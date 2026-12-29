using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;
using Engine.ThreeD;

namespace Engine.Tests;

public sealed class CollisionScene3DTests
{
    internal static CollisionSpace3D Space(World world, bool tiles = false) => CollisionSpace3D.Create(world,
        new CollisionLayer3D("player", ["wall", "player"], ["item", "wall"]),
        new CollisionLayer3D("wall", [], [], tiles), new CollisionLayer3D("item", [], []));

    internal const string Scene = """
        {"format":1,"resources":{"engine.layers3d":{"layers":[
         {"name":"player","blocks":["wall"],"touches":["item"]},
         {"name":"item","blocks":[],"touches":[]},{"name":"wall","blocks":[],"touches":[]}]}},
         "entities":[
          {"id":"p","components":{"engine.collision3d":{"center":{"x":0,"y":0,"z":0},"layer":"player","radius":1}}},
          {"id":"i","components":{"engine.collision3d":{"center":{"x":3,"y":0,"z":0},"layer":"item","radius":1}}},
          {"id":"w","components":{"engine.collision3d":{"center":{"x":8,"y":0,"z":0},"layer":"wall","size":{"x":2,"y":4,"z":4}}}}]}
        """;

    sealed class Game : Simulation<int>
    {
        public CollisionSpace3D Space => CollisionSpace3D.For(World);
        public Game(string json) : base(60)
        {
            CollisionSpace3D.Register(Components);
            LoadScene(json);
        }
        protected override void Update(int input)
        {
            if (input == -1) RequestScene("two");
            World.Find("p").Get<CollisionBody3D>().Velocity = new(input, 0, 0);
            Space.Move("p", 1);
            Space.StepContacts(Tick + 1);
        }
    }

    [Fact]
    public void LayerAndShapeErrorsKeepSourceLocations()
    {
        string bad = Scene.Replace("\"layer\":\"player\"", "\"layer\":\"ghost\",\"size\":{\"x\":0,\"y\":1,\"z\":1}")
            .Replace("\"layer\":\"item\",\"radius\":1", "\"layer\":\"item\"")
            .Replace("\"x\":2,\"y\":4", "\"x\":1e500,\"y\":4")
            .Replace("\"blocks\":[\"wall\"]", "\"blocks\":[\"wall\",\"wall\",\"unknown\"]");
        var errors = Assert.Throws<SceneLoadException>(() => new Game(bad)).Errors;
        void At(string id, int i, string suffix) => Assert.Contains(errors, e => e.Entity == id &&
            e.Path == $"$.entities[{i}].components['engine.collision3d']{suffix}");
        At("p", 0, ".layer");
        At("p", 0, ".size.x");
        At("p", 0, ".radius");
        At("i", 1, "");
        At("w", 2, ".size.x");
        foreach (int i in new[] { 1, 2 })
            Assert.Contains(errors, e => e.Path == $"$.resources['engine.layers3d'].layers[0].blocks[{i}]");
        var layers = Enumerable.Range(0, 33).Select(i => new { name = $"l{i}", blocks = Array.Empty<string>(), touches = Array.Empty<string>() });
        var json = GameJson.Write(new { format = 1, resources = new Dictionary<string, object> { ["engine.layers3d"] = new { layers } }, entities = new object[0] });
        Assert.Contains(Assert.Throws<SceneLoadException>(() => new Game(json)).Errors,
            e => e.Path == "$.resources['engine.layers3d'].layers[32].name");
        Assert.Contains(Assert.Throws<SceneLoadException>(() => new Game(Scene.Replace("\"name\":\"wall\"", "\"name\":\"item\""))).Errors,
            e => e.Path == "$.resources['engine.layers3d'].layers[2].name");
    }

    [Fact]
    public void ContactsResumeIncludingRemovalRespawnAndSceneChange()
    {
        var game = new Game(Scene);
        int[] moves = [2, 1, 1, 2, 0];
        TouchPhase3D[] phases = [TouchPhase3D.Enter, TouchPhase3D.Stay, TouchPhase3D.Stay, TouchPhase3D.Exit];
        for (int i = 0; i < moves.Length; i++)
        {
            var copy = new Game(Scene);
            copy.RestoreSnapshot(game.SaveSnapshot());
            foreach (int dx in moves.Skip(i))
            {
                copy.Step(dx);
                var expected = new Game(Scene);
                foreach (int x in moves.Take((int)copy.Tick)) expected.Step(x);
                Assert.Equal(expected.StateHash(), copy.StateHash());
                Assert.Equal(expected.Space.Events.ToArray(), copy.Space.Events.ToArray());
            }
            game.Step(moves[i]);
            if (i < phases.Length) Assert.Equal(phases[i], Assert.Single(game.Space.Events.ToArray()).Phase);
            else Assert.True(game.Space.Events.IsEmpty);
        }
        game = new Game(Scene);
        game.Step(2);
        game.World.Remove("i");
        game.World.Spawn("i").Add(new CollisionBody3D(new(2, 0, 0), "item", radius: 1));
        game.Step(0);
        Assert.Equal(new[] { TouchPhase3D.Exit, TouchPhase3D.Enter }, game.Space.Events.ToArray().Select(e => e.Phase));
        var item = game.World.Find("i").Get<CollisionBody3D>();
        item.Enabled = false;
        game.Step(0);
        Assert.Equal(TouchPhase3D.Exit, game.Space.Events[0].Phase);
        item.Enabled = true;
        game.Step(0);
        Assert.Equal(TouchPhase3D.Enter, game.Space.Events[0].Phase);
        item.Layer = "wall";
        game.Step(0);
        Assert.Equal(TouchPhase3D.Exit, game.Space.Events[0].Phase);
        Assert.Throws<InvalidOperationException>(() => game.Space.StepContacts(game.Tick));
        var list = SceneList.Parse("""{"format":1,"start":"one","scenes":{"one":"a.json","two":"b.json"}}""", _ => Scene)!;
        var multi = Simulation<int>.FromScenes(list, json => new Game(json));
        multi.Step(2);
        multi.Step(-1);
        Assert.Equal("two", multi.Scene);
        Assert.True(multi.Space.Events.IsEmpty);
        multi.Step(2);
        Assert.Equal(TouchPhase3D.Enter, multi.Space.Events[0].Phase);
    }

    [Fact]
    public void TilesAreReboundExplicitlyAfterRestore()
    {
        string s = Scene.Replace("\"name\":\"wall\"", "\"name\":\"wall\",\"tiles\":true");
        var g = new Game(s);
        Box3D[] tiles = [new(new(5, 1, 0), new(2))];
        g.Space.RegisterTiles("wall", tiles);
        var before = g.StateHash();
        g.RestoreSnapshot(g.SaveSnapshot());
        Assert.Contains("wall", Assert.Throws<InvalidOperationException>(() => g.Space.Raycast(default, new(12, 1, 0))).Message);
        g.Space.RegisterTiles("wall", tiles);
        Assert.Equal(0, g.Space.Raycast(new(0, 1, 0), new(12, 0, 0), "wall")!.Value.Target.Tile);
        Assert.Equal(before, g.StateHash());
    }

    [Fact]
    public void ReplacingAComponentDuringIterationRefreshesTheIndex()
    {
        var world = new World();
        var space = Space(world);
        world.Spawn("a").Add(new CollisionBody3D(new(150), "item", radius: 1));
        Assert.Null(space.Raycast(default, new(16, 0, 0)));
        world.ForEach((Entity _, ref CollisionBody3D body) => body = new(new(3, 0, 0), "item", radius: 1));
        Assert.Equal("a", space.Raycast(default, new(16, 0, 0))?.Target.Entity);
    }

    [Fact]
    public void QueryAtTickZeroPagesCurrentContactsWithoutAdvancingHistory()
    {
        string scene = Scene.Replace("\"x\":3", "\"x\":2")
            .Replace("\"id\":\"w\"", "\"id\":\"second\"")
            .Replace("\"layer\":\"wall\",\"size\"", "\"layer\":\"item\",\"size\"")
            .Replace("\"x\":8", "\"x\":1");
        var game = new Game(scene);
        var hash = game.StateHash();
        var result = GameJson.ToElement(CollisionQuery3D.Read(game,
            new Dictionary<string, string> { ["--entity"] = "p", ["--from"] = "1", ["--limit"] = "1" }));
        Assert.Equal(2, result.GetProperty("contacts").GetProperty("total").GetInt32());
        Assert.Equal("second", result.GetProperty("contacts").GetProperty("items")[0].GetProperty("entity").GetString());
        Assert.Equal(1, result.GetProperty("overlaps").GetProperty("total").GetInt32());
        Assert.Equal(0, result.GetProperty("overlaps").GetProperty("items").GetArrayLength());
        Assert.Equal(hash, game.StateHash());
        game.Step(0);
        Assert.Equal(2, game.Space.Events.Length);
        Assert.All(game.Space.Events.ToArray(), e => Assert.Equal(TouchPhase3D.Enter, e.Phase));
    }

    [Fact]
    public void QueryIsOptionalAndReplaysBeforeInspectingOrCasting()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """[{"ticks":1,"input":2},{"ticks":1,"input":10}]""");
            Game? current = null;
            Game Load(string json) => current = new(json);
            GameCli<Game, int> Cli(bool on) => new()
            {
                DefaultScene = "unused", Load = _ => Load(Scene), LoadSceneText = (text, _) => Load(text),
                Inspect = (g, _) => g.World.Entities.Count, RegisterComponents = CollisionSpace3D.Register,
                Collision = on ? CollisionQuery3D.Read<int> : null
            };
            JsonElement Call(bool on, params string[] args)
            {
                StringWriter output = new(), error = new();
                int result = Cli(on).Run(args, output, error);
                Assert.True(result == 0, error.ToString());
                return JsonDocument.Parse(output.ToString()).RootElement.Clone();
            }
            foreach (var name in new[] { "--help", "describe" })
            {
                Assert.False(Call(false, name).GetProperty("commands").TryGetProperty("collision", out _));
                Assert.True(Call(true, name).GetProperty("commands").TryGetProperty("collision", out _));
            }
            var r = Call(true, "collision", "--entity", "p", "--ticks", "1", "--replay", file, "--limit", "1");
            Assert.Equal("i", r.GetProperty("contacts").GetProperty("items")[0].GetProperty("entity").GetString());
            Assert.Equal("i", r.GetProperty("overlaps").GetProperty("items")[0].GetProperty("entity").GetString());
            var expected = new Game(Scene);
            expected.Step(2);
            Assert.Equal(expected.StateHash(), current!.StateHash());
            r = Call(true, "collision", "--entity", "p", "--replay", file);
            Assert.Equal("w", r.GetProperty("move").GetProperty("horizontal").GetProperty("entity").GetString());
            r = Call(true, "collision", "--ray", "4,1,0,10,0,0", "--layer", "item", "--exclude", "p", "--replay", file);
            Assert.Equal(JsonValueKind.Null, r.GetProperty("hit").ValueKind);
            Assert.Equal("w", r.GetProperty("excluded").GetProperty("target").GetProperty("entity").GetString());
            expected.Step(10);
            Assert.Equal(expected.StateHash(), current!.StateHash());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void BadCoordinatesLayersEntitiesAndTilesHaveActionableErrors()
    {
        var g = new Game(Scene);
        foreach (string ray in new[] { "0,1,2,3", "0,0,0,1,NaN,2", "a,0,0,0,0,0" })
        {
            var e = Assert.Throws<ArgumentException>(() =>
                CollisionQuery3D.Read(g, new Dictionary<string, string> { ["--ray"] = ray }));
            Assert.Contains("--ray x,y,z,dx,dy,dz", e.Message);
        }
        Assert.Throws<KeyNotFoundException>(() => g.Space.Move("gone", 1));
        Assert.Throws<KeyNotFoundException>(() => g.Space.Raycast(default, default, exclude: "gone"));
        Assert.Throws<ArgumentException>(() => g.Space.Raycast(default, default, "ghost"));
        Assert.Throws<ArgumentOutOfRangeException>(() => g.Space.CastSphere(default, -1, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => g.Space.CastBox(default, new(1, 2, 0), default));
        Assert.Throws<ArgumentException>(() => g.Space.Raycast(default, new(float.NaN)));
        Assert.Throws<InvalidOperationException>(() => g.Space.RegisterTiles("wall", []));
        Assert.False(typeof(CollisionBody3D).GetProperty("Center")!.SetMethod!.IsPublic);
    }

    private sealed class Mixed : Simulation<int>
    {
        public Mixed() : base(60)
        {
            CollisionSpace2D.Register(Components);
            CollisionSpace3D.Register(Components);
            CollisionTests.Space(World);
            Space(World);
            World.Spawn("both")
                .Add(new CollisionBody2D(default, "player", radius: 1) { Velocity = Vector2.One })
                .Add(new CollisionBody3D(default, "player", radius: 1) { Velocity = Vector3.UnitZ });
        }

        protected override void Update(int input)
        {
            CollisionSpace2D.For(World).Move("both", 1);
            CollisionSpace3D.For(World).Move("both", 1);
            CollisionSpace2D.For(World).StepContacts(Tick);
            CollisionSpace3D.For(World).StepContacts(Tick);
        }
    }

    [Fact]
    public void TwoSpacesShareAWorldAfterRestore()
    {
        var first = new Mixed();
        first.Step(1);
        var second = new Mixed();
        second.RestoreSnapshot(first.SaveSnapshot());
        first.Step(1);
        second.Step(1);
        var body = second.World.Find("both");
        Assert.Equal(new Vector2(2), body.Get<CollisionBody2D>().Center);
        Assert.Equal(new Vector3(0, 0, 2), body.Get<CollisionBody3D>().Center);
        Assert.Equal(first.StateHash(), second.StateHash());
    }
}
