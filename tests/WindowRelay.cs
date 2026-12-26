// Included only in the generated RELAY test project.
using Engine.Core;
using Engine.Cli;

internal static partial class WindowDriver
{
    static partial void CheckMute() => Relay.Program.CheckMute();
}

namespace Relay
{

    internal static partial class Program
    {
        internal static void CheckMute()
        {
            var root = Path.Combine(AppContext.BaseDirectory, "data");
            var game = RelayGame.Load(Path.Combine(root, "level.json"));
            var replay = Replay<Move>.Read(Path.Combine(root, "win.json"));
            int played = 0;
            var tape = new Recording<Move>();
            var session = CreateSession(game, tape, _ => played++);
            var baseline = RelayGame.Load(Path.Combine(root, "level.json"));
            var recorded = new Recording<Move>();
            var plain = CreateSession(baseline, recorded, _ => { });
            var plainState = Controls.Load();
            var state = Controls.Load();
            HashSet<string> mute = ["M"], empty = [];
            int skipped = 0;
            foreach (var segment in replay.Inputs)
            for (int i = 0; i < segment.Ticks && !game.Finished; ++i)
            {
                bool toggle = game.Tick == 0 || game.Collected == 1 && skipped == 0;
                if (game.Collected == 1) skipped = 1;
                state.Update(toggle ? mute : empty);
                session.Levels.Master = game.Tick % 10 / 10f;
                session.Levels.Music = .25f;
                session.Levels.Effects = .5f;
                session.Step(state, segment.Input);
                plainState.Update(empty);
                plain.Step(plainState, segment.Input);
                if (session.Levels.Muted != (skipped == 0)) throw new Exception("Mute level mismatch");
                if (played != Math.Max(0, game.Collected - 1))
                    throw new Exception("Muted pickup leaked into a later tick");
            }
            if (skipped != 1 || played == 0) throw new Exception("Missing pickup after unmute");
            if (baseline.StateHash() != game.StateHash() || !tape.Segments.SequenceEqual(recorded.Segments))
                throw new Exception("Volume changed the game or its recording");
            CheckWatchedSounds(root, replay);
        }

        static void CheckWatchedSounds(string root, Replay<Move> replay)
        {
            string file = Path.GetTempFileName();
            try
            {
                var text = File.ReadAllText(Path.Combine(root, "level.json"));
                File.WriteAllText(file, text);
                var watch = new SceneWatch<RelayGame, Move>(file, 0, (json, _) => new(json), TextWriter.Null, out var game);
                int played = 0;
                var session = CreateSession(game, watch.Recording, _ => played++);
                var state = Controls.Load();
                HashSet<string> empty = [];
                bool changed = false;
                foreach (var segment in replay.Inputs)
                for (int i = 0; i < segment.Ticks && !session.Current().Finished; i++)
                {
                    state.Update(empty);
                    session.Step(state, segment.Input);
                    if (!changed && game.Collected == 1)
                    {
                        File.WriteAllText(file, text.Replace("\"timeLimitSeconds\": 30", "\"timeLimitSeconds\": 31"));
                        for (int poll = 0; poll < 2000 && game == session.Current(); poll++)
                        {
                            watch.Pump(poll * 150, session.Replace!);
                            Thread.Sleep(1);
                        }
                        if (game == session.Current() || played != 1) throw new Exception("Replayed a pickup sound");
                        changed = true;
                    }
                    if (played != session.Current().Collected) throw new Exception("Stale sound baseline after scene edit");
                }
                if (!changed || played < 2) throw new Exception("Missing live pickups around a scene edit");
            }
            finally { File.Delete(file); }
        }
    }
}
