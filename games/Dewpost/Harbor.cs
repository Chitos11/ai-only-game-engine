using Engine.Core;

namespace Dewpost;

public sealed record Tray(string Id, string Label, long Cost, long Rate);

public sealed partial class Route
{
    public required Tray[] Trays { get; init; }
    public required int MaxLevel { get; init; }
    public required int Increase { get; init; }
    public required int BaseRate { get; init; }
    public required int Tap { get; init; }

    static void Require(bool ok, string path, string reason)
    {
        if (!ok) throw new InvalidDataException($"level.json $.resources['dew.route'].{path} {reason}");
    }

    internal decimal NextPrice(decimal cost) =>
        Math.Min(Harbor.Cap + 1, decimal.Ceiling(cost * (100 + Increase) / 100));

    public void Validate()
    {
        Require(MaxLevel is >= 1 and <= 1000, "maxLevel", "expected 1..1000");
        Require(Increase is >= 0 and <= 100, "increase", "expected 0..100");
        Require(BaseRate > 0, "baseRate", "must be positive");
        Require(Tap > 0, "tap", "must be positive");
        Require(Trays.Length is >= 1 and <= 500, "trays", "expected 1..500 stations");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var limits = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < Trays.Length; i++)
        {
            var t = Trays[i];
            Require(!string.IsNullOrWhiteSpace(t.Id) && ids.Add(t.Id), $"trays[{i}].id", "missing or duplicate id");
            Require(t.Cost is > 0 and <= Harbor.Cap, $"trays[{i}].cost", "price out of range");
            Require(t.Rate is > 0 and <= Harbor.Cap, $"trays[{i}].rate", "production out of range");
            // Between purchases the player may earn the full balance again.
            // Only the price of one level needs to fit, not their cumulative sum.
            int levels = 0;
            for (decimal price = t.Cost; levels < MaxLevel && price <= Harbor.Cap; price = NextPrice(price))
                levels++;
            limits.Add(t.Id, levels);
        }
        ValidateCoats(ids, limits);
        ValidateGoals(ids, limits.Values.Sum());
    }
}

public sealed partial class Ledger
{
    public long Coins { get; set; }
    public int Carry { get; set; }
    public long Lifetime { get; set; }
    public long Voyage { get; set; }
    public int[] Levels { get; set; } = [];
    public long Orders { get; set; }
    public int Frontier { get; set; }
}

public sealed class Day
{
    public Ledger Book { get; set; } = new();
    public long Flow { get; set; }
    public int Batch { get; set; } = 1;
    public int Page { get; set; }
    public long LastTicket { get; set; } = -1;
    public long Bought { get; set; } = -10;
    public long Cleared { get; set; } = -10;
    public long Launched { get; set; } = -10;
    public long Delivered { get; set; } = -10;
    public long Rise { get; set; } = -10;
    public long Raised { get; set; }
    public bool SaveNow { get; set; }
    public bool SaveFailed { get; set; }
    public bool Rescued { get; set; }
}

public readonly record struct Order(string? Press = null, Ledger? Load = null, long? Away = null, long Ticket = 0,
    bool Rescued = false, bool? SaveFailed = null);

public sealed partial class Harbor : Simulation<Order>
{
    Board? view;
    internal Board View => view ??= new(this);
    public const int Hz = 10;
    public const long Cap = 9_000_000_000_000_000L;
    public Route Route => World.GetResource<Route>();
    public Day Day => World.GetResource<Day>();
    public Ledger Book => Day.Book;
    public long Rate => Day.Flow;
    decimal[][] prices = [];

    public static void Register(ComponentRegistry r)
    {
        r.RegisterResource<Route>("dew.route");
        r.RegisterResource<Day>("dew.day");
    }

    public Harbor(string json) : base(Hz)
    {
        Register(Components);
        LoadScene(json);
        Route.Validate();
        Book.Levels = new int[Route.Trays.Length];
        Book.Owned = new bool[Route.Coats.Length];
        BuildPrices();
        Recount();
    }

    protected override void OnRestored()
    {
        view = null;
        BuildPrices();
        Recount();
    }

    void BuildPrices()
    {
        var rule = Route;
        IndexCoats(rule);
        prices = new decimal[rule.Trays.Length][];
        for (int i = 0; i < prices.Length; i++)
        {
            var sum = prices[i] = new decimal[rule.MaxLevel + 1];
            decimal cost = rule.Trays[i].Cost;
            for (int n = 1; n < sum.Length; n++)
            {
                sum[n] = sum[n - 1] + cost;
                cost = rule.NextPrice(cost);
            }
        }
    }

    public bool Open(int i) => i == 0 || Book.Levels[i - 1] > 0;

    // A prefix of rounded unit prices makes a bulk order identical to successive single orders.
    public int Quantity(int i, int batch)
    {
        int n = Book.Levels[i], room = Route.MaxLevel - n;
        if (batch != -1) return batch is 1 or 10 && batch <= room ? batch : 0;
        var sums = prices[i];
        int lo = 0, hi = room;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (sums[n + mid] - sums[n] <= Book.Coins) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    public long Quote(int i, int batch)
    {
        int n = Book.Levels[i], units = Quantity(i, batch);
        return units == 0 ? 0 : (long)Math.Min(Cap + 1, prices[i][n + units] - prices[i][n]);
    }

    public bool Buy(int i, int batch)
    {
        if ((uint)i >= prices.Length || !Open(i)) return false;
        long price = Quote(i, batch);
        if (price == 0 || price > Book.Coins) return false;
        int count = Quantity(i, batch);
        Book.Coins -= price;
        Book.Levels[i] += count;
        Book.Orders = Math.Min(Cap, Book.Orders + count);
        Book.Frontier = Math.Max(Book.Frontier, i + 1);
        Purchased();
        Day.SaveNow = true;
        Recount();
        return true;
    }

    void Recount()
    {
        var rules = Route;
        Array.Fill(factors, 1L);
        for (int i = 0; i < rules.Coats.Length; i++)
            if (Book.Owned[i])
            {
                int slot = slots[i];
                factors[slot] = (long)Math.Min(Cap, (decimal)factors[slot] * rules.Coats[i].Factor);
            }
        decimal total = (decimal)rules.BaseRate * Bonus;
        for (int i = 0; i < rules.Trays.Length; i++) total += Output(i);
        Day.Flow = (long)Math.Min(Cap, total);
    }

    void Credit(long amount)
    {
        var b = Book;
        long received = Math.Min(amount, Cap - b.Coins);
        b.Coins += received;
        b.Lifetime = Math.Min(Cap, b.Lifetime + received);
        b.Voyage = Math.Min(Cap, b.Voyage + received);
    }

    void Purchased()
    {
        if (Tick - Day.Bought >= 3) Day.Bought = Tick;
    }

    protected override void Update(Order order)
    {
        Day.SaveNow = false;
        if (order.SaveFailed is bool failed) Day.SaveFailed = failed;
        Arrive(order);
        long before = Book.Coins;
        if (Day.Page is 7 or 8)
        {
            if (order.Press == "back") Day.Page = 3;
            else if (Day.Page == 7 && order.Press == "confirm") Day.Page = 8;
            else if (Day.Page == 8 && order.Press == "reset")
            {
                Day.Book = new Ledger { Levels = new int[Route.Trays.Length], Owned = new bool[Route.Coats.Length] };
                Day.Batch = 1;
                Day.Page = 0;
                Day.SaveNow = true;
                Recount();
                return;
            }
        }
        else if (Day.Page == 6)
        {
            if (order.Press == "back")
            {
                Book.Continued = true;
                Day.Page = 0;
                Day.SaveNow = true;
            }
        }
        else if (Day.Page is 5 or 9)
        {
            if (order.Press == "back") Dismiss();
        }
        else if (Day.Page == 4)
        {
            if (order.Press == "launch" && CanSail) { Depart(); CheckGoals(); return; }
            if (order.Press == "back") Day.Page = 0;
        }
        else switch (order.Press)
        {
            case "back": case "stations": Day.Page = 0; break;
            case "plans": Day.Page = 1; break;
            case "map": Day.Page = 2; break;
            case "settings": Day.Page = 3; break;
            case "volume" when Day.Page == 3:
                Book.Volume = (Book.Volume + 1) % 5;
                Day.SaveNow = true;
                break;
            case "language" when Day.Page == 3:
                Book.English = !Book.English;
                Day.SaveNow = true;
                break;
            case "notation" when Day.Page == 3:
                Book.Full = !Book.Full;
                Day.SaveNow = true;
                break;
            case "erase" when Day.Page == 3: Day.Page = 7; break;
            case "sail" when CanSail: Day.Page = 4; break;
            case string tag when Day.Page == 1 && tag.StartsWith("coat-", StringComparison.Ordinal)
                                 && int.TryParse(tag.AsSpan(5), out int j):
                Enhance(j);
                break;
            case "collect": Credit(Route.Tap); break;
            case "one": Day.Batch = 1; break;
            case "ten": Day.Batch = 10; break;
            case "max": Day.Batch = -1; break;
            case string key when Day.Page == 0 && key.StartsWith("buy-", StringComparison.Ordinal)
                                 && int.TryParse(key.AsSpan(4), out int i):
                Buy(i, Day.Batch);
                break;
        }
        long due = Rate + Book.Carry;
        Book.Carry = (int)(due % Hz);
        Credit(due / Hz);
        if (Book.Coins > before && Tick - Day.Rise >= 5)
        {
            Day.Raised = Book.Coins - before;
            Day.Rise = Tick;
        }
        CheckGoals();
    }

    public object Summary() => new { Book.Coins, Rate, Book.Orders, Book.Frontier, Day.Batch,
        Day.Page, Day.SaveFailed, Book.Stamps, Book.Goal, Book.Improvements, Book.Gift, Book.Seconds,
        Book.Volume, Book.English, Book.Full, Book.Continued, Book.Levels, Book.Owned };
}
