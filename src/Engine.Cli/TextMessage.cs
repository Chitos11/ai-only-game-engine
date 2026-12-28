using System.Globalization;
using System.Text;

namespace Engine.Cli;

/// <summary>A named argument for a translated UI string. Numbers retain their precision until display.</summary>
public readonly record struct TextValue
{
    public string Name { get; }
    internal string? Text { get; }
    internal decimal Number { get; }

    public TextValue(string name, string value) => (Name, Text) = (name, value ?? throw new ArgumentNullException(nameof(value)));
    public TextValue(string name, decimal value) => (Name, Number) = (name, value);
}

// Each bound field can keep its own last result even when all rows share a key.
internal sealed class MessageCache
{
    private TextMessage? message;
    private TextValue[] arguments = [];
    private string result = "";

    public string Get(TextMessage source, ReadOnlySpan<TextValue> values)
    {
        if (message == source && values.SequenceEqual(arguments)) return result;
        string text = source.Format(values);
        if (arguments.Length != values.Length) arguments = new TextValue[values.Length];
        values.CopyTo(arguments);
        message = source;
        return result = text;
    }
}

internal sealed class TextMessage
{
    private readonly record struct Part(string Text, bool IsValue = false, string? Format = null, string? Particle = null);
    private readonly string key;
    private readonly NumberFormatInfo numbers;
    private readonly Part[] parts;
    private MessageCache? cache;
    private TextMessage? expanded;
    public string[] Names { get; }

    private TextMessage(string key, NumberFormatInfo numbers, Part[] parts)
    {
        this.key = key;
        this.numbers = numbers;
        this.parts = parts;
        Names = parts.Where(p => p.IsValue).Select(p => p.Text).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    public static TextMessage Parse(string key, NumberFormatInfo numbers, string text)
    {
        if (!text.AsSpan().ContainsAny('{', '}')) return new(key, numbers, [new(text)]);
        var parts = new List<Part>();
        var literal = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is not ('{' or '}')) { literal.Append(c); continue; }
            if (i + 1 < text.Length && text[i + 1] == c) { literal.Append(c); i++; continue; }
            int end = text.IndexOf('}', i + 1);
            if (c == '}' || end < 0) throw new FormatException("Unpaired brace. Use {{ or }} for a literal brace.");
            if (literal.Length > 0) { parts.Add(new(literal.ToString())); literal.Clear(); }
            string token = text[(i + 1)..end];
            var fields = token.Split('|', 2);
            var value = fields[0].Split(':', 2);
            string name = value[0];
            string? format = value.ElementAtOrDefault(1);
            string? particle = fields.ElementAtOrDefault(1);
            if (name.Length == 0 || name.Any(c => !char.IsLetterOrDigit(c) && c != '_') ||
                format != null && (format.Length is < 2 or > 3 || format[0] is not ('N' or 'F') ||
                    !int.TryParse(format.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int digits) ||
                    digits > 28) ||
                particle is not (null or "은/는" or "이/가" or "을/를" or "과/와" or "으로/로"))
                throw new FormatException($"Invalid placeholder '{{{token}}}'.");
            parts.Add(new(name, true, format, particle));
            i = end;
        }
        if (literal.Length > 0) parts.Add(new(literal.ToString()));
        return new(key, numbers, parts.ToArray());
    }

    // Count Unicode scalars, not the braces, argument names or substituted values.
    public TextMessage Pseudo => expanded ??= Expand();

    private TextMessage Expand()
    {
        int count = parts.Where(p => !p.IsValue).Sum(p => p.Text.EnumerateRunes().Count());
        int extra = (int)Math.Round(count * .4, MidpointRounding.AwayFromZero);
        return extra == 0 ? this : new(key, numbers, [.. parts, new(new string('~', extra))]);
    }

    public IEnumerable<string> Samples()
    {
        foreach (var part in parts)
        {
            if (!part.IsValue) yield return part.Text;
            if (part.Particle != null) yield return part.Particle.Replace("/", "(") + ")";
            if (part.Format != null)
                yield return "0123456789-" + (part.Format[0] == 'N' ? numbers.NumberGroupSeparator : "") +
                    (part.Format.TrimEnd('0').Length > 1 ? numbers.NumberDecimalSeparator : "");
        }
    }

    internal string? MissingArgument(ReadOnlySpan<TextValue> values)
    {
        foreach (string name in Names)
        {
            int i = 0;
            while (i < values.Length && values[i].Name != name) i++;
            if (i == values.Length) return name;
        }
        return null;
    }

    public string Read(ReadOnlySpan<TextValue> values, MessageCache? field = null)
    {
        if (parts.Length == 1 && !parts[0].IsValue) return parts[0].Text;
        return (field ?? (cache ??= new())).Get(this, values);
    }

    internal string Format(ReadOnlySpan<TextValue> values)
    {
        var result = new StringBuilder();
        foreach (var part in parts)
        {
            if (!part.IsValue) { result.Append(part.Text); continue; }
            int i = 0;
            while (i < values.Length && values[i].Name != part.Text) i++;
            if (i == values.Length)
                throw new InvalidDataException($"Translation '{key}' requires value '{part.Text}'.");
            var value = values[i];
            if (value.Text != null && part.Format != null)
                throw new InvalidDataException($"Translation '{key}' requires a number for '{part.Text}'.");
            // Equal decimals can carry different scales. Match cache equality while retaining all 28 places.
            string s = value.Text ?? value.Number.ToString(part.Format ?? "0.############################", numbers);
            result.Append(s);
            if (part.Particle != null) result.Append(Particle(s, part.Particle));
        }
        return result.ToString();
    }

    private static string Particle(string value, string pair)
    {
        // The final digit determines the reading even in grouped numbers like 1,000.
        char c = value.Length == 0 ? '\0' : value[^1];
        int final = c switch
        {
            >= '가' and <= '힣' => (c - '가') % 28,
            '1' or '7' or '8' => 8, // ㄹ
            '0' or '3' or '6' => 1,
            '2' or '4' or '5' or '9' => 0,
            _ => -1
        };
        int slash = pair.IndexOf('/');
        if (final < 0) return pair[..slash] + "(" + pair[(slash + 1)..] + ")";
        return final == 0 || final == 8 && pair == "으로/로" ? pair[(slash + 1)..] : pair[..slash];
    }
}
