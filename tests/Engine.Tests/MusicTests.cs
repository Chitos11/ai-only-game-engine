using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

[CollectionDefinition("Audio memory", DisableParallelization = true)]
public sealed class AudioMemoryCollection;

[Collection("Audio memory")]
public sealed partial class MusicTests(ITestOutputHelper output) : IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);
    string FileName(string name) => Path.Combine(dir.FullName, name);
    string Write(string name, string contents)
    {
        File.WriteAllText(FileName(name), contents);
        return FileName(name);
    }

    static JsonNode Call(GameCli<Demo, Input> cli, int code, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int actual = cli.Run(args, stdout, stderr);
        Assert.True(code == actual, $"Expected {code}, got {actual}: {stdout}{stderr}");
        return JsonNode.Parse(stdout.ToString().Length == 0 ? stderr.ToString() : stdout.ToString())!;
    }

    string SceneListFile()
    {
        var scene = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter", "level.json"));
        Write("a.json", scene);
        Write("b.json", scene.Replace("\"x\": 0", "\"x\": 17"));
        return Write("list.json", """{"format":1,"start":"one","scenes":{"one":"a.json","two":"b.json"}}""");
    }

    GameCli<Demo, Input> Game(SoundProfile<Demo, Input>? sounds = null) => new()
    {
        DefaultScene = SceneListFile(),
        Load = path => new Demo(File.ReadAllText(path)),
        LoadSceneText = (json, _) => new(json),
        Inspect = (game, entity) => game.Snapshot(entity),
        Sounds = sounds
    };

    [Fact]
    public void CasesUseTheirOwnStartAndCheckRecordedStart()
    {
        var cli = Game();
        string cases = Write("cases.json", """
            [{"name":"a","inputs":[{"ticks":1,"input":{"right":true}}],"checks":[{"tick":0,"scene":"one"}]},
             {"name":"b","startScene":"two","inputs":[{"ticks":1,"input":{"right":true}}],"checks":[{"tick":0,"scene":"two"}]}]
            """);
        Assert.Equal(2, (int)Call(cli, 0, "verify", "--cases", cases)["count"]!);
        Call(cli, 0, "verify", "--cases", cases, "--case", "a", "--start-scene", "one");
        var invalid = Call(cli, 2, "verify", "--cases", cases, "--case", "a", "--start-scene", "absent");
        Assert.Contains("absent", invalid.ToJsonString());
        var list = SceneList.Parse(File.ReadAllText(cli.DefaultScene), n => File.ReadAllText(FileName(n)))!;
        var game = Demo.FromScenes(list, text => new Demo(text), "one");
        var tape = new Replay<Input>([new(1, new(true))], ReplayMetadata.Capture(game, list.Hash));
        using (var stream = File.Create(FileName("tape.json"))) tape.Write(stream);
        Write("cases.json", JsonSerializer.Serialize(new[] { new { name = "recorded", startScene = "two",
            replay = FileName("tape.json"), observe = new[] { 0 } } }));
        Assert.Contains("startScene", Call(cli, 2, "verify", "--cases", cases).ToJsonString());
    }

    static void Wave(string path, int rate, int channels, int frames, Func<int, int, short> sample)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = channels * frames * 2;
        w.Write("RIFF"u8);
        w.Write(36 + bytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(bytes);
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++) w.Write(sample(i, c));
    }

    [Fact]
    public void WinFormsWarnsOnlyOnceWhenMusicIsAvailable()
    {
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = SceneListFile(),
            Load = path => new Demo(File.ReadAllText(path)),
            LoadSceneText = (json, _) => new(json),
            Inspect = (game, entity) => game.Snapshot(entity),
            Play = (_, _) => { },
            Sounds = Pair()
        };
        Assert.Contains("--renderer sdl", Assert.Single(Call(cli, 0, "play")["warnings"]!.AsArray())!.ToString());
        foreach (var command in new[] { "describe", "--help" })
        {
            var audio = Call(Game(), 0, command)["audio"]!;
            Assert.Contains("Ogg Vorbis", audio["music"]!.ToString());
            Assert.False((bool)audio["enabled"]!);
        }
    }

    [Fact]
    public void ManifestAndExportAreDiscoverableBeforeAddingMusic()
    {
        Wave(FileName("hit.wav"), 48000, 1, 64, (_, _) => 8192);
        var sounds = new SoundProfile<Demo, Input>(
            Write("sounds.json", """{"format":1,"sounds":{"hit":"hit.wav"}}"""), ["hit"], _ => (_, emit) => emit("hit"));
        var cli = Game(sounds);
        Assert.Contains("--out", Call(cli, 0, "--help").ToJsonString().Split("\"sound\":")[1].Split(']')[0]);
        Assert.NotNull(Call(cli, 0, "describe")["sounds"]!["properties"]!["music"]);
        Write("sounds.json", """{"format":1,"sounds":{"hit":{"file":"hit.wav","volume":0.25}},"music":{}}""");
        Call(cli, 0, "validate");
        var wav = FileName("mix.wav");
        Call(cli, 0, "sound", "--ticks", "1", "--out", wav);
        var bytes = File.ReadAllBytes(wav);
        Assert.Equal(2048, BitConverter.ToInt16(bytes, 44 + 800 * 4));
        Call(cli, 2, "sound", "--out", wav);
        Assert.Equal(bytes, File.ReadAllBytes(wav));
    }

    [Fact]
    public void OggValidationRejectsTruncationCorruptionAndOversizeHeaders()
    {
        byte[] original = File.ReadAllBytes(Fixture("probe-44100.ogg"));
        var game = Game(Profile(new { a = new { file = "bad.ogg" } }));
        void Reject(byte[] data)
        {
            File.WriteAllBytes(FileName("bad.ogg"), data);
            var result = Call(game, 2, "validate");
            Assert.Equal("$.music.a.file", (string?)result["errors"]![0]!["path"]);
        }
        Reject([]);
        Reject(original[..^1]);
        var damaged = original.ToArray();
        damaged[^1] ^= 1;
        Reject(damaged);

        // Keep valid page checksums so these reach the header and packet bounds checks.
        static void Checksum(Span<byte> page)
        {
            page.Slice(22, 4).Clear();
            uint crc = 0;
            foreach (byte b in page)
                for (int mask = 0x80; mask != 0; mask >>= 1)
                    crc = (crc << 1) ^ (((crc >> 31) != 0) != ((b & mask) != 0) ? 0x04c11db7u : 0u);
            BinaryPrimitives.WriteUInt32LittleEndian(page[22..], crc);
        }
        var zeroRate = original.ToArray();
        zeroRate.AsSpan(40, 4).Clear();
        Checksum(zeroRate.AsSpan(0, 58));
        Reject(zeroRate);
        var invalidComments = original.ToArray();
        var secondPage = invalidComments.AsSpan(58);
        int body = 27 + secondPage[26];
        int size = body;
        for (int i = 27; i < body; ++i) size += secondPage[i];
        int vendor = BinaryPrimitives.ReadInt32LittleEndian(secondPage[(body + 7)..]);
        secondPage.Slice(body + 11 + vendor, 4).Fill(255);
        Checksum(secondPage[..size]);
        Reject(invalidComments);
        using var oversized = new MemoryStream();
        oversized.Write(original, 0, 58);
        for (uint number = 1; number <= 17; ++number)
        {
            var page = new byte[27 + 255 + 255 * 255];
            original.AsSpan(0, 27).CopyTo(page);
            page[5] = (byte)(number == 1 ? 0 : 1);
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), number);
            page.AsSpan(26, 256).Fill(255);
            if (number == 1) "\u0003vorbis"u8.CopyTo(page.AsSpan(282));
            Checksum(page);
            oversized.Write(page);
        }
        Reject(oversized.ToArray());
        Assert.Contains("1 MiB", (string?)Call(game, 2, "validate")["error"]);
    }

    [Fact]
    public void RejectsBrokenAudioAndLimitsLocatedDiagnostics()
    {
        Wave(FileName("zero.wav"), 0, 1, 1, (_, _) => 0);
        Wave(FileName("empty.wav"), 44100, 1, 0, (_, _) => 0);
        Wave(FileName("ok.wav"), 48000, 2, 32, (_, _) => 0);
        Write("truncated.wav", "RIFF");
        Write("bad.ogg", "OggS");
        var entries = new Dictionary<string, object>
        {
            ["gain"] = new { file = "ok.wav", volume = 1.1 },
            ["loop"] = new { file = "ok.wav", loopStart = 32 },
            ["bad"] = new { file = "bad.ogg" }, ["empty"] = new { file = "empty.wav" },
            ["zero"] = new { file = "zero.wav" }, ["short"] = new { file = "truncated.wav" },
            ["format"] = new { file = "song.mp3" }
        };
        for (int i = 0; i < 20; ++i) entries.Add("missing" + i, new { file = "missing.wav" });
        var profile = new SoundProfile<Demo, Input>(Write("sounds.json", JsonSerializer.Serialize(
            new { format = 1, sounds = new { hit = "ok.wav" }, music = entries })), ["hit"], _ => (_, _) => { });
        var error = Call(Game(profile), 2, "validate");
        Assert.Equal(27, (int)error["errorCount"]!);
        var issues = error["errors"]!.AsArray();
        Assert.Equal(20, issues.Count);
        Assert.EndsWith(".volume", (string?)issues[0]!["path"]);
        Assert.EndsWith(".loopStart", (string?)issues[1]!["path"]);
        Assert.All(issues, e => Assert.StartsWith("$.music.", (string?)e!["path"]));
    }
}
