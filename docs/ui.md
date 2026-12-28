# A shop with named buttons

See [A shop in Korean, English and Japanese](languages.md) for translated labels and language checks.
See [Enter a name and quantity](text-input.md) for editable fields, submission and replay.

Generate a fresh starter with `dotnet engine.dll new --template starter --name ShopDemo --out ShopDemo`.
In ShopDemo, remove `Program.Windows.cs` (this example uses SDL on both systems).
Replace or add the following files. Keep the generated fonts, project and libraries.
The starter's other demo files and replays are unused.

### `Program.cs`
```csharp
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

readonly record struct Order(string? Button);
sealed class Wallet
{
    public long Coins { get; set; }
    public int Level { get; set; }
    public bool Asking { get; set; }
}

sealed class Shop : Simulation<Order>
{
    public Wallet Money => World.GetResource<Wallet>();
    public long Cost => 8L * (Money.Level + 1);
    public static void Register(ComponentRegistry r) => r.RegisterResource<Wallet>("shop.wallet");

    public Shop(string file) : base(60)
    {
        Register(Components);
        LoadScene(File.ReadAllText(file));
    }

    protected override void Update(Order input)
    {
        var m = Money;
        if (input.Button == "buy" && !m.Asking && m.Coins >= Cost) m.Asking = true;
        else if (m.Asking && input.Button is "yes" or "no")
        {
            if (input.Button == "yes" && m.Coins >= Cost)
            {
                m.Coins -= Cost;
                m.Level++;
            }
            m.Asking = false;
        }
        m.Coins += m.Level + 1;
    }
}

static class Program
{
    static readonly Size Canvas = new(800, 450);
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");

    static void Bind(Shop game, UiLayout ui)
    {
        var m = game.Money;
        ui.Set("title", $"COPPER WORKS     /     LEVEL {m.Level}");
        ui.Set("balance", $"{m.Coins} coins     +{m.Level + 1} per tick");
        ui.Set("buy", $"Upgrade for {game.Cost}", enabled: m.Coins >= game.Cost);
        ui.Set("accent", "Change accent", windowOnly: true);
        ui.Set("hint", "Use arrows and Enter or click an upgrade", visible: !m.Asking);
        ui.Set("dialog", visible: m.Asking);
        ui.Set("question", $"Spend {game.Cost} coins to upgrade?");
        ui.Set("yes", "Confirm");
        ui.Set("no", "Cancel");
    }

    static void Background(Shop game, Frame2D frame) => frame.Begin(Canvas.Width, Canvas.Height);

    static int Main(string[] args)
    {
        bool warm = true;
        bool Paint(Frame2D frame, UiElement item)
        {
            if (item.Name == "root") frame.Rectangle(item.Bounds, Color.FromArgb(12, 20, 34));
            else if (item.Name == "dialog") frame.Rectangle(item.Bounds, Color.FromArgb(43, 61, 82));
            else if (item.Name == "title")
                frame.Text(item.Text, item.Bounds, "Segoe UI", 17, warm ? Color.Gold : Color.Aquamarine, true);
            else if (item.Kind != "stack" || item.Name == "card") return false;
            return true;
        }

        PlaySession<Shop, Order> Start(Shop game, Recording<Order>? tape, Action<string> sound)
        {
            void Step(ControlState controls, Order input)
            {
                tape?.Append(input);
                game.Step(input);
            }
            void Reset()
            {
                game = new Shop(Data("level"));
                tape?.Clear();
            }
            return new(() => game, Step, Reset, Background)
            {
                WindowButton = name => { if (name == "accent") warm = !warm; }
            };
        }

        var controls = new InputProfile<Order>(Data("input"), ["restart", "close"], [], state => default);
        return new GameCli<Shop, Order>
        {
            DefaultScene = Data("level"),
            Load = file => new Shop(file),
            RegisterComponents = Shop.Register,
            Inspect = (game, id) => game.Money,
            Ui = new(Data("ui"), Canvas, Bind, (name, input) => input with { Button = name })
                { DrawElement = Paint },
            Controls = controls,
            DrawFrame = Background,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<Shop, Order>("Copper Works", Canvas, controls, Start),
        }.RunApp(args);
    }
}
```

### `data/level.json`
```json
{
  "format": 1,
  "resources": { "shop.wallet": { "coins": 0, "level": 0, "asking": false } },
  "entities": []
}
```

### `data/input.json`
```json
{
  "format": 1,
  "buttons": {
    "up": ["Up", "Pad.Up"], "down": ["Down", "Pad.Down"],
    "left": ["Left", "Pad.Left"], "right": ["Right", "Pad.Right"],
    "confirm": ["Enter", "Pad.A"], "restart": ["R", "Pad.Y"], "close": ["Escape", "Pad.Back"]
  },
  "axes": {}
}
```

### `data/ui.json`
```json
{
  "format": 1,
  "root": { "kind": "box", "name": "root", "children": [
    { "kind": "stack", "name": "card", "axis": "vertical", "anchor": "center",
      "width": 536, "height": 390, "padding": 24, "gap": 12, "children": [
        { "kind": "text", "name": "title", "height": 28 },
        { "kind": "text", "name": "balance", "height": 46 },
        { "kind": "stack", "name": "actions", "axis": "horizontal", "gap": 16, "height": 58, "children": [
          { "kind": "button", "name": "buy", "next": { "right": "accent" } },
          { "kind": "button", "name": "accent" }
        ] },
        { "kind": "text", "name": "hint" }
      ] },
    { "kind": "stack", "name": "dialog", "axis": "vertical", "blocks": true, "anchor": "center",
      "y": 73, "width": 488, "height": 156, "padding": 18, "gap": 10, "children": [
        { "kind": "text", "name": "question", "height": 46 },
        { "kind": "stack", "name": "choices", "axis": "horizontal", "gap": 12, "children": [
          { "kind": "button", "name": "yes" },
          { "kind": "button", "name": "no" }
        ] }
      ] }
  ] }
}
```

### `data/checks.json`
```json
[
  { "tick": 8, "expect": { "coins": 8, "level": 0 },
    "frame": [{ "name": "buy", "topAt": { "x": 274, "y": 181 } }] },
  { "tick": 9, "expect": { "asking": true },
    "frame": [{ "name": "yes", "inside": { "x": 0, "y": 0, "width": 800, "height": 450 } }] },
  { "tick": 10, "expect": { "coins": 3, "level": 1, "asking": false } }
]
```

## Try the shop

Run each command in ShopDemo. Choose new filenames for each recording and trace.

```sh
dotnet run -- validate
dotnet run -- ui --ticks 8 --name buy
dotnet run -- ui --ticks 8 --at 274,181 --limit 2
dotnet run -- ui --ticks 8 --size 1080x1920
dotnet run -- ui --ticks 8 --press buy --record offer.json
dotnet run -- ui --replay offer.json --press yes --record sale.json
dotnet run -- run --replay sale.json
dotnet run -- verify --replay sale.json --checks data/checks.json
dotnet run -- trace --replay sale.json --out sale.jsonl
dotnet run -- render --replay offer.json --out offer.png
dotnet run -- play --record live.json
```

At tick 8 the upgrade becomes affordable. Opening the dialog blocks both buttons behind it.
Confirming pays eight coins before the next income of two. Check that the press, run and verify
hashes agree at tick 10. In the window, try the arrow keys and Enter or the D-pad and A.
Changing the title color affects this window alone. Escape closes it.

## Layout and input rules

- Assign `GameCli.Ui` to opt in. Use a unique, case-sensitive name and a kind on every node.
  The root uses the canvas as its parent. Boxes overlay children in file order. Stacks require
  `axis` (`horizontal` or `vertical`). Containers accept `padding`, stacks also accept `gap` and
  `align` (`start`, `center`, `end`) for spare space along the axis. Hidden children leave no gaps.
- Width and height take whole pixels, percentages such as `"33.3%"` of the padded parent
  (rounded down), or `"fill"` (default). A stack allocates fixed lengths and gaps first.
  Remaining whole pixels are split equally among fills, with leftovers assigned in file order.
  On overflow fills shrink to zero and fixed sizes survive. Parents do not clip. The canvas
  clips hits. A button needs some exposed area. Pixel values range from 0 to 1,000,000.
- `anchor` defaults to `topLeft`. Also use `top`, `topRight`, `left`, `center`, `right`,
  `bottomLeft`, `bottom`, `bottomRight`. In a stack only the cross-axis anchor applies.
  Signed `x` and `y` offsets come last. Text never changes the geometry.
- Bind reads the current world. Each pass starts with empty text and visible, enabled nodes.
  Visibility and disabling propagate to descendants. Return true from `DrawElement` to draw
  that element yourself, using its bounds and flags. Every element has a named frame group.
- A visible container with `blocks: true` shields all earlier buttons, even outside the panel.
  Later buttons win in overlaps, including disabled ones. Release over the same active button
  to click. Losing window focus cancels pending input.
- Focus starts on the first available button. If it becomes disabled, it keeps its outline
  and ignores confirmation until enabled again. You can move away from it. Outside lists,
  navigation skips disabled buttons. Inside lists, arrows and the D-pad can focus a disabled
  button. Moving along the list skips rows with no visible button, including when entering
  the list or starting without focus. Closing a blocking panel restores the previous focus,
  one panel at a time.
  If the focused or restored button is hidden, focus moves to the next available button
  in file order, or the previous one if none follows.
- Navigation uses the nearest center in the requested half-plane, breaking ties in file order.
  A `next` link to a focusable button takes priority. Override
  `UiProfile.Actions` to select other existing input button names.
- `ui` lists elements in file order. `--at x,y` returns frontmost first and tests at that point.
  Page with `--from` and `--limit`. `--size WxH` changes only this calculation.
  `reason` can be `hidden`, `disabled`, `blocked`, `covered`, `offscreen` or `notButton`.
  A window-only button reports `windowOnly` and needs a session handler.
- `--press NAME` takes one step after the selected replay prefix. With no `--ticks` the prefix
  ends at the last replay tick. The conversion receives the original next input (default after
  the end). `changed` lists differences in top-level public state. `--record` saves the prefix
  and converted input. Record the resolved input once per simulated step in the SDL session.
  Keep the menu state in registered game data if it affects simulation. Focus, hover and clicks
  stay outside the world. The existing Click and Pointer callbacks still receive raw logical input.

## Expand the shop to the window

Start with the files in **A shop with named buttons** above. Keep the 800×450 `Canvas`,
the SDL command, the UI profile and the layout. Make just these two edits to `Program.cs`.

1. Add this line to the `GameCli<Shop, Order>` initializer, above `DefaultScene`.

```csharp
            Expansion = new CanvasExpansion(Canvas),
```

2. Replace the entire `Background` method with this method.

```csharp
    static void Background(Shop game, Frame2D frame)
    {
        var size = frame.CanvasSize;
        frame.Begin(size.Width, size.Height);
    }
```

From ShopDemo, run `dotnet run -- play` and resize the window. The root already fills
the canvas. The card and dialog stay centered. Use the same `frame.CanvasSize` before
`Begin` in a `DrawBetweenTicks` callback if you have one. Passing a different size
reports both dimensions. `validate` records a wide frame and a tall frame in memory to check this. Expansion requires a 2D SDL view. Fixed-size 3D scene textures
and legacy Windows views cannot expand.

The base canvas stays visible. The smaller ratio of drawable pixels to base units sets
the scale. Only the longer relative axis grows. The engine rounds to the nearest canvas
unit and spreads the rounding difference across the output to avoid seams. To stop at a
maximum and center the canvas between margins, use
`Expansion = new CanvasExpansion(Canvas, new Size(1200, 1500)),` instead. Both limits
must cover the base. Without a maximum the dimensions can grow up to the integer range.
The PNG writer still accepts up to 16384 pixels on each axis.

With expansion enabled, `--size` on `ui`, `frame`, `verify` and `render` supplies **drawable
window pixels**. Omit it to use the base size. The results include `window` in pixels and
`canvas` in drawing units. Bounds, `--at` and frame assertions use canvas units. A
1080×1920 portrait window gives an 800×1422 canvas. Save this as `portrait.json`
in ShopDemo to check the upgrade button at tick 8.

```json
[
  { "tick": 8, "frame": [
    { "name": "buy", "visible": true,
      "inside": { "x": 0, "y": 0, "width": 800, "height": 1422 },
      "topAt": { "x": 274, "y": 667 } }
  ] }
]
```

```sh
dotnet run -- ui --size 1080x1920 --ticks 8 --name buy
dotnet run -- frame --size 1080x1920 --ticks 8 --name buy
dotnet run -- verify --size 1080x1920 --checks portrait.json
dotnet run -- render --size 1080x1920 --ticks 8 --out portrait.png
```

The PNG uses the requested window dimensions. In play, pointer and click positions map
through the last displayed canvas. Resizing releases a held button. Focus and completed
presses survive if the target is still available. Keep the visible area out of game rules,
world state, inputs and recordings. Record the resolved action such as `buy`, never the
window dimensions or the pointer position. Replaying a purchase must give the same state
hash on every display.

## Build a shop with a scrolling list

Create a fresh starter with `dotnet engine.dll new --template starter --name ListShop --out ListShop`.
In ListShop, remove `Program.Windows.cs`, keep the project, libraries and fonts, and replace the five
files below. The shop has 50 kits. Each costs one coin. A purchase records the kit ID, so replay
does not require a wheel, focus or a particular window size.

### `Program.cs`
```csharp
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

readonly record struct Order(string? Kit);
sealed class Basket
{
    public int Coins { get; set; }
    public string? Last { get; set; }
}

sealed class Shop : Simulation<Order>
{
    public Basket Items => World.GetResource<Basket>();
    public static readonly string[] Kits = Enumerable.Range(1, 50).Select(i => $"kit-{i:D2}").ToArray();
    public static void Register(ComponentRegistry r) => r.RegisterResource<Basket>("shop.basket");

    public Shop(string file) : base(60)
    {
        Register(Components);
        LoadScene(File.ReadAllText(file));
        BindKit = Bind;
    }

    public Action<UiRow> BindKit { get; }
    void Bind(UiRow row)
    {
        row.Set("title", row.Key);
        row.Set("buy", "Buy", enabled: Items.Coins > 0);
    }

    protected override void Update(Order order)
    {
        if (order.Kit is not { } id || Items.Coins == 0 || !Kits.Contains(id)) return;
        Items.Last = id;
        Items.Coins--;
    }
}

static class Program
{
    static readonly Size Canvas = new(800, 450);
    static readonly UiKeys Keys = new(Shop.Kits);
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");

    static void Draw(Shop game, Frame2D frame)
    {
        var size = frame.CanvasSize;
        frame.Begin(size.Width, size.Height);
    }

    static PlaySession<Shop, Order> Start(Shop game, Recording<Order>? tape, Action<string> sound)
    {
        void Step(ControlState state, Order input)
        {
            tape?.Append(input);
            game.Step(input);
        }
        void Reset()
        {
            game = new Shop(Data("level"));
            tape?.Clear();
        }
        return new(() => game, Step, Reset, Draw);
    }

    static int Main(string[] args)
    {
        var controls = new InputProfile<Order>(Data("input"), ["restart", "close"], [], state => default);
        return new GameCli<Shop, Order>
        {
            DefaultScene = Data("level"), Load = file => new Shop(file),
            RegisterComponents = Shop.Register, Inspect = (game, id) => game.Items,
            Ui = new(Data("ui"), Canvas,
                (game, ui) => ui.BindList("kits", Keys, game.BindKit),
                (name, input) => new Order(Uri.UnescapeDataString(name.Split('/')[1]))),
            Controls = controls, Expansion = new CanvasExpansion(Canvas), DrawFrame = Draw,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<Shop, Order>("Kit shop", Canvas, controls, Start),
        }.RunApp(args);
    }
}
```

### `data/level.json`
```json
{
  "format": 1,
  "resources": { "shop.basket": { "coins": 5, "last": null } },
  "entities": []
}
```

### `data/input.json`
```json
{
  "format": 1,
  "buttons": {
    "up": ["Up", "Pad.Up"], "down": ["Down", "Pad.Down"],
    "left": ["Left", "Pad.Left"], "right": ["Right", "Pad.Right"],
    "confirm": ["Enter", "Pad.A"], "restart": ["R", "Pad.Y"], "close": ["Escape", "Pad.Back"]
  },
  "axes": {}
}
```

### `data/ui.json`
```json
{
  "format": 1,
  "root": { "kind": "box", "name": "background", "children": [
    { "kind": "list", "name": "kits", "anchor": "center", "width": 600, "height": "80%",
      "axis": "vertical", "padding": 12, "gap": 6, "itemSize": 42,
      "item": { "kind": "stack", "axis": "horizontal", "name": "row", "children": [
        { "kind": "text", "name": "title" },
        { "kind": "button", "name": "buy", "width": 140 }
      ] }
    }
  ] }
}
```

### `data/checks.json`
```json
[
  { "tick": 0, "frame": [
    { "name": "kits/kit-50/buy", "visible": true,
      "inside": { "x": 548, "y": 351, "width": 140, "height": 42 },
      "topAt": { "x": 600, "y": 370 } }
  ] }
]
```

From ListShop, run the following commands. In `play`, use the wheel over the list or move
with arrows or the D-pad. Enter or Pad.A buys the focused kit. Escape closes the window.
The bar shows the current position. The first named query returns `scrolledOut`. The last
two commands should report the same hash and four coins. Choose unused output names.

```sh
dotnet run -- validate
dotnet run -- play
dotnet run -- ui --name kits/kit-50/buy
dotnet run -- ui --size 1080x1920 --reveal kits/kit-50/buy
dotnet run -- frame --reveal kits/kit-50/buy --name kits/kit-50/buy
dotnet run -- render --reveal kits/kit-50/buy --out kits.png
dotnet run -- verify --reveal kits/kit-50/buy --checks data/checks.json
dotnet run -- ui --reveal kits/kit-50/buy --press kits/kit-50/buy --record sale.json
dotnet run -- run --replay sale.json
```

- Use `axis` set to `vertical` or `horizontal`. Each `item` gets the same positive
  `itemSize` along that axis, in canvas units. Place a box, stack, text or button
  inside the slot. The slot and padded list clip drawing and hits. Nested lists
  and variable item sizes are unsupported. Keep `blocks: true` outside the item template.
- Build a new `UiKeys` only when the keys or their order change. Keys are unique,
  nonblank, case-sensitive strings. `BindList` calls the row binder for visible
  slots, explicit lookups and offscreen rows examined during navigation.
  Use `row.Key` for identity and `row.Index` for
  the current zero-based position. Call `row.Set` with a local field name in the binder.
  `UiLayout.Set` rejects full item names. Cache unchanged
  strings and callbacks. Keep binders free of side effects.
- `UiLayout.ItemName(list, key, field)` joins three URI-escaped components with
  `/`. A key of `iron/ore` becomes `kits/iron%2Fore/buy`. The press callback,
  frame names and queries share this spelling. Static names cannot shadow an item.
- `ui` lists only the current page of rows. Its `lists` array gives each list's
  `name`, `total`, `offset`, `firstKey` and `lastKey`. Use `--reveal LIST/KEY/FIELD`
  on each command to align a row to the start, clamped at the end. This also works
  with `verify --cases`. A named button inherits hidden and disabled states even off the
  current page. Only a button rejected as `scrolledOut` gets a `--reveal` hint. A clipped
  button only receives hits on its visible part.
  `UiLayout.Scroll` takes a signed distance in canvas units. Adding or removing
  earlier rows preserves the leading key and its offset when the range allows it.
  For a list without buttons, bind your own keys to `UiLayout.Scroll` to scroll by keyboard.

## Measure text and fix overflow

Create a new starter with `dotnet engine.dll new --template starter --name Labels --out Labels`.
In Labels, remove `Program.Windows.cs`, keep the starter game, level and fonts, and replace
the following four files. The list has 50 entries and the last description is too wide.
The Go button records one ordinary rightward step.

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
    static readonly UiKeys Keys = new(Enumerable.Range(1, 50).Select(i => $"pack-{i}"));
    static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");

    static void Bind(Demo game, UiLayout ui)
    {
        ui.Set("go", "Go");
        ui.Set("hidden", "Never show this", visible: false);
        ui.BindList("packs", Keys, row => row.Set("title", row.Index == 49
            ? "Carry the lantern across the river before dark." : "여행 준비  " + row.Key));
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
        return new(() => game, Step, Reset, Draw);
    }

    static int Main(string[] args)
    {
        var controls = new InputProfile<Input>(Data("input"), ["restart", "close"], [], state => default);
        return new GameCli<Demo, Input>
        {
            DefaultScene = Data("level"), Load = file => new Demo(File.ReadAllText(file)),
            RegisterComponents = Demo.RegisterComponents, Inspect = (game, id) => game.Snapshot(id),
            Ui = new(Data("ui"), Canvas, Bind, (name, input) => new Input(true)),
            Controls = controls, Expansion = new CanvasExpansion(Canvas), DrawFrame = Draw,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<Demo, Input>("Labels", Canvas, controls, Start),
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
    { "kind": "list", "name": "packs", "axis": "vertical", "anchor": "center",
      "width": 220, "height": 312, "itemSize": 104,
      "item": { "kind": "text", "name": "title", "font": "Segoe UI",
                "fontSize": 18, "bold": false, "align": "start", "wrap": false } },
    { "kind": "button", "name": "go", "anchor": "bottom", "width": 100, "height": 50,
      "fontSize": 20, "bold": true, "align": "center" },
    { "kind": "text", "name": "hidden", "width": 1, "height": 1 }
  ] }
}
```

### `data/checks.json`
```json
[{"tick":1,"frame":[{"name":"packs/pack-50/title","textFits":true}]}]
```

Build the game and run these commands from the project directory.

```sh
dotnet build -c Release -p:EngineHeadless=true
dotnet bin/Release/net10.0/Labels.dll ui --measure true
dotnet bin/Release/net10.0/Labels.dll ui --overflow true
dotnet bin/Release/net10.0/Labels.dll ui --press go --record step.json
dotnet bin/Release/net10.0/Labels.dll verify --replay step.json --reveal packs/pack-50/title --checks data/checks.json
```

Both the overflow scan and the frame check should exit 1. The scan names
`packs/pack-50/title` even on the first page. Change `"wrap": false` to `"wrap": true` in
`data/ui.json`, rebuild with the same command and repeat the scan and the check.
Both should exit 0. Keep the same recording. Inspect the new lines with
`dotnet bin/Release/net10.0/Labels.dll ui --name packs/pack-50/title --measure true`.

- Text and buttons accept `font` (registered family), `fontSize` (1 to 1024 logical
  pixels), `bold`, `align` (`start`, `center` or `end`) and `wrap`. The defaults are
  Segoe UI, the smaller of 20 and 65% of the height, bold on buttons only, centered,
  with wrapping off. Wrapping preserves explicit line breaks, drops trailing spaces
  and prefers spaces between words, including Korean. Non-breaking spaces (U+00A0
  and U+202F) keep their width and bind both neighbors. Han and kana can break between
  characters. Long words break at grapheme boundaries. A punctuation pair or a single
  grapheme can still be too wide. Right-to-left layout and contextual shaping are unsupported.
- `ui --measure true` adds `measurement` to returned text and buttons with content.
  Wrapped labels include it automatically. Plain queries for legacy labels keep fonts closed.
  `boxWidth`, `boxHeight`, `requiredWidth`, `requiredHeight`, `overflowX` and `overflowY` are
  canvas pixels. The required width includes spacing and font overhang allowances.
  A label that overflows on the canvas still reports overflow even if it happens to fit
  at a particular window size.
  Check `lines`, `lineCount`, `lineHeight`, `missingFonts` and `missingCodePoints` before
  changing the box. Missing families count as problems even when a fallback renders.
  `measurementSource` is `layout` or `defaults`. With a DrawElement hook, `customLayout`
  or `customDefaults` reports the declared style or defaults. Match the callback's
  font, size, weight and box in the layout for a meaningful check.
- `ui --overflow true` checks every bound label including off-page list rows, excluding
  hidden items. Use `--from` and `--limit` to page through problems. Exit 1 covers the
  entire scan, even when the returned page is empty. A frame check uses a visible UI
  name, so reveal an off-page row first. Missing font files or SDL libraries leave
  `ui` and `frame` usable with a `measurementError` when measurement was needed.
  The scan and `textFits` fail if they cannot measure. Restore the game runtime,
  `data/fonts.json` and its font files before rendering wrapped text.
- Layout, line breaks and measurement results are for presentation only. Keep them
  out of the world, input decisions and recordings. Changing a box must leave a
  recorded action and the resulting state hash unchanged.
