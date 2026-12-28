# Timers, state transitions and tweens

## Try a patrolling guard

From the repository root, generate a starter.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name PatrolDemo --out ../PatrolDemo
cd ../PatrolDemo
```

Remove the generated `Program.Windows.cs`. Replace or add the files below. The entry point uses SDL on both platforms. Keep the generated project and libraries. Hold **P** to pause, tap **H** to hit the guard or **N** to change rooms, **R** to restart and **Escape** to close.

### `Program.cs`
```csharp
using System.Drawing;
using System.Numerics;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using static Engine.Core.StateRule;

internal readonly record struct Buttons(bool Pause = false, bool Hit = false, bool Next = false);

internal sealed class Guard
{
    public required StateValue Mode;
    public required TickTimer Cooldown;
    public required Tween<Vector2> Platform { get; init; }
    [SceneReference] public required string Next { get; init; }
    public string Why = "start";
}

internal sealed class Patrol : Simulation<Buttons>
{
    private static readonly StateRules Rules = new("Patrol",
        On("Patrol", "ready", "Prepare"), After("Prepare", 6, "Attack"),
        After("Attack", 4, "Rest"), After("Rest", 8, "Patrol"),
        Any("hit", "Hit"), After("Hit", 5, "Patrol"));

    public Guard Enemy => World.Find("guard").Get<Guard>();
    public GameClock Clock => World.GetResource<GameClock>();

    public static void Register(ComponentRegistry registry)
    {
        registry.Register<Guard>("demo.guard");
        registry.RegisterResource<GameClock>("demo.clock");
    }

    public Patrol(string scene) : base(60)
    {
        Register(Components);
        LoadScene(scene);
    }

    protected override void Update(Buttons input)
    {
        var guard = Enemy;
        var clock = Clock;
        clock.ScalePercent = input.Pause ? 0 : 100;
        if (clock.Advance() == 0)
        {
            guard.Why = "paused";
            return;
        }
        long now = clock.Tick;
        string? signal = input.Hit ? "hit" :
            guard.Mode.Current == "Patrol" && guard.Cooldown.JustFinished(now) ? "ready" : null;
        var change = Rules.Step(ref guard.Mode, now, signal);
        if (change.Changed && change.To == "Patrol") guard.Cooldown.Restart(now);
        guard.Why = change.Reason switch
        {
            TransitionReason.Signal => signal!,
            TransitionReason.Elapsed => "elapsed",
            TransitionReason.TooEarly => "tooEarly",
            _ => "cooldown"
        };
        if (input.Next) RequestScene(guard.Next);
    }
}

internal static class Program
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly InputProfile<Buttons> Controls = new(Path.Combine(Data, "input.json"),
        ["pause", "hit", "next", "restart", "close"], [],
        s => new(s.Down("pause"), s.Pressed("hit"), s.Pressed("next")));

    private static void Draw(Patrol game, Frame2D frame, double fraction)
    {
        var enemy = game.Enemy;
        var time = game.Clock.DrawTime(fraction);
        var p = enemy.Platform.At(time.Tick, time.Fraction);
        frame.Begin(800, 450);
        frame.Rectangle(new(0, 0, 800, 450), Color.MidnightBlue);
        frame.Rectangle(new(p.X, p.Y, 160, 14), Color.LightSeaGreen);
        var color = enemy.Mode.Current == "Attack" ? Color.OrangeRed : Color.Gold;
        frame.Rectangle(new(p.X + 60, p.Y - 48, 40, 48), color);
        frame.Text($"{game.Scene}   {enemy.Mode.Current}   {enemy.Why}",
            new(0, 50, 800, 60), "Segoe UI", 28, Color.White);
    }

    private static void Still(Patrol game, Frame2D frame) => Draw(game, frame, 0);

    private static PlaySession<Patrol, Buttons> Session(Patrol game, Recording<Buttons>? tape, Action<string> play)
    {
        void Step(ControlState actions, Buttons input)
        {
            tape?.Append(input);
            game.Step(input);
        }
        void Restart()
        {
            game.RestartScenes();
            tape?.Clear();
        }
        return new(() => game, Step, Restart, Still)
        {
            Replace = (next, inputs) => (game, tape) = (next, inputs),
            DrawBetweenTicks = (frame, fraction) => Draw(game, frame, fraction)
        };
    }

    [STAThread]
    public static int Main(string[] args) => new GameCli<Patrol, Buttons>
    {
        DefaultScene = Path.Combine(Data, "list.json"),
        Controls = Controls,
        RegisterComponents = Patrol.Register,
        Load = file => new Patrol(File.ReadAllText(file)),
        LoadSceneText = (json, _) => new Patrol(json),
        Inspect = (game, id) => new { game.Enemy.Mode, game.Enemy.Why, game.Clock.Tick },
        DrawFrame = Still,
        Render = Engine.Gpu.Offscreen.Command(),
        Window = SdlWindow.Command<Patrol, Buttons>("Patrol", new(800, 450), Controls, Session),
    }.RunApp(args);
}
```

### `data/input.json`
```json
{
  "format": 1, "axes": {},
  "buttons": { "pause": ["P"], "hit": ["H"], "next": ["N"], "restart": ["R"], "close": ["Escape"] }
}
```

### `data/list.json`
```json
{"format":1,"start":"yard","scenes":{"yard":"yard.json","hall":"hall.json"}}
```

### `data/yard.json`
```json
{
  "format": 1, "resources": { "demo.clock": {} },
  "entities": [{ "id": "guard", "components": { "demo.guard": {
    "mode": { "current": "Patrol" }, "next": "hall",
    "cooldown": { "startTick": 0, "duration": 12 },
    "platform": { "from": {"x":100,"y":280}, "to": {"x":540,"y":240},
                  "startTick": 0, "duration": 60, "curve": "quadInOut", "loop": "pingPong" }
  } } }]
}
```

### `data/hall.json`
```json
{
  "format": 1, "resources": { "demo.clock": {} },
  "entities": [{ "id": "guard", "components": { "demo.guard": {
    "mode": { "current": "Patrol" }, "next": "yard",
    "cooldown": { "startTick": 0, "duration": 8 },
    "platform": { "from": {"x":320,"y":320}, "to": {"x":320,"y":180},
                  "startTick": 0, "duration": 30, "curve": "bounceOut", "loop": "pingPong" }
  } } }]
}
```

### `data/round.json`
```json
[
  {"ticks":14,"input":{}},
  {"ticks":3,"input":{"pause":true}},
  {"ticks":8,"input":{}},
  {"ticks":1,"input":{"hit":true}},
  {"ticks":5,"input":{}},
  {"ticks":1,"input":{"next":true}},
  {"ticks":24,"input":{}}
]
```

## Find the first attack without a window

Run from PatrolDemo. Use fresh output names. The explicit target puts the assembly in the same directory on both OSes.

```sh
dotnet build -c Release -p:EngineHeadless=true
dotnet bin/Release/net10.0/PatrolDemo.dll describe
dotnet bin/Release/net10.0/PatrolDemo.dll validate --replay data/round.json
dotnet bin/Release/net10.0/PatrolDemo.dll trace --replay data/round.json --entity guard --fields demo.guard.mode.current,demo.guard.why,demo.clock.tick --out guard.jsonl
dotnet bin/Release/net10.0/PatrolDemo.dll inspect --replay data/round.json --ticks 20 --entity guard
dotnet bin/Release/net10.0/PatrolDemo.dll trace --replay data/round.json --out full.jsonl
dotnet bin/Release/net10.0/PatrolDemo.dll diff --before full.jsonl --replay data/round.json
dotnet bin/Release/net10.0/PatrolDemo.dll play --scene data/list.json --watch true --record live.json
dotnet bin/Release/net10.0/PatrolDemo.dll run --scene data/list.json --replay live.json
dotnet bin/Release/net10.0/PatrolDemo.dll snapshot --scene data/list.json --replay live.json
dotnet bin/Release/net10.0/PatrolDemo.dll render --scene data/list.json --replay live.json --size 800x450 --out guard.png
```

Find the first `"current":"Attack"` in `guard.jsonl`. Read the frame's outer `tick` (21) and compare it with the preceding `inspect` result. The guard entered Prepare at game tick 12. Six game ticks later, the attack begins. The pause consumed three input ticks.

| Input tick | Game clock | Guard | Why |
|---|---|---|---|
| 11 | 11 | Patrol | cooldown |
| 12 | 12 | Prepare | ready |
| 15–17 | 14 | Prepare | paused |
| 20 | 17 | Prepare | tooEarly |
| 21 | 18 | Attack | elapsed |
| 25 | 22 | Rest | elapsed |
| 26 | 23 | Hit | hit |
| 32 | 0 | Patrol in hall | start |

Every room loads its own clock. The second attack starts at input tick 46. The `diff` command checks all 57 frames including tick zero. With the window open in the yard, change the cooldown duration from 12 to 6 in `data/yard.json`. The engine replays the current inputs. Keep the edited files for the recorded replay. See [live editing](scene-watch.md).

## Choosing a clock

All times are nonnegative ticks. Pass `Simulation.Tick` for unscaled time (inside Update this counts previously completed updates). For scaled time, register `GameClock` as a resource. Retrieve it from the current world again after restore or scene replacement. Call `Advance()` exactly once per input. `ScalePercent` accepts 0 through 1000. Zero pauses the game clock. `Freeze(n)` holds it for the next n inputs and keeps the longer of overlapping holds. Unscaled time continues. The fractional hundredths and remaining hold are saved.

The example runs at 0% or 100%. For faster rates run one gameplay step for each tick from `clock.Tick - steps + 1` through `clock.Tick`, where `steps` is the return value of `Advance()`. Deliver a pressed signal once. Decide whether to buffer it on a zero-step input. Put any buffer in registered state.

Pass the input-frame fraction (0 through 1) to `clock.DrawTime(fraction)`. Use both parts of its result in `At`. At 30% speed with a saved remainder of 90 hundredths, halfway through the frame the game is one tick and 0.05 ahead of `clock.Tick`. At 250% the sample can cross several tick boundaries. A pause or freeze holds the saved fractional position. Drawing never advances the simulation.

`DrawTime(1)` predicts `DrawTime(0)` after the next `Advance()` at the current speed. Changing the speed or starting a freeze before that step can shift the actual sample forward or back relative to the prediction. For exact replay comparisons use frame fraction 0, as `render` does in this example. This still includes the saved remainder.

## Using the values in your own components

Register only the containing component or resource. Pass monotonically increasing or equal ticks from the same clock.

Timer writes require a writable variable. If the compiler reports CS0206 or CS1510 on `Start`, `Restart`, `Pause`, `Resume`, `Consume` or `JustFinished`, use a public field as in `Guard`. For a struct component, access it by `ref` in `World.ForEach`. `Entity.Get<T>()` returns a copy of a struct. If you need a property, write the modified value back on every call, including when checking for completion.

```csharp
var timer = foe.Cooldown;
bool ready = timer.JustFinished(now);
foe.Cooldown = timer;
```

- **TickTimer** in `Engine.Core` starts as `default` with `Started == false`. Call `Start(now, duration, repeat: true)` for a repeating timer. Omit the last argument for one shot. Positive lengths end first at `now + duration`. For a one-shot, `IsFinished` stays true and `Progress` stays at 1. For a loop, `Remaining` and `Progress` wrap at each boundary and `IsFinished` stays false. `Consume(now)` returns all newly completed periods, even after a jump. `JustFinished(now)` consumes that same count as a boolean. `Pause` and `Resume` preserve the phase. `Restart(now)` clears pauses and consumed periods. Convert once with `TickTimer.FromSeconds(0.025m, 60)` (2 ticks). Nearest tick wins and half ticks round up. Very short intervals can round to zero, which `Start` rejects.
- **StateRules** in `Engine.Core` holds the shared table. `Start(now)` creates a `StateValue`. Names are case sensitive. `Step` checks both saved names and takes at most one transition. `On("Guard", "hit", "Guard")` overrides `Any("hit", "Hurt")` and restarts Guard. Use `Ignore("Guard", "hit")` to stay in Guard without restarting it. This returns `Ignored` with `Changed == false`. A matching signal, including an ignored one, takes priority over a due `After` for that call. An unmatched signal still allows a due timeout. A miss returns `NoRule` for an unknown signal or no rule, or `TooEarly` while waiting without a signal. `End("Dead")` declares an absorbing state that receives no global signals. Every other state needs a way to reach a different state after local overrides. A single state must be an explicit `End`. Duplicate local signals in one state or duplicate globals are errors regardless of order. A default state or transition stores empty names. Initialize the state with `Start` before stepping. Use `Changed`, `From` and `To` for exit and entry actions, even if both names are equal. Store the result you need to query, such as the guard's reason.
- **Tween<T>** in `Engine.Rendering` accepts finite `float`, `Vector2`, `Vector3` and `Rgba` values. Pass a positive duration for motion. An all-default tween can be saved and restored. Check `Started` before sampling it. `At` and `Retarget` require an initialized tween. Assign `motion = motion.Retarget(now, target, duration)` to continue from the current value with the same curve and loop. `At(now, fraction)` accepts a fraction from 0 through 1 and never mutates the world. Once holds the end value, Repeat wraps to the start, and PingPong runs the curve backwards on odd legs. BackOut can overshoot. Color channels (including alpha) round to the nearest byte with halves up and clamp to the byte range. `Rgba` converts to and from `System.Drawing.Color`. The scene schema lists the nine curve names under `platform.curve`.
