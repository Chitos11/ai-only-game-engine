using System.Text.Json;
using Dewpost;

static partial class Checks
{
    enum Policy { Cheapest, Payback, Occasional }

    static (string? action, int page) Choose(Harbor game, Policy policy)
    {
        decimal best = decimal.MaxValue;
        string? action = null;
        int page = 0;
        void Candidate(long cost, long gain, string name, int list)
        {
            if (cost == 0 || cost > game.Book.Coins) return;
            decimal score = policy == Policy.Cheapest ? cost : (decimal)cost / Math.Max(1, gain);
            if (score >= best) return;
            best = score;
            (action, page) = (name, list);
        }
        var route = game.Route;
        for (int i = 0; i < route.Trays.Length && game.Open(i); i++)
        {
            long gain = game.Book.Levels[i] > 0 ? game.Output(i) / game.Book.Levels[i] : route.Trays[i].Rate * game.Bonus;
            Candidate(game.Quote(i, 1), gain, "buy-" + i, 0);
        }
        for (int i = 0; i < route.Coats.Length; i++)
        {
            if (game.Book.Owned[i] || !game.Unlocked(i)) continue;
            var coat = route.Coats[i];
            int station = Array.FindIndex(route.Trays, t => t.Id == coat.Tray);
            Candidate(coat.Cost, game.Output(station) * (coat.Factor - 1), "coat-" + i, 1);
        }
        return (action, page);
    }

    sealed class Part(int count, string? key)
    {
        public int ticks { get; set; } = count;
        public bool Empty { get; } = key == null;
        public object input { get; } = key == null ? new { } : new { press = key };
    }

    static void Bot(Policy policy, string? export, string? digest)
    {
        var game = New();
        int interval = policy == Policy.Occasional ? 25 : 2;
        var times = new long[game.Route.Goals.Length];
        int first = 0, gap = 0, longest = 0;
        string? next = null;
        var tape = new List<Part>();
        using var hashes = digest == null ? null : new StreamWriter(digest) { NewLine = "\n" };
        void Save(string name)
        {
            if (export == null) return;
            var data = tape.Select(p => new { p.ticks, p.input });
            File.WriteAllText(Path.Combine(export, name + ".json"), JsonSerializer.Serialize(data) + "\n");
        }

        for (int t = 0; t < 24 * 3600 * Harbor.Hz; t++)
        {
            string? press = next;
            next = null;
            if (game.Day.Page == 4) press = "launch";
            else if (game.Book.Stamps < 3 && game.CanSail) press = game.Day.Page == 2 ? "sail" : "map";
            else if (t % Harbor.Hz == 0)
            {
                var choice = Choose(game, policy);
                gap = choice.action == null ? gap + 1 : 0;
                longest = Math.Max(gap, longest);
                if (choice.action != null && t % (Harbor.Hz * interval) == 0)
                {
                    if (game.Day.Page != choice.page)
                    {
                        press = choice.page == 1 ? "plans" : "stations";
                        next = choice.action;
                    }
                    else press = choice.action;
                }
                else if (game.Rate < 25 && t % (Harbor.Hz * 2) == 0) press = "collect";
            }
            int old = game.Book.Goal;
            game.Step(new(press));
            if (export != null)
            {
                if (press == null && tape.Count > 0 && tape[^1].Empty) tape[^1].ticks++;
                else tape.Add(new(1, press));
            }
            if (hashes != null) hashes.WriteLine(game.StateHash());
            for (int i = old; i < game.Book.Goal; i++) times[i] = game.Tick;
            if (first == 0 && game.Book.Stamps > 0)
            {
                first = t + 1;
                Save("first");
            }
            if (game.Day.Page != 6) continue;
            Save("finish");
            Console.WriteLine($"{policy} first={first} end={game.Tick} gapSeconds={longest} goals={string.Join(',', times)}");
            Test(first > 0 && times.All(n => n > 0), "missing milestones");
            game.Step(new("back"));
            Test(game.Day.Page == 0 && game.Book.Continued, "free play");
            return;
        }
        throw new Exception($"No ending for {policy}, goal {game.Book.Goal}");
    }
}
