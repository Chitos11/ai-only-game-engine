using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.TwoD;
using Starter;

internal static partial class Program
{
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    static readonly ImageProfile Images = new(Data("images"));
    static readonly InputProfile<Input> Controls = new(Data("input"),
        ["up", "down", "left", "right", "attack", "roll", "confirm", "pause", "restart", "close"], [],
        s => new((s.Down("right") ? 1 : 0) - (s.Down("left") ? 1 : 0),
            (s.Down("down") ? 1 : 0) - (s.Down("up") ? 1 : 0),
            s.Down("attack"), s.Pressed("roll"), s.Pressed("confirm"), s.Pressed("pause"),
            s.Pressed("down") || s.Pressed("right") ? 1 : s.Pressed("up") || s.Pressed("left") ? -1 : 0));

    static readonly string[] Clips = ["swing", "hurt", "roll", "drop", "gate", "roar", "bolt", "clang"];
    static readonly SoundProfile<Demo, Input> Sounds = new(Data("sounds"), Clips,
        _ => (game, emit) => Emit(game, emit))
    {
        Music = g => g.Room.Number switch { 4 => "depths", 1 or 2 or 3 => "current", _ => null },
        OnEnter = (_, g, emit) =>
        {
            if (g.Scene == "belfry") emit("roar");
            if (g.Finished && !g.Run.Won) emit("hurt");
        }
    };

    static void Emit(Demo game, Action<string> emit)
    {
        int bits = game.State.Sounds;
        for (int i = 0; i < Clips.Length; i++) if ((bits & (1 << i)) != 0) emit(Clips[i]);
    }

    internal static PlaySession<Demo, Input> CreateSession(Demo game, Recording<Input>? tape, Action<string> play)
    {
        var audio = Sounds.Start(game);
        var levels = new AudioLevels { Master = game.Run.Volume / 4f };
        void Step(ControlState actions, Input input)
        {
            if (game.Finished) return;
            tape?.Append(input);
            int language = game.Run.Language;
            game.Step(input);
            if (language != game.Run.Language) Hud.Switch();
            levels.Master = game.Run.Volume / 4f;
            foreach (string effect in audio.Collect()) play(effect);
        }
        void Restart()
        {
            game = game.Restart();
            audio = Sounds.Start(game);
            levels.Master = game.Run.Volume / 4f;
            tape?.Clear();
        }
        return new(() => game, Step, Restart, DemoFrame.Draw)
        {
            Levels = levels,
            Music = () => audio.Music,
            Replace = (next, inputs) =>
            {
                audio = Sounds.Start(next);
                levels.Master = next.Run.Volume / 4f;
                (game, tape) = (next, inputs);
            }
        };
    }

    [STAThread]
    static int Main(string[] args) => new GameCli<Demo, Input>
    {
        DefaultScene = Data("level"),
        Controls = Controls,
        Images = Images,
        Sounds = Sounds,
        Particles = DemoFrame.Effects,
        Ui = new(Data("ui"), DemoFrame.Size, Hud.Bind, (_, input) => input)
            { Languages = new("ko"), DrawElement = Hud.Paint },
        RegisterComponents = Demo.RegisterComponents,
        Load = file => new Demo(File.ReadAllText(file)),
        LoadWithSeed = (path, seed) => new Demo(File.ReadAllText(path), seed),
        LoadSceneText = (json, seed) => new Demo(json, seed),
        Inspect = (game, id) => game.Snapshot(id),
        Collision = CollisionQuery2D.Read<Input>,
        Pathfinding = (game, options) => PathQuery2D.Read(game, options, game.Paths,
            e => e.Has<Brain>() ? e.Get<Brain>().Walk : default),
        Render = Offscreen.Command(),
        DrawFrame = DemoFrame.Draw,
        Window = SdlWindow.Command<Demo, Input>("Bellwake", DemoFrame.Size, Controls, CreateSession, Sounds.Load, images: Images)
    }.RunApp(args);
}
