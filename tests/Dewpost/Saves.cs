using Dewpost;
using Engine.Gpu;

static partial class Checks
{
    static void Saves()
    {
        var slot = new Store(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        try
        {
            var game = New();
            var desk = new Desk(game, slot, null);
            var tape = new List<Order>();
            void Tick(long time, string? press = null) => tape.Add(desk.Advance(new(press), time));

            Tick(1000, "settings");
            Tick(1500, "volume");
            Test(File.Exists(slot.PathName), "initial save");
            File.Delete(slot.PathName);
            Directory.CreateDirectory(slot.PathName);
            Tick(2000, "notation");
            Tick(2100, "language");
            Test(game.Day.SaveFailed && game.Book.English && tape[^1].SaveFailed == true, "write failed during play");
            Directory.Delete(slot.PathName);
            Tick(2200);
            Tick(2499);
            Test(game.Day.SaveFailed && !File.Exists(slot.PathName), "do not retry every tick");
            Tick(2500);
            Test(File.Exists(slot.PathName) && slot.Open(New(), 2500).Load!.English, "resume saving all changes");
            Tick(2600);
            Test(!game.Day.SaveFailed && tape[^1].SaveFailed == false, "dismiss warning on recovery");
            var copy = New();
            foreach (var order in tape) copy.Step(order);
            Test(copy.StateHash() == game.StateHash(), "recording includes save outcomes");

            File.Delete(slot.PathName);
            Directory.CreateDirectory(slot.PathName);
            Tick(3200, "volume");
            Tick(3300);
            var error = new StringWriter();
            Test(game.Day.SaveFailed && !desk.Flush(error) && error.ToString().Contains("post.json"),
                "last save must report the error");
            Directory.Delete(slot.PathName);
            var start = New();
            slot.Save(start, 1000);
            var brief = new Desk(start, slot, null);
            brief.Advance(new("settings"), 2000);
            Test(start.Day.Page == 3 && start.Book.Gift == 1, "short startup accepts input");
            brief.Resume(TimeSpan.FromMilliseconds(5250), ResumeReason.Inactive);
            brief.Advance(new("volume"), 7250);
            Test(start.Day.Page == 3 && start.Book.Volume == 4 && start.Book.Gift == 5, "brief pause accepts input");
            start.Step(new(Away: 60, Ticket: 2));
            slot.Save(start, 7300);
            var again = New();
            new Desk(again, slot, null).Advance(new("back"), 12300);
            Test(again.Day.Page == 5 && again.Book.Seconds == 65 && again.Book.Gift == 65, "unread gift accumulates");
        }
        finally { Directory.Delete(slot.Folder, true); }
        Console.WriteLine("Temporary write failure, replay and final save passed");
    }
}
