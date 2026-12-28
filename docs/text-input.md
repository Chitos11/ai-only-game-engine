# Enter a name and quantity

Create a starter with `dotnet engine.dll new --template starter --name OrderForm --out OrderForm`.
Inside OrderForm, remove `Program.Windows.cs`, keep the bundled fonts and replace or add
the following UTF-8 files. The form uses an SDL window on both platforms.

### `Program.cs`
```csharp
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

readonly record struct Entry(string? Field, string? Value, bool Move = false);
sealed class Order
{
    public string Name { get; set; } = "";
    public string Quantity { get; set; } = "";
    public string Error { get; set; } = "";
    public int Moves { get; set; }
}

sealed class FormGame : Simulation<Entry>
{
    public Order Order => World.GetResource<Order>();
    public static void Register(ComponentRegistry r) => r.RegisterResource<Order>("form.order");

    public FormGame(string file) : base(60)
    {
        Register(Components);
        LoadScene(File.ReadAllText(file));
    }

    protected override void Update(Entry entry)
    {
        if (entry.Move) Order.Moves++;
        if (entry.Field == null) return;
        Order.Error = "";
        if (entry.Field == "name")
        {
            if (string.IsNullOrWhiteSpace(entry.Value)) Order.Error = "Name required";
            else Order.Name = entry.Value;
        }
        if (entry.Field == "quantity")
        {
            if (!int.TryParse(entry.Value, out int n) || n is < 1 or > 99) Order.Error = "Use 1 to 99";
            else Order.Quantity = entry.Value!;
        }
    }
}

static class Program
{
    static readonly Size Canvas = new(800, 450);
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    internal static UiLayout? Screen;

    static void Bind(FormGame game, UiLayout ui)
    {
        Screen = ui;
        ui.Set("name", game.Order.Name);
        ui.Set("quantity", game.Order.Quantity);
        ui.Set("error", game.Order.Error);
    }

    static void Draw(FormGame game, Frame2D frame) =>
        frame.Begin(frame.CanvasSize.Width, frame.CanvasSize.Height);

    static PlaySession<FormGame, Entry> Start(FormGame game, Recording<Entry>? tape, Action<string> sound)
    {
        void Step(ControlState controls, Entry entry)
        {
            tape?.Append(entry);
            game.Step(entry);
        }
        void Restart() { game = new FormGame(Data("level")); tape?.Clear(); }
        return new(() => game, Step, Restart, Draw);
    }

    static int Main(string[] args)
    {
        var controls = new InputProfile<Entry>(Data("input"), ["restart", "close"], [],
            state => new Entry(null, null, state.Down("move")));
        return new GameCli<FormGame, Entry>
        {
            DefaultScene = Data("level"), Load = file => new FormGame(file),
            RegisterComponents = FormGame.Register, Inspect = (game, id) => game.Order,
            Ui = new(Data("ui"), Canvas, Bind, (_, input) => input)
            {
                Languages = new("ko"),
                Submit = (field, value, input) => input with { Field = field, Value = value }
            },
            Controls = controls, Expansion = new CanvasExpansion(Canvas), DrawFrame = Draw,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<FormGame, Entry>("Order", Canvas, controls, Start),
        }.RunApp(args);
    }
}
```

### `data/level.json`
```json
{"format":1, "resources":{"form.order":{"name":"","quantity":"","error":"","moves":0}}, "entities":[]}
```

### `data/input.json`
```json
{
  "format": 1,
  "buttons": {
    "up": ["Up", "Pad.Up"], "down": ["Down", "Pad.Down"],
    "left": ["Left", "Pad.Left"], "right": ["Right", "Pad.Right"],
    "confirm": ["Enter", "Pad.A"], "restart": ["R", "Pad.Y"],
    "close": ["Escape", "Pad.Back"], "move": ["D", "Left", "Right"]
  },
  "axes": {}
}
```

### `data/ui.json`
```json
{
  "format": 1,
  "root": {"name":"panel", "kind":"box", "children":[
    {"name":"name", "kind":"input", "textKey":"name", "maxLength":64,
     "anchor":"center", "width":260, "height":48, "x":-85, "y":-60, "fontSize":20},
    {"name":"quantity", "kind":"input", "textKey":"quantity", "accept":"integer", "maxLength":4,
     "anchor":"center", "width":260, "height":48, "x":-85, "y":10, "fontSize":20},
    {"name":"saveName", "kind":"button", "textKey":"save", "submit":"name",
     "anchor":"center", "width":150, "height":48, "x":130, "y":-60},
    {"name":"saveCount", "kind":"button", "textKey":"save", "submit":"quantity",
     "anchor":"center", "width":150, "height":48, "x":130, "y":10},
    {"name":"error", "kind":"text", "anchor":"center", "width":420, "height":42, "y":85}
  ]}
}
```

### `data/languages/ko.json`
```json
{"strings":{"name":"이름", "quantity":"수량", "save":"저장"}}
```

### `data/languages/en.json`
```json
{"strings":{"name":"Name", "quantity":"Quantity", "save":"Save"}}
```

### `data/languages/ja.json`
```json
{"strings":{"name":"名前", "quantity":"いくつ", "save":"保存"}}
```

## Try the form without a window

Run these commands in the project directory. Use fresh filenames for output.

```sh
dotnet run -- validate
dotnet run -- translations
dotnet run -- ui --overflow true --language all
dotnet run -- ui --draft name --text 한글 --name name
dotnet run -- frame --draft name --text 한글 --name name
dotnet run -- render --draft name --text 한글 --size 1920x1080 --out editing.png
dotnet run -- ui --submit name --text 한글 --record name.json
dotnet run -- ui --replay name.json --submit quantity --text 00 --record rejected.json
dotnet run -- ui --replay rejected.json --name error
dotnet run -- ui --replay name.json --draft quantity --text 08 --press saveCount --record order.json
dotnet run -- run --replay order.json
```

`--draft` selects the field and places the caret at the end. A draft alone leaves the
hash unchanged. `--submit` or pressing a button with `submit` advances one tick. The
response includes the input, both hashes and the changed state. `00` passes the digit
filter but the game rejects it and displays `Use 1 to 99`. An empty argument (`--text ""`)
is valid too. An unavailable field, an invalid integer or too many characters causes
a rejected submission with an explanation and no recording.

**Recordings include submitted text in plain form.** Use fictitious names when sharing
a recording. Drafts, selections, caret position and unfinished IME text are local to the view.

## Field rules

- Use `input` outside lists. Use the same font, size, bold and alignment settings as
  `text` with single-line layout. `textKey` is the translated prompt when the value is empty.
  Overflow checks include prompts. Long values scroll horizontally and clip at the field edges.
- `ui.Set` supplies the initial value. `validate`, `ui` and `frame` check visible fields
  against `maxLength` and `accept` before you click, even when the field is disabled.
- Click or confirm to edit. Clicking elsewhere keeps the draft. A click, focus loss,
  gamepad navigation or confirmation, disabling the field or opening a blocking dialog
  commits the composing text at its original position first. Escape, hiding the field
  and restarting discard the draft and the unfinished composition together.
- Use arrows, Home and End with Shift, drag to select, or use Ctrl+A/C/X/V.
  Starting a composition ends the drag and keeps the selection for the incoming text.
  Backspace and Delete remove one visible character. Enter or gamepad confirm submits.
  A gamepad direction moves focus. Alt+Enter and Alt+F4 retain their window functions.
- `maxLength` counts grapheme clusters, defaults to 64 and accepts 1 through 65536.
  Interactive entry clips the inserted text at a whole character. The CLI rejects excess text.
  Both normalize to NFC, turn line breaks and tabs into spaces and drop other control
  characters and isolated surrogates. `accept` defaults to `text`. `integer` accepts
  ASCII digits or an empty string and keeps leading zeros. Signs and mixed pastes are rejected.
- Supply `UiProfile.Submit` for every form with inputs. It receives the field name, the
  submitted string and the current game input. Multiple activations are delivered one per tick.
  Set `"keepEditing":true` on a chat field to clear it and keep typing after submission.

## Check a real Korean IME on Windows

1. Run `dotnet run -- play --record korean.json` with a fresh filename and select the Korean keyboard.
2. Click the name field. Type 한글 slowly and check that the composing part is underlined once.
3. Resize the window and invoke Hanja candidates. Check the candidate popup beside the caret, then close it.
4. Select all and type 한글 again. While 글 is still underlined, click the Save button next to the name.
5. Close the window and run `dotnet run -- run --replay korean.json`. Verify the saved name is 한글 exactly once.
