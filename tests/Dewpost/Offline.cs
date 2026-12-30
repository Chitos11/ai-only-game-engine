using Dewpost;
using Engine.Core;

static partial class Checks
{
    static void Offline()
    {
        foreach (long seconds in new long[] { -100, 0, 1, 28799, 28800, 2880000 })
        {
            var game = New();
            var source = game.Book.Copy();
            source.Levels[0] = 2;
            var input = new Order(Load: source, Away: seconds);
            game.Step(input);
            long pay = 3 * Math.Clamp(seconds, 0, 28800);
            Test(game.Book.Coins == pay && game.Book.Gift == pay, "offline seconds " + seconds);
            Test(source.Coins == 0, "loading changed the tape");
            game.Step(new(Away: seconds));
            Test(game.Book.Coins == pay, "paid twice");
        }
        var full = New();
        full.Book.Coins = Harbor.Cap;
        full.Step(new(Away: long.MaxValue));
        Test(full.Book.Coins == Harbor.Cap && full.Book.Gift == 0, "overflow");
        var slot = new Store(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        try
        {
            Test(slot.Open(New(), 10000).Load == null, "new game");
            var a = New();
            slot.Save(a, 10000);
            File.WriteAllText(slot.PathName + ".tmp", "{");
            var b = New();
            var start = slot.Open(b, 20000);
            b.Step(start);
            Test(b.Book.Gift == 10 && b.Book.Coins == 10, "interrupted save");
            Test(b.Day.Page == 0, "small payment should not block");
            slot.Save(b, 20000);
            var again = New();
            again.Step(slot.Open(again, 20000));
            Test(again.Day.Page == 0 && again.Book.Coins == 10, "no modal after short payment");
            b.Step(new(Away: 60, Ticket: 1));
            slot.Save(b, 80000);
            var c = New();
            c.Step(slot.Open(c, 80000));
            Test(c.Book.Gift == 60 && c.Book.Coins == 70 && c.Day.Page == 5, "pending gift");
            c.Step(new("back"));
            Test(c.Day.Page == 0 && c.Book.Gift == 0 && c.Book.Coins == 70, "gift claim");
            new SaveSlot<OldMail>(slot.PathName, 1).Write(new(88, 3, 30000));
            var migrated = slot.Open(New(), 29000);
            Test(migrated.Load!.Coins == 88 && migrated.Load.Levels[0] == 3 && migrated.Away == -1, "old slot");
            new SaveSlot<Mail>(slot.PathName, 9).Write(new(a.Book, 40000));
            byte[] future = File.ReadAllBytes(slot.PathName);
            Test(slot.Open(New(), 40000).Rescued && !File.Exists(slot.PathName), "future slot");
            File.WriteAllText(slot.PathName, "{broken");
            Test(slot.Open(New(), 40000).Rescued && !File.Exists(slot.PathName), "broken slot");
            var copies = Directory.GetFiles(slot.Folder, "*.bak");
            Test(copies.Length == 2 && copies.Any(file => File.ReadAllBytes(file).SequenceEqual(future))
                && copies.Any(file => File.ReadAllText(file) == "{broken"), "recovery bytes");
        }
        finally { Directory.Delete(slot.Folder, true); }
        Console.WriteLine("Offline and save recovery passed");
    }
}
