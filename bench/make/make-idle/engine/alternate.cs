    record Balance(long coins, long earned, int[] levels, bool silver, int stamps);
    Balance b = new(0, 0, new int[4], false, 0);
    static readonly long[][] Sums = new long[] { 30, 120, 480, 1920 }.Select(price =>
    {
        long[] sums = new long[101];
        for (int n = 1; n <= 100; n++)
        {
            sums[n] = sums[n-1] + price;
            price = (long)Math.Ceiling(price * 1.15m);
        }
        return sums;
    }).ToArray();

    void Restore(JsonElement s) => b = s.Deserialize<Balance>()! with
        { levels = s.TryGetProperty("levels", out var a) ? a.Deserialize<int[]>()! : new int[4] };
    string Snapshot() => JsonSerializer.Serialize(b);
    void Gain(long n) => b = b with { coins = b.coins + n, earned = b.earned + n };
    long Rate() => (1 + b.stamps) * (1 + b.levels[0] * (b.silver ? 2 : 1) +
        3 * (b.levels[1] + 3 * (b.levels[2] + 3 * b.levels[3])));
    object State() => new { b.coins, b.earned, b.stamps, b.levels, b.silver, warning, reward, rate = Rate(),
        prices = b.levels.Select((n, i) => n < 100 ? Sums[i][n+1] - Sums[i][n] : 0) };

    void Update(string? op, JsonElement input)
    {
        if (op == "tap") Gain(5);
        if (op == "wait") Gain(Rate() * Read(input, "seconds"));
        if (op == "depart" && b.earned >= 2300000 && b.stamps == 0)
            b = new(0, 0, new int[4], false, 1);
        if (op == "coat" && b.levels[0] > 4 && !b.silver && b.coins > 209)
            b = b with { silver = true, coins = b.coins - 210 };
        if (op != "buy") return;
        int i = (int)Read(input, "index"), n = b.levels[i];
        if (i != 0 && b.levels[i-1] < 1) return;
        int count = (int)Read(input, "count");
        long available = b.coins + Sums[i][n];
        int end = count < 0 ? Array.FindLastIndex(Sums[i], x => x <= available) : n + count;
        if (end > 100 || Sums[i][end] > available) return;
        var levels = (int[])b.levels.Clone();
        levels[i] = end;
        b = b with { coins = available - Sums[i][end], levels = levels };
    }
