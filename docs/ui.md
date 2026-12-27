# A shop with named buttons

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
  and ignores confirmation until enabled again. You can move away from it. Navigation skips
  disabled buttons. Closing a blocking panel restores the previous focus, one panel at a time.
  If the focused or restored button is hidden, focus moves to the next available button
  in file order, or the previous one if none follows.
- Navigation uses the nearest center in the requested half-plane, breaking ties in file order.
  A valid enabled `next` link takes priority. Override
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
reports both dimensions. Expansion requires a 2D SDL view. Fixed-size 3D scene textures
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
