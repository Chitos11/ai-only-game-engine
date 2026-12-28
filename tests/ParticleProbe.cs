// Compiled only in the disposable particle guide project.
using System.Diagnostics;
using System.Text.Json;
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using static SDL3.SDL;

internal static class ParticleProbe
{
    private static readonly StringWriter messages = new();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["play", ..])
        {
            var diagnostics = Console.Error;
            Console.SetError(messages);
            try { return Program.Main(args); }
            finally
            {
                Console.SetError(diagnostics);
                diagnostics.Write(messages.ToString());
            }
        }
        if (args is not ["check-pixels", var level, var stress]) return Program.Main(args);
        string scene = File.ReadAllText(level);
        using var gpu = new FrameDevice();
        var frame = new Frame2D();
        byte[] Pixels(Run game)
        {
            string hash = game.StateHash();
            Program.Draw(game, frame, 0);
            frame.End();
            if (hash != game.StateHash()) throw new Exception("Drawing changed state");
            return gpu.Render(frame).Rgba;
        }

        Keys Input(int tick) => new(Hit: tick == 23, Stop: tick == 15, Pause: tick is 11 or 12);
        var live = new Run(scene);
        var restored = new List<Run>();
        byte[]? previous = null;
        for (int tick = 0; tick <= 42; tick++)
        {
            if (tick is 5 or 11 or 16 or 26)
            {
                var copy = new Run(scene);
                copy.RestoreSnapshot(live.SaveSnapshot());
                restored.Add(copy);
            }
            var pixels = Pixels(live);
            if (tick is 11 or 12 && !pixels.AsSpan().SequenceEqual(previous))
                throw new Exception("Particles moved during pause");
            previous = pixels;
            var replay = new Run(scene);
            for (int i = 1; i <= tick; i++) replay.Step(Input(i));
            void Compare(Run game)
            {
                if (live.StateHash() != game.StateHash() || !pixels.AsSpan().SequenceEqual(Pixels(game)))
                    throw new Exception($"Particle replay or restore mismatch at tick {tick}");
            }
            Compare(replay);
            foreach (var copy in restored) Compare(copy);
            live.Step(Input(tick + 1));
            foreach (var copy in restored) copy.Step(Input(tick + 1));
        }

        var effect = new ParticleProfile(stress).Load()["load"];
        var pieces = new Particle[effect.Peak];
        var emitter = new ParticleEmitter("load", 0, new(400, 225), 0, 42);
        const int passes = 40;
        long elapsed = 0;
        for (int i = -5; i < passes; i++)
        {
            int n = effect.Sample(emitter, 1_000_000 + i, .5, pieces);
            frame.Begin(800, 450);
            effect.Record(frame, pieces, 60);
            frame.End();
            if (n != 2000 || frame.Count != 2000) throw new Exception("Expected 2000 particles");
            long start = Stopwatch.GetTimestamp();
            var rendered = gpu.Render(frame);
            long duration = Stopwatch.GetTimestamp() - start;
            if (rendered.DrawCalls == 0) throw new Exception("No GPU submission");
            if (i >= 0) elapsed += duration;
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, passes, ms = elapsed * 1000d / Stopwatch.Frequency / passes, gpu.Backend
        }));
        return 0;
    }

    public static WindowCommand<Run, Keys> Connect(WindowCommand<Run, Keys> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Run, Keys>)command.Open(game, sync, warn);
            string path = Environment.GetEnvironmentVariable("PARTICLE_EDIT")!;
            string initial = File.ReadAllText(path);
            string green = initial.Replace("#ffe680ff", "#30ff80ff");
            string blue = initial.Replace("#ffe680ff", "#3080ffff");
            var clock = Stopwatch.StartNew();
            string? hash = null;
            byte[]? last = null;
            int stage = 0;
            host.Captured = pixels =>
            {
                if (host.Game.Tick != 14 || stage == 4) return;
                hash ??= game.StateHash();
                if (host.Game != game || hash != game.StateHash()) throw new Exception("Art edit reset the game");
                if (stage > 0)
                {
                    string text = messages.ToString().Trim();
                    if (text.Length == 0) return;
                    var result = JsonSerializer.Deserialize<JsonElement>(text);
                    messages.GetStringBuilder().Clear();
                    bool invalid = stage == 2;
                    if (result.GetProperty("ok").GetBoolean() == invalid || result.GetProperty("replayed").GetBoolean())
                        throw new Exception("Unexpected edit result: " + text);
                    if (invalid && (result.GetProperty("file").GetString() != "particles.json" ||
                        !result.GetProperty("path").GetString()!.EndsWith(".count", StringComparison.Ordinal)))
                        throw new Exception("Missing diagnostics: " + text);
                    if (pixels.Rgba.AsSpan().SequenceEqual(last) != invalid)
                        throw new Exception($"Incorrect pixels after edit {stage}");
                }
                last = pixels.Rgba;
                switch (stage++)
                {
                    case 0: File.WriteAllText(path, green); break;
                    case 1: File.WriteAllText(path, green.Replace("\"count\": 24", "\"count\": 0")); break;
                    case 2: File.WriteAllText(path, blue); break;
                    case 3:
                        string file = $"particles-{pixels.Width}x{pixels.Height}.rgba";
                        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, file), pixels.Rgba);
                        break;
                }
            };
            host.NextFrame = () =>
            {
                if (clock.Elapsed.TotalSeconds > 45 || host.Game.Tick > 14)
                    throw new Exception($"Incomplete particle edit {stage}: {messages}");
                Event next = new() { Type = (uint)(stage == 4 ? EventType.Quit : EventType.WindowFocusGained) };
                PushEvent(ref next);
                return host.Game.Tick < 14 ? TimeSpan.FromTicks(166667) : TimeSpan.Zero;
            };
            return host;
        }};
}
