using Engine.Cli;
using Engine.Core;
using Engine.Windows;
using Input = Sunpost.Control;

namespace Sunpost;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => new GameCli<CourierGame, Input>
    {
        RegisterComponents = CourierGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Load = CourierGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        Capture = (game, path) =>
        {
            using var view = new CityView();
            GameWindow.SavePng(CityView.Size, path, g => view.Draw(g, game));
        },
        Play = Play
    }.Run(args.Length == 0 ? ["play"] : args);

    private static void Play(CourierGame game, Recording<Input>? record)
    {
        ApplicationConfiguration.Initialize();
        using var city = new CityView();
        using var audio = new SoundBank();
        audio.Load("letter", Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"));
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
            tape.Clear();
            paused = false;
            remaining = 0;
        }
        void Step(IReadOnlySet<Keys> keys)
        {
            if (remaining > 0) remaining--;
            if (window.Pressed(Keys.M))
            {
                audio.Muted = !audio.Muted;
                Notify(audio.Muted ? "효과음 꺼짐" : "효과음 켜짐");
            }
            if (window.Pressed(Keys.P) || window.Clicked(CityView.Pause))
            {
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (window.Pressed(Keys.F5) || window.Pressed(Keys.F9))
            {
                try
                {
                    if (window.Pressed(Keys.F5))
                    {
                        slot.Write(game.Save(tape));
                        Notify("진행 상황 저장 완료");
                    }
                    else if (slot.Exists)
                    {
                        game = CourierGame.Resume(game.SceneJson, slot.Read(), out var loaded);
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
            int Axis(Keys a, Keys b) => keys.Contains(a) || keys.Contains(b) ? 1 : 0;
            var input = new Input(Axis(Keys.D, Keys.Right) - Axis(Keys.A, Keys.Left),
                keys.Contains(Keys.Space) || window.Pressed(Keys.Space) || keys.Contains(Keys.Up));
            if (game.Tick == 0 && input == default) return;
            int before = game.Taken;
            tape.Append(input);
            game.Step(input);
            if (game.Taken > before) audio.Play("letter");
        }

        using var host = new GameWindow("SUNPOST", CityView.Size, game.TickRate, Step,
            g => city.Draw(g, game, paused, window.Pointer, remaining > 0 ? note : ""), Restart);
        window = host;
        window.Run();
    }
}
