using System.Drawing;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed record FramePoint(float X, float Y);
internal sealed record FrameBox(float X, float Y, float Width, float Height);

internal sealed record FrameCondition(string? Entity = null, string? Name = null, bool? Visible = null,
    string? Text = null, FrameBox? Inside = null, FramePoint? TopAt = null, bool? TextFits = null)
{
    public string? InvalidReason()
    {
        if (Entity == null && Name == null || Entity != null && string.IsNullOrWhiteSpace(Entity) ||
            Name != null && string.IsNullOrWhiteSpace(Name))
            return "Select a non-blank entity, name or both.";
        if (Visible == null && Text == null && Inside == null && TopAt == null && TextFits == null)
            return "Supply visible, text, inside, topAt or textFits.";
        if (TextFits != null && (Name == null || Entity != null))
            return "Select a UI name without an entity for textFits.";
        if (TopAt is { } p && (!float.IsFinite(p.X) || !float.IsFinite(p.Y)))
            return "topAt requires finite x and y.";
        if (Inside is { } b && (b.Width < 0 || b.Height < 0 || !float.IsFinite(b.X) || !float.IsFinite(b.Y) ||
            !float.IsFinite(b.X + b.Width) || !float.IsFinite(b.Y + b.Height)))
            return "inside requires finite bounds with non-negative width and height.";
        return null;
    }

    public Mismatch? Compare(Frame2D frame, long tick, int index, UiLayout? ui = null)
    {
        bool Selected(int i) => FrameQuery.Matches(frame[i], Entity, Name);
        var targets = Enumerable.Range(0, frame.Count).Where(Selected).ToArray();
        bool missing = targets.Length == 0;
        Mismatch Fail(string field, JsonNode expected, JsonNode? actual) =>
            new(tick, $"frame[{index}].{field}", expected, actual, missing);
        static JsonObject Object(object value) => JsonObject.Create(GameJson.ToElement(value))!;

        if (TextFits is bool fits)
        {
            var item = ui?.Elements.FirstOrDefault(e => e.Name == Name && e.Visible && e.Kind is "text" or "button" or "input");
            if (ui == null || item == null)
                return Fail("textFits", fits, $"Expected a visible UI text, input or button named '{Name}'. Try --reveal for list items.");
            if (item.Input is { Display.Length: > 0 })
            {
                if (!fits) return Fail("textFits", fits, true);
            }
            else
            {
                var measured = ui.Measure(item);
                if (measured == null) return Fail("textFits", fits, ui.TextError);
                if (measured.Fits != fits)
                    return Fail("textFits", fits, Object(new { Name, measurementSource = ui.Source(item), measurement = measured }));
            }
        }

        if (Visible.HasValue || Text != null)
        {
            var seen = targets.Where(i => frame[i].Visible(frame.Width, frame.Height)).ToArray();
            if (Visible is bool expected && expected != (seen.Length != 0))
                return Fail("visible", expected, seen.Length != 0);
            if (Text != null)
            {
                var texts = seen.Select(i => frame[i].Text?.Value).OfType<string>().ToArray();
                if (!texts.Contains(Text, StringComparer.Ordinal))
                    return Fail("text", Text, JsonArray.Create(GameJson.ToElement(texts)));
            }
        }

        if (Inside is { } b)
        {
            if (missing) return Fail("inside", Object(b), null);
            var container = new RectangleF(b.X, b.Y, b.Width, b.Height);
            foreach (int i in targets)
            {
                if (frame[i].IsEmpty()) continue;
                var bounds = frame[i].Bounds();
                if (!container.Contains(bounds))
                    return Fail("inside", Object(b), Object(new { index = i, bounds = FrameQuery.Box(bounds) }));
            }
        }

        if (TopAt is { } p)
        {
            // Include every layer in the hit test, even ones outside the selector.
            for (int i = frame.Count - 1; i >= 0; --i)
            {
                var command = frame[i];
                if (!command.Covers(new(p.X, p.Y))) continue;
                return Selected(i) ? null :
                    Fail("topAt", Object(p), Object(new { index = i, command.Entity, command.Name }));
            }
            return Fail("topAt", Object(p), null);
        }
        return null;
    }
}
