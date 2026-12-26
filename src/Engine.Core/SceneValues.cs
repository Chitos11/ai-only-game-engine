using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    private sealed partial class SceneReader
    {
        private readonly Dictionary<Type, string[]?> _enumNames = [];
        private readonly Dictionary<MemberInfo, string?> _referenceKinds = [];

        private object? ReadValue(Entry entry, JsonElement data, SceneLocation at) =>
            ReadValue(entry, data, at, out _);

        private object? ReadValue(Entry entry, JsonElement data, SceneLocation at, out JsonElement full)
        {
            full = default;
            int before = _errors.Count;
            try
            {
                CheckInput(data, entry.Type, at);
                if (_errors.Count != before) return null;
                if (entry.Checks.SaveError is { } reason) throw new InvalidDataException(reason);
                var value = data.Deserialize(entry.Type, Json);
                if (value == null) throw new InvalidDataException("Expected a non-null value.");
                if (entry.Checks.CheckRuntimeTypes) CheckRuntimeType(entry.Type, value, entry.Name);
                full = Serialize(entry, value, "scene");
                CheckSupplied(data, full, entry.Type, at);
                if (_errors.Count != before) return null;

                // A constructor may also change omitted defaults on the next read. The complete
                // value must survive the same strict comparison as a snapshot, including defaults.
                var restored = full.Deserialize(entry.Type, Json);
                if (restored == null || !JsonElement.DeepEquals(full, Serialize(entry, restored, "scene")))
                    throw new InvalidDataException("Cannot restore the complete value from a snapshot.");
                return value;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (ex is ArgumentException { ParamName: { } name } &&
                    Json.GetTypeInfo(entry.Type).Properties.Any(p => p.Name == name))
                    at = at.Field(name);
                _errors.Add(at, ex.Message);
                return null;
            }
        }

        // Inspect the serializer's actual member names and constructor bindings. Deserializing
        // the whole value first would only report the first bad field in each component.
        private void CheckInput(JsonElement data, Type type, SceneLocation at, JsonPropertyInfo? property = null,
            bool partial = false)
        {
            if (data.ValueKind == JsonValueKind.Null)
            {
                if (Nullable.GetUnderlyingType(type) == null &&
                    (type.IsValueType || property is { IsSetNullable: false } || property == null))
                    _errors.Add(at, "Expected a non-null value.");
                return;
            }

            type = Nullable.GetUnderlyingType(type) ?? type;
            var info = SceneJson.GetTypeInfo(type);
            if (info.Kind == JsonTypeInfoKind.Object)
            {
                if (data.ValueKind != JsonValueKind.Object) { _errors.Add(at, "Expected an object."); return; }
                foreach (var (key, field, child) in Fields(data, at))
                {
                    var member = info.Properties.FirstOrDefault(p => p.Get != null && p.Name == key);
                    if (member == null)
                        _errors.Add(child, "Unknown or ignored field.",
                            info.Properties.Where(p => p.Get != null).Select(p => p.Name).ToArray());
                    else if (member.Set == null && member.AssociatedParameter == null)
                        _errors.Add(child, "Read-only field without a matching constructor argument.");
                    else CheckInput(field, member.PropertyType, child, member, partial);
                }
                // A later layer can complete an object, but cannot patch an array or dictionary element.
                if (partial) return;
                foreach (var member in info.Properties)
                    if (member.Get != null && (member.IsRequired ||
                        member.AssociatedParameter is { HasDefaultValue: false, IsMemberInitializer: false })
                        && !data.TryGetProperty(member.Name, out _))
                        _errors.Add(at.Field(member.Name), "Missing required field.");
                return;
            }
            if (info.Kind == JsonTypeInfoKind.Dictionary)
            {
                foreach (var (_, item, child) in Fields(data, at)) CheckInput(item, info.ElementType!, child);
                return;
            }
            if (info.Kind == JsonTypeInfoKind.Enumerable)
            {
                if (data.ValueKind != JsonValueKind.Array) { _errors.Add(at, "Expected an array."); return; }
                int i = 0;
                foreach (var item in data.EnumerateArray()) CheckInput(item, info.ElementType!, at.Index(i++));
                return;
            }

            if (type.IsEnum && EnumNames(type) is { } allowed)
            {
                if (data.ValueKind != JsonValueKind.String || !allowed.Contains(data.GetString()))
                    _errors.Add(at, "Expected a registered enum name.", allowed);
                return;
            }
            try
            {
                var parsed = data.Deserialize(type, Json);
                if (parsed is float f && !float.IsFinite(f) || parsed is double d && !double.IsFinite(d) ||
                    parsed is Half h && !Half.IsFinite(h))
                    _errors.Add(at, "Expected a finite number.");
                else if (property?.AttributeProvider is MemberInfo member &&
                    member.GetCustomAttribute<ComponentRangeAttribute>() is { } range &&
                    data.ValueKind == JsonValueKind.Number &&
                    (Compare(data, range.Minimum) < 0 || Compare(data, range.Maximum) > 0))
                    _errors.Add(at, FormattableString.Invariant($"Expected {range.Minimum} through {range.Maximum} inclusive."));
            }
            catch (JsonException) { _errors.Add(at, $"Expected a valid {type.Name} value."); }
        }

        private string[]? EnumNames(Type type)
        {
            if (!_enumNames.TryGetValue(type, out var names))
                _enumNames[type] = names = Json.GetJsonSchemaAsNode(type, SchemaOptions)["enum"]?
                    .AsArray().Select(n => n!.GetValue<string>()).ToArray();
            return names;
        }

        private static int Compare(JsonElement number, double boundary)
        {
            int result = number.GetDouble().CompareTo(boundary);
            // A long integer or high-precision decimal can round onto the inclusive boundary.
            if (result == 0 && number.TryGetDecimal(out decimal exact) &&
                decimal.TryParse(boundary.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out decimal limit))
                return exact.CompareTo(limit);
            return result;
        }

        // Compare only supplied fields, allowing defaults to fill in the others. Round numeric
        // input to its declared floating-point type, never to an arbitrary epsilon.
        private void CheckSupplied(JsonElement input, JsonElement actual, Type type, SceneLocation at)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (input.ValueKind == actual.ValueKind)
            {
                var info = Json.GetTypeInfo(type);
                if (input.ValueKind == JsonValueKind.Object)
                {
                    // Check the fully merged value, including defaults on omitted marked fields.
                    bool defaults = input.GetPropertyCount() < actual.GetPropertyCount();
                    foreach (var property in info.Properties)
                    {
                        if (property.PropertyType != typeof(string))
                        {
                            // A default object can itself contain marked string members.
                            if (defaults && !input.TryGetProperty(property.Name, out _) &&
                                actual.TryGetProperty(property.Name, out var nested) &&
                                nested.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                                CheckSupplied(nested, nested, property.PropertyType, at.Field(property.Name));
                            continue;
                        }
                        if (property.AttributeProvider is not MemberInfo member) continue;
                        if (!_referenceKinds.TryGetValue(member, out var kind))
                            _referenceKinds[member] = kind = member.IsDefined(typeof(SceneReferenceAttribute)) ? "scene" :
                                member.GetCustomAttribute<AssetReferenceAttribute>()?.Kind;
                        if (kind != null && actual.TryGetProperty(property.Name, out var target) &&
                            target.ValueKind == JsonValueKind.String)
                            _errors.Reference(at.Field(property.Name), target.GetString()!, kind);
                    }
                    foreach (var field in input.EnumerateObject())
                    {
                        var child = at.Field(field.Name);
                        if (!actual.TryGetProperty(field.Name, out var found))
                            _errors.SuppliedError(child, "The supplied field was ignored.");
                        else
                        {
                            var childType = info.ElementType ?? info.Properties.FirstOrDefault(p => p.Name == field.Name)?.PropertyType;
                            CheckSupplied(field.Value, found, childType ?? typeof(JsonElement), child);
                        }
                    }
                    return;
                }
                if (input.ValueKind == JsonValueKind.Array && input.GetArrayLength() == actual.GetArrayLength())
                {
                    for (int i = 0; i < input.GetArrayLength(); i++)
                        CheckSupplied(input[i], actual[i], info.ElementType ?? typeof(JsonElement), at.Index(i));
                    return;
                }
                if (input.ValueKind == JsonValueKind.Number &&
                    (type == typeof(float) || type == typeof(double) || type == typeof(Half)) &&
                    Equals(input.Deserialize(type, Json), actual.Deserialize(type, Json))) return;
                if (JsonElement.DeepEquals(input, actual)) return;
            }
            _errors.SuppliedError(at, "The supplied value was changed or ignored.");
        }
    }
}
