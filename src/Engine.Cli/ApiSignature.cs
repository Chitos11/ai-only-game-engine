using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Engine.Cli;

internal sealed class ApiSignature
{
    private readonly NullabilityInfoContext nullable = new();

    internal static string TypeName(Type type, NullabilityInfo? info = null)
    {
        if (type.IsByRef) return TypeName(type.GetElementType()!, info);
        if (Nullable.GetUnderlyingType(type) is { } element) return TypeName(element, info) + "?";
        string suffix = !type.IsValueType && info?.ReadState == NullabilityState.Nullable ? "?" : "";
        if (type.IsArray)
            return TypeName(type.GetElementType()!, info?.ElementType) + "[" + new string(',', type.GetArrayRank() - 1) + "]" + suffix;
        if (type.IsGenericParameter) return type.Name + suffix;
        var args = type.GetGenericArguments();
        int outer = type.DeclaringType?.GetGenericArguments().Length ?? 0;
        string prefix = type.DeclaringType == null ? "" : TypeName(type.DeclaringType) + ".";
        string name = type.FullName switch
        {
            "System.Void" => "void", "System.Boolean" => "bool", "System.Char" => "char",
            "System.Byte" => "byte", "System.SByte" => "sbyte", "System.Int16" => "short",
            "System.UInt16" => "ushort", "System.Int32" => "int", "System.UInt32" => "uint",
            "System.Int64" => "long", "System.UInt64" => "ulong", "System.Single" => "float",
            "System.Double" => "double", "System.Decimal" => "decimal", "System.Object" => "object",
            "System.String" => "string", _ => type.Name.Split('`')[0]
        };
        if (args.Length > outer)
            name += "<" + string.Join(", ", args.Select((arg, i) =>
                TypeName(arg, info?.GenericTypeArguments.ElementAtOrDefault(i))).Skip(outer)) + ">";
        return prefix + name + suffix;
    }

    private static string Literal(object? value, Type type)
    {
        if (value == null) return type.IsValueType && Nullable.GetUnderlyingType(type) == null ? "default" : "null";
        if (value is bool b) return b ? "true" : "false";
        if (value is string s) return JsonSerializer.Serialize(s);
        if (value is char c) return "'" + JsonSerializer.Serialize(c)[1..^1] + "'";
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Enum.GetName(type, value) is { } name ? TypeName(type) + "." + name :
            $"({TypeName(type)}){Convert.ToInt64(value, CultureInfo.InvariantCulture)}";
        string text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (value is float f)
            return !float.IsFinite(f) ? "float." + (float.IsNaN(f) ? "NaN" : f < 0 ? "NegativeInfinity" : "PositiveInfinity")
                : text + "f";
        if (value is double d && !double.IsFinite(d))
            return "double." + (double.IsNaN(d) ? "NaN" : d < 0 ? "NegativeInfinity" : "PositiveInfinity");
        return text + (value is decimal ? "m" : "");
    }

    private string Parameter(ParameterInfo p)
    {
        string modifier = p.ParameterType.IsByRef ? p.IsOut ? "out " : p.IsIn ? "in " : "ref " :
            p.IsDefined(typeof(ParamArrayAttribute)) ? "params " : "";
        string fallback = p.HasDefaultValue ? " = " + Literal(p.DefaultValue, p.ParameterType) : "";
        return modifier + TypeName(p.ParameterType, nullable.Create(p)) + " " + p.Name + fallback;
    }

    private string Parameters(ParameterInfo[] args) => string.Join(", ", args.Select(Parameter));

    internal string Format(MemberInfo member)
    {
        switch (member)
        {
            case ConstructorInfo c:
                return $"{TypeName(c.DeclaringType!)}({Parameters(c.GetParameters())})";
            case MethodInfo m:
                string generic = m.IsGenericMethod
                    ? "<" + string.Join(", ", m.GetGenericArguments().Select(t => t.Name)) + ">" : "";
                return (m.IsStatic ? "static " : "") + (m.ReturnType.IsByRef ? "ref " : "") +
                    TypeName(m.ReturnType, nullable.Create(m.ReturnParameter)) + $" {m.Name}{generic}({Parameters(m.GetParameters())})";
            case PropertyInfo p:
                var args = p.GetIndexParameters();
                string name = args.Length == 0 ? p.Name : $"this[{Parameters(args)}]";
                string get = p.GetMethod?.IsPublic == true ? "get; " : "";
                string set = p.SetMethod?.IsPublic != true ? "" :
                    p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit))
                        ? "init; " : "set; ";
                return ((p.GetMethod ?? p.SetMethod)!.IsStatic ? "static " : "") +
                    TypeName(p.PropertyType, nullable.Create(p)) + $" {name} {{ {get}{set}}}";
            case FieldInfo f when f.DeclaringType!.IsEnum:
                return f.Name + " = " + Convert.ToString(f.GetRawConstantValue(), CultureInfo.InvariantCulture);
            case FieldInfo f:
                return (f.IsLiteral ? "const " : f.IsStatic ? "static " : "") + (f.IsInitOnly ? "readonly " : "") +
                    TypeName(f.FieldType, nullable.Create(f)) + " " + f.Name +
                    (f.IsLiteral ? " = " + Literal(f.GetRawConstantValue(), f.FieldType) : "");
            case EventInfo e:
                return "event " + TypeName(e.EventHandlerType!, nullable.Create(e)) + " " + e.Name;
            default:
                throw new ArgumentException("Unsupported member.");
        }
    }
}
