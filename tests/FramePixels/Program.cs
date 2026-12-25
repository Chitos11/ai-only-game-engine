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
    int different = 0;
    for (int y = 0; y < before.Height; ++y)
        for (int x = 0; x < before.Width; ++x)
            if (before.GetPixel(x, y).ToArgb() != after.GetPixel(x, y).ToArgb())
            {
                if (different++ == 0) Console.WriteLine($"{name} first difference at {x},{y}");
            }
    Console.WriteLine($"{name} changed {different} of {before.Width * before.Height} pixels");
    if (negative == (different == 0)) throw new Exception($"Unexpected capture comparison for {name}");
}
