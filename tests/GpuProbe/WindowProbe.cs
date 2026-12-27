using System.Diagnostics;
using Color = System.Drawing.Color;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Gpu;
using Engine.Rendering;
using Relay;
using Starter;
using static SDL3.SDL;

internal static partial class WindowProbe
{
    static void Require(bool ok, string what)
    {
        if (!ok) throw new InvalidDataException(what + " " + GetError());
    }

    public static void Run()
    {
        using (var surface = new WindowSurface("Input", new(160, 96), false, Console.WriteLine))
        {
            Controls();
            Audio();
            Timing();
            Interpolation();
        }
        Presentation(false);
        Presentation(true);
        SkyTests.RunWindow();
        Pixels();
        Memory();
        Console.WriteLine("Window tests passed");
    }

    static void Interpolation()
    {
        var game = RelayGame.Load("samples/Relay/data/level.json");
        var motion = new RelayMotion();
        float Ship(double? fraction)
        {
            var f = new Frame2D();
            if (fraction.HasValue) RelayFrame.Draw(game, f, motion, fraction.Value);
            else RelayFrame.Draw(game, f);
            f.End();
            return Enumerable.Range(0, f.Count).Select(i => f[i]).First(c => c.Entity == "player").World.M31;
        }
        motion.Remember(game);
        game.Step(new(1, 0));
        string hash = game.StateHash();
        float start = Ship(0), end = Ship(null);
        Require(end > start && Math.Abs(Ship(.5) - (start + end) / 2) < .001, "interpolated display list");
        Require(hash == game.StateHash() && game.Tick == 1, "interpolation mutated the simulation");
        game.Ship.Position += new Vector2(150, 0);
        Require(Ship(.25) == Ship(null), "teleport");
        motion.Remember(game);
        game = game.Restart();
        motion.Clear();
        Require(Ship(.25) == Ship(null), "restart");
    }

    static void CheckVsync(int hz, double reported, int depth, int maxWakeMicros)
    {
        double work = hz == 60 ? .003 : .002;
        double now = 0;
        for (int frame = 1; frame <= 60 * hz; frame++)
        {
            double start = now;
            // A full FIFO releases one slot at each physical refresh. Frame n must be
            // queued by refresh n, otherwise the previous image stays up for another cycle.
            now = Math.Max(start + work, (double)(frame - depth) / hz);
            if (now > (double)frame / hz)
                throw new InvalidDataException($"Missed refresh {frame} at {hz} Hz (reported {reported}, " +
                    $"queue {depth}, wake delay up to {maxWakeMicros} us)");

            double rest = SdlWindow.Rest(reported, now - start);
            // Sweep from zero to the maximum wake delay without using a real clock.
            if (rest > 0) now += rest + maxWakeMicros * 1e-6 * (frame % 101) / 100;
        }
    }

    static void Timing()
    {
        foreach (int hz in new[] { 60, 144, 165 })
        foreach (double reported in new[] { hz, hz * .999, hz * 1.001 })
        {
            foreach (int depth in new[] { 2, 3 })
            foreach (int delay in new[] { 0, 20, 100 })
                CheckVsync(hz, reported, depth, delay);

            // With no driver wait, waking exactly on time gives the highest frame rate.
            double work = hz == 60 ? .003 : .002;
            double fps = 1 / (work + SdlWindow.Rest(reported, work));
            Require(fps >= .99 * hz && fps <= 1.2 * hz, $"unpaced display at {hz} Hz: {fps} fps");
        }
        foreach (double rate in new[] { 0d, 60, 144, 240 })
        {
            double hz = rate == 0 ? 60 : rate;
            double dt = .001;
            double rest = SdlWindow.Rest(rate, dt);
            Require(Math.Abs(1 / (dt + rest) - hz / .9) < .01, "unpaced display");
            Require(SdlWindow.Rest(rate, .95 / hz) == 0, "extra wait after a nearly full refresh");
            Require(SdlWindow.Rest(rate, 1 / hz) == 0 && SdlWindow.Rest(rate, .25) == 0, "double wait");
        }
        // Request ten ms at a time, independently of the simulated display clock.
        foreach (int fps in new[] { 12, 20, 60 })
        {
            using var mix = new Engine.Cli.SoundMixer(new Dictionary<string, string>());
            mix.Add(Enumerable.Repeat(.25f, 96000).ToArray());
            float[] chunk = new float[960];
            int sample = 0;
            for (int frame = 1; frame <= fps; frame++)
            {
                int deadline = Math.Min(96000, frame * 96000 / fps + (frame >= fps / 2 ? 24000 : 0));
                if (frame == fps / 2) mix.Add(Enumerable.Repeat(.5f, 960).ToArray());
                bool first = true;
                while (sample < deadline)
                {
                    mix.Mix(chunk);
                    float expected = first && frame == fps / 2 ? .75f : .25f;
                    Require(chunk.All(x => x == expected), "audio gap or late voice");
                    sample += chunk.Length;
                    first = false;
                }
            }
            Require(sample == 96000, "mixed duration");
        }
    }

    static void Audio()
    {
        // A constant stereo sample lets us check exact sums and which voice was evicted.
        var folder = Directory.CreateTempSubdirectory();
        string Wave(short value)
        {
            string file = Path.Combine(folder.FullName, value + ".wav");
            using var writer = new BinaryWriter(File.Create(file));
            writer.Write("RIFF"u8);
            writer.Write(52);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)2);
            writer.Write(48000);
            writer.Write(192000);
            writer.Write((short)4);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(16);
            for (int i = 0; i < 8; ++i) writer.Write(value);
            return file;
        }
        int warnings = 0;
        using var bank = new SdlAudio(new Dictionary<string, string>
        {
            ["a"] = Wave(8192), ["b"] = Wave(1024)
        }, _ => warnings++);
        string manifest = Path.Combine(folder.FullName, "sounds.json");
        File.WriteAllText(manifest, """{"format":1,"sounds":{},"music":{"a":{"file":"8192.wav","loop":true}}}""");
        var sounds = new Engine.Cli.SoundProfile<Demo, Starter.Input>(manifest, [], _ => (_, _) => { });
        int notices = 0;
        using (var music = new SdlAudio(sounds.Load(), _ => notices++))
        {
            Require(music.Connected && music.Pause(), "pause dummy music");
            music.Mixer.SetMusic("a");
            float[] block = new float[16];
            music.Mix(block);
            Require(block.All(v => v == .25f), "looping music");
            music.Mixer.Paused = true;
            music.Mix(block);
            Require(block.All(v => v == 0), "paused music");
            music.Disconnect();
            music.Disconnect();
            music.Connect();
            Require(music.Connected && music.Pause() && notices == 1, "music device recovery");
            music.Mixer.Paused = false;
            music.Mix(block);
            Require(block.All(v => v == .25f), "music after reconnect");
        }
        folder.Delete(true);
        Require(bank.Connected && bank.Pause() && GetCurrentAudioDriver() == "dummy", "dummy audio");
        void Samples(float expected)
        {
            var data = new float[8];
            bank.Mix(data);
            Require(data.All(x => Math.Abs(x - expected) < .0001), $"mix expected {expected}, got {data[0]}");
        }
        bank.Play("a");
        bank.Play("b");
        Samples(.28125f);
        bank.Play("a");
        for (int i = 0; i < SdlAudio.Limit; i++) bank.Play("b");
        Samples(.5f);
        bank.Play("a");
        bank.Disconnect();
        bank.Disconnect();
        bank.Play("a");
        bank.Connect();
        Require(bank.Connected && bank.Pause() && warnings == 1, "audio recovery");
        Samples(0);
        bank.Play("a");
        Samples(.25f);
        bank.Play("b");
        bank.Pump();
        Require(bank.Connected, "queued to dummy output");
        CheckDummyPlayback();
    }

    // Exercise SDL's native F32 mix and queue separately from the engine's pull callback.
    static void CheckDummyPlayback()
    {
        const int count = 2048;
        var spec = new AudioSpec { Freq = 48000, Channels = 2, Format = AudioFormat.AudioF32LE };
        var stream = OpenAudioDeviceStream(AudioDeviceDefaultPlayback, in spec, null!, 0);
        Require(stream != 0, "open queued dummy stream");
        try
        {
            float[] mix = new float[count], track = new float[count], a = new float[count], b = new float[count];
            for (int i = 0; i < count; ++i)
            {
                track[i] = i % 16 < 8 ? .125f : -.125f;
                a[i] = i < 1200 ? .5f : 0;
                b[i] = i is >= 600 and < 1600 ? -.25f : 0;
            }
            var dst = GCHandle.Alloc(mix, GCHandleType.Pinned);
            try
            {
                foreach (var source in new[] { track, a, b })
                {
                    var src = GCHandle.Alloc(source, GCHandleType.Pinned);
                    try
                    {
                        Require(MixAudio(dst.AddrOfPinnedObject(), src.AddrOfPinnedObject(), spec.Format,
                            count * sizeof(float), .5f), "mix audio");
                    }
                    finally { src.Free(); }
                }
            }
            finally { dst.Free(); }
            for (int i = 0; i < count; ++i)
                Require(mix[i] == (track[i] + a[i] + b[i]) / 2, $"dummy mix at sample {i}");
            var bytes = MemoryMarshal.AsBytes(mix.AsSpan());
            Require(PutAudioStreamData(stream, bytes, bytes.Length) && FlushAudioStream(stream) &&
                ResumeAudioStreamDevice(stream), "queue and play samples");
            Require(SpinWait.SpinUntil(() => GetAudioStreamQueued(stream) == 0, 3000), "drain dummy queue");
        }
        finally { DestroyAudioStream(stream); }
    }

    static void Pixels()
    {
        foreach (float scale in new[] { 1.5f, 2f })
        {
            var pixels = new Size((int)(640 * scale), (int)(480 * scale));
            Require(WindowCoordinates.Pointer(new(320, 240), new(640, 480), pixels, new(800, 450)) ==
                new PointF(400, 225), "HiDPI center");
            Require(WindowCoordinates.Pointer(new(79, 20), new(640, 480), pixels, new(800, 450)) == null, "letterbox");
        }
        byte[] font = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
        void Load(FrameDevice d)
        {
            d.RegisterImage("spot", 1, 1, [127, 80, 19, 255]);
            d.RegisterFont("Segoe UI", font);
        }
        var frame = Scenes.List(f =>
        {
            f.Sprite("spot", new(0, 0, 1, 1), new(15, 15, 20, 40));
            f.Text("한글 ABC", new(40, 10, 110, 60), "Segoe UI", 16, Color.White);
        });
        using var surface = new WindowSurface("Pixels", new(320, 200), true, Console.WriteLine, Load);
        Require(surface.Vsync, "VSync default");
        using var offscreen = new FrameDevice();
        Load(offscreen);
        var demo = new Demo(File.ReadAllText("templates/starter/data/level.json"));
        FramePixels Compare(CanvasExpansion? expand = null)
        {
            SyncWindow(surface.Handle);
            for (int i = 0; i < 200; i++)
            {
                PumpEvents();
                if (expand != null)
                {
                    if (!surface.TryFit(frame, expand, out _)) { Delay(8); continue; }
                    var size = frame.CanvasSize;
                    frame.Begin(size.Width, size.Height);
                    frame.Rectangle(new(0, 0, size.Width, size.Height), Color.LightBlue);
                    frame.End();
                }
                if (surface.Present(frame, true, out var displayed))
                {
                    Require(GetWindowSizeInPixels(surface.Handle, out int w, out int h), "drawable dimensions");
                    if (w == displayed!.Width && h == displayed.Height)
                    {
                        var expected = offscreen.Render(frame, w, h);
                        Require(expected.Rgba.AsSpan().SequenceEqual(displayed.Rgba), $"RGBA mismatch {w}x{h}");
                        return displayed;
                    }
                }
                Delay(8);
            }
            throw new InvalidDataException("No visible frame");
        }
        Compare();
        var original = frame;
        frame = new Frame2D();
        for (int i = 0; i < 30; ++i) demo.Step(new(true));
        DemoFrame.Draw(demo, frame);
        frame.End();
        Compare();
        frame = original;
        Require(SetWindowSize(surface.Handle, 421, 307), "resize");
        var odd = Compare();
        Require(odd.Width == 421 && odd.Height == 307, "odd dimensions");
        surface.Invalidate();
        Require(odd.Rgba.AsSpan().SequenceEqual(Compare().Rgba), "reloaded font and sprite");
        surface.ToggleFullscreen();
        Compare();
        Require((GetWindowFlags(surface.Handle) & WindowFlags.Fullscreen) != 0, "enter fullscreen");
        surface.ToggleFullscreen();
        Compare();
        Require((GetWindowFlags(surface.Handle) & WindowFlags.Fullscreen) == 0, "leave fullscreen");
        Require(MinimizeWindow(surface.Handle), "minimize");
        PumpEvents();
        Require(RestoreWindow(surface.Handle), "restore");
        Compare();
        var expansion = new CanvasExpansion(new(800, 450));
        frame = new Frame2D();
        foreach (bool full in new[] { true, false })
        {
            surface.ToggleFullscreen();
            var image = Compare(expansion);
            Require(((GetWindowFlags(surface.Handle) & WindowFlags.Fullscreen) != 0) == full, "expanded fullscreen");
            Require(frame.CanvasSize == expansion.Fit(new(image.Width, image.Height)).Canvas, "expanded layout");
            Require(image.Rgba[0] > 20 && image.Rgba[^4] > 20, "expanded corners");
        }
        var capped = Compare(new CanvasExpansion(new(800, 450), new Size(800, 450)));
        Require(capped.Rgba[0] == 6 && capped.Rgba[^4] == 6, "capped margins");
        AllocationCheck.Zero(() =>
        {
            var steady = new Frame2D();
            void Fit()
            {
                if (!surface.TryFit(steady, expansion, out _)) throw new Exception("No drawable size");
                steady.Begin(steady.CanvasSize.Width, steady.CanvasSize.Height);
                steady.End();
            }
            for (int i = 0; i < 100; ++i) Fit();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i) Fit();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }, Console.WriteLine);
        Console.WriteLine("Window RGBA, resize, recovery, fullscreen and restore matched render");
    }

    static void Memory()
    {
        var frame = Scenes.List(f => f.Rectangle(new(0, 0, 100, 60), Color.Blue));
        void Fonts(FrameDevice device) =>
            device.RegisterFont("Segoe UI", File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf"));
        using (var surface = new WindowSurface("Frames", new(96, 64), false, Console.WriteLine, Fonts))
        {
            var demo = new Demo(File.ReadAllText("templates/starter/data/level.json"));
            long Draw(int count, bool record = false)
            {
                long deadline = Environment.TickCount64 + 90000;
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < count; i++)
                {
                    while (PollEvent(out _)) { }
                    if (record)
                    {
                        DemoFrame.Draw(demo, frame);
                        frame.End();
                    }
                    if (!surface.Present(frame))
                    {
                        Require(Environment.TickCount64 < deadline, "no available swapchain image");
                        Delay(1);
                        i--;
                    }
                }
                return (GC.GetAllocatedBytesForCurrentThread() - start) / count;
            }
            Draw(100);
            var first = Draw(1800);
            var last = Draw(1800);
            Console.WriteLine($"3600 displayed frames, allocated bytes/frame {first}, {last}");
            Require(last <= first + 16, "allocation growth");
            Draw(100, true);
            first = Draw(1800, true);
            last = Draw(1800, true);
            Console.WriteLine($"3600 starter redraws, allocated bytes/frame {first}, {last}");
            Require(last <= first + 32, "starter allocation growth");
        }
        frame = Scenes.List(f => f.Rectangle(new(0, 0, 100, 60), Color.Blue));
        using var process = Process.GetCurrentProcess();
        var managed = new List<long>();
        var resident = new List<long>();
        for (int i = 1; i <= 50; ++i)
        {
            using (var surface = new WindowSurface("Lifetime", new(96, 64), false, Console.WriteLine))
            {
                PumpEvents();
                surface.Present(frame);
            }
            Require(WasInit(InitFlags.Video) == 0, "leaked video subsystem");
            if (i % 10 != 0) continue;
            managed.Add(GC.GetTotalMemory(true));
            process.Refresh();
            resident.Add(process.WorkingSet64);
        }
        Console.WriteLine($"10 through 50 opens, managed {string.Join(',', managed)}, resident {string.Join(',', resident)}");
        Require(managed[^1] - managed[0] < 1024 * 1024 && resident[^1] - resident[0] < 96L * 1024 * 1024, "window leak");
    }
}
