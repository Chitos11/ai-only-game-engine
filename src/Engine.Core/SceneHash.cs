using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Engine.Core;

/// <summary>Hash the scene document before game defaults or migrations are applied.</summary>
public static class SceneHash
{
    // UTF-32 LE starts with the UTF-16 LE preamble. Test the longer markers first.
    private static readonly Encoding[] WideEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
    ];

    public static string FromFile(string path) => Compute(File.ReadAllBytes(path));

    public static string Compute(ReadOnlyMemory<byte> bytes)
    {
        static string Hash(ReadOnlySpan<byte> input) => Convert.ToHexStringLower(SHA256.HashData(input));

        try
        {
            using var doc = JsonDocument.Parse(Utf8(bytes), new JsonDocumentOptions { MaxDepth = 1000 });
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer)) Write(writer, doc.RootElement);
            return Hash(buffer.WrittenSpan);
        }
        catch (JsonException) { return Hash(bytes.Span); }
        catch (DecoderFallbackException) { return Hash(bytes.Span); }
        catch (InvalidOperationException) { return Hash(bytes.Span); } // Invalid Unicode in a JSON string.
    }

    private static ReadOnlyMemory<byte> Utf8(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Span.StartsWith(Encoding.UTF8.Preamble)) return bytes[Encoding.UTF8.Preamble.Length..];
        // File.ReadAllText also recognizes UTF-16 and UTF-32 byte order marks.
        foreach (var encoding in WideEncodings)
            if (bytes.Span.StartsWith(encoding.Preamble))
                return Encoding.Convert(encoding, Encoding.UTF8, bytes[encoding.Preamble.Length..].ToArray());
        return bytes;
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(Normalize(value.GetRawText()), skipInputValidation: true);
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString());
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    // Keep the significand as digits. Never round through double/decimal or expand a large exponent.
    private static string Normalize(string token)
    {
        bool negative = token[0] == '-';
        int e = token.AsSpan().IndexOfAny('e', 'E');
        string mantissa = token[(negative ? 1 : 0)..(e < 0 ? token.Length : e)];
        int point = mantissa.IndexOf('.');
        string digits = mantissa.Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return "0";
        string significant = digits.TrimEnd('0');
        BigInteger power = e < 0 ? 0 : BigInteger.Parse(token.AsSpan(e + 1), CultureInfo.InvariantCulture);
        if (point >= 0) power -= mantissa.Length - point - 1;
        power += digits.Length - significant.Length;
        return (negative ? "-" : "") + significant +
            (power.IsZero ? "" : "e" + power.ToString(CultureInfo.InvariantCulture));
    }
}
