using Dewpost;
using Engine.Gpu;

static partial class Checks
{
    static void Checkpoints()
    {
        var game = New();
        game.Book.Coins = game.Book.Voyage = game.Route.Fare;
        void Compare(string stage)
        {
            var restored = New();
            restored.RestoreSnapshot(game.SaveSnapshot());
            for (int i = 0; i <= 20; i++)
            {
                Test(game.StateHash() == restored.StateHash(), $"{stage}, tick {game.Tick}");
                var order = new Order(i == 14 ? "collect" : null);
                game.Step(order);
                restored.Step(order);
            }
        }
        game.Step(new("buy-0"));
        Test(game.Book.Levels[0] == 1, "purchase checkpoint");
        Compare("purchase");
        game.Step(new(Away: 32));
        Test(game.Day.Page == 0 && game.Book.Gift == 64, "short return stays on screen");
        Compare("short return");
        game.Step(new(Away: 60, Ticket: 1));
        Test(game.Day.Page == 5 && game.Book.Gift == 120, "parcel checkpoint");
        Compare("parcel");
        game.Step(new("back"));
        game.Step(new("map"));
        game.Step(new("sail"));
        Test(game.Day.Page == 4, "confirmation checkpoint");
        Compare("confirmation");
        game.Step(new("launch"));
        Test(game.Book.Stamps == 1, "departure checkpoint");
        Compare("departure");
        Console.WriteLine("Five snapshot continuations passed");
    }

    static void Gaps()
    {
        var slot = new Store(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        try
        {
            var game = New();
            var desk = new Desk(game, slot, null);
            // The SDL clock tests cover the 4.9/5s boundary and subtract catch-up once.
            // The game only rounds supplied durations, never infers them from UTC.
            foreach (var (duration, seconds) in new[] { (0, 0), (4750, 4), (5000, 5) })
            {
                var test = new Desk(New(), slot, null);
                test.Advance(default, 10000);
                test.Resume(TimeSpan.FromMilliseconds(duration), ResumeReason.Stalled);
                Test((test.Advance(default, 10000).Away ?? 0) == seconds, "reported stall duration");
                File.Delete(slot.PathName);
            }
            var early = new Desk(New(), slot, null);
            early.Resume(TimeSpan.FromSeconds(1), ResumeReason.Inactive);
            Test(early.Advance(default, 1000).Away == 1, "inactive before first step");
            Test(early.Advance(default, 100000).Away == null, "no notification, no award");
            File.Delete(slot.PathName);
            desk.Advance(default, 1000);
            Test(desk.Advance(default, 3500).Away == null, "slow active frame counted as absence");
            desk.Resume(TimeSpan.FromMilliseconds(61250), ResumeReason.Stalled);
            var resume = desk.Advance(default, 65000);
            Test(game.Book.Gift == 61 && resume.Away == 61 && game.Day.Page == 5, "first active input");
            desk.Advance(new("back"), 65100);
            desk.Advance(default, 65200);
            Test(game.Book.Gift == 0 && game.Book.Coins == 61, "only one payment");
            var backward = desk.Advance(default, 50000);
            Test(backward.Away == null && game.Day.Page == 0, "ignore reversed interval");
            desk.Resume(TimeSpan.FromSeconds(100 * Harbor.MaxAbsence), ResumeReason.Inactive);
            var capped = desk.Advance(default, 50250 + 100000 * Harbor.MaxAbsence);
            Test(capped.Away == Harbor.MaxAbsence * 100 && game.Book.Gift == Harbor.MaxAbsence, "raw long time");
            var replay = New();
            foreach (var order in new Order[] { default, default, resume, new("back"), default, backward, capped })
                replay.Step(order);
            Test(replay.StateHash() == game.StateHash(), "gap replay");
            desk.Flush();
            var again = slot.Open(New(), 50250 + 100000 * Harbor.MaxAbsence + 8100);
            Test(again.Away == 8, "closing while hidden must keep last settled time");
        }
        finally { Directory.Delete(slot.Folder, true); }
        Console.WriteLine("Gaps between active inputs passed");
    }

    static void Settings()
    {
        var game = New();
        void Click(string id) => game.Step(new(id));
        Click("collect");
        Click("settings");
        Click("volume");
        Click("language");
        Click("notation");
        Test(game.Book.Volume == 4 && game.Book.English && game.Book.Full, "changed settings");
        Click("erase");
        Click("confirm");
        Test(game.Day.Page == 8 && game.Book.Coins >= 5, "no early reset");
        Click("back");
        Test(game.Book.Coins >= 5, "cancel reset");
        Click("settings");
        Click("erase");
        Click("confirm");
        Click("reset");
        Test(game.Day.Page == 0 && game.Book.Coins == 0 && game.Book.Volume == 3 && !game.Book.Full, "reset");
        Console.WriteLine("Settings passed");
    }
}
