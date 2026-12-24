using System.Text.Json.Nodes;
using Engine.Core;
using Sunpost;

namespace Engine.Tests;

public class SunpostTests
{
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "sunpost", file);
    private static string Scene => File.ReadAllText(Data("level.json"));

    [Theory]
    [InlineData("win.json", Delivery.Delivered)]
    [InlineData("fall.json", Delivery.Fell)]
    public void DeliveryCanBeWonAndLostWithThePublishedInputs(string file, Delivery result)
    {
        var game = new CourierGame(Scene);
        foreach (var segment in GameJson.Read<Segment<Control>[]>(Data(file)))
            for (int i = 0; i < segment.Ticks; i++) game.Step(segment.Input);
        Assert.Equal(result, game.Status);
        if (result == Delivery.Delivered)
        {
            Assert.Equal(8, game.Taken);
            Assert.True(game.Camera.Center.X > 700);
        }
    }

    [Fact]
    public void SaveRestoresPhysicsAndInputsWithoutUsingWindowTime()
    {
        var game = new CourierGame(Scene);
        var history = new Recording<Control>();
        for (int i = 0; i < 85; i++)
        {
            var input = new Control(1, i == 70);
            history.Append(input);
            game.Step(input);
        }
        var file = Path.GetTempFileName();
        try
        {
            var slot = new SaveSlot<Journey>(file, Journey.Version);
            slot.Write(game.Save(history));
            var saved = slot.Read();
            Assert.Equal(2, Journey.Version);
            var compact = JsonNode.Parse(Scene)!.ToJsonString();
            var restored = CourierGame.Resume(compact, saved, out var replay);
            Assert.Equal(game.StateHash(), restored.StateHash());
            Assert.Equal(history.Segments, replay.Segments);
            Assert.Equal(history.Ticks, replay.Ticks);
            Assert.Equal(GameJson.Write(game.Snapshot(null)), GameJson.Write(restored.Snapshot(null)));
            for (int i = 0; i < 20; i++)
            {
                restored.Step(new(1, false));
                game.Step(new(1, false));
            }
            Assert.Equal(GameJson.Write(game.Snapshot(null)), GameJson.Write(restored.Snapshot(null)));
            var changed = JsonNode.Parse(Scene)!;
            changed["resources"]!["sunpost.map"]!["timeLimit"] = 60;
            Assert.Throws<InvalidDataException>(() => CourierGame.Resume(changed.ToJsonString(), saved, out _));
            changed = JsonNode.Parse(Scene)!;
            changed["entities"]![0]!["id"] = "another";
            Assert.Throws<InvalidDataException>(() => CourierGame.Resume(changed.ToJsonString(), saved, out _));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void InvalidMapsAndAxesAreRejected()
    {
        var scene = JsonNode.Parse(Scene)!;
        var entities = scene["entities"]!.AsArray();
        while (entities.Count > 2) entities.RemoveAt(2);
        var empty = Assert.Throws<SceneLoadException>(() => new CourierGame(scene.ToJsonString()));
        Assert.Equal("$.entities", Assert.Single(empty.Errors).Path);
        var map = scene["resources"]!["sunpost.map"]!;
        map["rows"] = new JsonArray("...", "...", "##z");
        var invalid = Assert.Throws<SceneLoadException>(() => new CourierGame(scene.ToJsonString()));
        Assert.Contains(invalid.Errors, e => e.Path == "$.resources['sunpost.map'].rows[2]");
        Assert.Throws<InvalidDataException>(() => new Control(3, false));
    }
}
