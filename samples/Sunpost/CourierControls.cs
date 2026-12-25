using Engine.Controls;

namespace Sunpost;

internal static class CourierControls
{
    public static InputProfile<Control> Create(string file) => new(file,
        ["jump", "pause", "mute", "save", "load", "restart", "close"], ["move"],
        state => new Control(state.Direction("move"), state.Down("jump")));
}
