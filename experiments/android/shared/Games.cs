using System.IO.Compression;
using Engine.Core;
using Engine.Gpu;
using Engine.Models;
using Engine.Rendering;
using Relay;

namespace Wickwharf;

// Supply the model catalog expected by the game's original SkyScene.cs.
internal static class Program
{
    public static ModelProfile Models { get; set; } = null!;
}

internal sealed class Games(string root)
{
    string Data(string file) => Path.Combine(root, "data", file);
    readonly Frame2D frame = new();
    Harbour current = null!;
    Drive[] route = [];
    public long Tick => current.Tick;
    public string Hash => current.StateHash();

    static T[] Expand<T>(string replay) where T : struct =>
        Replay<T>.Read(replay).Inputs.SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();

    void Check<T>(string name, Simulation<T> game, T[] inputs, bool record, Action<object> log) where T : struct
    {
        string path = Data(name + ".ticks");
        using var trace = record ? new StreamWriter(path) : null;
        using var expected = record ? null : new StreamReader(path);
        string hash = "";
        foreach (T input in inputs)
        {
            if (game.Finished) break;
            game.Step(input);
            hash = game.StateHash();
            if (record) trace!.WriteLine(hash);
            else if (expected!.ReadLine() != hash)
                throw new InvalidDataException($"{name} differs at tick {game.Tick}, actual {hash}");
        }
        if (!game.Finished || expected?.ReadLine() != null) throw new InvalidDataException($"{name} length mismatch");
        log(new { @event = "hash", game = name, tick = game.Tick, value = hash });
    }

    public void ReplayBoth(bool record, Action<object> log)
    {
        var relay = RelayGame.Load(Data("relay/level.json"));
        Check("relay", relay, Expand<Move>(Data("relay/win.json")), record, log);
        if (relay.Status != Outcome.Won || relay.Tick != 535) throw new InvalidDataException("RELAY did not win");
        current = Harbour.Load(Data("wick/level.json"));
        route = Expand<Drive>(Data("wick/win.json"));
        Check("wick", current, route, record, log);
        if (current.State.Status != Phase.Clear || Tick != 1273) throw new InvalidDataException("Wickwharf did not win");
        current = current.Restart();
    }

    public void Advance()
    {
        if (current.Finished) current = current.Restart();
        current.Step(route[Tick]);
    }

    public Frame2D Draw()
    {
        Panel.Draw(current, frame);
        frame.End();
        return frame;
    }

    public bool Images(FrameDevice gpu, bool record, Action<object> log, ProbeDetails? details = null)
    {
        Offscreen.RegisterFonts(gpu, root);
        Program.Models = new ModelProfile(Data("wick/models.json"));
        var relay = RelayGame.Load(Data("relay/level.json"));
        foreach (var input in Expand<Move>(Data("relay/win.json")).Take(180)) relay.Step(input);
        RelayFrame.Draw(relay, frame);
        frame.End();
        bool first = Image("relay", relay.Tick, gpu.Render(frame), record, log, details);
        current = current.Restart();
        while (Tick < 225) Advance();
        gpu.RegisterScene("scene3d", Panel.Width, Panel.Height, r => Pier.Draw(current, r));
        return Image("wick", Tick, gpu.Render(Draw()), record, log, details) && first;
    }

    bool Image(string name, long tick, FramePixels pixels, bool record, Action<object> log, ProbeDetails? details)
    {
        var path = Data(name + ".rgba.gz");
        if (pixels.SkippedText + pixels.TruncatedLines + pixels.MissingCodePoints.Count + pixels.MissingFonts.Count != 0)
            throw new InvalidDataException($"Text missing in {name}");
        var rgba = pixels.Rgba;
        if (!rgba.Any(x => x > 150) || !rgba.Any(x => x < 100)) throw new InvalidDataException("Empty frame");
        if (record)
        {
            using var output = new GZipStream(File.Create(path), CompressionLevel.Fastest);
            output.Write(rgba);
        }
        using var input = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        byte[] reference = new byte[rgba.Length];
        input.ReadExactly(reference);
        if (input.ReadByte() != -1) throw new InvalidDataException("Different frame size");
        long total = 0;
        int changed = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int worst = 0;
            for (int c = i; c < i+4; c++)
            {
                int error = Math.Abs(rgba[c] - reference[c]);
                worst = Math.Max(worst, error);
                total += error;
            }
            if (worst > 12) changed++;
        }
        double mean = (double)total / rgba.Length;
        double fraction = (double)changed / (pixels.Width * pixels.Height);
        bool pass = mean <= 1.5 && fraction <= .015;
        details?.Image(name, mean, fraction, pass);
        log(new { @event = "image", game = name, tick, pixels.Width, pixels.Height, mean, fraction, pass });
        return pass;
    }
}
