using System.Drawing;
using Engine.Controls;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

public sealed record UiActions(string Up = "up", string Down = "down", string Left = "left",
    string Right = "right", string Confirm = "confirm")
{
    internal void Validate(ControlState state)
    {
        foreach (var action in new[] { Up, Down, Left, Right, Confirm }) state.Down(action);
    }
}

/// <summary>Opt in once. Bind reads game state, Press converts one activation to an ordinary game input.</summary>
public sealed record UiProfile<TGame, TInput>(string File, Size Canvas, Action<TGame, UiLayout> Bind,
    Func<string, TInput, TInput> Press) where TGame : Simulation<TInput> where TInput : struct
{
    public UiProfile(string file, Size canvas, Func<string, TInput, TInput> press)
        : this(file, canvas, static (_, _) => { }, press) { }

    /// <summary>Map the field name, committed text and current input to one replayable step.</summary>
    public Func<string, string, TInput, TInput>? Submit { get; init; }
    public LanguageFiles? Languages { get; init; }
    public UiActions Actions { get; init; } = new();
    public Func<Frame2D, UiElement, bool>? DrawElement { get; init; }
}

internal interface IUiWindow<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    UiSession<TGame, TInput>? Ui { set; }
    CanvasExpansion? Expansion { set; }
}

internal sealed class UiSession<TGame, TInput>(UiProfile<TGame, TInput> profile) : IDisposable
    where TGame : Simulation<TInput> where TInput : struct
{
    // Load only on use. Checking a recorded run without screen assertions needs no presentation data.
    private UiLayout? layout;
    public RenderCommand? Render { get; init; }
    public bool StrictText { get; init; }
    public string? Language { get; init; }
    public UiLayout Layout => layout ??= Load();
    public void Dispose() => layout?.CloseFonts();

    private UiLayout Load()
    {
        var result = UiLayout.Parse(File.ReadAllText(GameData.Resolve(profile.File)));
        if (result.Inputs.Length != 0 && profile.Submit == null)
            throw new InvalidDataException($"Provide UiProfile.Submit for input '{result.Inputs[0].Name}'.");
        result.Configure(profile.Languages, profile.File, Language);
        result.OpenFonts = Render?.OpenFonts;
        result.StrictText = StrictText;
        result.CustomPaint = profile.DrawElement != null;
        return result;
    }
    public CanvasView? View { get; set; }
    public string? Reveal { get; init; }
    public string? Draft { get; init; }
    public string? Text { get; init; }
    private bool previewed;
    public Size Canvas => View?.Canvas ?? profile.Canvas;
    public UiActions Actions => profile.Actions;

    public void Refresh(TGame game, Size? size = null)
    {
        Layout.ResetBindings();
        profile.Bind(game, Layout);
        if (View is { } view) Layout.ArrangeCanvas(view.Canvas);
        else Layout.Arrange(size ?? Canvas);
        if (Reveal != null) Layout.Reveal(Reveal);
        if (!previewed && Draft != null)
        {
            var item = Layout[Draft];
            if (item.Input is not { } field || !item.CanPress)
                throw new ArgumentException($"Cannot preview input '{Draft}' ({item.Reason ?? "notInput"}).");
            if (field.Check(Text!, out var value) is { } reason)
                throw new ArgumentException($"Invalid draft for '{Draft}' ({reason}).");
            Layout.BeginEdit(item, value);
            previewed = true;
        }
    }

    public string Inspect(TGame game, Size? size = null)
    {
        string hash = game.StateHash();
        Refresh(game, size);
        if (hash != game.StateHash()) throw new InvalidDataException("UI binding changed the game state.");
        return hash;
    }

    public void Draw(TGame game, Frame2D frame, PointF? pointer = null)
    {
        if (frame.Width != Canvas.Width || frame.Height != Canvas.Height)
            throw new ArgumentException("UI canvas must match Frame2D.Begin.");
        Refresh(game);
        Layout.Hover(pointer);
        Layout.Draw(frame, profile.DrawElement);
    }

    internal TInput Submit(UiElement item, string value, TInput original) =>
        profile.Submit!(item.Name, value, original);

    public TInput Press(UiElement item, TInput original)
    {
        if (!item.CanPress || item.WindowOnly) throw new ArgumentException($"Cannot record '{item.Name}'.");
        return profile.Press(item.Name, original);
    }

    public TInput Tick(TGame game, ControlState state, TInput original, Action<string>? windowButton)
    {
        Refresh(game);
        var a = profile.Actions;
        if (state.Pressed(a.Up)) Layout.Navigate("up");
        if (state.Pressed(a.Down)) Layout.Navigate("down");
        if (state.Pressed(a.Left)) Layout.Navigate("left");
        if (state.Pressed(a.Right)) Layout.Navigate("right");
        if (state.Pressed(a.Confirm)) Layout.Confirm();
        if (!Layout.TakeActivation(out var action)) return original;
        if (action.Field != null) return Submit(action.Field, action.Value!, original);
        var item = action.Target;
        if (!item.WindowOnly) return Press(item, original);
        if (windowButton == null) throw new ArgumentException("Provide PlaySession.WindowButton for window-only buttons.");
        windowButton(item.Name);
        return original;
    }
}
