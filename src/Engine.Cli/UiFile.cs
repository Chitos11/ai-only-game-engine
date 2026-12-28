using System.Text.Json;

namespace Engine.Cli;

public sealed record UiError(string Path, string? Name, string Message);

public sealed class UiLayoutException(IReadOnlyList<UiError> errors)
    : Exception("Invalid UI layout.")
{
    public IReadOnlyList<UiError> Errors { get; } = errors;
}

public sealed partial class UiLayout
{
    public static UiLayout Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var reader = new Reader();
        return reader.Read(document.RootElement);
    }

    // Keep reading siblings even after a bad field. Resolve links only after all names are known.
    private sealed class Reader
    {
        private readonly List<UiError> errors = [];
        private readonly Dictionary<string, UiElement> names = new(StringComparer.Ordinal);
        private readonly List<UiElement> elements = [];
        private readonly List<(UiElement From, string Path, string Target)> submissions = [];
        private readonly List<(UiElement From, string Path, string Target, Dictionary<string, UiElement>? Local)> links = [];

        public UiLayout Read(JsonElement file)
        {
            if (file.ValueKind != JsonValueKind.Object)
                throw new UiLayoutException([new("$", null, "Expected an object.")]);
            Fields(file, "$", null, ["format", "root"]);
            if (!file.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.Number ||
                !f.TryGetInt32(out int format) || format != 1)
                errors.Add(new("$.format", null, "Expected 1."));
            file.TryGetProperty("root", out var root);
            Element(root, "$.root");
            foreach (var (from, path, target, local) in links)
                if ((local?.GetValueOrDefault(target) ?? names.GetValueOrDefault(target))?.Kind is not ("button" or "input"))
                    errors.Add(new(path, from.Name, $"Unknown button '{target}'."));
            foreach (var (from, path, target) in submissions)
            {
                from.Submit = names.GetValueOrDefault(target);
                if (from.Submit?.Kind != "input") errors.Add(new(path, from.Name, $"Unknown input '{target}'."));
            }
            foreach (var item in elements)
                if (Parts(item.Name) is { } parts && names.GetValueOrDefault(parts.List)?.List is { } list &&
                    list.Template.ContainsKey(parts.Field))
                    errors.Add(new("$.root", item.Name, "Name reserved for a list item."));
            if (errors.Count > 0) throw new UiLayoutException(errors);
            return new(elements.ToArray(), names);
        }

        private void Fields(JsonElement value, string path, string? name, HashSet<string> allowed)
        {
            var seen = new HashSet<string>();
            foreach (var p in value.EnumerateObject())
            {
                if (!seen.Add(p.Name)) errors.Add(new($"{path}.{p.Name}", name, "Duplicate field."));
                else if (!allowed.Contains(p.Name)) errors.Add(new($"{path}.{p.Name}", name, "Unknown field."));
            }
        }

        private UiElement? Element(JsonElement node, string path, Dictionary<string, UiElement>? template = null)
        {
            if (node.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new(path, null, "Expected an element."));
                return null;
            }
            JsonElement Get(string key) => node.TryGetProperty(key, out var v) ? v : default;
            string? name = Get("name").ValueKind == JsonValueKind.String ? Get("name").GetString() : null;
            void Error(string key, string message) => errors.Add(new($"{path}.{key}", name, message));
            string Choice(string key, string? fallback, params string[] choices)
            {
                var v = Get(key);
                if (v.ValueKind == JsonValueKind.Undefined && fallback != null) return fallback;
                if (v.ValueKind == JsonValueKind.String && choices.Contains(v.GetString())) return v.GetString()!;
                Error(key, "Expected " + string.Join(" | ", choices) + ".");
                return "";
            }
            int Pixels(string key, bool signed = false)
            {
                var v = Get(key);
                if (v.ValueKind == JsonValueKind.Undefined) return 0;
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) &&
                    n >= (signed ? -MaxPixels : 0) && n <= MaxPixels) return n;
                Error(key, $"Expected whole pixels in [{(signed ? -MaxPixels : 0)}, {MaxPixels}].");
                return 0;
            }
            UiLength Length(string key)
            {
                var v = Get(key);
                if (v.ValueKind == JsonValueKind.Undefined) return default;
                if (v.ValueKind == JsonValueKind.Number) return new(Pixels(key), null);
                if (v.ValueKind == JsonValueKind.String)
                {
                    string s = v.GetString()!;
                    if (s == "fill") return default;
                    if (s.EndsWith('%') && decimal.TryParse(s.AsSpan(0, s.Length - 1),
                        System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture,
                        out decimal percent) && percent is >= 0 and <= 100) return new(null, percent);
                }
                Error(key, "Expected whole pixels, 0% to 100%, or fill.");
                return default;
            }

            string kind = Choice("kind", null, "box", "stack", "text", "button", "list", "input");
            HashSet<string> fields = ["kind", "name", "width", "height", "anchor", "x", "y"];
            if (kind is "box" or "stack") fields.UnionWith(["padding", "blocks", "children"]);
            if (kind == "stack") fields.UnionWith(["axis", "gap", "align"]);
            if (kind == "list") fields.UnionWith(["axis", "padding", "gap", "itemSize", "item"]);
            if (kind is "button" or "input") fields.Add("next");
            if (kind == "button") fields.Add("submit");
            if (kind == "input") fields.UnionWith(["maxLength", "accept", "keepEditing"]);
            bool caption = kind is "text" or "button" or "input";
            if (caption) fields.UnionWith(["textKey", "font", "fontSize", "bold", "align", "wrap"]);
            Fields(node, path, name, fields);
            var blocks = Get("blocks");
            if (blocks.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Undefined))
                Error("blocks", "Expected a boolean.");
            if (template != null && blocks.ValueKind == JsonValueKind.True)
                Error("blocks", "A list item cannot block earlier rows. Put the blocking panel outside the list.");
            var item = new UiElement(name ?? "", kind)
            {
                Width = Length("width"), Height = Length("height"),
                X = Pixels("x", true), Y = Pixels("y", true), Padding = Pixels("padding"), Gap = Pixels("gap"),
                Blocks = blocks.ValueKind == JsonValueKind.True,
                Horizontal = kind is "stack" or "list" && Choice("axis", null, "horizontal", "vertical") == "horizontal",
                Align = Choice("align", caption && kind != "input" ? "center" : "start", "start", "center", "end"),
                Anchor = Choice("anchor", "topLeft", "topLeft", "top", "topRight", "left", "center",
                    "right", "bottomLeft", "bottom", "bottomRight")
            };
            if (caption)
            {
                if (node.TryGetProperty("textKey", out var keyField))
                {
                    if (keyField.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(keyField.GetString()))
                        Error("textKey", "Expected a nonempty translation key.");
                    else item.TextKey = item.DeclaredKey = keyField.GetString();
                }
                bool Flag(string key, bool fallback)
                {
                    var flag = Get(key);
                    if (flag.ValueKind == JsonValueKind.Undefined) return fallback;
                    if (flag.ValueKind is JsonValueKind.True or JsonValueKind.False) return flag.GetBoolean();
                    Error(key, "Expected a boolean.");
                    return fallback;
                }
                if (Get("font") is { ValueKind: not JsonValueKind.Undefined } font)
                {
                    if (font.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(font.GetString()))
                        item.Font = font.GetString()!;
                    else Error("font", "Expected a nonempty font family.");
                }
                if (Get("fontSize") is { ValueKind: not JsonValueKind.Undefined } size)
                {
                    if (size.ValueKind == JsonValueKind.Number && size.TryGetSingle(out float n) && n is >= 1 and <= 1024)
                        item.FontSize = n;
                    else Error("fontSize", "Expected a size between 1 and 1024 canvas pixels.");
                }
                item.Bold = Flag("bold", kind == "button");
                item.Wrap = Flag("wrap", false);
                if (kind == "input")
                {
                    if (template != null) Error("kind", "An input cannot appear in a list item. Place it outside the list.");
                    if (item.Wrap) Error("wrap", "An input has only one line.");
                    int limit = 64;
                    if (node.TryGetProperty("maxLength", out var max) &&
                        (max.ValueKind != JsonValueKind.Number || !max.TryGetInt32(out limit) || limit is < 1 or > 65536))
                        Error("maxLength", "Expected 1 to 65536 visible characters.");
                    item.Input = new(limit, Choice("accept", "text", "text", "integer") == "integer",
                        Flag("keepEditing", false));
                }
                if (kind == "button" && node.TryGetProperty("submit", out var submit))
                {
                    if (submit.ValueKind != JsonValueKind.String) Error("submit", "Expected an input name.");
                    else submissions.Add((item, path + ".submit", submit.GetString()!));
                }
                item.Styled = kind == "input" || node.TryGetProperty("font", out _) || item.FontSize != null ||
                    node.TryGetProperty("bold", out _) || node.TryGetProperty("align", out _) || item.Wrap;
            }
            if (string.IsNullOrWhiteSpace(name)) Error("name", "Expected a nonempty name.");
            else if (!(template ?? names).TryAdd(name, item)) Error("name", "Duplicate name.");
            if (template == null) elements.Add(item);
            if (kind == "list")
            {
                if (template != null) Error("kind", "Nested lists are not supported.");
                int extent = Pixels("itemSize");
                if (extent <= 0) Error("itemSize", "Use one positive fixed item size in pixels for the whole list.");
                var local = new Dictionary<string, UiElement>(StringComparer.Ordinal);
                if (Element(Get("item"), path + ".item", local) is { } root)
                    item.List = new UiList(item, extent, root, local);
            }
            var next = Get("next");
            if (next.ValueKind == JsonValueKind.Object)
            {
                Fields(next, path + ".next", name, ["up", "down", "left", "right"]);
                foreach (var p in next.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.String)
                        Error($"next.{p.Name}", "Expected a button name.");
                    else
                    {
                        item.Next[p.Name] = p.Value.GetString()!;
                        links.Add((item, $"{path}.next.{p.Name}", item.Next[p.Name], template));
                    }
                }
            }
            else if (next.ValueKind != JsonValueKind.Undefined) Error("next", "Expected an object.");
            var children = Get("children");
            if (children.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (var child in children.EnumerateArray())
                    if (Element(child, $"{path}.children[{index++}]", template) is { } parsed) item.Children.Add(parsed);
            }
            else if (children.ValueKind != JsonValueKind.Undefined) Error("children", "Expected an array.");
            return item;
        }
    }
}
