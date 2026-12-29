using System.Diagnostics;
using Engine.Cli;
using Starter;

// Run in a separate process. No other test should see the exhausted pool.
internal static class WorkerProbe
{
    public static void Run()
    {
        ThreadPool.GetMaxThreads(out _, out int io);
        ThreadPool.GetMinThreads(out _, out int minIo);
        if (!ThreadPool.SetMinThreads(1, minIo) || !ThreadPool.SetMaxThreads(1, io))
            throw new Exception("Could not limit worker pool");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string scene = Path.Combine(dir.FullName, "scene.json");
            var json = File.ReadAllText("templates/starter/data/level.json");
            File.WriteAllText(scene, json);
            var watch = new SceneWatch<Demo, Input>(scene, 0, (text, _) => new(text), Console.Error, out _);
            Blocked("edit", () =>
            {
                File.WriteAllText(scene, json.Replace("\"goal\": 120", "\"goal\": 83"));
                bool applied = false;
                long clock = 0;
                while (!applied)
                {
                    watch.Pump(clock += 150, (game, _) => applied = game.Goal == 83);
                    Thread.Sleep(1);
                }
                var again = new SceneWatch<Demo, Input>(scene, 0, (text, _) => new(text), Console.Error, out var game);
                if (game.Goal != 83) throw new Exception("Initial read");
                GC.KeepAlive(again);
            });

            var names = Enumerable.Range(0, 16).Select(i => $"song{i}").ToArray();
            var tracks = names.ToDictionary(n => n, n =>
            {
                var path = Path.Combine(dir.FullName, n + ".wav");
                File.Copy("samples/Relay/data/pickup.wav", path);
                return new SoundAsset(AudioFile.Open(path, true), 1, true, 0, 48000);
            });
            void Closed(string name)
            {
                using var file = File.Open(tracks[name].Source.Path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            var stream = new MusicStream(tracks[names[0]], true);
            try
            {
                WaitFull(stream);
                Blocked("refill", () =>
                {
                    // Same PCM in a separate file so the reference cannot keep the tested file open.
                    using var reference = new MusicStream(tracks[names[1]], false);
                    for (int block = 0; block < 20; block++)
                    {
                        for (int i = 0; i < 2048; i++)
                        {
                            if (!stream.Next(out float l, out float r) || !reference.Next(out float x, out float y)
                                || l != x || r != y) throw new Exception("PCM mismatch or underrun");
                        }
                        WaitFull(stream);
                    }
                    stream.Dispose();
                    stream.Completion.GetAwaiter().GetResult();
                    Closed(names[0]);
                });
            }
            finally { stream.Dispose(); stream.Completion.GetAwaiter().GetResult(); }

            Blocked("switch", () =>
            {
                using (var mixer = new SoundMixer(new SoundAssets([], tracks), true))
                {
                    var buffer = new float[512];
                    for (int i = 0; i < names.Length; i++)
                    {
                        mixer.SetMusic(names[i]);
                        if (i >= 8) Closed(names[i - 8]);
                        mixer.Mix(buffer);
                    }
                    if (mixer.Underrun) throw new Exception("Underrun");
                }
                foreach (var name in names) Closed(name);
            });
            if (failures != 0) throw new Exception($"{failures} blocked-pool checks failed");
        }
        finally { dir.Delete(true); }
    }

    private static int failures;

    private static void WaitFull(MusicStream stream)
    {
        if (!SpinWait.SpinUntil(() => stream.BufferedFrames == 16384, 3000))
            throw new Exception("Producer did not fill the ring");
    }

    private static void Blocked(string name, Action check)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocker = Task.Run(() => { entered.Set(); release.Wait(); });
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        var timer = Stopwatch.StartNew();
        try
        {
            if (!entered.Wait(5000)) throw new Exception("Worker did not start");
            ThreadPool.GetAvailableThreads(out int available, out _);
            if (available != 0) throw new Exception("Pool is not exhausted");
            worker.Start();
            if (!worker.Join(10000) || failure != null)
            {
                failures++;
                Console.Error.WriteLine($"{name}: {failure?.Message ?? "timed out"}");
            }
            else Console.WriteLine($"{name} passed in {timer.ElapsedMilliseconds} ms");
        }
        finally
        {
            release.Set();
            blocker.GetAwaiter().GetResult();
            if (worker.IsAlive && !worker.Join(10000)) throw new Exception("Worker did not exit");
        }
    }
}
