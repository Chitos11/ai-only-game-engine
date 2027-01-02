using System.Drawing;
using System.Numerics;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

namespace Driftloom;

public static partial class Session
{
    public static Size Canvas => new(960,540);
    public static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");
    public static readonly InputProfile<Intent> Controls = new(Data("input"),
        ["restart","close","jump","pause","cycle","use","accept","cancel","map","menuUp","menuDown","less","more","pad"],
        ["walk","depth","yaw","tilt","zoom"], state =>
        {
            int Edge(string a) => state.Pressed(a) ? 1 : 0;
            bool stick = state.Direction("walk")!=0 && !state.Down("less") && !state.Down("more") ||
                state.Direction("depth")!=0 && !state.Down("menuUp") && !state.Down("menuDown");
            return new(state.Direction("walk"), -state.Direction("depth"), state.Down("jump"),
                state.Direction("yaw"), state.Direction("tilt"), state.Direction("zoom"),
                state.Pressed("cycle"), state.Pressed("use"), Accept:state.Pressed("accept"),
                Pause:state.Pressed("pause"), Menu:Edge("menuDown")-Edge("menuUp"),
                Adjust:Edge("more")-Edge("less"), Pad:stick || state.Down("pad"), Back:state.Pressed("cancel"), Map:state.Down("map"));
        });

    public static readonly SoundProfile<Loom,Intent> Sounds = new(Data("sounds"),
        ["jump","land","thread","rail","alert","return"], _ => (game, emit) =>
        {
            Cue cues = (Cue)game.S.Sounds;
            if ((cues & Cue.Jump) != 0) emit("jump");
            if ((cues & Cue.Land) != 0) emit("land");
            if ((cues & Cue.Thread) != 0) emit("thread");
            if ((cues & Cue.Rail) != 0) emit("rail");
            if ((cues & Cue.Alert) != 0) emit("alert");
            if ((cues & Cue.Return) != 0) emit("return");
        }) { Music = g => g.Playing ? Loom.Rooms[g.Level.Stage] : null };

    public static void Frame(Loom game, Frame2D frame)
    {
        frame.Begin(960,540);
        var screen = new RectangleF(0,0,960,540);
        frame.Sprite("island",screen,screen);
        Overlay(game,frame);
    }

    public static PlaySession<Loom,Intent> Start(Loom game, Recording<Intent>? tape, Action<string> emit)
    {
        string home = Environment.GetEnvironmentVariable("DRIFTLOOM_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Driftloom");
        var path = Path.Combine(home, "save.json");
        var slot = new SaveSlot<Passport>(path,1);
        Passport? saved = null;
        bool blocked = false, failed = false, restart = false;
        try
        {
            try
            {
                var p = slot.Read();
                if (!Loom.Valid(p)) throw new InvalidDataException("Invalid progress.");
                saved = p;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (InvalidDataException)
            {
                File.Move(path, path+"."+Guid.NewGuid().ToString("N")+".bak");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The path might become accessible later. Never overwrite a slot
            // whose initial contents could not be established.
            blocked = true;
        }

        var firstInput = saved;
        var audio = Sounds.Start(game);
        string? pick = null;
        var levels = new AudioLevels { Master = (saved?.Volume ?? 4) / 5f };
        void Save()
        {
            if (game.Tick == 0 || blocked || game.Level.Stage == 0) return;
            var progress = game.Progress();
            if (progress == saved && !failed) return;
            try
            {
                slot.Write(progress);
                saved = progress;
                failed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
        }
        void Step(ControlState state, Intent input)
        {
            if (game.Finished) return;
            if (restart) input = input with { Pause = true };
            restart = false;
            input = input with { Pick=pick, Load=game.Tick == 0 ? firstInput : null,
                Warning=(blocked || failed) == game.T.Warning ? null : blocked || failed };
            pick = null;
            tape?.Append(input);
            var area = game.Scene;
            bool paused = game.S.Paused;
            game.Step(input);
            foreach (string sound in audio.Collect()) emit(sound);
            levels.Master = game.T.Volume / 5f;
            if (area != game.Scene || paused || failed && game.Tick % 60 == 0) Save();
        }
        void Restart()
        {
            if (!game.Finished)
            {
                restart = true;
                return;
            }
            // Only preferences cross into a new run. Record them at tick
            // one, just like continuing from the save slot.
            var options = game.Progress();
            if (!game.RestartScenes()) return;
            tape?.Clear();
            audio = Sounds.Start(game);
            firstInput = options;
            restart = false;
            pick = null;
        }
        return new(() => game, Step, Restart, Frame)
        {
            Levels = levels,
            Music = () => audio.Music,
            Paused = () => game.S.Paused,
            Click = p => { if (game.Playing && !game.S.Paused) pick = game.Pick(new(p.X,p.Y)); },
            Resumed = (_,_) => { pick = null; restart = false; },
            Suspending = Save,
            Closed = Save,
            Replace = (next, inputs) =>
            {
                audio = Sounds.Start(next);
                (game,tape) = (next,inputs);
                levels.Master = game.T.Volume / 5f;
                pick = null;
            }
        };
    }
}
