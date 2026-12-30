using System.Text.Json;
using static SDL3.SDL;

static class Bridge
{
    static void Main(string[] args)
    {
        if (!args.Contains("--trial"))
        {
            Window();
            return;
        }
        using var requests = JsonDocument.Parse(File.ReadAllBytes("requests.json"));
        foreach (var request in requests.RootElement.EnumerateArray())
        {
            var game = new Game();
            game.Start(request.GetProperty("start"));
            foreach (var input in request.GetProperty("steps").EnumerateArray())
                Console.WriteLine("@frame " + JsonSerializer.Serialize(game.Step(input)));
        }
    }

    static void Window()
    {
        if (!InitSubSystem(InitFlags.Video)) throw new Exception(GetError());
        nint window = CreateWindow("Game", 960, 600, WindowFlags.Resizable);
        nint canvas = CreateRenderer(window, (string?)null);
        if (canvas == 0) throw new Exception(GetError());
        try
        {
            Game game = new();
            game.Start(JsonSerializer.SerializeToElement(new { }));
            HashSet<Keycode> keys = [];
            long tick = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                while (PollEvent(out var e))
                {
                    switch ((EventType)e.Type)
                    {
                        case EventType.Quit:
                        case EventType.WindowCloseRequested: return;
                        case EventType.WindowFocusLost: keys.Clear(); break;
                        case EventType.KeyDown: keys.Add(e.Key.Key); break;
                        case EventType.KeyUp: keys.Remove(e.Key.Key); break;
                    }
                }
                if (keys.Contains(Keycode.Escape)) return;
                if (watch.Elapsed.TotalSeconds * 30 < tick) { Thread.Sleep(1); continue; }
                var state = game.Step(JsonSerializer.SerializeToElement(game.Controls(keys, ++tick)));
                SetRenderDrawColor(canvas, 15, 28, 48, 255);
                RenderClear(canvas);
                game.Draw(canvas, JsonSerializer.SerializeToElement(state));
                RenderPresent(canvas);
            }
        }
        finally
        {
            DestroyRenderer(canvas);
            DestroyWindow(window);
            QuitSubSystem(InitFlags.Video);
        }
    }
}
