# A shop in Korean, English and Japanese

Use `UiLayout.InitialLanguage` to read the starting language even after `ChangeLanguage`. See [replaying a world-backed language switch](drive.md#replay-settings-across-a-restart).

Create the starter with `dotnet engine.dll new --template starter --name Market --out Market`.
In Market, remove `Program.Windows.cs`, keep the game, level and fonts, and write these files in UTF-8.
The first button changes the language. The second sends one normal game input.
Translations load only when a game opts in with `UiProfile.Languages`.

### `Program.cs`
```csharp
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using Starter;

static class Program
{
    static readonly Size Canvas = new(800, 450);
    static readonly UiKeys Keys = new(Enumerable.Range(1, 50).Select(i => $"kit-{i}"));
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    internal static UiLayout? Screen;

    static void Bind(Demo game, UiLayout ui)
    {
        Screen = ui;
        ui.Set("switch", windowOnly: true);
        ui.SetMessage("balance", "coins", new TextValue("count", 1000 + game.X));
        ui.BindList("stock", Keys, row =>
            row.SetMessage("price", row.Index == 49 ? "last" : "offer",
                new("number", row.Index + 1), new("price", 1.25m + row.Index)));
    }

    static void Draw(Demo game, Frame2D frame)
    {
        var size = frame.CanvasSize;
        frame.Begin(size.Width, size.Height);
    }

    static PlaySession<Demo, Input> Start(Demo game, Recording<Input>? tape, Action<string> sound)
    {
        void Step(ControlState state, Input input)
        {
            tape?.Append(input);
            game.Step(input);
        }
        void Reset() { game = game.Restart(); tape?.Clear(); }
        return new(() => game, Step, Reset, Draw)
        {
            WindowButton = _ => Screen!.ChangeLanguage(Screen.Language switch
            {
                "ko" => "en", "en" => "ja", _ => "ko"
            })
        };
    }

    static int Main(string[] args)
    {
        var controls = new InputProfile<Input>(Data("input"), ["restart", "close"], [], state => default);
        return new GameCli<Demo, Input>
        {
            DefaultScene = Data("level"), Load = file => new Demo(File.ReadAllText(file)),
            RegisterComponents = Demo.RegisterComponents, Inspect = (game, id) => game.Snapshot(id),
            Ui = new(Data("ui"), Canvas, Bind, (_, _) => new Input(true)) { Languages = new("ko") },
            Controls = controls, Expansion = new CanvasExpansion(Canvas), DrawFrame = Draw,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<Demo, Input>("Market", Canvas, controls, Start),
        }.RunApp(args);
    }
}
```

### `data/input.json`
```json
{
  "format": 1,
  "buttons": {
    "up": ["Up"], "down": ["Down"], "left": ["Left"], "right": ["Right"],
    "confirm": ["Enter"], "restart": ["R"], "close": ["Escape"]
  },
  "axes": {}
}
```

### `data/ui.json`
```json
{
  "format": 1,
  "root": { "kind": "box", "name": "panel", "children": [
    { "kind": "text", "name": "title", "textKey": "title", "anchor": "top",
      "width": 360, "height": 48, "fontSize": 22 },
    { "kind": "text", "name": "balance", "anchor": "topRight", "width": 200, "height": 48, "fontSize": 18 },
    { "kind": "list", "name": "stock", "axis": "vertical", "anchor": "center",
      "width": 320, "height": 300, "itemSize": 60,
      "item": { "kind": "text", "name": "price", "textKey": "offer", "fontSize": 18 } },
    { "kind": "button", "name": "switch", "textKey": "switch", "anchor": "bottom",
      "x": -100, "width": 180, "height": 52, "fontSize": 18 },
    { "kind": "button", "name": "go", "textKey": "go", "anchor": "bottom",
      "x": 100, "width": 106, "height": 52, "fontSize": 20 }
  ] }
}
```

### `data/languages/ko.json`
```json
{
  "strings": {
    "title": "여행 상점", "switch": "언어 변경", "go": "준비 완료",
    "coins": "보유 {count:N0}개",
    "offer": "{number}번 꾸러미  {price:F2}",
    "last": "마지막 {number}번  {price:F2}"
  }
}
```

### `data/languages/en.json`
```json
{
  "group": ",", "decimal": ".",
  "strings": {
    "title": "Travel shop", "switch": "Language", "go": "Ready",
    "coins": "{count:N0} coins",
    "offer": "{price:F2} for kit {number}",
    "last": "Final kit {number}  {price:F2}"
  }
}
```

### `data/languages/ja.json`
```json
{
  "strings": {
    "title": "旅の店", "switch": "言語", "go": "準備完了",
    "coins": "所持金 {count:N0}",
    "offer": "セット {number}  {price:F2}",
    "last": "最後のセット {number}  {price:F2}"
  }
}
```

### `data/checks.json`
```json
[{"tick":5,"frame":[{"name":"title","textFits":true},{"name":"go","textFits":true},
                     {"name":"stock/kit-50/price","textFits":true}]}]
```

## Find and repair problems

Build from Market with `dotnet build -c Release -p:EngineHeadless=true`.
Run the following from the project folder. Rebuild after editing source data to copy it into the output.
The optional `--data data` reads the edited UI file and language folder directly.
Keep the registered fonts and runtime libraries in the build output.

```sh
dotnet bin/Release/net10.0/Market.dll validate
dotnet bin/Release/net10.0/Market.dll assets --kind language
dotnet bin/Release/net10.0/Market.dll translations --data data
dotnet bin/Release/net10.0/Market.dll ui --language en --name balance
dotnet bin/Release/net10.0/Market.dll frame --language ja --name title
dotnet bin/Release/net10.0/Market.dll ui --overflow true --language all --size 1920x1080
dotnet bin/Release/net10.0/Market.dll ui --overflow true --language all --size 1080x1920
dotnet bin/Release/net10.0/Market.dll verify --language all --checks data/checks.json --reveal stock/kit-50/price
dotnet bin/Release/net10.0/Market.dll render --language ja --out market.png
dotnet bin/Release/net10.0/Market.dll play --language en
```

1. Remove `title` from `en.json`. Run `translations --data data`. It exits 1 with
   `missing`, `languages/en.json` and `title`. Run `ui --data data --language en --name title`
   to see the Korean fallback. Restore `"title": "Travel shop"`. The command now exits 0.
   `validate` counts missing translations but exits 2 for unreadable files, unknown base keys,
   extra keys, bad syntax or different argument names.
   An explicit empty translation (`""`) displays a blank and counts as present.
2. Give `last` in `ja.json` the value `最後のセット {number}  {price:F2}  とてもとてもとても長い説明です`.
   Run `ui --data data --overflow true --language all`. Find `ja`, `stock/kit-50/price`
   and `last` even while the row is off screen. Restore the shorter text above and rerun.
   The overflow command checks every row and returns 1 for any problem. Use `--from` and `--limit`
   to page through the results. `verify --language all` draws each language at the same checkpoint
   before advancing. On failure, `failures` lists the failing conditions at that tick.
3. Run `ui --overflow true --language pseudo`. The narrow `go` button shows how to test for
   longer translations before they exist. Widen it to 140 and rebuild. This preview pads the
   base literals by about 40% with `~`. It leaves values and hardcoded text unchanged.
   `all` includes only real language files.
4. To add a language, copy `ko.json` to a new file such as `fr.json`, translate the values,
   keep the argument names and run both checks again. The file stem is the case-sensitive language
   code. Use ASCII letters, digits, `-` or `_` and reserve `all` and `pseudo`. The folder
   defaults to `languages` in the UI data directory. Override it with `new LanguageFiles("ko", "i18n")`.
   Absolute paths, parent segments and symbolic links are rejected.
5. For Simplified Chinese, test `设` and `备`. A `missingGlyph` lists the code points.
   Each declared key must work with every element's own font and its fallbacks. For code-only
   keys, the checker searches the default UI font, fonts used in the layout and their fallbacks.
   Supply a licensed font covering those characters, include its license and register it in
   `data/fonts.json` with the next positive `fallback` position. Rebuild and recheck.
   `fontsUnavailable` means coverage could not be checked. Restore the font files and SDL3_ttf.
   The other translation diagnostics still run.

## Bind values and switch languages

- Use `textKey` on a text or button, including in list templates. A static UI can omit the bind
  callback with `new UiProfile<Demo, Input>(Data("ui"), Canvas, (_, input) => input) { Languages = new("ko") }`.
  Each refresh starts from the layout key. `ui.Set("go", visible: false)` keeps the translation.
  An explicit string wins for that bind, including `ui.Set("go", "")`. The same applies to `row.Set`.
  Hidden elements, including children of a hidden parent, can omit required values. Their key
  remains in `ui` with empty text until values are supplied. A visible element needs all values.
  For dynamic text, set flags first and then call `SetMessage`. This retains the key for inspection
  and caches the formatted result per element. Keep the callback and `UiKeys` reusable.
- Use `ui.Translate("coins", new TextValue("count", 1000))` for a string outside a field.
  Names consist of letters, digits and underscores. Repeat or reorder names freely. Supply every
  referenced value. Use `{{` and `}}` to print literal braces. Numeric arguments accept decimal
  and integral values. `{price:F2}` prints two decimal places and `{coins:N0}` groups thousands.
  Without a numeric format, trailing fractional zeros are removed (e.g. `1.00` becomes `1` and `1.50` becomes `1.5`).
  Both forms allow 0–28 places. Each file can define `group` and `decimal`, defaulting to `,` and `.`.
  Missing entries use the base file's formatting too.
- `{item|은/는}` prints the value followed by the matching particle. Use `이/가`, `을/를`,
  `과/와` or `으로/로` the same way. `{count:N0|으로/로}` gives `1,000으로` and `1로`.
  Unrecognized endings give both forms, as in `Box을(를)`. Other languages can omit the particle.
- Start with `--language CODE` or omit it for the base language. In the SDL window, activate
  the first button to cycle languages. `ChangeLanguage` cancels held and queued presses and retains
  focus and scroll position. The next bind refreshes the text. Keep the preference in the game's
  presentation settings. A replay contains only game inputs and can run in any language.
