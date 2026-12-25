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
        var track = Sounds.Start(game);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIOnlyGameEngine", "Sunpost");
        var slot = new SaveSlot<Journey>(Path.Combine(folder, "journey-v2.json"), Journey.Version);
        var tape = record ?? new Recording<Input>();
        bool paused = false;
        int remaining = 0;
        string note = "";
        GameWindow window = null!;
        void Notify(string message) { note = message; remaining = 100; }
        void Restart()
        {
            game = game.Restart();
            track = Sounds.Start(game);
            tape.Clear();
            paused = false;
            remaining = 0;
        }
        void Step(ControlState actions, Input input)
        {
            if (remaining > 0) remaining--;
            if (actions.Pressed("mute"))
            {
                audio.Muted = !audio.Muted;
                Notify(audio.Muted ? "효과음 꺼짐" : "효과음 켜짐");
            }
            if (actions.Pressed("pause") || window.Clicked(CityView.Pause))
            {
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (actions.Pressed("save") || actions.Pressed("load"))
            {
                try
                {
                    if (actions.Pressed("save"))
                    {
                        slot.Write(game.Save(tape));
                        Notify("진행 상황 저장 완료");
                    }
                    else if (slot.Exists)
                    {
                        game = CourierGame.Resume(game.SceneJson, slot.Read(), out var loaded);
                        track = Sounds.Start(game);
                        tape.Clear();
                        foreach (var segment in loaded.Segments)
                            for (int i = 0; i < segment.Ticks; i++) tape.Append(segment.Input);
                        paused = true;
                        Notify("불러오기 완료");
                    }
                    else if (File.Exists(Path.Combine(folder, "journey.json")))
                        Notify("이전 버전 저장은 새 씬에서 열 수 없습니다");
                    else Notify("저장된 게임이 없습니다");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Notify("저장 파일을 확인해 주세요");
                }
                return;
            }
            if (game.Finished || paused) return;
            if (game.Tick == 0 && input == default) return;
            tape.Append(input);
            game.Step(input);
            foreach (string sound in track.Collect()) audio.Play(sound);
        }

        using var host = GameWindow.WithControls("SUNPOST", CityView.Size, game.TickRate, Controls, Step,
            g => city.Draw(g, game, paused, window.Pointer, remaining > 0 ? note : ""), Restart);
        window = host;
        window.Run();
    }
}
