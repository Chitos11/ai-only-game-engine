using System.Drawing;
using System.Numerics;

namespace Engine.Rendering;

/// <summary>A quarter degree per entry. No platform-specific trigonometry, no per-frame angle cache.</summary>
internal static class ParticleAngles
{
    private const int Quarter = 360;
    private static readonly Layer[] rotations = Build();

    private static Layer[] Build()
    {
        // Taylor series on [0, pi/2]. Evaluate one quadrant and reflect, including the axes.
        static double Sine(int step)
        {
            double x = step * (Math.PI / (2 * Quarter));
            double term = x, sum = x;
            for (int n = 2; n <= 14; n += 2)
            {
                term *= -x * x / (n * (n + 1));
                sum += term;
            }
            return sum;
        }
        var layers = new Layer[4 * Quarter];
        for (int i = 0; i < Quarter; i++)
        {
            float x = (float)Sine(Quarter - i), y = (float)Sine(i);
            for (int q = 0; q < 4; q++)
            {
                layers[q * Quarter + i] = new(null, new(x, y, -y, x, 0, 0), null, null);
                (x, y) = (-y, x);
            }
        }
        return layers;
    }

    public static Layer Rotation(double degrees)
    {
        double positive = degrees % 360;
        if (positive < 0) positive += 360;
        return rotations[(int)(positive * 4 + .5) % rotations.Length];
    }

    public static Vector2 Vector(double degrees)
    {
        var m = Rotation(degrees).Local;
        return new(m.M11, m.M12);
    }
}

public sealed partial class Frame2D
{
    private List<Layer>? _particleLayers;
    private int _nextParticleLayer;

    // Reserve a distinct slot for each rotated command, even across separate Record calls.
    private Layer ParticleRotation(Layer parent, Matrix3x2 local)
    {
        var layers = _particleLayers ??= [];
        int index = _nextParticleLayer++;
        if (index == layers.Count) layers.Add(new(parent, local, null, null));
        else layers[index].ReuseParticleRotation(parent, local);
        return layers[index];
    }

    internal void RecordParticles(ParticleEffect effect, ReadOnlySpan<Particle> pieces, int tickRate)
    {
        CheckRecording();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        if (pieces.IsEmpty) return;
        string? image = null;
        ImageClip? clip = null;
        RectangleF source = default;
        if (effect.Region is string region)
            (image, source) = Images?.Resolve(region, null, Count, _scope?.Entity)
                ?? throw new SpriteImageException(Count, _scope?.Entity, region, [], "no image manifest");
        if (effect.Clip is string name)
            (image, clip) = Images?.ResolveClip(name, Count, _scope?.Entity)
                ?? throw new SpriteImageException(Count, _scope?.Entity, name, [], "no image manifest");

        foreach (ref readonly var p in pieces)
        {
            var center = p.Position;
            Layer? layer = _scope?.Layer;
            if (!float.IsFinite(p.Rotation)) throw Error("rotation");
            if (p.Rotation != 0)
            {
                // Move the box into the inverse rotation's space. At the root all pieces at
                // this angle share an immutable layer, even when their centers differ.
                var rotation = ParticleAngles.Rotation(p.Rotation);
                var m = rotation.Local;
                double x = m.M11, y = m.M12, length = x * x + y * y;
                center = new((float)((p.Position.X * x + p.Position.Y * y) / length),
                    (float)((p.Position.Y * x - p.Position.X * y) / length));
                layer = layer == null ? rotation : ParticleRotation(layer, m);
            }
            var box = new RectangleF(center.X - p.Size / 2, center.Y - p.Size / 2, p.Size, p.Size);
            CheckBox(box);
            int index = 0;
            if (clip != null)
            {
                index = clip.IndexAt(p.AgeTicks, tickRate);
                var area = clip[index].Source;
                source = new(area.X, area.Y, area.Width, area.Height);
            }
            _commands.Add(new(effect.Kind, box, p.Color)
            {
                Name = effect.Name, Entity = _scope?.Entity, Layer = layer, Viewport = new(Width, Height),
                Image = image, Clip = effect.Clip, ClipIndex = index, Source = source
            });
        }
    }
}
