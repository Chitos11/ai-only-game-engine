namespace Dewpost;

public sealed record Goal(string Id, string Label, string Metric, long Target);

public sealed partial class Route
{
    public required Goal[] Goals { get; init; }

    void ValidateGoals(HashSet<string> ids, int levelsPerVoyage)
    {
        Require(Goals.Length > 0, "goals", "at least one goal is required");
        for (int i = 0; i < Goals.Length; i++)
        {
            var goal = Goals[i];
            Require(!string.IsNullOrWhiteSpace(goal.Id) && ids.Add(goal.Id), $"goals[{i}].id", "missing or duplicate id");
            long maximum = goal.Metric switch
            {
                "lifetime" => Harbor.Cap,
                "orders" => (long)levelsPerVoyage * (StampLimit + 1),
                "frontier" => Trays.Length,
                "improvements" => (long)Coats.Length * (StampLimit + 1),
                "stamps" => StampLimit,
                _ => 0
            };
            Require(maximum > 0, $"goals[{i}].metric", "unknown metric");
            Require(goal.Target > 0 && goal.Target <= maximum, $"goals[{i}].target", "unreachable goal");
        }
    }
}

public sealed partial class Ledger
{
    public int Goal { get; set; }
    public bool Continued { get; set; }
}

public sealed partial class Harbor
{
    public long Value(Goal goal) => goal.Metric switch
    {
        "orders" => Book.Orders,
        "frontier" => Book.Frontier,
        "improvements" => Book.Improvements,
        "stamps" => Book.Stamps,
        _ => Book.Lifetime
    };

    void CheckGoals()
    {
        var goals = Route.Goals;
        var b = Book;
        while (b.Goal < goals.Length && Value(goals[b.Goal]) >= goals[b.Goal].Target)
        {
            b.Goal++;
            Day.Cleared = Tick;
            Day.SaveNow = true;
        }
        if (b.Goal == goals.Length && !b.Continued && Day.Page is not (5 or 9)) Day.Page = 6;
    }
}
