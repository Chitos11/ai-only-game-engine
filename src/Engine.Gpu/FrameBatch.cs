using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Rendering;

namespace Engine.Gpu;

internal readonly record struct Texture(nint Handle, int Width, int Height);

internal struct Batch(uint start)
{
    public const int Capacity = 4;
    [InlineArray(Capacity)]
    public struct Slots { nint first; }

    public readonly uint Start = start;
    public uint Count;
    public Slots Textures;

    // A solid/gradient path does not sample a texture. It can stay in a full batch.
    public int Append(nint texture)
    {
        int slot = 0;
        if (texture != 0)
        {
            while (slot < Capacity && Textures[slot] != texture && Textures[slot] != 0) slot++;
            if (slot == Capacity) return -1;
            Textures[slot] = texture;
        }
        Count += 6;
        return slot;
    }
}
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Vertex(Vector2 Position, uint Command);

/// <summary>One conservative quad per command. The fragment shader evaluates coverage in local space.</summary>
internal sealed class FrameBatch
{
    readonly List<Vertex> vertices = [];
    readonly List<Vector4> data = [];
    readonly List<Batch> batches = [];
    public ReadOnlySpan<Vertex> Vertices => CollectionsMarshal.AsSpan(vertices);
    public ReadOnlySpan<Vector4> Data => CollectionsMarshal.AsSpan(data);
    public ReadOnlySpan<Batch> Batches => CollectionsMarshal.AsSpan(batches);

    public void Prepare(Frame2D frame, int width, int height, IReadOnlyDictionary<string, Texture> images, Texture white,
        FrameDevice.FontBook fonts)
    {
        if (frame.Width <= 0 || frame.Height <= 0) throw new ArgumentException("Call Frame2D.Begin before rendering.");
        vertices.Clear();
        data.Clear();
        batches.Clear();
        var size = new Vector2(width, height);
        Vector2 offset, scale;
        if (frame.View is { Viewport: var viewport })
        {
            offset = new(viewport.X, viewport.Y);
            scale = new(viewport.Width / frame.Width, viewport.Height / frame.Height);
        }
        else
        {
            scale = new(Math.Min((float)width / frame.Width, (float)height / frame.Height));
            offset = (size - new Vector2(frame.Width, frame.Height) * scale) / 2;
        }
        var fit = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(offset);
        var toNdc = new Vector2(2, -2) / size;
        for (int i = 0; i < frame.Count; ++i)
        {
            var c = frame[i];
            if (c.Kind == Shape.Text)
            {
                var transform = c.World * fit;
                if (!Matrix3x2.Invert(transform, out var inv)) continue;
                fonts.Layout(c, transform);
                foreach (var glyph in fonts.Quads)
                {
                    var quad = c with { Kind = Shape.Sprite, Source = glyph.Source, Box = glyph.Box };
                    Emit(quad, glyph.Image, glyph.PixelAligned, transform, inv, fit, offset, size, toNdc,
                        c.Text!.PointAnchor ? null : c.Box);
                }
                continue;
            }
            if (c.Kind is < Shape.Rectangle or > Shape.RadialGradient)
                throw new InvalidOperationException($"command {i}: unsupported shape {c.Kind}");
            var texture = white;
            bool nearest = c.Kind == Shape.Sprite && c.Layer?.Pixelated == true;
            if (c.Kind == Shape.Sprite)
            {
                if (!images.TryGetValue(c.Image!, out texture))
                    throw new InvalidOperationException($"command {i}: image '{c.Image}' is not registered");
                var src = c.Source;
                if (src.Left < 0 || src.Top < 0 || src.Right > texture.Width || src.Bottom > texture.Height)
                    throw new InvalidOperationException($"command {i}: source outside image '{c.Image}'");
            }
            // Avoid FrameGeometry's allocating polygon query. Odd-even coverage handles degenerate paths.
            if (c.Kind != Shape.Polygon && c.IsEmpty()) continue;
            var world = c.World * fit;
            if (!Matrix3x2.Invert(world, out var inverse)) continue;
            Emit(c, texture, nearest, world, inverse, fit, offset, size, toNdc);
        }
    }

    void Emit(DrawCommand c, Texture texture, bool nearest, Matrix3x2 world, Matrix3x2 inverse,
        Matrix3x2 fit, Vector2 offset, Vector2 size, Vector2 toNdc, RectangleF? textClip = null)
    {
        var bounds = Bounds(c);
        var center = Vector2.Transform(new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), world);
        var half = Vector2.Abs(new Vector2(world.M11, world.M12)) * (bounds.Width / 2)
            + Vector2.Abs(new Vector2(world.M21, world.M22)) * (bounds.Height / 2) + Vector2.One;
        var min = Vector2.Max(center - half, offset);
        var max = Vector2.Min(center + half, size - offset);
        if (max.X <= min.X || max.Y <= min.Y) return;
        var index = (uint)data.Count;
        nint handle = c.Kind == Shape.Sprite ? texture.Handle : 0;
        int slot = batches.Count == 0 ? -1 : CollectionsMarshal.AsSpan(batches)[^1].Append(handle);
        if (slot < 0)
        {
            var next = new Batch((uint)vertices.Count);
            slot = next.Append(handle);
            batches.Add(next);
        }
        Pack(c, inverse, fit, texture, nearest, slot, textClip);
        var a = min * toNdc + new Vector2(-1, 1);
        var b = max * toNdc + new Vector2(-1, 1);
        vertices.Add(new(a, index));
        vertices.Add(new(new(b.X, a.Y), index));
        vertices.Add(new(b, index));
        vertices.Add(new(a, index));
        vertices.Add(new(b, index));
        vertices.Add(new(new(a.X, b.Y), index));
    }

    static RectangleF Bounds(DrawCommand c)
    {
        var b = c.Box;
        if (!c.Points.IsEmpty)
        {
            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            foreach (var point in c.Points.Span)
            {
                min = Vector2.Min(min, point.ToVector2());
                max = Vector2.Max(max, point.ToVector2());
            }
            b = RectangleF.FromLTRB(min.X, min.Y, max.X, max.Y);
        }
        // Miter joins may project beyond the endpoints by up to the default pen miter limit.
        float pad = c.Kind == Shape.Lines && c.Points.Length > 2 ? 5 * c.Stroke : c.Stroke / 2;
        b.Inflate(pad, pad);
        return b;
    }

    static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    static Vector4 Rgba(Color c) => new Vector4(c.R, c.G, c.B, c.A) / 255;

    // GDI+ starts a closed dash pattern one flattened segment before the seam.
    // Estimate its length by subdividing a cubic quarter arc until the midpoint
    // deviates from the chord by at most a quarter of an output pixel.
    static float FirstChord(Vector2 radii, Matrix3x2 world)
    {
        var rx = Vector2.TransformNormal(new Vector2(radii.X, 0), world);
        var ry = Vector2.TransformNormal(new Vector2(0, radii.Y), world);
        float sagitta = (1 - MathF.Sqrt(.5f)) * MathF.Max(rx.Length(), ry.Length());
        float t = 1;
        while (sagitta * t * t > .25f) t *= .5f;
        float u = 1 - t, k = 4 * (MathF.Sqrt(2) - 1) / 3;
        var chord = new Vector2(t * t * (3 * u * (1 - k) + t), t * (3 * k * u * u + t * (3 * u + t)));
        return (chord * radii).Length();
    }

    // Header of eight float4s, then inverse clip rows, path, dash ends and gradient stops.
    // Frame.hlsl consumes this layout. Indices are in float4s, never bytes.
    void Pack(DrawCommand c, Matrix3x2 inv, Matrix3x2 fit, Texture texture, bool nearest, int slot, RectangleF? textClip)
    {
        int index = data.Count;
        var b = c.Box;
        data.Add(new(b.X, b.Y, b.Width, b.Height));
        data.Add(Rgba(c.Color));
        data.Add(new(inv.M11, inv.M21, inv.M31, c.Layer?.Smooth == false ? 0 : 1));
        data.Add(new(inv.M12, inv.M22, inv.M32, (int)c.Kind));
        data.Add(default); // counts
        data.Add(default); // stroke or UV
        data.Add(c.Kind == Shape.LinearGradient ? GradientAxis(b, c.Gradient!) : default);
        data.Add(c.Gradient is { } g ? Rgba(g.EndColor) : new Vector4(slot, 0, 0, 0));
        int clips = 0;
        if (textClip is { } area)
        {
            data.Add(new(inv.M11, inv.M21, inv.M31 - area.X, area.Width));
            data.Add(new(inv.M12, inv.M22, inv.M32 - area.Y, area.Height));
            ++clips;
        }
        for (var layer = c.Layer; layer != null; layer = layer.Parent)
        {
            if (layer.Clip is not { } box) continue;
            Matrix3x2.Invert(layer.World * fit, out var m);
            data.Add(new(m.M11, m.M21, m.M31 - box.X, box.Width));
            data.Add(new(m.M12, m.M22, m.M32 - box.Y, box.Height));
            ++clips;
        }
        var points = c.Points.Span;
        float travel = 0;
        for (int i = 0; i < points.Length; ++i)
        {
            var p = points[i].ToVector2();
            float length = i + 1 < points.Length ? Vector2.Distance(p, points[i+1].ToVector2()) : 0;
            data.Add(new(p, travel, length));
            travel += length;
        }
        float period = 0;
        foreach (float dash in c.Dashes.Span)
        {
            period += c.Stroke * dash;
            data.Add(new(period, 0, 0, 0));
        }
        float start = c.Start % 360;
        if (c.Kind == Shape.Ellipse && !c.Dashes.IsEmpty)
        {
            // A quarter-perimeter table maps the ellipse parameter to distance along the pen.
            Vector2 radii = new(b.Width / 2, b.Height / 2);
            start = FirstChord(radii, c.World * fit);
            Vector2 last = new(radii.X, 0);
            float distance = 0;
            data.Add(default);
            for (int n = 1; n <= 128; n++)
            {
                var p = Direction(n * (MathF.PI / 256)) * radii;
                distance += Vector2.Distance(last, p);
                data.Add(new(distance, 0, 0, 0));
                last = p;
            }
        }
        if (c.Gradient is { } gradient)
            foreach (var stop in gradient.Stops.Span)
            {
                data.Add(new(stop.Position, 0, 0, 0));
                data.Add(Rgba(stop.Color));
            }
        data[index + 4] = new(clips, points.Length, c.Dashes.Length, c.Gradient?.Stops.Length ?? 0);
        if (c.Kind == Shape.Sprite)
        {
            var r = c.Source;
            var rect = new Vector4(c.FlipX ? r.Right : r.Left, c.FlipY ? r.Bottom : r.Top,
                c.FlipX ? -r.Width : r.Width, c.FlipY ? -r.Height : r.Height);
            if (nearest)
                data[index + 5] = rect / new Vector4(texture.Width, texture.Height, texture.Width, texture.Height);
            else
            {
                // Bilinear coordinates stay in texels. Clamp both taps to this half-open cell.
                data[index + 5] = rect;
                var (left, right) = TexelRange(r.Left, r.Right);
                var (top, bottom) = TexelRange(r.Top, r.Bottom);
                data[index + 6] = new(left, top, right, bottom);
            }
        }
        else data[index + 5] = new(c.Stroke, start, Math.Clamp(c.Sweep, -360, 360), period);
    }

    static (int First, int End) TexelRange(float start, float end)
    {
        // Include centers i + 0.5 in [start, end). A subtexel region may
        // contain no center, in which case use the texel under its midpoint.
        int first = (int)MathF.Ceiling(start - .5f), limit = (int)MathF.Ceiling(end - .5f);
        if (first < limit) return (first, limit);
        int middle = (int)(((double)start + end) / 2);
        return (middle, middle + 1);
    }

    static Vector4 GradientAxis(RectangleF b, Gradient g)
    {
        Vector2 a, delta;
        if (g.Start is { } from && g.End is { } to)
        {
            a = from.ToVector2();
            delta = to.ToVector2() - a;
        }
        else
        {
            // Exact cardinal axes keep the periodic brush seam on the rectangle edge.
            var direction = (g.Angle % 360) switch
            {
                0 => Vector2.UnitX,
                90 or -270 => Vector2.UnitY,
                180 or -180 => -Vector2.UnitX,
                270 or -90 => -Vector2.UnitY,
                var angle => Direction(angle * (MathF.PI / 180))
            };
            var size = new Vector2(b.Width, b.Height);
            delta = direction * Vector2.Dot(Vector2.Abs(direction), size);
            a = new Vector2(b.X, b.Y) + (size - delta) / 2;
        }
        var axis = delta / delta.LengthSquared();
        return new(a, axis.X, axis.Y);
    }
}
