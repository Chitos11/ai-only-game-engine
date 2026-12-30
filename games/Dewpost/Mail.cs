using Engine.Core;

namespace Dewpost;

public sealed partial class Ledger
{
    public long Seconds { get; set; }
    public long Gift { get; set; }
    public int Volume { get; set; } = 3;
    public bool English { get; set; }
    public bool Full { get; set; }

    public Ledger Copy()
    {
        var result = (Ledger)MemberwiseClone();
        result.Owned = (bool[])Owned.Clone();
        result.Levels = (int[])Levels.Clone();
        return result;
    }
}

public sealed partial class Harbor
{
    public const long ParcelThreshold = 60;
    public const long MaxAbsence = 8 * 3600;

    public void CheckLedger(Ledger book)
    {
        if (book.Coins is < 0 or > Cap || book.Lifetime is < 0 or > Cap || book.Voyage is < 0 or > Cap ||
            book.Gift is < 0 or > Cap || book.Seconds is < 0 or > Cap || book.Carry is < 0 or >= Hz ||
            book.Orders is < 0 or > Cap || book.Frontier < 0 || book.Frontier > Route.Trays.Length ||
            book.Goal < 0 || book.Goal > Route.Goals.Length ||
            book.Owned == null || book.Owned.Length != Route.Coats.Length || book.Improvements is < 0 or > Cap ||
            book.Stamps < 0 || book.Stamps > Route.StampLimit ||
            book.Volume is < 0 or > 4 || book.Levels == null || book.Levels.Length != Route.Trays.Length ||
            book.Levels.Any(n => n < 0 || n > Route.MaxLevel))
            throw new InvalidDataException("Invalid progress in Dewpost save.");
    }

    void Arrive(Order input)
    {
        if (input.Load != null)
        {
            if (Tick != 0) throw new InvalidDataException("Load is only valid on the first tick.");
            CheckLedger(input.Load);
            Day.Book = input.Load.Copy();
            Recount();
            if (Book.Seconds > 0) Day.Page = 5;
        }
        if (Tick == 0 && input.Rescued)
        {
            Day.Rescued = true;
            Day.Page = 9;
        }
        if (input.Away is not long raw || input.Ticket <= Day.LastTicket) return;
        Day.LastTicket = input.Ticket;
        long duration = Math.Clamp(raw, 0, MaxAbsence);
        if (duration == 0) return;
        // Only an unread parcel carries over. Small payments are shown in the footer.
        if (Day.Page != 5) Book.Seconds = Book.Gift = 0;
        long old = Book.Coins;
        Credit((long)Math.Min(Cap, (decimal)duration * Rate));
        Book.Seconds = Math.Min(Cap, Book.Seconds + duration);
        Book.Gift = Math.Min(Cap, Book.Gift + (Book.Coins - old));
        if (duration >= ParcelThreshold) Day.Page = 5;
        Day.Delivered = Tick;
        Day.SaveNow = true;
    }

    void Dismiss()
    {
        Book.Gift = Book.Seconds = 0;
        if (Day.Page == 9) Day.Rescued = false;
        Day.Page = Day.Rescued ? 9 : 0;
        Day.SaveNow = true;
    }
}

// This file is also the boundary between game time and the operating system.
public sealed record Mail(Ledger Progress, long SavedAt);
public sealed record OldMail(long Coins, int Funnels, long SavedAt);

public sealed class Store
{
    public string Folder { get; }
    public string PathName => Path.Combine(Folder, "post.json");
    private readonly SaveSlot<Mail> current;

    public Store(string? folder = null)
    {
        Folder = folder ?? Environment.GetEnvironmentVariable("DEWPOST_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dewpost");
        Directory.CreateDirectory(Folder);
        current = new(PathName, 2);
    }

    public void Save(Harbor game, long now)
    {
        var progress = game.Book.Copy();
        if (game.Day.Page != 5) progress.Gift = progress.Seconds = 0;
        current.Write(new(progress, now));
    }

    static bool Invalid(Exception ex) => ex is InvalidDataException or System.Text.Json.JsonException or ArgumentException;

    public Order Open(Harbor game, long now)
    {
        try
        {
            Mail mail;
            try { mail = current.Read(); }
            catch (FileNotFoundException) { return default; }
            catch (DirectoryNotFoundException) { return default; }
            catch (Exception e) when (Invalid(e))
            {
                var old = new SaveSlot<OldMail>(PathName, 1).Read();
                var book = game.Book.Copy();
                book.Coins = book.Lifetime = book.Voyage = old.Coins;
                book.Levels[0] = old.Funnels;
                book.Orders = old.Funnels;
                book.Frontier = old.Funnels > 0 ? 1 : 0;
                mail = new(book, old.SavedAt);
            }
            if (mail.Progress == null || mail.SavedAt is < 0 or > 253402300799999L)
                throw new InvalidDataException("Invalid delivery record.");
            game.CheckLedger(mail.Progress);
            return new(Load: mail.Progress, Away: (now - mail.SavedAt) / 1000);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Cannot read post.json. Check access and try again.", e);
        }
        catch (Exception e) when (Invalid(e))
        {
            File.Move(PathName, PathName + "." + Guid.NewGuid().ToString("N") + ".bak");
            return new(Rescued: true);
        }
    }
}
