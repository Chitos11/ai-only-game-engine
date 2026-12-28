using System.Globalization;
using System.Text;

namespace Engine.Cli;

/// <summary>Positions count extended grapheme clusters. Translate to UTF-16 only at string boundaries.</summary>
internal sealed class TextField(int maxLength, bool integer, bool keepEditing)
{
    public int MaxLength => maxLength;
    public bool Integer => integer;
    public bool KeepEditing => keepEditing;
    public string Bound { get; set; } = "";
    public string? Draft { get; private set; }
    public string Value => Draft ?? Bound;
    public int Cursor { get; private set; }
    public int Anchor { get; private set; }
    public string Composition { get; private set; } = "";
    public string Display => preview ?? Value;
    public bool Composing => Composition.Length != 0;
    public int CompositionCursor { get; private set; }
    public int Count => starts.Length;
    public int Boundary(int index) => Offset(index);
    internal InputLine? Line;
    internal System.Drawing.Rectangle Caret;
    public int Left => Math.Min(Anchor, Cursor);
    public int Right => Math.Max(Anchor, Cursor);
    public string Selected => Value[Offset(Left)..Offset(Right)];

    private string checkedBinding = "", normalizedBinding = "";
    private string? preview;
    private int[] starts = [];
    private int Offset(int i) => i == Count ? Value.Length : starts[i];

    internal static string Clean(string text)
    {
        var line = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (c is '\r' or '\n' or '\t' or '\u2028' or '\u2029') line.Append(' ');
            else if (char.IsSurrogatePair(text, i)) line.Append(c).Append(text[++i]);
            else if (!char.IsControl(c) && !char.IsSurrogate(c) && c != '\ufffe') line.Append(c);
        }
        return line.ToString().Normalize(NormalizationForm.FormC);
    }

    public string? Check(string raw, out string text)
    {
        text = Clean(raw);
        if (integer && text.AsSpan().ContainsAnyExceptInRange('0', '9')) return "notInteger";
        return StringInfo.ParseCombiningCharacters(text).Length > maxLength ? "tooLong" : null;
    }

    // Bindings reset before every tick and draw. Cache both spellings across resets.
    public void ValidateBinding(string name)
    {
        if (Bound == normalizedBinding) return;
        if (Bound != checkedBinding)
        {
            if (Check(Bound, out var value) is { } reason)
            {
                string rule = reason == "tooLong" ? $"maxLength={maxLength}" : "accept=integer";
                throw new InvalidDataException($"Invalid binding for input '{name}' ({reason}, {rule}).");
            }
            checkedBinding = Bound;
            normalizedBinding = value;
        }
        Bound = normalizedBinding;
    }

    public void Begin(string? initial = null)
    {
        if (initial != null) Set(initial, initial.Length);
        else if (Draft == null) Set(Bound, Bound.Length);
        else Compose("");
    }

    public void Discard()
    {
        Compose("");
        Draft = null;
        starts = [];
        Cursor = Anchor = 0;
    }

    private void Set(string text, int offset)
    {
        Draft = text;
        starts = StringInfo.ParseCombiningCharacters(text);
        int index = Array.BinarySearch(starts, offset);
        Cursor = Anchor = index < 0 ? ~index : index;
        Compose("");
    }

    public void Select(int index, bool extend)
    {
        Cursor = Math.Clamp(index, 0, Count);
        if (!extend) Anchor = Cursor;
    }

    public void SelectAll()
    {
        Anchor = 0;
        Cursor = Count;
    }

    public void Move(int step, bool extend) =>
        Select(!extend && Left != Right ? step < 0 ? Left : Right : Cursor + step, extend);

    public void Delete(bool back)
    {
        if (Left == Right) Move(back ? -1 : 1, true);
        if (Left != Right) Replace("");
    }

    public void Insert(string raw)
    {
        Compose("");
        string text = Clean(raw);
        if (text.Length == 0 || integer && text.AsSpan().ContainsAnyExceptInRange('0', '9')) return;
        Replace(text);
    }

    private void Replace(string addition)
    {
        // Keep both sides of the selection. Joining can itself turn jamo or a combining
        // mark into part of another grapheme, even with a field already at capacity.
        string left = Value[..Offset(Left)], right = Value[Offset(Right)..];
        var boundaries = StringInfo.ParseCombiningCharacters(addition);
        int take = Math.Min(boundaries.Length, maxLength + 1);
        while (take >= 0)
        {
            int end = take == boundaries.Length ? addition.Length : boundaries[take];
            var prefix = string.Concat(left, addition.AsSpan(0, end)).Normalize();
            var next = (prefix + right).Normalize();
            int excess = StringInfo.ParseCombiningCharacters(next).Length - maxLength;
            if (excess <= 0)
            {
                Set(next, prefix.Length);
                return;
            }
            take -= excess;
        }
    }

    // Preedit temporarily replaces the selection on screen without changing the draft.
    public void Compose(string text, int start = -1)
    {
        Composition = text;
        preview = null;
        CompositionCursor = 0;
        if (text.Length == 0) return;
        preview = string.Concat(Value.AsSpan(0, Offset(Left)), text, Value.AsSpan(Offset(Right)));
        foreach (var rune in text.EnumerateRunes())
        {
            if (start-- == 0) break;
            CompositionCursor += rune.Utf16SequenceLength;
        }
    }

    internal int SelectionStart => Offset(Left);
    internal int SelectionEnd => Offset(Right);
    internal int CaretOffset => Composing ? SelectionStart + CompositionCursor : Offset(Cursor);
}
