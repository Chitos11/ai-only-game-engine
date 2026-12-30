# Optional 2D action modules

For effects that survive snapshots and replay, see the [particle guide](https://github.com/Chitos11/ai-only-game-engine/blob/main/docs/particles.md). It uses `ParticleEmitter` with `Frame2D` in the standard starter. The experimental `ParticleSystem2D` below keeps its own mutable state.

Add `--modules action2d` to `engine new` with `starter`, `relay` or `sunpost`. The option includes libraries and this guide. Existing gameplay and drawing callbacks stay unchanged. Keep ACTION2D-NOTICES.txt, THIRD-PARTY-NOTICES.txt and ENGINE-LICENSE.txt with distributed builds.

| Module | Windows desktop | Linux and Windows headless |
| --- | --- | --- |
| Engine.Core, Engine.Cli | Simulation, scenes, CLI | Simulation, scenes, CLI |
| Engine.Controls | Portable button and axis bindings | Portable button and axis bindings |
| Engine.TwoD, Engine.ThreeD | Geometry and simulation | Geometry and simulation |
| Engine.Physics2D | Rigid bodies, joints and queries | Rigid bodies, joints and queries |
| Engine.Windows | Window, XInput, UI, PNG | Unavailable |
| Engine.Direct3D11 | GPU and WARP rendering | Unavailable |
| Engine.Audio | Mixing and playback | Unavailable |

Keep the complete project when switching systems. Put presentation code in `*.Windows.cs` or guard it with `#if WINDOWS`. The headless target omits the assemblies under `lib/windows`. Use `dotnet run -p:EngineHeadless=true -- validate` to try this build on Windows.

## Experimental status and replay limits

All `action2d` modules are experimental. Their APIs may change. In particular, `Scene`, `SceneSet` and `Prefab` may change as M1-4 and M3 introduce a common scene format. The public API of `SpriteRenderer2D` may also change with the shared rendering layer planned for M2.

`PhysicsWorld2D`, `Animator2D`, `GameTime`, `StateMachine` and `ParticleSystem2D` keep runtime state outside `Simulation.World` or in private fields. Each scene in a `SceneSet` has its own world, and `SceneSet.Persistent` is also separate from `Simulation.World`. The `inspect` command does not expose this state automatically. M1-2 snapshots do not include it.

For a game that needs snapshots, use the clock, timer, state transitions and tweens in the engine repository's `docs/gameplay-time.md` example. Store a `GameClock` resource and keep `TickTimer`, `StateValue` and `Tween<T>` fields in registered components. Keep `StateRules` outside the world and run entry and exit logic from its result.

For a named PNG sequence, use `Frame2D.SpriteClip` with `data/images.json` and elapsed simulation ticks. Store the start tick in a registered component to recover the same pose after a snapshot, replay or live scene edit. Use `Animator2D` for a code-defined sequence with markers, speed controls or an intro before a loop. Its playhead lives outside the world. Keep attack windows and other simulation decisions on the game clock so an art edit cannot change the outcome.

To reproduce a particular tick, start the same game and scene at tick 0 and replay the recorded inputs from the beginning. Use the same data, runtime and physics version. A save slot containing room flags alone cannot restore an in-progress simulation.

## Simulation

Use `Engine.Core`, `Engine.TwoD` and `Engine.Physics2D` on the simulation thread. Give each independently loaded scene its own physics world. The solver uses metres, seconds and radians. The example chooses positive Y down and draws 32 pixels per metre.

```csharp
using System.Numerics;
using Engine.Core;
using Engine.Physics2D;
using Engine.TwoD;

var time = new GameTime();
var physics = new PhysicsWorld2D(new(0, 10));
physics.Create("floor", new(0, 5)).Edge(new(-8, 0), new(8, 0), layer: 2);
var body = physics.Create("actor", new(3, 1), Motion.Dynamic);
body.FixedRotation = true;
var box = body.Box(new(1, 2));
var player = new Animator2D(60);
bool active = false;
player.Marker += name => active = name == "open";
player.Play(new AnimationClip2D(24, [new(4), new(7, 2, "open"), new(3, 1, "close")]));

for (int inputTick = 0; inputTick < 60; inputTick++)
{
    int steps = time.Advance();
    for (int i = 0; i < steps; i++)
    {
        player.Advance();
        physics.Step(1f / 60);
        if (active)
        {
            var hits = physics.OverlapCircle(body.Position + Vector2.UnitX, .5f, mask: 4,
                includeSensors: true, ignore: body);
            // Apply game-specific rules once per target here.
        }
    }
}
```

- Use `GameTime.Freeze(n)` for a pause measured in input ticks. Update menus on unscaled ticks. ScalePercent can produce zero or several simulation steps per input. Record resolved input before applying it.
- Animation frame durations use source frames. Markers fire on entry, including Play and loop restarts. A one-shot holds its final sprite and calls Completed once. Stop interrupts playback without firing Completed. Reset any gameplay flags on interruption.
- `StateMachine<TState,TSignal>` processes external signals before due timers. The first matching transition consumes the pending queue and cancels timers. Signals posted in Changed wait for the next Step. Keep multiple machines in one component when needed.
- Layer and mask values are bit sets in the low 31 bits. Queries exclude sensors by default. Raycast follows the solver's inside-start behavior. BoxCast and CircleCast return fraction zero and a zero normal for initial overlap. They sweep a fixed orientation against the current positions of fixtures. Solver tolerances apply.
- Supply a convex polygon with 3 to 8 vertices. Split concave geometry before loading. Capsule is a compound body with two overlapping end circles and a centre box. Mass and contact pairs are per fixture. Contact normals point from A to B. Sensors have no normal. Read Contacts before the next Step and use NormalFor to find the reaction direction. An exit retains the previous contact data.
- Use short fixed steps. Verify replays with the same runtime, data and physics version. This solver does not promise bitwise agreement between platforms.

## GPU sprites

On Windows use `Engine.Direct3D11` and `Engine.Windows`. Reuse the renderer and uploaded textures across frames.

```csharp
using var renderer = new SpriteRenderer2D(640, 360, ShaderDriver.Warp);
var source = SpritePixels.Load(path);
using var atlas = renderer.CreateTexture(source.Width, source.Height, source.Argb);
var camera = new Camera2D(new(640, 360));
var region = new SpriteRegion(0, 0, 16, 24, new(8, 12));
renderer.Begin(0xff102030, camera.Transform);
renderer.Draw(atlas, Matrix3x2.CreateTranslation(body.Position * 32), region, layer: 2);
renderer.End();
renderer.Present(windowHandle);
```

Use a window owned by the presentation host. Present attaches to a single HWND and stretches to its client size. For a GDI+ overlay or a PNG, use PixelSurface.Draw with renderer.Pixels instead. This reads the pixels back to the CPU. WARP runs the same shader on the CPU. Select ShaderDriver.Hardware for hardware.

Input pixels and tint use straight ARGB. Region sizes are packed pixel sizes. If PackedClockwise is true the pivot is still measured in the unrotated frame. Use a negative local scale to flip about it. Transform2D.World includes the parent chain. Camera2D.FollowSmooth uses seconds and a half-life. LayerTransform accepts a parallax factor and a screen-space shake offset. ParticleSystem2D uses a fixed budget and reports overflow through Emit.

Draw sorts by ascending layer and keeps submission order within each layer. Consecutive sprites sharing texture and blend mode form batches of up to 1,024. Use SetShader with trusted HLSL between frames. Start with SpriteRenderer2D.DefaultShader. POSITION is already in clip space, TEXCOORD0 is a normalized UV and COLOR0 is the tint. The atlas and point sampler are bound to t0 and s0.

## Scene lifetime, input and sound

For new games, use [scene lists and tick-boundary transitions](scenes.md) for a single active world with replay, snapshots and inspection.

For existing experimental games, use SceneSet.Load between ticks. It builds the incoming world before unloading the previous worlds. Pass additive to retain them. Persistent survives scene changes. Keep serializable per-room flags in a game-owned [`SaveSlot`](saves.md). Prefab.Spawn calls your component factory for each instance. Own acquired resources with Scene.Own to release them in reverse order. AcquireAsync shares simultaneous loads for an ID and releases the asset after its last lease. Use thread-safe data for asynchronous loading. Upload GPU resources on the renderer thread.

Start with `data/input.json`. Run `dotnet run -- input --keys D,Pad.A` or `dotnet run -- input --stick Pad.LeftX=0.7` to see the game input. Use `describe` for the allowed names and `validate` to check the file. Edit the on-screen hints separately if you change controls.

Register an `InputProfile<T>` on `GameCli.Controls`. List all required buttons and axes and supply a side-effect-free conversion from `ControlState` to simulation input. Loading the profile runs it with neutral input, which can miss names used only in conditional branches. Pass that profile to `GameWindow.WithControls` with `restart` and `close` buttons. Alt+F4 always closes the window.

Use `Down`, `Pressed` and `Released` for actions, `Axis` for analog values and `Direction` for a signed direction with a 0.5 threshold. The host samples a connected pad every tick and checks an empty slot every two seconds. Stick Y increases downwards.

The original `ActionMap` and `GameWindow` constructor remain available for custom input. Sample Gamepad.Read once per input tick. Set GameWindow.CloseKey and RestartKey to null to handle those keys yourself. Stop vibration on deactivation and shutdown. MenuList keeps the selected row visible. Use Canvas2D.Clip to limit scrolling content.

AudioMixer streams mono or stereo WAV and Ogg Vorbis files. Call StartOutput on the host thread once or consume Read for offline tests. Play returns a voice ID for Stop. Delay is in stereo frames at 48 kHz. SetGain controls a named bus. Dispose the mixer on the host thread before exit. File decoding happens during mixing, so measure latency under load.
