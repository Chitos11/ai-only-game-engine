# Save progress and replay a return

In this 10 Hz counter, hold D to earn one point per tick. Leave the window or close it to earn one point per whole second away, up to eight hours per return. A recording includes the initial score, elapsed seconds and save warnings. You can replay it in another process without the save file.

Generate a fresh project with `dotnet engine.dll new --template starter --name Savings --out Savings`. In Savings remove `Program.Windows.cs`, keep the generated controls, fonts and libraries, and replace these two files in UTF-8.

### `Program.cs`
```csharp
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

readonly record struct Keys(bool Right, long? Load = null, long Away = 0,
    bool Rescued = false, bool? Warning = null);
sealed record Save(long Points, long Settled);
sealed record Old(long Points);

sealed class Progress
{
    public long Points { get; set; }
    public bool Warning { get; set; }
    public bool Rescued { get; set; }
}

sealed class Counter : Simulation<Keys>
{
    public const long Limit = 1_000_000_000_000;
    public Progress Score => World.GetResource<Progress>();
    public static void Register(ComponentRegistry registry) => registry.RegisterResource<Progress>("counter.progress");

    public Counter(string file) : base(10)
    {
        Register(Components);
        LoadScene(File.ReadAllText(file));
    }

    protected override void Update(Keys input)
    {
        var score = Score;
        if (Tick == 0)
        {
            score.Points = input.Load ?? 0;
            score.Rescued = input.Rescued;
        }
        score.Points = Math.Min(Limit, score.Points + Math.Clamp(input.Away, 0, 28800) + (input.Right ? 1 : 0));
        if (input.Warning is bool failed) score.Warning = failed;
    }
}

static class Program
{
    static readonly Size Canvas = new(800, 450);
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static Keys Read(string path, SaveSlot<Save> slot, long now)
    {
        try
        {
            Save data;
            try { data = slot.Read(); }
            catch (FileNotFoundException) { return default; }
            catch (DirectoryNotFoundException) { return default; }
            catch (InvalidDataException)
            {
                // Version 1 had no timestamp. Start its clock now.
                data = new(new SaveSlot<Old>(path, 1).Read().Points, now);
            }
            if (data.Points is < 0 or > Counter.Limit || data.Settled is < 0 or > 253402300799999L)
                throw new InvalidDataException("Invalid counter values.");
            return new(false, data.Points, Math.Max(0, now - data.Settled) / 1000);
        }
        catch (InvalidDataException)
        {
            File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            return new(false, Rescued: true);
        }
    }

    static PlaySession<Counter, Keys> Start(Counter game, Recording<Keys>? tape, Action<string> sound)
    {
        string home = Environment.GetEnvironmentVariable("COUNTER_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Counter");
        string path = Path.Combine(home, "save.json");
        var slot = new SaveSlot<Save>(path, 2);
        long settled = Now();
        Keys pending;
        try { pending = Read(path, slot, settled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Cannot read or preserve save.json. Check access and try again.", ex);
        }

        bool failed = false;
        void Write(bool final)
        {
            if (game.Tick == 0) return;
            try
            {
                slot.Write(new(game.Score.Points, settled));
                failed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed = true;
                if (final) throw new IOException("Cannot save progress on exit.", ex);
            }
        }

        void Step(ControlState controls, Keys input)
        {
            settled = Now();
            input = pending with { Right = input.Right, Warning = failed == game.Score.Warning ? null : failed };
            pending = default;
            tape?.Append(input);
            game.Step(input);
            if ((game.Tick - 1) % (failed ? 10 : 150) == 0) Write(false);
        }

        return new(() => game, Step, () => { }, Draw)
        {
            Resumed = (elapsed, reason) =>
                pending = pending with { Away = pending.Away + elapsed.Ticks / TimeSpan.TicksPerSecond },
            Closed = () => Write(true)
        };
    }

    static void Draw(Counter game, Frame2D frame)
    {
        frame.Begin(Canvas.Width, Canvas.Height);
        var score = game.Score;
        frame.Text($"Points {score.Points}   Hold D to earn more", new(0, 80, 800, 60), "Segoe UI", 24, Color.White);
        if (score.Warning)
            frame.Text("Save failed. Retrying...", new(0, 160, 800, 60), "Segoe UI", 22, Color.Orange);
        if (score.Rescued)
            frame.Text("Unrecognized save moved to a backup.", new(0, 240, 800, 60), "Segoe UI", 22, Color.White);
    }

    [STAThread]
    static int Main(string[] args)
    {
        var controls = new InputProfile<Keys>(Data("input"), ["right", "restart", "close"], [],
            state => new(state.Down("right")));
        return new GameCli<Counter, Keys>
        {
            DefaultScene = Data("level"), Load = file => new Counter(file),
            RegisterComponents = Counter.Register, Inspect = (game, _) => game.Score,
            Controls = controls, DrawFrame = Draw, Render = Offscreen.Command(),
            Window = SdlWindow.Command<Counter, Keys>("Counter", Canvas, controls, Start)
        }.RunApp(args);
    }
}
```

### `data/level.json`
```json
{"format":1,"resources":{"counter.progress":{}},"entities":[]}
```

## Play twice and compare the second recording

Run these commands from Savings. Hold D for a few seconds, then press Escape. Wait a few seconds before the second launch. The counter should include both your previous points and time away. Press Escape again.

```sh
dotnet run -c Release -p:EngineHeadless=true -- play --record first.json
dotnet run -c Release -p:EngineHeadless=true -- play --record second.json
dotnet run -c Release -p:EngineHeadless=true -- snapshot --replay second.json
```

Compare the second window's `tick` and `hash` with the snapshot. The replay starts from the original scene. Only the SDL session reads the slot and UTC time. Before the first `Step`, it puts both values into the same input that it appends to the recording. Later returns and changes to the warning go through that same path. The simulation owns the reward limit. This example leaves restart unbound in the session so pressing R preserves the current score.

## When the window returns

Both callbacks are optional on SDL `PlaySession`. The engine never adds a reward or advances the world for time away. Put any effect into the next recorded input to reproduce it on another machine.

- `Resumed(TimeSpan elapsed, ResumeReason reason)` runs once immediately before the next live `Step`. Losing focus or minimizing starts an `Inactive` interval. It starts with the first loss and ends when the window is both restored and focused. Closing while away gives no return.
- An active frame lasting at least five seconds produces `Stalled`. A long frame and system sleep look the same. The duration already excludes the 0.25 seconds reserved for normal catch-up. Live timing uses UTC because some platforms pause `Stopwatch` during sleep. A backwards change gives zero elapsed time. Moving the clock forward can increase rewards. Reloading and replaying edits in `--watch` do not count as stalls.
- In [a drive script](drive.md), consecutive inactive steps contribute their combined `ticks` divided by the game's tick rate. They consume no simulation ticks, take no real-time wait and never cause `Stalled`. The 100,000-tick script limit includes active and inactive ticks. At 10 Hz you can simulate over 2 hours 46 minutes away.
- `Closed()` runs once on normal exit after the last step, including the window close button, the mapped close action, the end of a drive and a handled termination signal. The last `expect` runs first. An exception in `Step` or a failed expectation skips the callback. An exception in `Closed` produces a JSON error and nonzero exit. With `--record`, check `recordingSaved` and replay the tape. A hard kill or power loss cannot run cleanup.

To try a return without waiting, save this as `pause.json` and run `dotnet run -c Release -p:EngineHeadless=true -- play --drive pause.json --record pause-tape.json` with a fresh `COUNTER_HOME`. Ten inactive ticks earn one point and only two live ticks run.

```json
{"format":1,"steps":[
  {"ticks":1},
  {"focus":false,"ticks":7,"tick":1},
  {"ticks":3,"tick":1},
  {"focus":true,"ticks":1,"tick":2,"expect":{"points":1}}
]}
```

## Keep the last usable save

`SaveSlot<Save>(path, 2)` stores a JSON object with `version` and `data` in the user's local application data directory under `Counter/save.json`. Set `COUNTER_HOME` to an empty directory to isolate experiments. `Read()` checks the version and deserializes the payload. `Write(data)` writes to a temporary sibling before replacing the slot.

**Read the slot before deciding to start fresh.** `Exists` can return `false` when the parent directory is inaccessible or when the slot name points to a directory. Starting a new game then could overwrite the original once access returns. Only `FileNotFoundException` and `DirectoryNotFoundException` from the initial read mean there is no prior save to load.

Try `{"version":1,"data":{"points":42}}` as `save.json`. The old reader migrates the points and gives no credit for unknown time. The first successful write uses version 2. For invalid data or an unknown version, including a newer save, the example moves the original bytes to a unique `.bak` file before starting fresh. A locked file, an I/O failure while reading or a failed backup stops play with a diagnostic. Close the other process or restore access and try again. The session never overwrites a file it could not read.

The first step saves immediately, then the game saves every 150 ticks. On failure it keeps running and retries every ten ticks. The warning appears or clears on the input after a write result changes. Closing makes a final attempt with the time of the last live input. This keeps the time spent minimized just before exit available on the next launch.
