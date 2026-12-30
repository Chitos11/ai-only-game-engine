    long coins, earned;
    int stamps;
    int[] levels = new int[4];
    bool silver;
    static readonly int[] Output = [1, 3, 9, 27];

    void Restore(JsonElement s)
    {
        coins = Read(s, "coins");
        earned = Read(s, "earned");
        stamps = (int)Read(s, "stamps");
        levels = s.TryGetProperty("levels", out var l) ? l.Deserialize<int[]>()! : new int[4];
        silver = s.TryGetProperty("silver", out var c) && c.GetBoolean();
    }

    long Rate() => (1L + levels.Select((n, i) => n * Output[i]).Sum() + (silver ? levels[0] : 0)) * (1 + stamps);
    void Gain(long n) { coins += n; earned += n; }
    string Snapshot() => JsonSerializer.Serialize(new { coins, earned, stamps, levels, silver });

    static long Cost(int i, int n)
    {
        long p = 30 << (2 * i);
        for (int j = 0; j < n; j++) p = (p * 115 + 99) / 100;
        return n == 100 ? 0 : p;
    }

    object State() => new { coins, earned, stamps, levels, silver, warning, reward, rate = Rate(),
        prices = levels.Select((n, i) => Cost(i, n)) };

    void Update(string? op, JsonElement input)
    {
        switch (op)
        {
            case "tap": Gain(5); break;
            case "wait": Gain(Read(input, "seconds") * Rate()); break;
            case "coat" when !silver && levels[0] >= 5 && coins >= 210:
                silver = true;
                coins -= 210;
                break;
            case "depart" when stamps == 0 && earned >= 2300000:
                stamps++;
                earned = coins = 0;
                Array.Clear(levels);
                silver = false;
                break;
            case "buy":
                int i = (int)Read(input, "index");
                if (i > 0 && levels[i - 1] == 0) return;
                int count = (int)Read(input, "count");
                int wanted = count == -1 ? 100 : count == 10 ? 10 : count == 1 ? 1 : 0;
                int k = 0;
                long total = 0;
                while (k < wanted && k + levels[i] < 100)
                {
                    long next = Cost(i, k + levels[i]);
                    if (total + next > coins) break;
                    total += next;
                    k++;
                }
                if (count > 0 && k != count) return;
                coins -= total;
                levels[i] += k;
                break;
        }
    }
