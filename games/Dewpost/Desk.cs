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
    bool dirty;

    public static long? MissedSeconds(long lastSettled, long now) =>
        now - lastSettled >= 5000 ? (now - lastSettled - 250) / 1000 : null;
    readonly AudioLevels levels = new();

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public Order Advance(Order input, long now)
    {
        if (game.Tick == 0)
        {
            var saved = store.Open(game, now);
            input = saved with { Press = saved.Rescued || saved.Away > 0 || saved.Load?.Seconds > 0 ? null : input.Press };
            lastSave = now;
        }
        else if (MissedSeconds(lastUpdate, now) is long elapsed)
            input = new(Away: elapsed, Ticket: ++ticket);
        lastUpdate = now;
        tape?.Append(input);
        game.Step(input);
        levels.Master = game.Book.Volume / 4f;
        dirty |= game.Day.SaveNow;
        if (input.Away > 0 || input.Press is "launch" or "reset" ||
            now < lastSave || now - lastSave >= (dirty ? 500 : 15000))
            Flush();
        return input;
    }

    public void Flush()
    {
        if (game.Tick == 0) return;
        store.Save(game, lastUpdate);
        lastSave = lastUpdate;
        dirty = false;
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
