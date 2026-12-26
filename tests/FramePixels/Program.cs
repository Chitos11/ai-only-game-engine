// Compare decoded pixels, independent of PNG metadata and compression.
string[] required = ["relay-win-0", "relay-win-267", "relay-win-535", "relay-hit-56",
    "starter-win-0", "starter-win-60", "starter-win-120", "changed"];
if (args.Length != 30 || required.Except(args.Skip(1)).Any() || args.Skip(1).Distinct().Count() != 29)
    throw new Exception("Expected 19 game pairs, nine overlay pairs and one negative control");
foreach (string name in args.Skip(1))
{
    bool negative = name == "changed";
    using var before = new Bitmap(Path.Combine(args[0], (negative ? "starter-win-0" : name) + "-before.png"));
    using var after = new Bitmap(Path.Combine(args[0], name + "-after.png"));
    if (before.Size != after.Size) throw new Exception($"Different size for {name}");
    // Only the RELAY key hint and the SUNPOST title and envelope may change.
    Rectangle[] allowed = name.StartsWith("relay-") ? [new(89, 698, 166, 32)] :
        name.StartsWith("sunpost-") ? [new(28, 21, 166, 56), new(190, 21, 127, 56)] : [];
    int different = 0;
    for (int y = 0; y < before.Height; ++y)
        for (int x = 0; x < before.Width; ++x)
            if (before.GetPixel(x, y).ToArgb() != after.GetPixel(x, y).ToArgb())
            {
                if (!negative && !allowed.Any(r => r.Contains(x, y)))
                    throw new Exception($"Unexpected pixel change at {name} {x},{y}");
                if (different++ == 0) Console.WriteLine($"{name} first difference at {x},{y}");
            }
    Console.WriteLine($"{name} changed {different} of {before.Width * before.Height} pixels");
    if ((negative || name is "relay-win-0" or "sunpost-win-0") && different == 0)
        throw new Exception($"Missing expected change for {name}");
    if (name is "relay-win-0" or "sunpost-win-0")
    {
        string directory = Directory.CreateDirectory("artifacts/renders").FullName;
        var area = allowed.Aggregate(Rectangle.Union);
        using var comparison = new Bitmap(area.Width, area.Height * 3);
        for (int y = 0; y < area.Height; ++y)
            for (int x = 0; x < area.Width; ++x)
            {
                var a = before.GetPixel(area.X + x, area.Y + y);
                var b = after.GetPixel(area.X + x, area.Y + y);
                comparison.SetPixel(x, y, a);
                comparison.SetPixel(x, y + area.Height, b);
                comparison.SetPixel(x, y + 2 * area.Height, a.ToArgb() == b.ToArgb() ? Color.Black : Color.Gold);
            }
        comparison.Save(Path.Combine(directory, name + "-before-after-diff.png"), System.Drawing.Imaging.ImageFormat.Png);
    }
}
