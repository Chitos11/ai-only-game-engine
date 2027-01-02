using Dewpost;
using Engine.Core;
using Engine.Gpu;

static partial class Checks
{
    static void Absences()
    {
        foreach (var scenario in new[] { "A", "B", "C", "duplicate" })
        {
            using var folder = new SaveDirectory();
            var store = new Store(folder.PathName);
            var slot = new SaveSlot<Mail>(store.PathName, 2);
            var game = New();
            var desk = new Desk(game, store, null);
            desk.Advance(default, 9900);
            desk.Advance(new("collect"), 10000);
            Test(desk.Flush() && game.Book.Coins == 5 && game.Book.Gift == 0, "departure");
            var departure = slot.Read();
            Test(departure.SavedAt == 10000 && departure.Progress.Coins == 5, "departure save");

            if (scenario != "B")
            {
                desk.Resume(TimeSpan.FromMilliseconds(7200), ResumeReason.Inactive);
                Order input = desk.Advance(default, 17200);
                Test(input is { Away: 7, Ticket: 1 } && game.Book.Coins == 12 && game.Book.Gift == 7,
                    "first absence");
                Test(slot.Read() is { SavedAt: 17200, Progress.Coins: 12 }, "reward checkpoint");
                if (scenario == "A")
                {
                    Test(desk.Advance(default, 17300).Away == null && game.Book.Coins == 12, "second live tick");
                    continue;
                }
                Test(desk.Flush(), "second departure");
            }

            long savedAt = scenario == "B" ? 10000 : 17200;
            long now = scenario == "B" ? 17200 : 22500;
            long due = (now - savedAt) / 1000;
            Mail saved = slot.Read();
            Test(saved.SavedAt == savedAt && saved.Progress.Gift == 0, "short gift already credited");
            if (scenario == "duplicate")
                slot.Write(saved with { SavedAt = departure.SavedAt }); // Pay the first seven seconds again.
            var reopened = New();
            var restored = new Desk(reopened, store, null);
            var order = restored.Advance(default, now);
            bool paidOnce = order.Away == due && order.Ticket == 0 &&
                reopened.Book.Coins == saved.Progress.Coins + due && reopened.Book.Gift == due;
            if (scenario == "duplicate")
            {
                Test(!paidOnce && order.Away == 12 && reopened.Book.Coins == 24, "missed double payment");
                continue;
            }
            Test(paidOnce && slot.Read().SavedAt == now, scenario + " cold start");
            Test(restored.Advance(default, now + 100).Away == null &&
                reopened.Book.Coins == saved.Progress.Coins + due, "second cold tick");
        }
    }

    sealed class SaveDirectory : IDisposable
    {
        public string PathName { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(PathName, true);
    }
}
