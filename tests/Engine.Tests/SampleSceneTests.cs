using System.Text.Json.Nodes;
using Engine.Core;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public class SampleSceneTests
{
    private static string FileFor(string game, string file) => Path.Combine(AppContext.BaseDirectory, game, file);
    private static JsonNode Scene(string game) => JsonNode.Parse(File.ReadAllText(FileFor(game, "level.json")))!;

    private static void Reject(string game, JsonNode scene, string path, string? id = null)
    {
        var json = scene.ToJsonString();
        var ex = game == "sunpost" ? Assert.Throws<SceneLoadException>(() => new CourierGame(json))
                                   : Assert.Throws<SceneLoadException>(() => new SkyGame(json));
        Assert.Contains(ex.Errors, error => error.Entity == id && error.Path == path);
    }

    [Theory]
    [InlineData("timeLimit", "0")]
    [InlineData("timeLimit", "601")]
    [InlineData("rows", "[]")]
    [InlineData("rows[0]", "\"\"")]
    [InlineData("rows[1]", "\"..\"")]
    [InlineData("rows[2]", "null")]
    [InlineData("rows[3]", "\"P\"")]
    [InlineData("rows[4]", "\"*\"")]
    [InlineData("rows[5]", "\"F\"")]
    public void InvalidMapFieldsHaveResourcePaths(string field, string value)
    {
        var scene = Scene("sunpost");
        var map = scene["resources"]!["sunpost.map"]!;
        if (field.StartsWith("rows["))
        {
            int row = field[5] - '0';
            var item = JsonNode.Parse(value);
            if (item?.ToString() is "P" or "*" or "F")
                item = item.ToString().PadRight(map["rows"]![row]!.ToString().Length, '.');
            map["rows"]![row] = item;
        }
        else map[field] = JsonNode.Parse(value);
        Reject("sunpost", scene, "$.resources['sunpost.map']." + field);
    }

    [Theory]
    [InlineData("sunpost", "engine.boxbody2d")]
    [InlineData("sunpost", "sunpost.postbox")]
    [InlineData("sunpost", "sunpost.letter")]
    [InlineData("skyway", "engine.boxbody3d")]
    [InlineData("skyway", "skyway.gate")]
    [InlineData("skyway", "skyway.powercore")]
    public void MissingRolesAreReportedOnTheCollection(string game, string role)
    {
        var scene = Scene(game);
        var entities = scene["entities"]!.AsArray();
        foreach (var entity in entities.Where(e => e!["components"]![role] != null).ToArray())
            entities.Remove(entity);
        Reject(game, scene, "$.entities");
    }

    [Theory]
    [InlineData("sunpost", 0, "engine.boxbody2d")]
    [InlineData("sunpost", 1, "sunpost.postbox")]
    [InlineData("skyway", 0, "engine.boxbody3d")]
    [InlineData("skyway", 1, "skyway.gate")]
    [InlineData("skyway", 4, "skyway.powercore")]
    public void DuplicateRolesAndCoreLocationsIdentifyTheSecondEntity(string game, int index, string name)
    {
        var scene = Scene(game);
        var entities = scene["entities"]!.AsArray();
        var extra = entities[index]!.DeepClone();
        extra["id"] = "extra";
        entities.Add(extra);
        var suffix = name == "skyway.powercore" ? ".position" : "";
        Reject(game, scene, $"$.entities[{entities.Count - 1}].components['{name}']{suffix}", "extra");
    }

    [Theory]
    [InlineData(0, "engine.boxbody2d", "center")]
    [InlineData(1, "sunpost.postbox", "position")]
    [InlineData(2, "sunpost.letter", "position")]
    public void RejectSunpostSpawnsOutsideTheMapOrInWalls(int index, string name, string field)
    {
        var scene = Scene("sunpost");
        var entity = scene["entities"]![index]!;
        var component = entity["components"]![name]!;
        foreach (var (x, y) in new[] { (-1, 40), (928, 40), (40, -1), (40, 192), (40, 152) })
        {
            component[field] = new JsonObject { ["x"] = x, ["y"] = y };
            Reject("sunpost", scene, $"$.entities[{index}].components['{name}'].{field}", entity["id"]!.ToString());
        }
    }

    [Theory]
    [InlineData("sunpost", 2, "sunpost.letter")]
    [InlineData("skyway", 4, "skyway.powercore")]
    public void RejectAlreadyTakenItems(string game, int index, string name)
    {
        var scene = Scene(game);
        var entity = scene["entities"]![index]!;
        entity["components"]![name]!["taken"] = true;
        Reject(game, scene, $"$.entities[{index}].components['{name}'].taken", entity["id"]!.ToString());
    }

    [Theory]
    [InlineData(2, "engine.box3d", "size.x", 0.49)]
    [InlineData(2, "engine.box3d", "size.x", 9.01)]
    [InlineData(2, "engine.box3d", "size.y", 0.4)]
    [InlineData(2, "engine.box3d", "size.y", 4.1)]
    [InlineData(2, "engine.box3d", "size.z", 0.4)]
    [InlineData(2, "engine.box3d", "size.z", 4.1)]
    [InlineData(2, "engine.box3d", "center.x", -2.1)]
    [InlineData(2, "engine.box3d", "center.y", 0.5)]
    [InlineData(2, "engine.box3d", "center.z", -27.1)]
    [InlineData(2, "engine.box3d", "center.z", -1.99)]
    [InlineData(4, "skyway.powercore", "position.x", 4.6)]
    [InlineData(4, "skyway.powercore", "position.y", 0.4)]
    [InlineData(4, "skyway.powercore", "position.y", 1.6)]
    [InlineData(4, "skyway.powercore", "position.z", -29)]
    [InlineData(4, "skyway.powercore", "position.z", 0)]
    [InlineData(0, "engine.boxbody3d", "center.y", 0)]
    [InlineData(0, "engine.boxbody3d", "center.x", -5)]
    [InlineData(0, "engine.boxbody3d", "center.z", 4)]
    [InlineData(1, "skyway.gate", "position.x", 5)]
    [InlineData(1, "skyway.gate", "position.z", -32)]
    [InlineData(1, "skyway.gate", "position.y", 0.4)]
    [InlineData(1, "skyway.gate", "position.y", 1.6)]
    public void SkywayReportsTheOffendingAxis(int index, string name, string field, double value)
    {
        var scene = Scene("skyway");
        var entity = scene["entities"]![index]!;
        var parts = field.Split('.');
        entity["components"]![name]![parts[0]]![parts[1]] = value;
        Reject("skyway", scene, $"$.entities[{index}].components['{name}'].{field}", entity["id"]!.ToString());
    }

    [Theory]
    [InlineData(3, "engine.box3d", "center", -8)]
    [InlineData(4, "skyway.powercore", "position", -7)]
    [InlineData(0, "engine.boxbody3d", "center", -8)]
    [InlineData(1, "skyway.gate", "position", -8)]
    public void SkywayChecksAllWallsEvenThoseSpawnedLater(int index, string name, string field, int z)
    {
        var scene = Scene("skyway");
        var entity = scene["entities"]![index]!;
        entity["components"]![name]![field]!["z"] = z;
        Reject("skyway", scene, $"$.entities[{index}].components['{name}'].{field}", entity["id"]!.ToString());
    }

    [Theory]
    [InlineData(2, "engine.box3d", 2)]
    [InlineData(4, "skyway.powercore", 3)]
    public void SkywayLimitsEachSetTo32(int index, string name, int count)
    {
        var scene = Scene("skyway");
        var entities = scene["entities"]!.AsArray();
        for (int i = count + 1; i <= 33; i++)
        {
            var item = entities[index]!.DeepClone();
            item["id"] = $"item-{i}";
            var component = item["components"]![name]!;
            if (name == "engine.box3d")
            {
                component["size"]!["x"] = 0.5;
                component["center"]!["x"] = -4 + i % 10 * 0.75;
                component["center"]!["z"] = -14 - i / 10;
            }
            else component["position"]!["x"] = i * 0.1;
            entities.Add(item);
            if (i == 32) Assert.Equal(entities.Count, new SkyGame(scene.ToJsonString()).World.Entities.Count);
        }
        Reject("skyway", scene, $"$.entities[{entities.Count - 1}].components['{name}']", "item-33");
    }

    [Fact]
    public void SunpostRequiresItsMapAndChecksTheEntireBody()
    {
        var scene = Scene("sunpost");
        scene["entities"]![0]!["components"]!["engine.boxbody2d"]!["center"]!["y"] = 138;
        Reject("sunpost", scene, "$.entities[0].components['engine.boxbody2d'].center", "courier");
        scene["resources"]!.AsObject().Clear();
        Reject("sunpost", scene, "$.resources['sunpost.map']");
    }

    [Theory]
    [InlineData("sunpost")]
    [InlineData("skyway")]
    public void EmptyOrMixedRolesIdentifyTheComponentMap(string game)
    {
        var scene = Scene(game);
        var entities = scene["entities"]!;
        var first = entities[0]!;
        var id = first["id"]!.ToString();
        var components = first["components"]!.AsObject();
        var second = entities[1]!["components"]!.AsObject().Single();
        components.Add(second.Key, second.Value!.DeepClone());
        Reject(game, scene, "$.entities[0].components", id);
        components.Clear();
        Reject(game, scene, "$.entities[0].components", id);
    }

    [Fact]
    public void GateAndPostboxFollowTheRestoredWorldEvenWithDifferentIds()
    {
        var sky = Scene("skyway");
        var pilot = new SkyGame(sky.ToJsonString());
        sky["entities"]![1]!["components"]!["skyway.gate"]!["position"]!["x"] = 2;
        sky["entities"]![1]!["id"] = "finish";
        pilot.RestoreSnapshot(new SkyGame(sky.ToJsonString()).SaveSnapshot());
        Assert.Equal(2, pilot.Gate.X);
        Assert.Equal(0, pilot.Restart().Gate.X);

        var city = Scene("sunpost");
        var courier = new CourierGame(city.ToJsonString());
        city["entities"]![1]!["components"]!["sunpost.postbox"]!["position"]!["x"] = 800;
        city["entities"]![1]!["id"] = "finish";
        courier.RestoreSnapshot(new CourierGame(city.ToJsonString()).SaveSnapshot());
        Assert.Equal(800, courier.Destination.X);
        Assert.Equal(872, courier.Restart().Destination.X);
    }

    [Fact]
    public void RestoringIntoAnotherMapRebuildsCollisionsFromTheSavedRows()
    {
        var scene = Scene("sunpost");
        var source = new CourierGame(scene.ToJsonString());
        var rows = scene["resources"]!["sunpost.map"]!["rows"]!;
        rows[9] = new string('.', rows[9]!.ToString().Length);
        var target = new CourierGame(scene.ToJsonString());
        Assert.False(target.Grounded);
        target.RestoreSnapshot(source.SaveSnapshot());
        Assert.Equal('#', target.Map[2, 9]);
        foreach (var segment in GameJson.Read<Segment<Control>[]>(FileFor("sunpost", "win.json")))
        for (int i = 0; i < segment.Ticks; i++)
        {
            source.Step(segment.Input);
            target.Step(segment.Input);
            Assert.Equal(source.StateHash(), target.StateHash());
        }
        Assert.Equal(Delivery.Delivered, target.Status);
        Assert.Equal('.', target.Restart().Map[2, 9]);
    }

    [Fact]
    public void RolesSurviveRenamingRestartAndRestore()
    {
        static string Renamed(string game)
        {
            var scene = Scene(game);
            int i = 0;
            foreach (var entity in scene["entities"]!.AsArray()) entity!["id"] = $"item-{++i}";
            return scene.ToJsonString();
        }

        var courier = new CourierGame(Renamed("sunpost"));
        var pilot = new SkyGame(Renamed("skyway"));
        Check(courier, courier.Restart(), "sunpost", 410);
        Check(pilot, pilot.Restart(), "skyway", 380);
        Assert.Equal(Delivery.Delivered, courier.Status);
        Assert.Equal(Flight.Won, pilot.Status);

        static void Check<T>(Simulation<T> game, Simulation<T> fresh, string folder, int end) where T : struct
        {
            var start = fresh.SaveSnapshot();
            game.Step(default);
            game.RestoreSnapshot(start);
            foreach (var segment in GameJson.Read<Segment<T>[]>(FileFor(folder, "win.json")))
                for (int i = 0; i < segment.Ticks; i++) game.Step(segment.Input);
            Assert.Equal(end, game.Tick);
            Assert.True(game.Finished);
        }
    }
}
