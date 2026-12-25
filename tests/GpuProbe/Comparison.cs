using System.Buffers.Binary;

static class Comparison
{
    public static void Record(string output, Scene scene, string suffix, byte[] pixels)
    {
        using var f = File.Create(Path.Combine(output, $"{scene.Name}-{suffix}.rgba"));
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, scene.Width);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], scene.Height);
        f.Write(size);
        f.Write(pixels);
    }

    readonly record struct Limits(double Inside, double Edge);
    // Error is the largest absolute channel delta on a scale of 0..255.
    // Keep the edge allowance small for aligned images and hard-edged scenes.
    // Only the curved brushes need room for GDI+ path flattening differences.
    static Limits AgainstGdi(string scene) => scene switch
    {
        "fit" => new(0, 0),
        "rect" or "order" or "sprites" => new(.3, 1),
        "angle" or "points" or "stops" => new(.7, 1),
        "polygon" or "lines" or "clip" => new(.1, 4),
        "arcs" or "ellipse" or "dashes" => new(.1, 9),
        "radial" => new(.5, 10),
        "relay" => new(.5, 2),
        "sunpost" => new(.5, 1),
        "skyway" => new(.1, .5),
        _ => throw new InvalidDataException("No GDI+ limits for " + scene)
    };

    readonly record struct Stats(double Inside, double Edge, double Outliers)
    {
        public bool Within(Limits l) => Inside <= l.Inside && Edge <= l.Edge && Outliers == 0;
    }

    // Classify solely from the reference. A bad candidate cannot move its own errors into the edge band.
    static Stats Measure(Scene s, byte[] reference, byte[] test, byte[] diff)
    {
        int w = s.Width, h = s.Height;
        long edgeSum = 0, flatSum = 0;
        int edges = 0, flat = 0, outliers = 0;
        for (int y = 0, i = 0; y < h; ++y)
        for (int x = 0; x < w; ++x, i += 4)
        {
            bool edge = false;
            for (int dy = -2; dy <= 2 && !edge; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                if ((uint)(x + dx) >= w || (uint)(y + dy) >= h) continue;
                int j = i + (dy * w + dx) * 4;
                if (Math.Abs(reference[i] - reference[j]) > 20 ||
                    Math.Abs(reference[i+1] - reference[j+1]) > 20 ||
                    Math.Abs(reference[i+2] - reference[j+2]) > 20) { edge = true; break; }
            }
            int error = 0;
            for (int c = 0; c < 4; ++c)
                error = Math.Max(error, Math.Abs(test[i+c] - reference[i+c]));
            if (edge) { edgeSum += error; edges++; }
            else { flatSum += error; flat++; if (error > 32) outliers++; }
            diff[i + (edge ? 0 : 1)] = (byte)Math.Min(255, error * 4);
            diff[i+3] = 255;
        }
        return new((double)flatSum / Math.Max(1, flat), (double)edgeSum / Math.Max(1, edges),
            100d * outliers / Math.Max(1, flat));
    }

    public static void ComparePlatforms(string root)
    {
        var errors = new List<string>();
        string output = Path.Combine(root, "gpu-diff");
        Directory.CreateDirectory(output);
        foreach (var s in Scenes.All())
        {
            byte[] Load(string system, string suffix)
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, system + "-traces", "gpu", $"{s.Name}-{suffix}.rgba"));
                if (bytes.Length != 8 + s.Width * s.Height * 4 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != s.Width ||
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) != s.Height)
                    throw new InvalidDataException($"Wrong dimensions for {s.Name}");
                return bytes[8..];
            }
            bool cpu = s.Name == "bilinear";
            string source = cpu ? "cpu" : "gdi";
            var reference = Load("windows", source);
            if (cpu && !reference.AsSpan().SequenceEqual(Load("linux", source)))
                throw new InvalidDataException("CPU bilinear references differ");
            var win = Load("windows", "gpu");
            var linux = Load("linux", "gpu");
            Png.Save(Path.Combine(output, $"{s.Name}-{source}.png"), s, reference);
            var limits = cpu ? new Limits(1, 1) : AgainstGdi(s.Name);
            foreach (var (system, candidate) in new[] { ("windows", win), ("linux", linux) })
            {
                var diff = new byte[win.Length];
                var stats = Measure(s, reference, candidate, diff);
                Png.Save(Path.Combine(output, $"{s.Name}-{system}.png"), s, candidate);
                Png.Save(Path.Combine(output, $"{s.Name}-{system}-diff.png"), s, diff);
                Console.WriteLine($"{source.ToUpperInvariant()} {s.Name} {system} {stats.Inside:F4} {stats.Edge:F4} {stats.Outliers:F4}%");
                if (!stats.Within(limits)) errors.Add(s.Name + "-" + system);
                if (s.Name != "order") continue;
                foreach (string fault in new[] { "move", "swap", "clip", "blend", "channels" })
                {
                    var bad = Measure(s, reference, Load(system, fault), diff);
                    Console.WriteLine($"Fault {system} {fault} {bad.Inside:F4} {bad.Edge:F4} {bad.Outliers:F4}%");
                    if (bad.Within(limits)) errors.Add("missed " + fault);
                }
            }
            var cross = Measure(s, win, linux, new byte[win.Length]);
            Console.WriteLine($"Cross {s.Name} {cross.Inside:F4} {cross.Edge:F4} {cross.Outliers:F4}%");
            if (!cross.Within(new(.2, .7))) errors.Add("cross " + s.Name);
        }
        if (errors.Count != 0) throw new InvalidDataException("GPU comparison failed for " + string.Join(", ", errors));
    }
}
