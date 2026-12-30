# Drive an SDL window from a file

Run a generated starter on a Linux or Windows desktop. Keep the generated sources.
Save this as `start.json` in the game directory.

```json
{"format":1,"steps":[
  {"down":["D"],"ticks":3,"expect":{"x":3}},
  {"focus":false,"ticks":200,"tick":3},
  {"focus":true,"ticks":2,"tick":5,"expect":{"x":3}},
  {"down":["Pad.Right"],"ticks":1,"expect":{"x":4}}
]}
```

```sh
dotnet run -c Release -- play --drive start.json --record round.json --vsync false
dotnet run -c Release -- snapshot --replay round.json
```

Compare the two `hash` values. The drive file sends events through SDL and a virtual gamepad. The recording saves the resolved game inputs. You need a display and the same graphics and audio support as interactive play. Use the default SDL renderer. You can also supply `--scene`, `--start-scene`, `--seed` and `--language` on games that support them. Omit `--watch`.

Use the `drive` schema in `describe` and the names accepted by `input --keys`. Format 1 accepts 1 to 10,000 steps with at most 100,000 ticks in total, including inactive steps. The whole script is validated before opening a window. Steps apply these changes in order.

1. `resize` sets the window size with integer `width` and `height` from 1 to 4,096. `focus` and `minimized` are booleans. Losing focus or minimizing clears held input. While inactive the script advances past steps without sending controls or advancing game time.
2. `up` releases keys and pad buttons, then `down` presses them. Both take arrays of names. They stay held until released. `sticks` holds values from -1 to 1, for example `{"Pad.LeftX":0.9}`. Send zero to center an axis.
3. `pointer` moves to logical game coordinates `x` and `y`. Add `"button":"down"` or `"button":"up"` for the left button, or a signed `wheel` amount (negative scrolls down). `text` sends committed UTF-8 text to a focused field.
4. Required `ticks` gives the number of input updates, independent of wall time. Zero pumps events without stepping. A restart can reset the game clock and the game may ignore input. Optional `tick` checks the resulting game tick. `expect` checks fields returned by `Inspect` using the comparison rules of `verify`. A mismatch exits with a one-based step number, expected value and actual value. The window closes automatically after the last step.

A failed tick or state check in a game with a UI also names the focus before and after that step. A list row uses the same name as `ui`, such as `kits/kit-02/buy`. Missing focus is shown as `none`. Games without a UI keep the short error.

Consecutive inactive steps count as one [return](saves.md#when-the-window-returns). The next live step receives the time through `PlaySession.Resumed` if supplied. At 10 Hz, 600 inactive ticks represent a minute without waiting. The final expectations run before `Closed`.

Use `expect` to check the result. Sending `text` without an active input field or `up` for a key that is already up has no effect.

See [the shop](ui.md), [text entry](text-input.md) and [the complete keyboard run](../tests/Bellwake/keyboard.json) for larger examples.

## Replay settings across a restart

Generate a separate project with `dotnet engine.dll new --template starter --name Preferences --out Preferences`.
In Preferences remove the generated `Program.Windows.cs`, keep the fonts and libraries, and add or replace the following files in UTF-8.

A restart resets the world and clears the tape. Keep the previous options in the session until the first input of the new run. Put them in that input before recording it. The simulation applies them before processing the buttons, so replay works in a fresh process without an extra tick or a preferences file. The example maps the two volume levels to the session's master gain. It needs no sound assets.

The world stores a toggle relative to `UiLayout.InitialLanguage`, the language selected by the command or profile. Both SDL and `render` call the same binding. Reading the stable starting language on every call keeps the text from flipping back and forth when the layout is rebound.

### `Program.cs`
```csharp
using System.Drawing;
using System.Numerics;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

readonly record struct Keys(int Adjust, bool Toggle, int? InitialVolume = null, bool? InitialAlternate = null);

sealed class Options
{
    public int Volume { get; set; }
    public bool Alternate { get; set; }
}

sealed class Game : Simulation<Keys>
{
    public Options Settings => World.GetResource<Options>();
    public static void Register(ComponentRegistry registry) => registry.RegisterResource<Options>("demo.options");

    public Game(string file) : base(60)
    {
        Register(Components);
        LoadScene(File.ReadAllText(file));
    }

    protected override void Update(Keys input)
    {
        var options = Settings;
        if (Tick == 0)
        {
            options.Volume = input.InitialVolume ?? options.Volume;
            options.Alternate = input.InitialAlternate ?? options.Alternate;
        }
        options.Volume = Math.Clamp(options.Volume + input.Adjust, 0, 1);
        if (input.Toggle) options.Alternate = !options.Alternate;
    }
}

static class Program
{
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    static readonly Size Canvas = new(800, 450);
    static readonly ParticleProfile Effects = new(Data("particles"));
    static readonly Particle[] Buffer = new Particle[ParticleEffect.Limit];
    static readonly ParticleEmitter Burst = new("hit", 0, new Vector2(100, 90));

    static void Draw(Game game, Frame2D frame)
    {
        frame.Begin(Canvas.Width, Canvas.Height);
        var camera = new Vector2(10 * game.Tick, 0);
        var clock = new GameClock(tick: game.Tick);
        Effects.Load().Draw(frame, Burst, clock, 0, game.TickRate, Buffer, Burst.Position - camera);
    }

    [STAThread]
    static int Main(string[] args)
    {
        (int Volume, bool Alternate)? pending = null;
        void Bind(Game game, UiLayout ui)
        {
            bool alternate = pending?.Alternate ?? game.Settings.Alternate;
            ui.ChangeLanguage(((ui.InitialLanguage == "en") ^ alternate) ? "en" : "ko");
        }

        PlaySession<Game, Keys> Start(Game game, Recording<Keys>? tape, Action<string> sound)
        {
            var levels = new AudioLevels { Master = game.Settings.Volume };
            void Step(ControlState controls, Keys input)
            {
                if (pending is { } previous)
                {
                    input = input with { InitialVolume = previous.Volume, InitialAlternate = previous.Alternate };
                    pending = null;
                }
                tape?.Append(input);
                game.Step(input);
                levels.Master = game.Settings.Volume;
            }
            void Restart()
            {
                pending ??= (game.Settings.Volume, game.Settings.Alternate);
                game = new Game(Data("level"));
                tape?.Clear();
            }
            return new(() => game, Step, Restart, Draw) { Levels = levels };
        }

        var controls = new InputProfile<Keys>(Data("input"), ["restart", "close", "language"], ["volume"],
            state => new(state.Direction("volume"), state.Pressed("language")));
        return new GameCli<Game, Keys>
        {
            DefaultScene = Data("level"), Load = file => new Game(file),
            RegisterComponents = Game.Register, Inspect = (game, _) => game.Settings,
            Ui = new(Data("ui"), Canvas, Bind, (_, input) => input) { Languages = new("ko") },
            Controls = controls, Particles = Effects, DrawFrame = Draw, Render = Offscreen.Command(),
            Window = SdlWindow.Command<Game, Keys>("Preferences", Canvas, controls, Start)
        }.RunApp(args);
    }
}
```

### `data/level.json`
```json
{"format":1,"resources":{"demo.options":{"volume":1,"alternate":false}},"entities":[]}
```

### `data/input.json`
```json
{
  "format":1,
  "buttons":{
    "restart":["R"], "close":["Escape"], "language":["L"],
    "up":["Up"], "down":["Down"], "left":["Left"], "right":["Right"], "confirm":["Enter"]
  },
  "axes":{"volume":{"negative":["A"],"positive":["D"],"stick":"Pad.LeftX"}}
}
```

### `data/ui.json`
```json
{
  "format":1,
  "root":{"kind":"box","name":"panel","children":[
    {"kind":"text","name":"title","textKey":"title","anchor":"top","width":360,"height":48,"fontSize":22}
  ]}
}
```

### `data/languages/ko.json`
```json
{"strings":{"title":"설정"}}
```

### `data/languages/en.json`
```json
{"strings":{"title":"Settings"}}
```

### `data/particles.json`
```json
{
  "format":1,
  "effects":{"hit":{"count":1,"life":60,"speed":0,"startSize":8,"startColor":"#ffe680ff"}}
}
```

The last argument of `Draw` is the **absolute position of the emitter on the canvas**. Subtract the camera from the world position once. Passing only the camera displacement would lose the burst's original position. Here the center moves from (100, 90) at tick 0 to (80, 90) at tick 2. The saved emitter stays in world space.

### `preferences.json`
```json
{"format":1,"steps":[
  {"down":["L"],"sticks":{"Pad.LeftX":-1},"ticks":1,"expect":{"alternate":true,"volume":0}},
  {"up":["L"],"sticks":{"Pad.LeftX":0},"ticks":1},
  {"down":["R"],"ticks":1,"tick":0},
  {"up":["R"],"ticks":2,"tick":2,"expect":{"alternate":true,"volume":0}}
]}
```

Run from the project directory. The two hashes agree, the title is **Settings** in both the window and the English preview, and the first drawing command starts at (76, 86).

```sh
dotnet run -c Release -- play --drive preferences.json --record settings.json --language ko
dotnet run -c Release -- snapshot --replay settings.json
dotnet run -c Release -- ui --replay settings.json --language ko --name title
dotnet run -c Release -- render --replay settings.json --language ko --out settings.png
dotnet run -c Release -- frame --replay settings.json --detail true
```
