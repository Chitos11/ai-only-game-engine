using Engine.Core;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public sealed class SampleDocumentTests
{
    [Theory]
    [InlineData("sunpost", "sunpost.postbox", "postbox")]
    [InlineData("skyway", "skyway.gate", "gate")]
    public void PublishedScenesLoadFromTheRegistryWithoutRuntimeState(string folder, string role, string id)
    {
        var registry = new ComponentRegistry();
        if (folder == "sunpost") CourierGame.RegisterComponents(registry);
        else SkyGame.RegisterComponents(registry);
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, "level.json"));
        var world = registry.CreateWorldFromScene(json);
        Assert.Equal(id, Assert.Single(registry.Inspect(world, component: role).Entities).Id);
        Assert.DoesNotContain(registry.Describe(), c => c.Name.StartsWith("engine.vector"));
        Assert.DoesNotContain(folder + ".progress", registry.DescribeScene().ToJsonString());
    }

    [Fact]
    public void CheckVersionBeforeParsingTheOldSavePayloadAndLeaveTheFileIntact()
    {
        const string old = """
            {"version":1,"data":{"route":{"timeLimit":45,"rows":["P*F","###"]},"inputs":[]}}
            """;
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, old);
            var slot = new SaveSlot<Journey>(file, 2);
            var error = Assert.Throws<InvalidDataException>(slot.Read);
            Assert.Contains("version 1", error.Message);
            Assert.Contains("2", error.Message);
            Assert.Equal(old, File.ReadAllText(file));
            var other = new SaveSlot<string>(file, 2);
            Assert.Contains("version 1", Assert.Throws<InvalidDataException>(other.Read).Message);
        }
        finally { File.Delete(file); }
    }
}
