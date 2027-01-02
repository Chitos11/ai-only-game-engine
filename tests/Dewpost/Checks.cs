using Dewpost;

static partial class Checks
{
    static string Scene = "";
    static Harbor New() => new(Scene);
    static void Test(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void Economy()
    {
        var slow = New();
        for (int i = 0; i < Harbor.Hz * 60; i++) slow.Step(default);
        Test(slow.Book.Coins == slow.Rate * 60 && slow.Book.Carry == 0, "fractional production");
        var one = New();
        one.Book.Coins = one.Quote(0, 1) - 1;
        Test(!one.Buy(0, 1) && one.Book.Levels[0] == 0, "short by one");
        one.Book.Coins++;
        Test(one.Buy(0, 1) && !one.Buy(0, 1) && one.Book.Coins == 0, "two orders before production");
        foreach (int n in new[] { 10, -1 })
        {
            var batch = New();
            var single = New();
            batch.Book.Coins = single.Book.Coins = 13137;
            Test(batch.Buy(0, n), "batch purchase");
            int units = n == -1 ? batch.Book.Levels[0] : n;
            for (int i = 0; i < units; i++) Test(single.Buy(0, 1), "single purchase");
            Test(batch.Book.Levels[0] == units && single.Book.Coins == batch.Book.Coins, "batch price");
            if (n == -1) Test(!single.Buy(0, 1), "maximum affordable quantity");
            long start = batch.Book.Coins;
            for (int i = 0; i < Harbor.Hz * 60; i++) batch.Step(default);
            Test(batch.Book.Coins == start + 60 * batch.Rate, "production with purchased stations");
        }
        var full = New();
        full.Book.Coins = Harbor.Cap;
        full.Step(new("collect"));
        Test(full.Book.Coins == Harbor.Cap && full.Buy(0, -1) && full.Book.Coins >= 0, "coin cap");
        var data = System.Text.Json.Nodes.JsonNode.Parse(Scene)!;
        data["resources"]!["dew.route"]!["baseRate"] = int.MaxValue;
        var fast = new Harbor(data.ToJsonString());
        var saved = fast.Book.Copy();
        saved.Stamps = 1;
        fast.Step(new(Load: saved));
        Test(fast.Rate == 2L * int.MaxValue && fast.Book.Coins == fast.Rate / Harbor.Hz, "large base rate");
        Console.WriteLine("Economy passed");
    }

    static void Main(string[] args)
    {
        Scene = File.ReadAllText(Path.Combine(args[0], "data/level.json"));
        if (args.Length == 3 && args[1] == "seed")
        {
            var game = New();
            game.Book.Coins = game.Book.Lifetime = game.Book.Voyage = game.Route.Fare;
            // A fixed future date exercises the negative clock rule on every host.
            new Store(args[2]).Save(game, 253402300000000);
            return;
        }
        Economy();
        Offline();
        Progress();
        Checkpoints();
        Settings();
        Gaps();
        Saves();
        Absences();
        if (args.Length > 1)
        {
            if (args[1] == "calibrate")
                foreach (var policy in Enum.GetValues<Policy>()) Bot(policy, null, null);
            else if (args[1] == "export") Bot(Policy.Payback, args[2], null);
            else if (args[1] == "hash") Bot(Policy.Payback, null, args[2]);
        }
    }
}
