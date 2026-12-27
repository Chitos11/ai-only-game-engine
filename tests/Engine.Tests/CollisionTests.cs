using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public sealed class CollisionTests
{
    internal static CollisionSpace2D Space(World world, bool tiles = false) => CollisionSpace2D.Create(world,
        new CollisionLayer2D("player", ["wall", "player"], ["item", "wall"]),
        new CollisionLayer2D("wall", [], [], tiles), new CollisionLayer2D("item", [], []));

    [Fact]
    public void LegacyBoxesAgreeForTwoThousandLayouts()
    {
        var rng = new Random(719);
        float Number(int min, int max) => rng.Next(min, max) * .25f;
        for (int i = 0; i < 2000; i++)
        {
            var box = new BoxBody2D(new(Number(-200, 200), Number(-200, 200)), new(Number(1, 64), Number(1, 64)))
                { Velocity = new(Number(-1600, 1600), Number(-1600, 1600)) };
            var walls = Enumerable.Range(0, 24).Select(_ =>
                new Rect2D(Number(-400, 400), Number(-400, 400), Number(1, 128), Number(1, 128))).ToArray();
            var world = new World();
            var space = Space(world, true);
            space.RegisterTiles("wall", walls);
            var body = new CollisionBody2D(box.Center, "player", size: box.Size) { Velocity = box.Velocity };
            world.Spawn("box").Add(body);
            bool inside = walls.Any(w => w.Overlaps(box.Bounds));
            float seconds = rng.Next(10) / 8f;
            var actual = space.Move("box", seconds);
            Assert.Equal(inside, actual.StartedOverlapping);
            Assert.Equal(box.Move(walls, seconds), actual.Blocked);
            Assert.Equal(box.Center, body.Center);
            Assert.Equal(box.Velocity, body.Velocity);
        }
    }

    [Fact]
    public void SweepSlidesAndDoesNotPushOrTunnel()
    {
        World world = new();
        var space = Space(world, true);
        space.RegisterTiles("wall", [new(5, -20, .01f, 40), new(-10, 10, 40, .01f)]);
        var hero = new CollisionBody2D(default, "player", radius: 1) { Velocity = new(9000, 3) };
        world.Spawn("hero").Add(hero);
        var other = new CollisionBody2D(new(-6, 3), "player", radius: 1) { Velocity = new(50, 0) };
        world.Spawn("other").Add(other);
        var move = space.Move("hero", 1);
        Assert.Equal(Contact2D.Right, move.Blocked);
        Assert.Equal(0, move.Horizontal!.Value.Tile);
        Assert.Equal(new Vector2(4, 3), hero.Center);
        Assert.Equal(new Vector2(0, 3), hero.Velocity);
        Assert.Equal("hero", space.Move("other", 1).Horizontal!.Value.Entity);
        Assert.Equal(new Vector2(2, 3), other.Center);
        Assert.Equal(new Vector2(4, 3), hero.Center);
        hero.Velocity = new(10, 10);
        Assert.Equal(Contact2D.Right | Contact2D.Down, space.Move("hero", 1).Blocked);
        Assert.Equal(new Vector2(4, 9), hero.Center);
        other.Layer = "wall";
        other.Velocity = new(20, 10);
        Assert.Equal(Contact2D.None, space.Move("other", 1).Blocked);
        space.Teleport("hero", new(5, 1));
        hero.Velocity = new(6, 0);
        Assert.True(space.Move("hero", 1).StartedOverlapping);
        Assert.Equal(11, hero.Center.X);
    }

    [Fact]
    public void ArbitrarySweepsUseRoundedCornersAndStableTies()
    {
        World world = new();
        var space = Space(world, true);
        space.RegisterTiles("wall", [new(4, 4, 2, 2)]);
        world.Spawn("z").Add(new CollisionBody2D(new(5), "item", size: new(2)));
        world.Spawn("a").Add(new CollisionBody2D(new(5), "item", size: new(2)));
        var hit = space.CastCircle(default, 1, new(10))!.Value;
        Assert.Equal(0, hit.Target.Tile);
        Assert.Equal(new Vector2(4), hit.Point);
        Assert.Equal(-MathF.Sqrt(.5f), hit.Normal.X, 5);
        Assert.Equal((4 - MathF.Sqrt(.5f)) / 10, hit.Fraction, 5);
        Assert.Equal("z", space.Raycast(default, new(10), "item")!.Value.Target.Entity);
        Assert.Equal("a", space.Raycast(default, new(10), "item", "z")!.Value.Target.Entity);
        Assert.Null(space.CastCircle(new(0, 3.1f), 1, new(3.1f, 0)));
        Assert.Equal(.3f, space.CastBox(default, new(2), new(10))!.Value.Fraction);
        Assert.Null(space.Raycast(new(-3), default));
        var inside = space.Raycast(new(5), default)!.Value;
        Assert.Equal(0, inside.Fraction);
        Assert.Equal(Vector2.Zero, inside.Normal);
        var buffer = new CollisionTarget2D[2];
        Assert.Equal(3, space.OverlapCircle(new(5), 1, buffer));
        Assert.Equal(0, buffer[0].Tile);
        Assert.Equal("z", buffer[1].Entity);
        Assert.Equal(0, space.OverlapBox(new(3, 5), new(2), buffer));
        Assert.Equal(0, space.OverlapCircle(new(3, 5), 1, buffer));
        world.Spawn("orb").Add(new CollisionBody2D(new(-5, -5), "wall", radius: 1));
        Assert.Equal(.3f, space.CastBox(new(-10, -5), new(2), new(10, 0))!.Value.Fraction);
        Assert.Equal(.3f, space.CastCircle(new(-10, -5), 1, new(10, 0))!.Value.Fraction);
    }

    [Fact]
    public void RoundedHitStopsBothAxesAndStillTouchesAfterRebuildingTheGrid()
    {
        // Neither axis of this box has an exactly representable point of contact.
        var world = new World();
        var space = Space(world);
        var start = new Vector2(-48.98206f, 42.34337f);
        var body = new CollisionBody2D(start, "player", size: new(3.442988f, 7.535404f))
            { Velocity = new(105.35335f, 60.65799f) };
        world.Spawn("moving").Add(body);
        world.Spawn("orb").Add(new CollisionBody2D(new(-40.223488f, 46.594078f), "wall", radius: 5.4838886f));
        var result = space.Move("moving", 1);
        Assert.Equal(Contact2D.Right | Contact2D.Down, result.Blocked);
        Assert.Equal("orb", result.Horizontal?.Entity);
        Assert.Equal("orb", result.Vertical?.Entity);
        Assert.Equal(Vector2.Zero, body.Velocity);
        Assert.Equal(0, space.OverlapBox(body.Center, body.Size!.Value, [], "wall"));
        space.StepContacts(1);
        Assert.Equal(TouchPhase2D.Enter, Assert.Single(space.Events.ToArray()).Phase);
        world.Spawn("unrelated");
        space.StepContacts(2);
        Assert.Equal(TouchPhase2D.Stay, Assert.Single(space.Events.ToArray()).Phase);
    }

    [Fact]
    public void EqualDistanceMovesAndQueriesUseTileThenSpawnOrder()
    {
        World world = new();
        var space = Space(world, true);
        space.RegisterTiles("wall", [new(31, 0, 2, 4), new(31, 0, 2, 4)]);
        world.Spawn("last-name").Add(new CollisionBody2D(new(32, 2), "wall", size: new(2, 4)));
        world.Spawn("a").Add(new CollisionBody2D(new(32, 2), "wall", size: new(2, 4)));
        var body = new CollisionBody2D(new(-1000, 2), "player", size: new(2)) { Velocity = new(2000, 0) };
        world.Spawn("p").Add(body);
        Assert.Equal(0, space.Move("p", 1).Horizontal?.Tile);
        Assert.Equal(30, body.Center.X);
        space.StepContacts(1);
        var events = space.Events.ToArray();
        Assert.Equal(new int?[] { 0, 1, null, null }, events.Select(e => e.A.Tile));
        Assert.Equal(new[] { "last-name", "a" }, events.Skip(2).Select(e => e.A.Entity));
        var hits = new CollisionTarget2D[5];
        Assert.Equal(4, space.OverlapCircle(default, 100000, hits, "wall", "p"));
        Assert.Equal(events.Select(e => e.A), hits.Take(4));
        Assert.Null(space.CastCircle(new(30, 2), 1, default, "wall"));
        Assert.Equal(0, space.CastCircle(new(30, 2), 1, new(1, 0), "wall")?.Fraction);
    }

    internal const string Scene = """
        {"format":1,"resources":{"engine.layers":{"layers":[
         {"name":"player","blocks":["wall"],"touches":["item"]},
         {"name":"item","blocks":[],"touches":[]},{"name":"wall","blocks":[],"touches":[]}]}},
         "entities":[
          {"id":"p","components":{"engine.collision":{"center":{"x":0,"y":0},"layer":"player","radius":1}}},
          {"id":"i","components":{"engine.collision":{"center":{"x":3,"y":0},"layer":"item","radius":1}}},
          {"id":"w","components":{"engine.collision":{"center":{"x":8,"y":0},"layer":"wall","size":{"x":2,"y":4}}}}]}
        """;

    sealed class Game : Simulation<int>
    {
        public CollisionSpace2D Space => CollisionSpace2D.For(World);
        public Game(string json) : base(60)
        {
            CollisionSpace2D.Register(Components);
            LoadScene(json);
        }
        protected override void Update(int input)
        {
            if (input == -1) RequestScene("two");
            World.Find("p").Get<CollisionBody2D>().Velocity = new(input, 0);
            Space.Move("p", 1);
            Space.StepContacts(Tick + 1);
        }
    }

    [Fact]
    public void LayerAndShapeErrorsKeepSourceLocations()
    {
        string bad = Scene.Replace("\"layer\":\"player\"", "\"layer\":\"ghost\",\"size\":{\"x\":0,\"y\":1}")
            .Replace("\"layer\":\"item\",\"radius\":1", "\"layer\":\"item\"")
            .Replace("\"x\":2,\"y\":4", "\"x\":1e500,\"y\":4")
            .Replace("\"blocks\":[\"wall\"]", "\"blocks\":[\"wall\",\"wall\",\"unknown\"]");
        var errors = Assert.Throws<SceneLoadException>(() => new Game(bad)).Errors;
        void At(string id, int i, string suffix) => Assert.Contains(errors, e => e.Entity == id &&
            e.Path == $"$.entities[{i}].components['engine.collision']{suffix}");
        At("p", 0, ".layer");
        At("p", 0, ".size.x");
        At("p", 0, ".radius");
        At("i", 1, "");
        At("w", 2, ".size.x");
        foreach (int i in new[] { 1, 2 })
            Assert.Contains(errors, e => e.Path == $"$.resources['engine.layers'].layers[0].blocks[{i}]");
        var layers = Enumerable.Range(0, 33).Select(i => new { name = $"l{i}", blocks = Array.Empty<string>(), touches = Array.Empty<string>() });
        var json = GameJson.Write(new { format = 1, resources = new Dictionary<string, object> { ["engine.layers"] = new { layers } }, entities = new object[0] });
        Assert.Contains(Assert.Throws<SceneLoadException>(() => new Game(json)).Errors,
            e => e.Path == "$.resources['engine.layers'].layers[32].name");
        Assert.Contains(Assert.Throws<SceneLoadException>(() => new Game(Scene.Replace("\"name\":\"wall\"", "\"name\":\"item\""))).Errors,
            e => e.Path == "$.resources['engine.layers'].layers[2].name");
    }

    [Fact]
    public void ContactsResumeIncludingRemovalRespawnAndSceneChange()
    {
        var game = new Game(Scene);
        int[] moves = [2, 1, 1, 2, 0];
        TouchPhase2D[] phases = [TouchPhase2D.Enter, TouchPhase2D.Stay, TouchPhase2D.Stay, TouchPhase2D.Exit];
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
        game.World.Spawn("i").Add(new CollisionBody2D(new(2, 0), "item", radius: 1));
        game.Step(0);
        Assert.Equal(new[] { TouchPhase2D.Exit, TouchPhase2D.Enter }, game.Space.Events.ToArray().Select(e => e.Phase));
        var item = game.World.Find("i").Get<CollisionBody2D>();
        item.Enabled = false;
        game.Step(0);
        Assert.Equal(TouchPhase2D.Exit, game.Space.Events[0].Phase);
        item.Enabled = true;
        game.Step(0);
        Assert.Equal(TouchPhase2D.Enter, game.Space.Events[0].Phase);
        item.Layer = "wall";
        game.Step(0);
        Assert.Equal(TouchPhase2D.Exit, game.Space.Events[0].Phase);
        Assert.Throws<InvalidOperationException>(() => game.Space.StepContacts(game.Tick));
        var list = SceneList.Parse("""{"format":1,"start":"one","scenes":{"one":"a.json","two":"b.json"}}""", _ => Scene)!;
        var multi = Simulation<int>.FromScenes(list, json => new Game(json));
        multi.Step(2);
        multi.Step(-1);
        Assert.Equal("two", multi.Scene);
        Assert.True(multi.Space.Events.IsEmpty);
        multi.Step(2);
        Assert.Equal(TouchPhase2D.Enter, multi.Space.Events[0].Phase);
    }

    [Fact]
    public void TilesAreReboundExplicitlyAfterRestore()
    {
        string s = Scene.Replace("\"name\":\"wall\"", "\"name\":\"wall\",\"tiles\":true");
        var g = new Game(s);
        var tiles = new TileMap2D(["..#"], 2);
        g.Space.RegisterTiles("wall", tiles.Solids);
        var before = g.StateHash();
        g.RestoreSnapshot(g.SaveSnapshot());
        Assert.Contains("wall", Assert.Throws<InvalidOperationException>(() => g.Space.Raycast(default, new(12, 1))).Message);
        g.Space.RegisterTiles("wall", tiles.Solids);
        Assert.Equal(0, g.Space.Raycast(new(0, 1), new(12, 0), "wall")!.Value.Target.Tile);
        Assert.Equal(before, g.StateHash());
    }

    [Fact]
    public void ReplacingAComponentDuringIterationRefreshesTheIndex()
    {
        var world = new World();
        var space = Space(world);
        world.Spawn("a").Add(new CollisionBody2D(new(150), "item", radius: 1));
        Assert.Null(space.Raycast(default, new(16, 0)));
        world.ForEach((Entity _, ref CollisionBody2D body) => body = new(new(3, 0), "item", radius: 1));
        Assert.Equal("a", space.Raycast(default, new(16, 0))?.Target.Entity);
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
        var result = GameJson.ToElement(CollisionQuery2D.Read(game,
            new Dictionary<string, string> { ["--entity"] = "p", ["--from"] = "1", ["--limit"] = "1" }));
        Assert.Equal(2, result.GetProperty("contacts").GetProperty("total").GetInt32());
        Assert.Equal("second", result.GetProperty("contacts").GetProperty("items")[0].GetProperty("entity").GetString());
        Assert.Equal(1, result.GetProperty("overlaps").GetProperty("total").GetInt32());
        Assert.Equal(0, result.GetProperty("overlaps").GetProperty("items").GetArrayLength());
        Assert.Equal(hash, game.StateHash());
        game.Step(0);
        Assert.Equal(2, game.Space.Events.Length);
        Assert.All(game.Space.Events.ToArray(), e => Assert.Equal(TouchPhase2D.Enter, e.Phase));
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
                Inspect = (g, _) => g.World.Entities.Count, RegisterComponents = CollisionSpace2D.Register,
                Collision = on ? CollisionQuery2D.Read<int> : null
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
            r = Call(true, "collision", "--ray", "4,1,10,0", "--layer", "item", "--exclude", "p", "--replay", file);
            Assert.Equal(JsonValueKind.Null, r.GetProperty("hit").ValueKind);
            Assert.Equal("w", r.GetProperty("excluded").GetProperty("target").GetProperty("entity").GetString());
            expected.Step(10);
            Assert.Equal(expected.StateHash(), current!.StateHash());
        }
        finally { File.Delete(file); }
    }
}
