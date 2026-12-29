namespace Dewpost;

public sealed record Coat(string Id, string Label, string Tray, int Level, long Cost, int Factor, string? Requires);

public sealed partial class Route
{
    public required Coat[] Coats { get; init; }
    public required string DepartureLabel { get; init; }
    public required long Fare { get; init; }
    public required int StampBonus { get; init; }
    public required int StampLimit { get; init; }

    void ValidateCoats(HashSet<string> ids)
    {
        Require(Fare is > 0 and <= Harbor.Cap, "fare", "fare out of reach");
        Require(StampBonus is >= 1 and <= 100, "stampBonus", "expected a positive bonus up to 100");
        Require(StampLimit is >= 1 and <= 1000, "stampLimit", "expected 1..1000");
        Require(Coats.Length is >= 1 and <= 1000, "coats", "expected 1..1000 coatings");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Coats.Length; i++)
        {
            var c = Coats[i];
            Require(!string.IsNullOrWhiteSpace(c.Id) && ids.Add(c.Id), $"coats[{i}].id", "missing or duplicate id");
            var tray = Array.Find(Trays, t => t.Id == c.Tray);
            Require(tray != null, $"coats[{i}].tray", "unknown station");
            Require(c.Requires == null || seen.Contains(c.Requires), $"coats[{i}].requires", "expected an earlier coating");
            Require(c.Cost is > 0 and <= Harbor.Cap, $"coats[{i}].cost", "price out of range");
            Require(c.Factor is >= 2 and <= 100, $"coats[{i}].factor", "expected 2..100");
            Require(c.Level > 0 && c.Level <= MaxLevel, $"coats[{i}].level", "unreachable level");
            decimal price = tray!.Cost;
            for (int n = 1; n < c.Level && price <= Harbor.Cap; n++)
                price = decimal.Ceiling(price * (100 + Increase) / 100);
            Require(price <= Harbor.Cap, $"coats[{i}].level", "unreachable price");
            seen.Add(c.Id);
        }
    }
}

public sealed partial class Ledger
{
    public bool[] Owned { get; set; } = [];
    public long Improvements { get; set; }
    public int Stamps { get; set; }
}

public sealed partial class Harbor
{
    int[] slots = [], previous = [];
    long[] factors = [];

    void IndexCoats(Route route)
    {
        slots = route.Coats.Select(c => Array.FindIndex(route.Trays, t => t.Id == c.Tray)).ToArray();
        previous = route.Coats.Select(c => Array.FindIndex(route.Coats, u => u.Id == c.Requires)).ToArray();
        factors = new long[route.Trays.Length];
    }

    public int Bonus => 1 + Book.Stamps * Route.StampBonus;
    public long Output(int i)
    {
        decimal raw = Math.Min(Cap, (decimal)Route.Trays[i].Rate * Book.Levels[i] * Bonus);
        return raw > Cap / factors[i] ? Cap : (long)raw * factors[i];
    }

    public bool Unlocked(int i) => Book.Levels[slots[i]] >= Route.Coats[i].Level &&
        (previous[i] < 0 || Book.Owned[previous[i]]);

    public bool Enhance(int i)
    {
        if ((uint)i >= slots.Length || Book.Owned[i] || !Unlocked(i) || Route.Coats[i].Cost > Book.Coins)
            return false;
        Book.Coins -= Route.Coats[i].Cost;
        Book.Owned[i] = true;
        Purchased();
        Book.Improvements = Math.Min(Cap, Book.Improvements + 1);
        Day.SaveNow = true;
        Recount();
        return true;
    }

    public bool CanSail => Book.Voyage >= Route.Fare && Book.Stamps < Route.StampLimit;

    void Depart()
    {
        var book = Book;
        Array.Clear(book.Levels);
        Array.Clear(book.Owned);
        book.Coins = book.Voyage = book.Carry = 0;
        book.Stamps++;
        Day.Launched = Tick;
        Day.Page = 0;
        Day.SaveNow = true;
        Recount();
    }
}
