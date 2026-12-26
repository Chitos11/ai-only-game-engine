using System.Drawing;
using Engine.Core;
using Engine.Gpu;
using Engine.Cli;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif
using Input = Sunpost.Control;

namespace Sunpost;

internal static partial class Program
{
    private static readonly InputProfile<Input> Controls = CourierControls.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"));

    private static readonly SoundProfile<CourierGame, Control> Sounds = CourierSounds.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"));

    static void Images(FrameDevice device) => device.RegisterImage("courier", 100, 20, CourierArt.Rgba());

    private static PlaySession<CourierGame, Input> CreateSession(CourierGame game, Recording<Input>? record, Action<string> play)
    {
        var track = Sounds.Start(game);
        var motion = new CityMotion();
        PointF? pointer = null;
        bool clicked = false;
        var levels = new AudioLevels();
        var tape = record ?? new Recording<Input>();
        bool paused = false;
        int remaining = 0;
        string note = "";
        void Notify(string message) { note = message; remaining = 100; }
        void Restart()
        {
            game = game.Restart();
            track = Sounds.Start(game);
            tape.Clear();
            motion.Clear();
            clicked = paused = false;
            remaining = 0;
        }
        void Step(ControlState actions, Input input)
        {
            if (remaining > 0) remaining--;
            if (actions.Pressed("mute"))
            {
                levels.Muted = !levels.Muted;
                Notify(levels.Muted ? "효과음 꺼짐" : "효과음 켜짐");
            }
            bool pause = actions.Pressed("pause") || clicked;
            clicked = false;
            if (pause)
            {
                motion.Clear();
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (actions.Pressed("save") || actions.Pressed("load"))
            {
                try
                {
                    if (OperatingSystem.IsLinux() &&
                        !Path.IsPathFullyQualified(Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "") &&
                        !Directory.Exists(Environment.GetEnvironmentVariable("HOME")))
                        throw new IOException("No home directory.");
                    string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                        Environment.SpecialFolderOption.Create);
                    // The interactive check owns a temporary directory. Never fall back to the player's slot.
                    if (Environment.GetEnvironmentVariable("SUNPOST_DESKTOP_CHECK") is string scratch)
                    {
                        if (!scratch.StartsWith("desktop-check-", StringComparison.Ordinal) ||
                            scratch != Path.GetFileName(scratch)) throw new IOException("Invalid check directory.");
                        root = Path.Combine(Path.GetTempPath(), scratch);
                        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("Missing check directory.");
                    }
                    if (!Path.IsPathFullyQualified(root)) throw new IOException("No local data directory.");
                    string folder = Path.Combine(root, "AIOnlyGameEngine", "Sunpost");
                    var slot = new SaveSlot<Journey>(Path.Combine(folder, "journey-v2.json"), Journey.Version);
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
                        motion.Clear();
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
            motion.Remember(game);
            tape.Append(input);
            game.Step(input);
            foreach (string sound in track.Collect())
                if (!levels.Muted) play(sound);
        }

        string Note() => remaining > 0 ? note : "";
        return new(() => game, Step, Restart, (current, frame) => CityFrame.Draw(current, frame, paused, pointer, Note()))
        {
            Levels = levels,
            Music = () => track.Music,
            Paused = () => paused,
            Replace = (next, inputs) =>
            {
                track = Sounds.Start(next);
                (game, tape) = (next, inputs);
                motion.Clear();
                clicked = false;
            },
            Click = position => clicked = CityFrame.Pause.Contains(position),
            Pointer = position => pointer = position,
            DrawBetweenTicks = (frame, fraction) => CityFrame.Draw(game, frame, paused, pointer, Note(), motion, fraction)
        };
    }

    [STAThread]
    private static int Main(string[] args) => new GameCli<CourierGame, Input>
    {
        RegisterComponents = CourierGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Sounds = Sounds,
        Load = CourierGame.Load,
        LoadSceneText = (json, _) => new CourierGame(json),
        Inspect = (game, id) => game.Snapshot(id),
        Render = Offscreen.Command(Images),
        Window = SdlWindow.Command<CourierGame, Input>("SUNPOST", CityFrame.Size, Controls, CreateSession, Sounds.Load, Images),
        DrawFrame = (game, frame) => CityFrame.Draw(game, frame),
#if WINDOWS
        Capture = (game, path) =>
        {
            using var view = new CityView();
            GameWindow.SavePng(CityView.Size, path, g => view.Draw(g, game));
        },
        Play = Play
#endif
    }.RunApp(args);
}
