using Engine.Core;
using Engine.TwoD;
using Starter;
using System.Numerics;

internal static partial class Probe
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static Demo Load(long seed = 0, string? room = null)
    {
        var list = SceneList.Parse(File.ReadAllText("data/level.json"), name => File.ReadAllText(Path.Combine("data", name)));
        return Demo.FromScenes(list!, text => new Demo(text, seed), room);
    }

    static void Combat()
    {
        var game = Load();
        Check(game.Scene == "title", "start");
        game.Step(new(Confirm: true));
        Check(game.Scene == "quay" && !game.State.Open, "door closed");
        var first = game.Foes[0];
        var here = game.Hero.Center;
        game.Space.Teleport(first.Id, here + new Vector2(34, 0));
        int hp = first.Unit.Hp;
        game.Step(new(Attack: true));
        for (int i = 0; i < 7; i++) game.Step(default);
        Check(first.Unit.Hp == hp - game.Rules.Power, "one hit per swing");
        Check(!game.State.Open, "door before last kill");
        Console.WriteLine("combat passed");
    }

    public static void Main(string[] args)
    {
        switch (args[0])
        {
            case "combat": Cases(); break;
            case "replay": Replay(args[1], args[2]); break;
            case "record": Play(long.Parse(args[1]), int.Parse(args[2]), args[3]); break;
            case "bot":
                for (int i = 0; i < int.Parse(args[1]); i++) Play(i, 0, null);
                break;
            default: throw new ArgumentException(args[0]);
        }
    }
}
