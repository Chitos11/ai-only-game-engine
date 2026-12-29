# Replayable particles

Use a saved event to draw a burst or a continuous emitter at any game time. The game does not simulate or serialize individual pieces. Collisions, damage and other gameplay still belong to entities.

For a moving camera, pass the absolute canvas position `emitter.Position - camera` to `Draw`. See the [working camera example](drive.md#replay-settings-across-a-restart).

## A runner with a torch

Generate a starter from the repository root.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name Sparks --out ../Sparks
cd ../Sparks
```

Remove the generated Windows entry point `Program.Windows.cs` in this new project. Keep the starter's libraries. Replace or add the four files below. The runner moves automatically, with a burst on tick 4. Press **H** for more hits, **S** to stop the flame, **P** to pause while held, **R** to restart and **Escape** to close.

### `Program.cs`
```csharp
using System.Drawing;
using System.Numerics;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

internal readonly record struct Keys(bool Hit = false, bool Stop = false, bool Pause = false);

internal sealed class Runner
{
    [AssetReference("particle")] public required string Impact { get; init; }
    [AssetReference("particle")] public required string Flame { get; init; }
    [AssetReference("particle")] public required string Dust { get; init; }
    public ParticleList Hits { get; init; } = new(21);
    public ParticleEmitter Torch;
}

internal sealed class Run : Simulation<Keys>
{
    public GameClock Clock => World.GetResource<GameClock>();
    public ParticleList Trail => World.GetResource<ParticleList>();
    public Runner Hero => World.Find("runner").Get<Runner>();
    public static Vector2 Feet(long tick) => new(100 + tick % 140 * 4, 320);

    public static void Register(ComponentRegistry registry)
    {
        registry.Register<Runner>("demo.runner");
        registry.RegisterResource<GameClock>("demo.clock");
        registry.RegisterResource<ParticleList>("demo.trail", runtimeOnly: true);
    }

    public readonly string Source;
    public Run(string scene) : base(60)
    {
        Source = scene;
        Register(Components);
        LoadScene(scene);
        World.AddResource(new ParticleList(8));
        if (Hero.Torch.Name == null) Hero.Torch = new(Hero.Flame, Clock.Tick, default, -90, 57);
    }

    protected override void Update(Keys input)
    {
        Clock.ScalePercent = input.Pause ? 0 : 100;
        if (Clock.Advance() == 0) return;
        long now = Clock.Tick;
        var hero = Hero;
        if (now == 4 || input.Hit)
            hero.Hits.TryAddBurst(new(hero.Impact, now, Feet(now) + new Vector2(78, -45), 0, (uint)now),
                retainTicks: 21);
        if (input.Stop) hero.Torch.Stop(now);
        if (now % 3 == 0)
            Trail.TryAddBurst(new(hero.Dust, now, Feet(now), 180, (uint)now), retainTicks: 24);
    }
}

internal static class Program
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");
    internal static readonly ParticleProfile Effects = new(Path.Combine(Data, "particles.json"));
    private static readonly Particle[] Scratch = new Particle[ParticleEffect.Limit];
    private static readonly InputProfile<Keys> Controls = new(Path.Combine(Data, "input.json"),
        ["hit", "stop", "pause", "restart", "close"], [],
        s => new(s.Pressed("hit"), s.Pressed("stop"), s.Down("pause")));

    internal static void Draw(Run game, Frame2D frame, double fraction)
    {
        var effects = Effects.Load();
        var clock = game.Clock;
        var feet = Run.Feet(clock.Tick);
        var torch = feet + new Vector2(22, -76);
        frame.Begin(800, 450);
        frame.Rectangle(new(0, 0, 800, 450), Color.MidnightBlue);
        frame.Rectangle(new(0, 321, 800, 129), Color.DarkSlateBlue);
        var trail = game.Trail;
        for (int i = 0; i < trail.Count; i++)
            effects.Draw(frame, trail[i], clock, fraction, game.TickRate, Scratch);
        frame.Rectangle(new(feet.X - 14, feet.Y - 52, 28, 52), Color.Teal);
        frame.Rectangle(new(torch.X - 3, torch.Y, 6, 45), Color.SandyBrown);
        effects.Draw(frame, game.Hero.Torch, clock, fraction, game.TickRate, Scratch, torch);
        var hits = game.Hero.Hits;
        for (int i = 0; i < hits.Count; i++)
            effects.Draw(frame, hits[i], clock, fraction, game.TickRate, Scratch);
    }

    private static void Still(Run game, Frame2D frame) => Draw(game, frame, 0);

    private static PlaySession<Run, Keys> Session(Run game, Recording<Keys>? tape, Action<string> play)
    {
        void Step(ControlState actions, Keys input)
        {
            tape?.Append(input);
            game.Step(input);
        }
        void Restart()
        {
            game = new Run(game.Source);
            tape?.Clear();
        }
        return new(() => game, Step, Restart, Still)
        {
            Replace = (next, inputs) => (game, tape) = (next, inputs),
            DrawBetweenTicks = (frame, fraction) => Draw(game, frame, fraction)
        };
    }

    [STAThread]
    public static int Main(string[] args) => new GameCli<Run, Keys>
    {
        DefaultScene = Path.Combine(Data, "level.json"),
        Controls = Controls,
        Particles = Effects,
        RegisterComponents = Run.Register,
        Load = file => new Run(File.ReadAllText(file)),
        LoadSceneText = (json, _) => new Run(json),
        Inspect = (game, id) => new { game.Clock.Tick, game.Trail.Count },
        DrawFrame = Still,
        Render = Offscreen.Command(),
        Window = SdlWindow.Command<Run, Keys>("Sparks", new(800, 450), Controls, Session),
    }.RunApp(args);
}
```

### `data/input.json`
```json
{
  "format": 1, "axes": {},
  "buttons": {"hit":["H"],"stop":["S"],"pause":["P"],"restart":["R"],"close":["Escape"]}
}
```

### `data/level.json`
```json
{
  "format": 1, "resources": {"demo.clock": {}},
  "entities": [{"id":"runner", "components":{"demo.runner":{
    "impact":"hit", "flame":"torch", "dust":"dust"
  }}}]
}
```

### `data/particles.json`
```json
{
  "format": 1,
  "effects": {
    "hit": {
      "count": 24, "life": 21, "angle": [0,360], "speed": [2,8],
      "gravity": 0.22, "drag": 0.035, "rotation": [0,90], "spin": [-12,12],
      "startSize": [6,12], "endSize": 1, "sizeCurve": "quadIn",
      "startColor": "#ffe680ff", "endColor": "#ff604000"
    },
    "torch": {
      "count": 3, "interval": 2, "life": [12,20],
      "shape": "circle", "radius": 6, "angle": [-22,22], "speed": [1,3],
      "solid": "ellipse", "startSize": 14, "endSize": 2,
      "startColor": "#ffae30ff", "endColor": "#f0302000", "colorCurve": "quadIn"
    },
    "dust": {
      "count": 4, "life": 24, "shape": "box", "width": 12, "height": 4,
      "speed": [0.5,1.5], "angle": [15,65], "drag": 0.02,
      "solid": "ellipse", "startSize": 4, "endSize": 14,
      "startColor": "#cdbe99aa", "endColor": "#cdbe9900"
    }
  }
}
```

## Check an edit without a window

Build once. Run these inside the new project. Use the portable target on both systems.

```sh
dotnet build -c Release -p:EngineHeadless=true
dotnet bin/Release/net10.0/Sparks.dll validate --data data
dotnet bin/Release/net10.0/Sparks.dll assets --data data --kind particle --name torch
dotnet bin/Release/net10.0/Sparks.dll particles --data data --name torch
dotnet bin/Release/net10.0/Sparks.dll frame --data data --ticks 14 --name hit --limit 3 --detail true
dotnet bin/Release/net10.0/Sparks.dll frame --data data --ticks 14 --groups true
dotnet bin/Release/net10.0/Sparks.dll render --data data --ticks 14 --out before.png
```

Change `#ffe680ff` to `#30ff80ff` in `data/particles.json`, save and run the last command with `--out after.png`. The impact changes color. Its 24 centers stay put. Pass `--from 3 --limit 3` for the next three pieces. Compare ticks 3, 4, 24 and 25 for the first burst. A replay can supply inputs at any of those ticks. To edit in the window, use the same data directory and specify the scene explicitly.

```sh
dotnet bin/Release/net10.0/Sparks.dll play --scene data/level.json --data data --watch true --record round.json
```

Edits to the particle and image manifests are validated together. A bad edit reports the file and JSON path and keeps the previous drawing data. A successful art edit keeps the world, input buffer and recording. Replaying a recording uses the current artwork. Keep a copy of the data alongside the recording if you need the original pixels.

## File reference

Use `format` 1 and an `effects` object. Keys are nonblank, case-sensitive names without a slash. Unknown or duplicate fields are errors. Positions are logical pixels, positive Y points down, and time uses game ticks. Fields marked **range** accept a single number or an ordered pair `[min,max]`. Each piece receives independent samples. Life uses inclusive integer endpoints.

| Fields | Values and defaults |
| --- | --- |
| `count`, `life` | Required. 1–4096 pieces per birth and 1–1,000,000 ticks of life (**range**). |
| `interval` | Omit for a single burst. An integer 1–1,000,000 starts a new generation every N ticks. The peak upper bound is count times the maximum life divided by N rounded up. At most 4096 per emitter. |
| `shape` | `point` by default. `circle` requires `radius` and samples a filled disk. `box` requires `width` and `height`. Dimensions are 1–100,000. All shapes are centered. |
| `angle`, `rotation`, `spin` | **Range**, −36,000 to 36,000, default 0. Clockwise degrees from right. Angle adds to the event direction. Rotation is an independent initial orientation and spin is degrees per tick. |
| `speed`, `drag`, `gravity` | Speed (**range**) in pixels per tick. Drag is nonnegative. Both accept 0–100,000. Gravity is vertical acceleration from −100,000 to 100,000. Defaults are 0. At age t the distance along the heading is speed × t / (1 + drag × t). Gravity separately adds gravity × t² / 2 to Y. |
| `startSize`, `endSize` | Square side or diameter (**range**) from 0 to 100,000. Start defaults to 1. Omit the end to hold the sampled start. |
| `startColor`, `endColor` | `#RRGGBBAA` including alpha. Start defaults to opaque white. End defaults to start. |
| `sizeCurve`, `colorCurve` | `linear` by default. See the nine [tween curves](gameplay-time.md). Size clamps at zero and each color channel rounds and clamps to 0–255. |
| `solid`, `region`, `clip` | Choose one. Solid is `rectangle` (default) or `ellipse`. For a sprite pass a region such as `hero/spark` or a clip such as `hero/flash` and use the same `ImageProfile` for the second ParticleProfile argument, GameCli.Images and the SDL window’s `images` argument. The clip starts at each birth. Colors tint sprites with ordinary alpha blending. |

`particles --name` reports upper bounds. A burst lasts at most `durationTicks`. Continuous duration is unbounded (`null`) and the last generation lives at most `maxLifeTicks` after birth. `bounds` encloses possible square corners, motion and size overshoot relative to the center, independent of direction.

## Saving, sampling and following

- Store a `ParticleEmitter` in a writable component field or a registered resource. The default event is inactive. `Stop(tick)` takes a writable reference. For a resource, read a local, stop it and call `World.SetResource` with the result. The first stop excludes births at that tick and later. Already emitted pieces finish normally.
- Life includes birth and excludes birth + life. Interpolation reaches its end on the last live tick and holds there. A one-tick piece uses its start values. Motion continues at sub-tick resolution. Sample with both values from `GameClock.DrawTime`. For a continuing effect across scenes carry the clock and its emitter resources together through `CarryResources`. For a fresh scene start both together.
- The torch passes the current hand position as the final `Draw` argument. Every existing flame moves with it. Dust omits this override and saves a new burst every three ticks, so its pieces stay behind.
- Keep overlapping bursts in a `ParticleList`. The runner can hit at most once per tick. Its 21 slots cover the entire 21-tick life. A second hit on tick 11 leaves 48 pieces on screen until the first 24 expire on tick 25.
- Assigning a new emitter to the single `Torch` field immediately replaces the old flame, including its fading tail. To preserve it, use a list. Call `flames.TryAddContinuous(torch, retainTicks: 20)` for each ignition, `flames.Stop(index, now)` to extinguish it, then append the next ignition and draw each entry. Leave room for overlapping tails.
- `ParticleList` and `ParticleCatalog` are in `Engine.Rendering`. Only the file loader `ParticleProfile` needs `Engine.Cli`. Direct scene entries such as `"torch": {"name":"torch","direction":-90,"seed":57}` and entries in `"hits": {"capacity":21,"items":[{"name":"hit","seed":42}]}` participate in `validate` and `assets`. An empty emitter field is inactive.
- Each list holds 1–4096 events in insertion order. An insertion reuses the first expired slot and appends the newcomer. A full list of live effects returns false and discards the newcomer. For fixed art, `TryAdd(eventValue, catalog)` checks exact lifetimes. Use this overload for scene entries without a fixed retention policy. Without a catalog such entries stay reserved.
- For editable art use `TryAddBurst` or `TryAddContinuous`. Both save the event's own retention policy. Burst retention starts at birth. Continuous retention starts only at the first stop. Set `retainTicks` to cover the longest intended life, including tails. The runner keeps 24 ticks of dust and 21 ticks of hits regardless of file edits. Increasing life beyond that window can cut earlier effects short on insertion.
- Drawing uses a reusable scratch array per drawing thread. Call `Sample` with room for `Peak`, then `Record` on only the returned slice, or use `catalog.Draw` as above. Sampling visits only generations that could still be alive. Seed, generation, piece number and fixed channel numbers select values without consuming gameplay randomness. A quarter-degree table built with arithmetic supplies directions and rotations. At the root, rotated commands share immutable layers. Under a camera or another parent transform, each frame keeps a pool of rotation layers sized to the peak number of rotated commands. A layer remains valid until the next `Begin` on that frame. Copy the `World` matrix by value if you need it longer.
