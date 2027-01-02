using System.Text.Json;
using Engine.Gpu;
using Wickwharf;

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
