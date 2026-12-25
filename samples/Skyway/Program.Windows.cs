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
        var track = Sounds.Start(game);
        bool paused = false;
        GameWindow window = null!;
        void Restart()
        {
            game = game.Restart();
            track = Sounds.Start(game);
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
            tape?.Append(input);
            game.Step(input);
            foreach (string sound in track.Collect()) audio.Play(sound);
        }
        using var host = GameWindow.WithControls("SKYWAY", SkyView.Size, game.TickRate, Controls, Step,
            g => view.Draw(g, game, paused, window.Pointer, audio.Muted), Restart);
        window = host;
        window.Run();
    }
}
