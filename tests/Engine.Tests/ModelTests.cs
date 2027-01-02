using System.Diagnostics;
using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.Models;
using Engine.ThreeD;

namespace Engine.Tests;

public sealed class ModelTests : IDisposable
{
    private sealed record Prop([property: AssetReference("model")] string Name);
    private sealed class Game : Simulation<int>
    {
        public Game(string json) : base(60)
        {
            Components.Register<Prop>("test.prop");
            LoadScene(json);
        }
        protected override void Update(int input) { }
    }

    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    private string FileName(string file) => Path.Combine(dir.FullName, file);
    public void Dispose() => dir.Delete(true);

    private const string Scene = """
        {"format":1,"resources":{},"entities":[{"id":"e","components":{"test.prop":{"name":"flag"}}}]}
        """;

    private ModelProfile Profile()
    {
        File.WriteAllText(FileName("models.json"), """{"format":1,"models":{"flag":{"file":"flag.gltf"}}}""");
        File.WriteAllText(FileName("flag.gltf"), """
            {"asset":{"version":"2.0"},"scene":1,"scenes":[{"nodes":[0]},{"nodes":[1]}],
             "nodes":[{"mesh":0,"translation":[99,0,0]},{"mesh":0,"scale":[-1,1,1]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"material":0}]}],
             "materials":[{"pbrMetallicRoughness":{"baseColorFactor":[1,0.25,0.003,1],"metallicFactor":0.75,
                 "roughnessFactor":0.4},"emissiveFactor":[0.5,0.1,0.2]}],
             "buffers":[{"byteLength":36,"uri":"flag.bin"}],"bufferViews":[{"buffer":0,"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[-1,0.25,0],"max":[-0.25,1,0]}]}
            """);
        File.WriteAllBytes(FileName("flag.bin"), Convert.FromBase64String("AACAvwAAgD4AAAAAAACAvgAAgD4AAAAAAACAvwAAgD8AAAAA"));
        return new(FileName("models.json"));
    }


    [Fact]
    public void OptionalSurfaceChannelsMustBeEmptyOrMatchTheVertices()
    {
        var mesh = Mesh3D.Box;
        var empty = new SurfaceGeometry(mesh, [], [], [], []);
        Assert.Empty(empty.UV0);
        Assert.Throws<ArgumentException>(() => new SurfaceGeometry(mesh, [Vector3.Zero], [], [], []));
        Assert.Throws<ArgumentException>(() => new SurfaceGeometry(mesh, [], [Vector2.Zero], [], []));
        Assert.Throws<ArgumentException>(() => new SurfaceGeometry(mesh, [], [], [Vector4.One], []));
        Assert.Throws<ArgumentException>(() => new SurfaceGeometry(mesh, [], [], [], [Vector4.One]));
    }

    [Fact]
    public void JpegAllowsPaddingAndWarnsWhenTextureCoordinatesAreMissing()
    {
        var profile = Profile();
        string file = FileName("flag.gltf");
        File.WriteAllText(file, File.ReadAllText(file)
            .Replace("\"scene\":1", "\"images\":[{\"uri\":\"orange.jpg\"}],\"textures\":[{\"source\":0}],\"scene\":1")
            .Replace("\"metallicFactor\"", "\"baseColorTexture\":{\"index\":0},\"metallicFactor\""));
        byte[] jpeg = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAACAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAABgf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCtASg0f//Z");
        File.WriteAllBytes(FileName("orange.jpg"), [.. jpeg, 0, 0]);
        Assert.Contains(profile["flag"].Notes, note => note.Contains("UV0", StringComparison.Ordinal));

        // An EOI embedded in an APP segment does not finish a truncated scan.
        File.WriteAllBytes(FileName("orange.jpg"), [255, 216, 255, 225, 0, 4, 255, 217, .. jpeg[2..^3]]);
        var truncated = new ModelProfile(FileName("models.json"));
        var error = Assert.Throws<AssetManifestException>(() => truncated["flag"]);
        Assert.Contains("Truncated JPEG", error.Message);
    }


    [Theory]
    [InlineData("matrix")]
    [InlineData("bounds")]
    [InlineData("distance")]
    [InlineData("screen")]
    public void Frame3DIdentifiesNonFiniteObjectsBeforeFiltering(string field)
    {
        var profile = Profile();
        var cli = new GameCli<Game, int>
        {
            Models = profile, DefaultScene = FileName("level.json"), Load = _ => new(Scene),
            Inspect = (game, _) => new { game.Tick },
            Scene3D = SceneProfile.Create<Game>(64, 64, (_, r) =>
            {
                r.Begin(new Camera3D(new(0, 0, 2), Vector3.Zero, Vector3.UnitY), 0, 0);
                r.Draw(Mesh3D.Box, Matrix4x4.Identity, 0);
                using var group = r.Group(entity: "e", name: "banner");
                var transform = Matrix4x4.Identity;
                switch (field)
                {
                    case "matrix": transform.M14 = float.NaN; break;
                    case "bounds": transform.M11 = transform.M41 = float.MaxValue; break;
                    case "distance": transform = Matrix4x4.CreateScale(1e30f); break;
                    case "screen": transform.M11 = 2.5e38f; break; // Finite world, overflowing projection.
                }
                r.DrawModel(profile["flag"], transform);
            })
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(3, cli.Run(["frame3d", "--name", "other"], output, error));
        string message = output.ToString() + error;
        foreach (string part in new[] { "index=1", "model=flag", "entity=e", "name=banner", field })
            Assert.Contains(part, message);
    }

    [Fact]
    public void Frame3DReportsEachDrawModelOnceAcrossMirroredNodesAndMaterials()
    {
        var profile = Profile();
        string file = FileName("flag.gltf");
        string source = File.ReadAllText(file)
            .Replace("\"scene\":1", "\"scene\":0")
            .Replace("\"nodes\":[0]", "\"nodes\":[0,1]")
            .Replace("[99,0,0]", "[0,0,0]")
            .Replace("\"material\":0}", "\"material\":0},{\"attributes\":{\"POSITION\":0}}")
            .Replace("\"pbrMetallicRoughness\"", "\"alphaMode\":\"MASK\",\"pbrMetallicRoughness\"");
        File.WriteAllText(file, source);
        var cli = new GameCli<Game, int>
        {
            Models = profile, DefaultScene = FileName("level.json"), Load = _ => new(Scene),
            Inspect = (game, _) => new { game.Tick },
            Scene3D = SceneProfile.Create<Game>(64, 64, (_, r) =>
            {
                r.Begin(new Camera3D(new(0, 0, 2), Vector3.Zero, Vector3.UnitY, MathF.PI / 2), 0, 0);
                r.CullBackFaces = true;
                r.DrawModel(profile["flag"], Matrix4x4.CreateScale(-1, 1, 1));
            })
        };
        using var output = new StringWriter();
        Assert.Equal(0, cli.Run(["frame3d", "--model", "flag", "--detail", "true"], output));
        var result = System.Text.Json.Nodes.JsonNode.Parse(output.ToString())!;
        var row = Assert.Single(result["objects"]!.AsArray())!;
        Assert.Equal("model", (string?)row["kind"]);
        Assert.Equal("flag", (string?)row["model"]);
        Assert.Equal(4, (int)row["triangles"]!);
        // Two 12-pixel right triangles including their diagonal, each drawn twice.
        Assert.Equal(2 * 78, (int)row["pixels"]!);
        Assert.Equal(-1, (double)row["world"]!["min"]![0]!);
        Assert.Equal(1, (double)row["world"]!["max"]![0]!);
        Assert.Contains("MASK", (string?)result["note"]);
    }

    [Fact]
    public void AllAccessorsHaveAnAllocationBudgetEvenIfNotInTheSelectedScene()
    {
        var profile = Profile();
        string file = FileName("flag.gltf");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"accessors\":[",
            "\"accessors\":[{\"componentType\":5126,\"type\":\"VEC3\",\"count\":3000001},")
            .Replace("\"POSITION\":0", "\"POSITION\":1"));
        var error = Assert.Throws<AssetManifestException>(() => profile["flag"]);
        Assert.Contains("Accessor[0]", error.Message);
        Assert.Contains("3000001", error.Message);
        Assert.Contains("3000000", error.Message);
    }

    [Fact]
    public void CorruptSidecarIncludesModelFileAndImageNumber()
    {
        var profile = Profile();
        string file = FileName("flag.gltf");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"scene\":1",
            "\"images\":[{\"uri\":\"truncated.png\"}],\"scene\":1"));
        File.WriteAllBytes(FileName("truncated.png"), [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13]);
        var error = Assert.Throws<AssetManifestException>(() => profile["flag"]);
        Assert.Contains("flag (flag.gltf)", error.Message);
        Assert.Contains("Image[0]", error.Message);
        Assert.DoesNotContain("Model generated by", error.Message);
    }

    [Fact]
    public void ModelReferencesAreValidComponentFields()
    {
        var registry = new ComponentRegistry();
        registry.Register<Prop>("test.prop");
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("play")]
    public void SuggestsCorrectModelBeforeOpeningWindow(string command)
    {
        File.WriteAllText(FileName("level.json"), Scene.Replace("flag", "falg"));
        var cli = new GameCli<Game, int>
        {
            Models = Profile(), DefaultScene = FileName("level.json"), Load = path => new(File.ReadAllText(path)),
            Inspect = (game, _) => new { game.Tick }, Play = (_, _) => throw new Exception("Opened window")
        };
        using var error = new StringWriter();
        Assert.Equal(2, cli.Run([command], TextWriter.Null, error));
        Assert.Contains("Unknown model", error.ToString());
        Assert.Contains("flag", error.ToString());
    }

    [Fact]
    public void WatchingSidecarReportsRestartWithoutReplacingGameOrGeometry()
    {
        File.WriteAllText(FileName("level.json"), Scene);
        using var output = new StringWriter();
        var profile = Profile();
        var model = profile["flag"];
        var watch = new SceneWatch<Game, int>(FileName("level.json"), 0, (json, _) => new Game(json),
            output, out var game, null, null, null, false, null, null, models: profile);
        var hash = game.StateHash();
        File.AppendAllText(FileName("flag.bin"), "edited");
        var timer = Stopwatch.StartNew();
        long now = 0;
        while (output.GetStringBuilder().Length == 0 && timer.Elapsed.TotalSeconds < 10)
        {
            watch.Pump(now += 150, (_, _) => throw new Exception("Unexpected restart"));
            Thread.Sleep(2);
        }
        Assert.Contains("restartRequired", output.ToString());
        Assert.Same(model, profile["flag"]);
        Assert.Equal(hash, game.StateHash());
    }

    [Fact]
    public void DefaultSceneMirroredTwiceAndBaseColorAtCpuPixels()
    {
        var model = Profile()["flag"];
        Assert.Equal(1, Assert.Single(model.Nodes).Index);
        Assert.Equal(new Vector3(.25f, .25f, 0), model.Min);
        Assert.Equal(new Vector3(1, 1, 0), model.Max);
        var material = Assert.Single(model.Materials);
        Assert.Equal(.75f, material.Metallic);
        Assert.Equal(.4f, material.Roughness);
        Assert.Equal(new(.5f, .1f, .2f), material.Emissive);
        var view = new Renderer3D(200, 200) { CullBackFaces = true };
        view.Begin(new(new(0, 0, 3), Vector3.Zero, Vector3.UnitY), 0, 0);
        view.DrawModel(model, Matrix4x4.CreateTranslation(0, -1.25f, 0), lit: false);
        view.DrawModel(model, Matrix4x4.CreateScale(-1, 1, 1), lit: false);
        // Draw a green copy behind the left triangle last to exercise depth testing.
        view.Draw(model.Primitives[0].Geometry, Matrix4x4.CreateTranslation(0, 0, -1), 0x00ff00, false);
        Assert.Equal(0xff890a, view.Pixels[146 * 200 + 140] & 0xffffff);
        Assert.Equal(0xff890a, view.Pixels[75 * 200 + 60] & 0xffffff);
        Assert.Equal(0, view.Pixels[75 * 200 + 140] & 0xffffff);
        Assert.Equal(0, view.Pixels[146 * 200 + 60] & 0xffffff);
        Assert.True(view.CullBackFaces);
    }

    private sealed class Probe : IRenderer3D
    {
        public int Width => 10;
        public int Height => 10;
        public ReadOnlySpan<int> Pixels => [];
        public bool CullBackFaces { get; set; } = true;
        public List<Mesh3D> Meshes { get; } = [];
        public void Begin(Camera3D camera, int skyTop, int skyBottom) { }
        public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
        {
            Assert.False(CullBackFaces);
            Meshes.Add(mesh);
            if (Meshes.Count == 3) throw new InvalidOperationException();
        }
    }

    [Fact]
    public void TwoSidedReusesMeshAndRestoresCullingEvenOnFailure()
    {
        var profile = Profile();
        string path = FileName("flag.gltf");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"emissiveFactor\"", "\"doubleSided\":true,\"emissiveFactor\""));
        var probe = new Probe();
        probe.DrawModel(profile["flag"], Matrix4x4.Identity);
        probe.DrawModel(profile["flag"], Matrix4x4.Identity);
        Assert.Same(probe.Meshes[0], probe.Meshes[1]);
        Assert.True(probe.CullBackFaces);
        Assert.Throws<InvalidOperationException>(() => probe.DrawModel(profile["flag"], Matrix4x4.Identity));
        Assert.True(probe.CullBackFaces);
    }
}
