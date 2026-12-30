using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;

namespace Dewpost;

// The window resolves files and the clock into ordinary replay inputs.
// On resume SDL catches up at most 250 ms. Never grant that time a second time.
public sealed class Desk(Harbor game, Store store, Recording<Order>? tape)
{
    long lastUpdate, lastSave, ticket;
    bool dirty, writeFailed;

    public static long? MissedSeconds(long lastSettled, long now) =>
        now - lastSettled >= 5000 ? (now - lastSettled - 250) / 1000 : null;
    readonly AudioLevels levels = new();

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public Order Advance(Order input, long now)
    {
        if (game.Tick == 0)
        {
            var saved = store.Open(game, now);
            bool modal = saved.Rescued || saved.Away >= Harbor.ParcelThreshold || saved.Load?.Seconds > 0;
            input = saved with { Press = modal ? null : input.Press };
            lastSave = now;
        }
        else if (MissedSeconds(lastUpdate, now) is long elapsed)
            input = new(elapsed >= Harbor.ParcelThreshold || game.Day.Page == 5 ? null : input.Press,
                Away: elapsed, Ticket: ++ticket);
        // The result of a write is external to the simulation. Record transitions
        // on the next input so replay does not depend on the current filesystem.
        if (writeFailed != game.Day.SaveFailed) input = input with { SaveFailed = writeFailed };
        lastUpdate = now;
        tape?.Append(input);
        game.Step(input);
        levels.Master = game.Book.Volume / 4f;
        dirty |= game.Day.SaveNow;
        bool urgent = input.Away > 0 || input.Press is "launch" or "reset";
        if ((urgent && !writeFailed) || now < lastSave || now - lastSave >= (dirty ? 500 : 15000))
            Flush();
        return input;
    }

    public bool Flush(TextWriter? errors = null)
    {
        if (game.Tick == 0) return true;
        lastSave = lastUpdate;
        try
        {
            store.Save(game, lastUpdate);
            dirty = writeFailed = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dirty = writeFailed = true;
            if (errors != null)
            {
                string reason = Directory.Exists(store.PathName) ? "destination is a directory" :
                    ex is UnauthorizedAccessException ? "access denied" : $"I/O error 0x{ex.HResult:X8}";
                errors.WriteLine($"Dewpost could not save post.json ({reason}).");
            }
            return false;
        }
    }

    public PlaySession<Harbor, Order> Session(Action<string> play)
    {
        var audio = Program.Sounds.Start(game);
        void Step(ControlState actions, Order order)
        {
            Advance(order, Now());
            foreach (string effect in audio.Collect()) play(effect);
        }

        void Replace(Harbor next, Recording<Order>? recording)
        {
            audio = Program.Sounds.Start(next);
            game = next;
            tape = recording;
            levels.Master = game.Book.Volume / 4f;
        }

        return new(() => game, Step, () => { }, Board.Draw)
        {
            Levels = levels,
            Music = () => audio.Music,
            Replace = Replace
        };
    }
}
