using Engine.Core;
using Engine.Controls;
using Engine.Windows;

namespace Skyway;

internal static partial class Program
{
    internal static void Play(SkyView view, SkyGame game, Recording<Drive>? tape)
    {
        ApplicationConfiguration.Initialize();
        using var audio = new SoundBank();
        foreach (var (name, file) in Sounds.Load()) audio.Load(name, file);
        var session = CreateSession(game, tape, name => audio.Play(name));
        GameWindow window = null!;
        var frame = new Engine.Rendering.Frame2D();
        void Step(ControlState actions, Drive input)
        {
            if (window.Clicked(SkyView.Pause)) session.Click!(SkyView.Pause.Location);
            session.Step(actions, input);
        }
        void Draw(Graphics g)
        {
            session.Pointer!(window.Pointer);
            session.DrawFrame(session.Current(), frame);
            frame.End();
            view.Paint(g, session.Current(), frame);
        }
        using var host = GameWindow.WithControls("SKYWAY", SkyView.Size, game.TickRate, Controls, Step, Draw, session.Restart);
        window = host;
        window.Run();
    }
}
