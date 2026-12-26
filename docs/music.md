# Music, effects and offline audio

Use `sound` to inspect the **selected track** and the effect requests. Use `sound --out mix.wav` to hear or measure their mix. Both work without a window, audio device or display server. For live music use `play --renderer sdl` on Linux or Windows. The Windows default window still plays its usual effects and warns once if the manifest declares music.

## Try two rooms

Start with the [two-level starter example](scenes.md#try-two-levels) in a fresh generated project. Keep its Demo.cs, scene files and replay. Save this script as `tones.py` in that project and run `python tones.py` once with Python 3. It creates three synthetic test signals, a sound manifest and verification cases. It adds M to the starter's controls.

```python
from pathlib import Path
import json
import math
import struct
import wave

data = Path("data")
for name, frequency, length in [("one", 220, 4800), ("two", 330, 4800), ("door", 880, 960)]:
    with wave.open(str(data / (name + ".wav")), "wb") as out:
        out.setparams((1, 2, 48000, 0, "NONE", ""))
        out.writeframes(b"".join(struct.pack("<h", round(8000 * math.sin(i * math.tau * frequency / 48000)))
                                 for i in range(length)))

def save(name, contents):
    (data / name).write_text(json.dumps(contents, indent=2), encoding="utf-8")

bindings = json.loads((data / "input.json").read_bytes())
bindings["buttons"]["mute"] = ["M"]
save("input.json", bindings)
save("sounds.json", {
    "format": 1,
    "sounds": {"door": {"file": "door.wav", "volume": 0.4}},
    "music": {
        "one": {"file": "one.wav", "loop": True, "loopStart": 0, "volume": 0.6},
        "two": {"file": "two.wav", "loop": True, "fadeMs": 25}
    }
})
save("rooms.json", [
    {"name": "both", "scene": "data/list.json", "replay": "data/win.json", "startScene": "one",
     "checks": [{"tick": 0, "music": "one", "sound": [{"name": "door", "count": 0}]},
                {"tick": 3, "music": "two", "sound": [{"name": "door", "count": 1}]},
                {"tick": 6, "music": "two", "sound": [{"name": "door", "count": 1}]}]},
    {"name": "second", "scene": "data/list.json", "replay": "data/win.json", "startScene": "two",
     "checks": [{"tick": 0, "music": "two", "sound": [{"name": "door", "count": 0}]}]}
])
```

Replace `Program.cs` with this entry point. The starter normally has no audio profile. The other three templates already connect their profile, volume controls and mute key to the window.

```csharp
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif
using Starter;

internal static partial class Program
{
    private static readonly ImageProfile Images = new(Path.Combine(AppContext.BaseDirectory, "data", "images.json"));
    private static readonly InputProfile<Input> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["right", "restart", "close", "mute"], [],
        state => new Input(state.Down("right")));

    private static readonly SoundProfile<Demo, Input> Sounds = new(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"),
        ["door"], _ => (_, _) => { })
    {
        Music = game => game.Scene is "one" or "two" ? game.Scene : null,
        OnEnter = (previous, game, emit) =>
        {
            if (previous == "one" && game.Scene == "two") emit("door");
        }
    };

    private static PlaySession<Demo, Input> CreateSession(Demo game, Recording<Input>? tape, Action<string> play)
    {
        var levels = new AudioLevels { Master = .8f, Music = .6f, Effects = 1f };
        var audio = Sounds.Start(game);
        void Step(ControlState actions, Input input)
        {
            if (actions.Pressed("mute")) levels.Muted = !levels.Muted;
            if (game.Finished || game.Tick == 0 && !input.Right) return;
            tape?.Append(input);
            game.Step(input);
            foreach (string effect in audio.Collect()) play(effect);
        }
        void Restart()
        {
            game = game.Restart();
            audio = Sounds.Start(game);
            tape?.Clear();
        }
        return new(() => game, Step, Restart, DemoFrame.Draw)
        {
            Levels = levels,
            Music = () => audio.Music,
            Replace = (next, inputs) =>
            {
                audio = Sounds.Start(next);
                (game, tape) = (next, inputs);
            }
        };
    }

    [STAThread]
    private static int Main(string[] args) => new GameCli<Demo, Input>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Images = Images,
        Sounds = Sounds,
        RegisterComponents = Demo.RegisterComponents,
        Load = file => new Demo(File.ReadAllText(file)),
        LoadSceneText = (json, _) => new Demo(json),
        Inspect = (game, id) => game.Snapshot(id),
        Render = Engine.Gpu.Offscreen.Command(),
        DrawFrame = DemoFrame.Draw,
        Window = SdlWindow.Command<Demo, Input>("First run", DemoFrame.Size, Controls, CreateSession, Sounds.Load, images: Images),
#if WINDOWS
        Play = Play,
        Capture = Capture
#endif
    }.RunApp(args);
}
```

From the project directory run

```sh
dotnet run -- validate --scene data/list.json
dotnet run -- verify --cases data/rooms.json
dotnet run -- sound --scene data/list.json --replay data/win.json --out mix.wav
dotnet run -- play --scene data/list.json --renderer sdl
```

The replay starts in `one`, enters `two` and requests `door` once at tick 3, then ends at tick 6. The export contains 5,600 stereo frames. In the window hold D to move, press M to mute or resume, and R to restart. Supply a fresh filename for every export.

## Rules and data

- Keep `format` at 1. Use `sounds` for registered effects, with `{}` for music only. A value can still be a WAV path string. An object accepts `file` and optional `volume` (0 to 1, default 1). Each entry in the optional `music` map requires a `file` and also accepts `volume`, `loop` (default false), `loopStart` (default 0, integer frame in the original file before resampling) and `fadeMs` (integer 0 to 60,000, default 0). An intro plays only once. Every start must be inside the file.
- Match the exact relative path under the manifest folder. WAV supports uncompressed PCM, 8, 16, 24 or 32 bits. Music also accepts single-stream Ogg Vorbis via NVorbis. Use one or two channels and 1 to 384,000 Hz. Keep each Ogg packet within 1 MiB. Effects are preloaded and limited to ten minutes, so use short clips. Music is streamed. Run `validate` to see up to 20 errors and their JSON locations. Keep `LICENSE-NVorbis.txt` in the distribution.
- Call `Sounds.Start` after creation, restart, snapshot restore or a successful live scene replacement. This reads the current selection without emitting any effects. Call `Collect` immediately after each simulation step. On a transition the new effect rule gets a fresh baseline and the optional `OnEnter` callback receives the previous scene, new state and emitter once. Ordinary updates use the normal rule. A `Music` selector must be pure. It runs at initialization and after each step. The window compares registered state hashes at initialization, on scene entry, at tick 1, on whole seconds and on the final update. `sound` and `verify` cases with sound or music checks compare hashes at initialization and on every update.
- When the manifest declares tracks, `sound` returns the first 100 changes as `music` entries with `tick` and `name`. `musicCount` counts all changes, including switches to silence. The initial selection counts only if it names a track. Use `{"tick":12,"music":null}` to verify no track is selected. This checks selection even during fades and after a non-looping track has ended. An unchanged name never restarts playback. Effect filters and paging apply only to `sounds`.
- Each `verify --cases` entry may include `startScene`. A command-line `--start-scene` supplies the default for entries that omit it. An unknown scene or a conflict with a version 2 replay is an input error.

## Sample positions and levels

The mixer renders stereo at 48,000 Hz. Output frame *i* uses the integer quotient and remainder of *i × sourceRate / 48000*. We linearly interpolate the native frame and its successor by the remainder divided by 48,000. At the end, the successor is the loop start or the final frame for a one-shot. The integer index wraps by the length of the repeated region, preserving the fraction. Mono feeds both channels. The incoming track sets the linear fade duration. When switching to silence we use the outgoing duration. A new change starts from the current gains of the active tracks. The mixer keeps up to eight simultaneous tracks and decoders. When a ninth distinct track starts, it drops the existing track with the smallest current fade weight. Ties drop the oldest of those tracks. Selecting a track already in the mix reuses its stream.

Each window owns `AudioLevels`. Set `Master`, `Music` and `Effects` between 0 and 1. The mixer applies file gains, group gains and then master gain. The initial levels take effect on the first frame. Each later change to a group, master or mute ramps linearly over 480 stereo frames (10 ms), starting at the current gain even if the last ramp is still in progress. `Muted` sets the effective master gain to zero while music advances. Effects requested while muted never play later. Settings stay outside state hashes and recordings. Offline export uses the manifest gains and default player levels of 1. Loss of focus, minimization or `PlaySession.Paused = () => paused` freezes playback and fades until resumed. Device loss clears pending effects and preserves the music. A worker decodes ahead into a bounded buffer. Late frames become silence and the window warns once.

The interval for tick *t* starts at `floor(t × 48000 / tickRate)`. Export includes the last tick's interval so effects on that tick have a chance to play. It stops at the next tick boundary, even mid-effect. PCM16 samples are rounded to nearest, ties to even, then saturated. The `mix` result includes `frames`, `seconds`, `rate`, `channels`, pre-clamp absolute `peak`, individual channel samples outside ±1 in `clippedSamples` and a silence summary. `droppedEffects` counts oldest voices evicted above the 16-voice limit.

A silent interval requires at least 480 consecutive frames (10 ms) where both channels quantize to zero. `mix.silence` lists the first 100 qualifying intervals in frames (inclusive `from`, exclusive `to`). `mix.silenceCount` counts all qualifying intervals, and `mix.silentFrames` sums their lengths, including intervals beyond the first 100. Shorter runs such as isolated zero crossings contribute to neither total.
