using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Controls;
using Starter;

namespace Engine.Tests;

public sealed class InputBindingTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private string PathName => Path.Combine(_dir.FullName, "input.json");
    private const string Valid = """
        {"format":1,"buttons":{"jump":["Space","Pad.A"],"fire":["Space"]},
        "axes":{"move":{"negative":["A","Left"],"positive":["D","Right"],"stick":"Pad.LeftX"}}}
        """;

    public InputBindingTests() => File.WriteAllText(PathName, Valid);
    public void Dispose() => _dir.Delete(true);

    private InputProfile<Input> Profile => new(PathName, ["jump"], ["move"],
        state => new Input(state.Direction("move") == 1));

    private GameCli<Demo, Input> Game(bool enabled = true, InputProfile<Input>? profile = null) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = file => new Demo(File.ReadAllText(file)),
        Inspect = (game, id) => game.Snapshot(id),
        Controls = enabled ? profile ?? Profile : null,
        Play = (_, _) => throw new Exception("Should reject invalid controls before opening the window")
    };

    private static JsonNode Run(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = cli.Run(args, output, error);
        Assert.True(expected == code, $"{output}{error}");
        return JsonNode.Parse((code == 0 ? output : error).ToString())!;
    }

    [Fact]
    public void ShortPressHoldsForOneTickAndChangingDevicesDoesNotRepeatAnAction()
    {
        var state = Profile.Load();
        HashSet<string> empty = [];
        state.Update(empty, new HashSet<string> { "Space", "D" });
        Assert.True(state.Pressed("jump"));
        Assert.True(state.Down("jump"));
        Assert.Equal(1, state.Direction("move"));
        state.Update(empty);
        Assert.True(state.Released("jump"));
        Assert.False(state.Down("jump"));
        Assert.Equal(0, state.Direction("move"));
        state.Update(new HashSet<string> { "Space" });
        state.Update(new HashSet<string> { "Pad.A" });
        Assert.True(state.Down("jump"));
        Assert.False(state.Pressed("jump"));
        Assert.False(state.Released("jump"));
        state.Reset();
        Assert.False(state.Down("jump"));
        Assert.False(state.Released("jump"));
    }

    [Theory]
    [InlineData("A,D", 0, 0, 0)]
    [InlineData("A,D", .7f, .7f, 1)]
    [InlineData("Right,D", -.8f, 1, 1)]
    [InlineData("A", 1, -1, -1)]
    [InlineData("", .49f, .49f, 0)]
    [InlineData("", .5f, .5f, 1)]
    [InlineData("", -.49f, -.49f, 0)]
    [InlineData("", -.5f, -.5f, -1)]
    public void DigitalAndStickInputsCombineOnce(string keys, float stick, float axis, int direction)
    {
        var state = Profile.Load();
        state.Update(keys.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(),
            sticks: new Dictionary<string, float> { ["Pad.LeftX"] = stick });
        Assert.Equal(axis, state.Axis("move"));
        Assert.Equal(direction, state.Direction("move"));
    }

    [Theory]
    [InlineData("$.buttons.jump[1]", "Pad.A", "NoSuchKey")]
    [InlineData("$.buttons.jump[0]", "Space", "D1")]
    [InlineData("$.axes.move.stick", "Pad.LeftX", "LeftX")]
    [InlineData("$.axes.move.positive[0]", "\"D\"", "\"A\"")]
    [InlineData("$.buttons.jump", "\"Space\",\"Pad.A\"", "")]
    [InlineData("$.axes.move.negative", "\"A\",\"Left\"", "")]
    [InlineData("$.axes.move.other", "negative", "other")]
    [InlineData("$.extra", "\"format\"", "\"extra\":1,\"format\"")]
    [InlineData("$.format", ":1,", ":2,")]
    [InlineData("$.buttons.jump", "\"jump\"", "\"missing\"")]
    [InlineData("$.axes.move", "\"move\"", "\"missing\"")]
    public void InvalidFilesHaveALocationAndNeverOpenAWindow(string path, string before, string after)
    {
        File.WriteAllText(PathName, Valid.Replace(before, after));
        foreach (string command in new[] { "input", "validate", "play" })
            Assert.StartsWith(path + ":", Run(Game(), 2, command)["error"]!.ToString());
    }

    [Fact]
    public void UndeclaredActionsInTheConversionFailBeforePlayOrAQuery()
    {
        // A held Space would hide the missing second name if only the requested state were evaluated.
        var profile = new InputProfile<Input>(PathName, ["jump"], [],
            state => new Input(state.Down("jump") || state.Down("dash")));
        var cli = Game(profile: profile);
        foreach (string command in new[] { "validate", "input", "play" })
            Assert.StartsWith("$.buttons.dash:", Run(cli, 2, command)["error"]!.ToString());
        Assert.StartsWith("$.buttons.dash:", Run(cli, 2, "input", "--keys", "Space")["error"]!.ToString());
    }

    [Fact]
    public void UndeclaredAxisInTheConversionFailsOnLoad()
    {
        var profile = new InputProfile<Input>(PathName, [], [], state => new Input(state.Direction("strafe") != 0));
        var error = Assert.Throws<InvalidDataException>(() => profile.Load());
        Assert.StartsWith("$.axes.strafe:", error.Message);
    }

    [Fact]
    public void DescribePreservesGameInputAndQueryCanOverrideItsBindings()
    {
        var cli = Game();
        var schema = Run(cli, 0, "describe");
        Assert.NotNull(schema["input"]!["properties"]!["right"]);
        var keys = schema["inputBindings"]!["$defs"]!["key"]!["enum"]!.AsArray();
        foreach (string key in new[] { "A", "Z", "0", "9", "F1", "F12", "Enter", "Tab", "Backspace",
                     "Up", "Down", "Left", "Right", "Escape", "Space", "Shift", "Alt", "Control", "Pad.A" })
            Assert.Contains(keys, n => n!.ToString() == key);
        var listing = Run(cli, 0, "input");
        Assert.Equal(2, listing["overlaps"]!["Space"]!.AsArray().Count);
        var other = Path.Combine(_dir.FullName, "other.json");
        File.WriteAllText(other, Valid.Replace("Space", "J"));
        var result = Run(cli, 0, "input", "--keys", "J", "--stick", "Pad.LeftX=0.7", "--input", other);
        Assert.True((bool)result["input"]!["right"]!);
        Assert.Equal(.7f, (float)result["axes"]!["move"]!);
        Assert.Contains(result["active"]!.AsArray(), n => n!.ToString() == "jump");
        Assert.Empty(Run(cli, 0, "input", "--keys", "J")["active"]!.AsArray());
        Assert.Null(Run(Game(false), 0, "describe")["inputBindings"]);
        Assert.Null(Run(Game(false), 0, "--help")["commands"]!["input"]);
        Run(Game(false), 2, "input");
    }

    [Fact]
    public void InvalidDeviceSamplesAreInputErrors()
    {
        foreach (string stick in new[] { "Pad.A=1", "Pad.LeftX=NaN", "Pad.LeftX=1.1", "Pad.LeftX", "Pad.LeftX=1,Pad.LeftX=0" })
            Run(Game(), 2, "input", "--stick", stick);
        foreach (string key in new[] { "A,,D", "65", "Pad.LeftX", "ShiftKey", "NotAKey" })
            Run(Game(), 2, "input", "--keys", key);
    }
}
