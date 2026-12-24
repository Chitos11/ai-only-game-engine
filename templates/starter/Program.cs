using Engine.Cli;
using Engine.Core;
using Engine.Windows;

internal sealed record Level(int Goal);
internal readonly record struct Input(bool Right);

internal sealed class Demo : Simulation<Input>
{
    public int X { get; private set; }
    public int Goal { get; }
    public override bool Finished => X >= Goal;

    public Demo(Level scene) : base(60)
    {
        if (scene.Goal is < 1 or > 500) throw new InvalidDataException("goal must be 1..500.");
        Goal = scene.Goal;
        World.Spawn("player");
    }

    protected override void Update(Input input)
    {
        if (input.Right) X++;
    }

    public object Snapshot(string? id)
    {
        if (id != null) World.Find(id);
        return new { x = X, goal = Goal, won = Finished };
    }
}

internal static class Program
{
    private static readonly Size Size = new(800, 450);

    [STAThread]
    private static int Main(string[] args) => new GameCli<Demo, Input>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        SceneType = typeof(Level),
        Load = file => new Demo(GameJson.Read<Level>(file)),
        Inspect = (game, id) => game.Snapshot(id),
        Play = Play,
        Capture = (game, path) => GameWindow.SavePng(Size, path, g => Draw(g, game))
    }.Run(args.Length == 0 ? ["play"] : args);

    private static void Play(Demo game, Recording<Input>? tape)
    {
        ApplicationConfiguration.Initialize();
        using var window = new GameWindow("First run", Size, game.TickRate, keys =>
        {
            var input = new Input(keys.Contains(Keys.Right) || keys.Contains(Keys.D));
            if (game.Finished || game.Tick == 0 && !input.Right) return;
            tape?.Append(input);
            game.Step(input);
        }, g => Draw(g, game), () => { game = new Demo(new(game.Goal)); tape?.Clear(); });
        Application.Run(window);
    }

    private static void Draw(Graphics g, Demo game)
    {
        var canvas = new Canvas2D(g);
        var mint = Color.FromArgb(82, 241, 203);
        canvas.Fill(new(0, 0, 800, 450), Color.FromArgb(11, 19, 34));
        using var font = new Font("Segoe UI", 25, FontStyle.Bold, GraphicsUnit.Pixel);
        canvas.Label(game.Finished ? "Goal reached! Press R to restart" : "Hold D or → to reach the goal",
            new(0, 90, 800, 60), font, Color.White);
        float fraction = (float)game.X / game.Goal;
        canvas.Bar(new(100, 278, 600, 6), fraction, mint, Color.SlateGray);
        canvas.Fill(new(688, 208, 24, 65), Color.Gold);
        canvas.Fill(new(84 + 600 * fraction, 241, 32, 32), mint);
    }
}
