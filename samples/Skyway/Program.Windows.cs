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
        audio.Load("core", Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"));
        bool paused = false;
        GameWindow window = null!;
        void Restart()
        {
            game = game.Restart();
            tape?.Clear();
            paused = false;
        }
        void Step(ControlState actions, Drive input)
        {
            if (actions.Pressed("mute")) audio.Muted = !audio.Muted;
            if (actions.Pressed("pause") || window.Clicked(SkyView.Pause))
            {
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (paused || game.Finished) return;
            int before = game.Collected;
            tape?.Append(input);
            game.Step(input);
            if (game.Collected > before) audio.Play("core");
        }
        using var host = GameWindow.WithControls("SKYWAY", SkyView.Size, game.TickRate, Controls, Step,
            g => view.Draw(g, game, paused, window.Pointer, audio.Muted), Restart);
        window = host;
        window.Run();
    }
}
