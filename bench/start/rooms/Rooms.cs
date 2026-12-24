using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right, bool Swap = false, bool Take = false, bool Unlock = false);

internal sealed class Floor
{
    public int Room { get; set; }
    public bool[] Collected { get; set; } = new bool[2];
    public bool[] Unlocked { get; set; } = new bool[2];
}

internal sealed partial class Demo
{
    private readonly int[] _keys = new int[2];
    private Floor Map => World.GetResource<Floor>();
    public int Room => Map.Room;
    public int Keys => _keys[Room];
    public bool Taken => Map.Collected[Room];
    public bool Open => Map.Unlocked[Room];
    private object State => new { Room, Keys, Taken, Open };

    private static void RegisterGame(ComponentRegistry registry) =>
        registry.RegisterResource<Floor>("station.floor", runtimeOnly: true);

    private void StartRound() => World.AddResource(new Floor());

    private void Advance(Input input)
    {
        if (input.Take && !Taken)
        {
            Map.Collected[Room] = true;
            _keys[Room]++;
        }
        if (input.Unlock && Keys > 0 && !Open)
        {
            Map.Unlocked[Room] = true;
            _keys[Room]--;
        }
        if (input.Swap) Map.Room = 1 - Room;
    }
}
