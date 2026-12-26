using Engine.Core;
using Engine.Controls;
using Engine.Windows;
using Input = Sunpost.Control;

namespace Sunpost;

internal static partial class Program
{
    private static void Play(CourierGame game, Recording<Input>? record)
    {
        ApplicationConfiguration.Initialize();
        using var city = new CityView();
        using var audio = new SoundBank();
        foreach (var (name, file) in Sounds.Load()) audio.Load(name, file);
        var session = CreateSession(game, record, name => audio.Play(name));
        GameWindow window = null!;
        var frame = new Engine.Rendering.Frame2D();
        void Step(ControlState actions, Input input)
        {
            if (window.Clicked(CityView.Pause)) session.Click!(CityView.Pause.Location);
            session.Step(actions, input);
        }
        void Draw(Graphics g)
        {
            session.Pointer!(window.Pointer);
            session.DrawFrame(session.Current(), frame);
            frame.End();
            city.Paint(g, frame);
        }
        using var host = GameWindow.WithControls("SUNPOST", CityView.Size, game.TickRate, Controls, Step,
            Draw, session.Restart);
        window = host;
        window.Run();
    }
}
