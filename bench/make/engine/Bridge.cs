using System.Drawing;
using System.Text.Json;
using Engine.Controls;
using Engine.Core;
using Engine.Rendering;

namespace Starter;

internal static class Bridge
{
    public static bool Trial(string[] args)
    {
        if (args is not ["--trial"]) return false;
        using var requests = JsonDocument.Parse(File.ReadAllBytes("requests.json"));
        foreach (var request in requests.RootElement.EnumerateArray())
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Game Create(JsonElement start)
            {
                var fields = start.Deserialize<Dictionary<string, JsonElement>>()!;
                fields["savepath"] = JsonSerializer.SerializeToElement(path);
                var result = new Game();
                result.Start(JsonSerializer.SerializeToElement(fields));
                return result;
            }
            var game = Create(request.GetProperty("start"));
            var restarts = request.GetProperty("restarts").Deserialize<HashSet<int>>()!;
            int tick = 0;
            foreach (var input in request.GetProperty("steps").EnumerateArray())
            {
                if (restarts.Contains(tick++)) game = Create(JsonSerializer.SerializeToElement(new { }));
                Console.WriteLine("@frame " + JsonSerializer.Serialize(game.Step(input)));
            }
        }
        return true;
    }
}

internal readonly record struct Input(bool Right, bool Left, bool Up, bool Down, bool Space,
    bool Shift, bool Control, bool C, bool D, bool E, bool L, bool W, bool S, bool One, bool Two, bool Three, bool Four)
{
    public static Input Read(ControlState state) => new(
        state.Down("right"), state.Down("left"), state.Down("up"), state.Down("down"), state.Down("space"),
        state.Down("shift"), state.Down("control"), state.Down("c"), state.Down("d"), state.Down("e"),
        state.Down("l"), state.Down("w"), state.Down("s"), state.Down("1"), state.Down("2"), state.Down("3"), state.Down("4"));
}

internal sealed class Demo : Simulation<Input>
{
    readonly string scene;
    public readonly Game Game = new();
    public JsonElement State { get; private set; } = JsonSerializer.SerializeToElement(new { });
    public override bool Finished => false;

    public static void RegisterComponents(ComponentRegistry registry) { }

    public Demo(string scene) : base(30)
    {
        this.scene = scene;
        RegisterComponents(Components);
        LoadScene(scene, (world, errors) => { });
        Game.Start(JsonSerializer.SerializeToElement(new { savepath = Path.GetFullPath("game.save") }));
    }

    public Demo Restart() => RestartScenes() ? this : new(scene);
    public object Snapshot(string? id) => State;
    protected override void Update(Input input)
    {
        var actions = JsonSerializer.SerializeToElement(Game.Controls(input, Tick + 1));
        State = JsonSerializer.SerializeToElement(Game.Step(actions));
    }
}

internal static class DemoFrame
{
    public static readonly Size Size = new(960, 600);

    public static void Draw(Demo demo, Frame2D frame)
    {
        frame.Begin(Size.Width, Size.Height);
        frame.Rectangle(new(0, 0, Size.Width, Size.Height), Color.FromArgb(15, 28, 48));
        demo.Game.Draw(frame, demo.State);
    }
}
