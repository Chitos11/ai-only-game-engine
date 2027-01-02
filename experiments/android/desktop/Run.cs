using System.Text.Json;
using Engine.Gpu;
using StbImageSharp;
using Wickwharf;

if (args is ["check-rgb"])
{
    RgbTests.Verify();
    ProbeTests.Verify();
    return 0;
}
if (args is ["screen", var top, var bottom])
{
    using var stream = new MemoryStream();
    Console.OpenStandardInput().CopyTo(stream);
    stream.Position = 0;
    var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
    var rgb = SceneRgb.Measure(image.Data, image.Width, image.Height, int.Parse(top), int.Parse(bottom));
    Log(rgb);
    return rgb.Pass ? 0 : 1;
}
if (args is not [("record" or "check"), _]) return 2;
bool record = args[0] == "record";
void Log(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
try
{
    var games = new Games(args[1]);
    games.ReplayBoth(record, Log);
    using var device = new FrameDevice();
    return games.Images(device, record, Log) ? 0 : 1;
}
catch (InvalidDataException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
