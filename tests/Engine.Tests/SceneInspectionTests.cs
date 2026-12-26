using System.Text;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public sealed class SceneInspectionTests
{
    private sealed class Bag
    {
        public int Hp { get; set; }
        public int Max { get; set; } = 9;
        public int[] Items { get; set; } = [];
    }

    private sealed class BagGame : Simulation<int>
    {
        public static void Register(ComponentRegistry registry) => registry.Register<Bag>("t.bag");

        public BagGame(Action<World>? startup = null) : base(60)
        {
            Register(Components);
            LoadScene("""
                {"format":1,"resources":{},
                 "prefabs":{"p":{"components":{"t.bag":{"hp":10,"items":[4]}}}},
                 "entities":[{"id":"a","prefab":"p"}]}
                """);
            startup?.Invoke(World);
        }

        protected override void Update(int input) { }
    }

    private static byte[] Run(BagGame game, params string[] args)
    {
        var cli = new GameCli<BagGame, int>
        {
            DefaultScene = "test", RegisterComponents = BagGame.Register, Load = _ => game,
            Inspect = (g, _) => g.World.Find("a").Get<Bag>()
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.True(cli.Run(args, output, error) == 0, error.ToString());
        return Encoding.UTF8.GetBytes(output.ToString());
    }

    [Theory]
    [InlineData("hp")]
    [InlineData("longer")]
    [InlineData("shorter")]
    [InlineData("removed")]
    public void EntityQueryMatchesUnmodifiedSceneByteForByte(string change)
    {
        var game = new BagGame(world =>
        {
            var bag = world.Find("a").Get<Bag>();
            switch (change)
            {
                case "hp": bag.Hp = 77; break;
                case "longer": bag.Items = [1, 2, 3]; break;
                case "shorter": bag.Items = []; break;
                case "removed": world.Remove("a"); break;
            }
        });
        var before = game.StateHash();
        var bytes = Run(game, "scene", "--entity", "a");
        Assert.Equal(Run(new BagGame(), "scene", "--entity", "a"), bytes);
        Assert.Equal(before, game.StateHash());

        var result = JsonNode.Parse(bytes)!;
        var component = result["components"]!["t.bag"]!;
        Assert.Equal(10, (int)component["hp"]!);
        Assert.Equal(9, (int)component["max"]!);
        Assert.Equal(4, (int)Assert.Single(component["items"]!.AsArray())!);
        var sources = result["sources"]!;
        Assert.Equal("$.prefabs['p'].components['t.bag'].hp", (string?)sources["components['t.bag'].hp"]);
        Assert.Equal("$.prefabs['p'].components['t.bag'].items[0]", (string?)sources["components['t.bag'].items[0]"]);
        Assert.Equal("default", (string?)sources["components['t.bag'].max"]);
    }

    [Fact]
    public void TickZeroCommandsShowGameStartupChanges()
    {
        var game = new BagGame(world => world.Find("a").Get<Bag>().Hp = 77);
        var run = JsonNode.Parse(Run(game, "run", "--ticks", "0"))!;
        var inspect = JsonNode.Parse(Run(game, "inspect", "--ticks", "0"))!;
        Assert.Equal(77, (int)run["state"]!["hp"]!);
        Assert.Equal(77, (int)inspect["entities"]![0]!["components"]!["t.bag"]!["hp"]!);
    }
}
