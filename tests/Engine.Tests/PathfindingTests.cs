using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class PathfindingTests(ITestOutputHelper log)
{
    private static Vector2 Center(int x, int y) => new(5 + 10 * x, 5 + 10 * y);

    private sealed class Board(string[] rows, bool diagonals = true, bool blocks = true)
    {
        public readonly World World = new();
        public readonly TileMap2D Map = new(rows, 10);
        public CollisionSpace2D Space { get; private set; } = null!;
        public Pathfinder2D Finder { get; private set; } = null!;
        public CollisionBody2D Actor { get; private set; } = null!;
        public PathWalk2D Walk;

        public Board Spawn(Vector2 start, float width = 10, bool circle = false)
        {
            Space = CollisionSpace2D.Create(World,
                new CollisionLayer2D("unit", blocks ? ["wall", "unit", "door"] : ["unit"], []),
                new CollisionLayer2D("wall", [], [], true), new CollisionLayer2D("door", [], []));
            Space.RegisterTiles("wall", Map.Solids);
            Actor = circle ? new(start, "unit", radius: width / 2) : new(start, "unit", size: new(width));
            World.Spawn("hero").Add(Actor);
            Finder = new(Map, diagonals);
            return this;
        }

        public PathResult2D Plan(Vector2 goal, int max = int.MaxValue, params string[] ignore) =>
            Finder.Find(Space, "hero", goal, ref Walk, max, ignore);

        public void Travel(Vector2 destination, float speed)
        {
            const float seconds = 1f / 60;
            // Derive turns from the original route. A float step can reach
            // one coordinate of an intermediate center a tick before the other.
            static (int, int) Direction(Vector2 v) => (Math.Sign(v.X), Math.Sign(v.Y));
            Vector2[] path = [Actor.Center, .. Walk.Remaining];
            var turns = new Queue<Vector2>();
            for (int i = 1; i < path.Length; i++)
                if (i + 1 == path.Length || Direction(path[i] - path[i - 1]) != Direction(path[i + 1] - path[i]))
                    turns.Enqueue(path[i]);
            for (int tick = 0; tick < 2000; tick++)
            {
                var status = Space.Follow("hero", ref Walk, speed, seconds);
                if (status == WalkStatus2D.Arrived)
                {
                    Assert.Equal(destination, Actor.Center);
                    Assert.Equal(Vector2.Zero, Actor.Velocity);
                    Assert.True(Walk.Remaining.IsEmpty);
                    Assert.Empty(turns);
                    return;
                }
                Assert.Equal(WalkStatus2D.Walking, status);
                Vector2 old = Actor.Center, next = turns.Peek();
                Assert.InRange(Actor.Velocity.Length(), 0, speed + .001f);
                var expected = old + Actor.Velocity * seconds;
                var moved = Space.Move("hero", seconds);
                Assert.False(moved.StartedOverlapping);
                Assert.NotEqual(old, Actor.Center);
                Assert.InRange(Actor.Center.X, Math.Min(old.X, next.X), Math.Max(old.X, next.X));
                Assert.InRange(Actor.Center.Y, Math.Min(old.Y, next.Y), Math.Max(old.Y, next.Y));
                // A legal touch can occur at an intermediate center. Move must
                // still realize the whole requested step on both axes.
                Assert.Equal(expected, Actor.Center);
                if (Actor.Center == next) turns.Dequeue();
            }
            Assert.Fail("The route did not finish.");
        }
    }

    [Theory]
    [InlineData(120, 60, false)]
    [InlineData(240, 60, false)]
    [InlineData(300, 60, false)]
    [InlineData(360, 60, false)]
    [InlineData(420, 60, false)]
    [InlineData(150, 10, false)]
    [InlineData(420, 60, true)]
    [InlineData(1500, 60, true)]
    public void CrossesCellCentersAtTheRequestedSpeed(int speed, int rate, bool diagonal)
    {
        var b = new Board(Enumerable.Repeat(new string('.', 60), diagonal ? 60 : 1).ToArray())
            .Spawn(Center(0, 0), 8, true);
        var goal = Center(50, diagonal ? 50 : 0);
        Assert.True(b.Plan(goal).Found);
        float step = (float)speed / rate, seconds = 1f / rate;
        int ticks = (int)Math.Ceiling(Vector2.Distance(b.Actor.Center, goal) / step);
        for (int i = 0; i < ticks; i++)
        {
            var from = b.Actor.Center;
            Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, speed, seconds));
            Assert.Equal(from, b.Actor.Center);
            b.Space.Move("hero", seconds);
            float length = Vector2.Distance(from, b.Actor.Center);
            Assert.InRange(Math.Abs(Math.Min(step, Vector2.Distance(from, goal)) - length), 0, .0001f);
        }
        Assert.Equal(goal, b.Actor.Center);
        Assert.Equal(WalkStatus2D.Arrived, b.Space.Follow("hero", ref b.Walk, speed, seconds));
        Assert.Empty(b.Walk.Remaining.ToArray());
        log.WriteLine($"{speed} units/s at {rate} Hz, diagonal {diagonal}, {ticks} ticks");
    }

    [Fact]
    public void ALongDiagonalClearsAnObstacleAwayFromBothMoveAxes()
    {
        var b = new Board(["....", "....", "#...", "...."]).Spawn(Center(0, 0), 8, true);
        Assert.Equal(42, b.Plan(Center(3, 3)).Cost);
        Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, 50, 1));
        var move = b.Space.Move("hero", 1);
        Assert.Null(move.Horizontal);
        Assert.Null(move.Vertical);
        Assert.Equal(Center(3, 3), b.Actor.Center);
    }

    [Fact]
    public void AThickBlockedGoalCanAlsoBeProvedLocally()
    {
        var board = new Board(Enumerable.Repeat(new string('.', 200), 200).ToArray()).Spawn(Center(0, 0), 8, true);
        board.World.Spawn("gate").Add(new CollisionBody2D(Center(5, 5), "door", size: new(30)));
        var result = board.Plan(Center(5, 5), 100);
        Assert.Equal(PathFailure2D.GoalBlocked, result.Reason);
        Assert.False(result.Truncated);
        Assert.Equal(Center(5, 3), result.Closest);
        Assert.Equal(62, result.Cost);
    }

    [Fact]
    public void ShortensOnlyTheUnsafeDiagonalStep()
    {
        var b = new Board(["..#.", "....", "....", "...."]).Spawn(Center(0, 0), 8, true);
        Assert.Equal(42, b.Plan(Center(3, 3)).Cost);
        for (int tick = 0; tick < 2; tick++)
        {
            Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, 50, 1));
            var move = b.Space.Move("hero", 1);
            Assert.Null(move.Horizontal);
            Assert.Null(move.Vertical);
            Assert.Equal(tick == 0 ? Center(1, 1) : Center(3, 3), b.Actor.Center);
        }
        Assert.Equal(WalkStatus2D.Arrived, b.Space.Follow("hero", ref b.Walk, 50, 1));
    }

    [Fact]
    public void AReopenedDoorResumesAnOptedInPartialWalkWithoutLosingItsReason()
    {
        var b = new Board(["....#.."]).Spawn(Center(0, 0), 8, true);
        var door = new CollisionBody2D(Center(1, 0), "door", size: new(10)) { Enabled = false };
        b.World.Spawn("gate").Add(door);
        Assert.Equal(PathFailure2D.Unreachable, b.Plan(Center(6, 0)).Reason);
        Assert.Equal(WalkStatus2D.Blocked, b.Space.Follow("hero", ref b.Walk, 10, 1));
        b.Walk.TakeClosest();
        door.Enabled = true;
        Assert.Equal(WalkStatus2D.Blocked, b.Space.Follow("hero", ref b.Walk, 10, 1));
        Assert.Equal(PathFailure2D.Obstructed, b.Walk.Reason);
        Assert.Equal("gate", b.Walk.Blocker?.Entity);
        Assert.Equal(Vector2.Zero, b.Actor.Velocity);
        door.Enabled = false;
        Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, 10, 1));
        Assert.Equal(PathFailure2D.Unreachable, b.Walk.Reason);
        Assert.Equal(0, b.Walk.Blocker?.Tile);
        b.Travel(Center(3, 0), 120);
    }

    private sealed class Hall : Simulation<int>
    {
        private readonly Pathfinder2D finder = new(40, 1, 10);
        public Hall() : base(60)
        {
            CollisionSpace2D.Register(Components);
            Components.Register<Guard>("demo.guard");
            CollisionSpace2D.Create(World, new CollisionLayer2D("unit", ["unit"], []));
            World.Spawn("front").Add(new CollisionBody2D(Center(2, 0), "unit", radius: 4)).Add(new Guard());
            World.Spawn("rear").Add(new CollisionBody2D(Center(0, 0), "unit", radius: 4)).Add(new Guard());
        }

        protected override void Update(int input)
        {
            var space = CollisionSpace2D.For(World);
            Walk("front", 30, 60);
            Walk("rear", 28, 90);

            void Walk(string id, int x, int speed)
            {
                ref var walk = ref World.Find(id).Get<Guard>().Walk;
                if (Tick == 0) Assert.True(finder.Find(space, id, Center(x, 0), ref walk, ignore: ["unit"]).Found);
                space.Follow(id, ref walk, speed, DeltaSeconds);
                space.Move(id, DeltaSeconds);
            }
        }
    }

    [Fact]
    public void RearWalkerWaitsAndCatchesUpWithOneSearchEvenAfterRestore()
    {
        var game = new Hall();
        var body = game.World.Find("rear").Get<CollisionBody2D>();
        var rear = game.World.Find("rear").Get<Guard>();
        Hall? copy = null;
        int waits = 0;
        for (int i = 0; i < 310; i++)
        {
            float previous = body.Center.X;
            game.Step(0);
            copy?.Step(0);
            Assert.InRange(body.Center.X, previous, 285);
            if (rear.Walk.Status == WalkStatus2D.Blocked)
            {
                waits++;
                Assert.Equal(PathFailure2D.Obstructed, rear.Walk.Reason);
                Assert.Equal("front", rear.Walk.Blocker?.Entity);
                Assert.Equal(Vector2.Zero, body.Velocity);
                if (copy == null)
                {
                    copy = new Hall();
                    copy.RestoreSnapshot(game.SaveSnapshot());
                }
            }
            if (copy != null) Assert.Equal(game.StateHash(), copy.StateHash());
        }
        Assert.True(waits > 1);
        Assert.Equal(Center(28, 0), body.Center);
        Assert.Equal(WalkStatus2D.Arrived, rear.Walk.Status);
        Assert.Null(rear.Walk.Blocker);
        Assert.Equal(PathFailure2D.None, rear.Walk.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStaleCopyFailsOnUseAndSaveWithRecoveryAdvice(bool otherEntity)
    {
        var game = new Chase();
        var target = otherEntity ? game.World.Spawn("other").Add(new Guard()).Get<Guard>() : game.Unit;
        var space = CollisionSpace2D.For(game.World);
        ref var walk = ref game.Unit.Walk;
        game.Finder.Find(space, "hero", Center(4, 1), ref walk);
        target.Other = walk;
        game.Step(0);
        var error = Assert.Throws<InvalidDataException>(() => game.SaveSnapshot());
        Assert.Contains("PathWalk2D", error.Message);
        Assert.Contains("default", error.Message);
        Assert.Throws<InvalidOperationException>(() => space.Follow("hero", ref target.Other, 25, .1f));
        Assert.Throws<InvalidOperationException>(() => target.Other.Status);
        target.Other = default;
        game.SaveSnapshot();
        target.Other = walk;
        space.Follow("hero", ref walk, 25, .1f);
        Assert.Throws<InvalidDataException>(() => game.SaveSnapshot());
        Assert.Throws<InvalidOperationException>(() => game.Finder.Find(space, "hero", Center(1, 1), ref target.Other));
    }

    [Fact]
    public void BlockedNearbyGoalNeedsOnlyALocalSearch()
    {
        var board = new Board(Enumerable.Repeat(new string('.', 200), 200).ToArray()).Spawn(Center(0, 0), 8, true);
        board.World.Spawn("player").Add(new CollisionBody2D(Center(3, 3), "unit", radius: 4));
        for (int i = 0; i < 2; i++)
        {
            long start = Stopwatch.GetTimestamp();
            var result = board.Plan(Center(3, 3));
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.Equal(PathFailure2D.GoalBlocked, result.Reason);
            Assert.Equal("player", result.Blocker?.Entity);
            Assert.False(result.Truncated);
            Assert.Equal(Center(3, 2), result.Closest);
            Assert.Equal(38, result.Cost);
            Assert.InRange(result.Visited, 1, 100);
            if (i == 1) log.WriteLine($"Nearby goal, {result.Visited} visits, {ms:F3} ms");
        }
    }

    [Fact]
    public void BlockedGoalsMatchExhaustiveDistanceCostAndRowOrder()
    {
        var rng = new Random(913);
        for (int i = 0; i < 400; i++)
        {
            int size = rng.Next(4, 16);
            var cells = Layout(rng, size, rng.Next(5, 50));
            int x = rng.Next(1, size), y = rng.Next(1, size);
            cells[y] = cells[y].Remove(x, 1).Insert(x, "#");
            var costs = Dijkstra(cells, i % 2 == 0);
            int closest = Enumerable.Range(0, costs.Length).Where(k => costs[k] != int.MaxValue)
                .OrderBy(k => Math.Pow(k % size - x, 2) + Math.Pow(k / size - y, 2))
                .ThenBy(k => costs[k]).ThenBy(k => k).First();
            var b = new Board(cells, i % 2 == 0).Spawn(Center(0, 0));
            var result = b.Plan(Center(x, y));
            Assert.Equal(PathFailure2D.GoalBlocked, result.Reason);
            Assert.False(result.Truncated);
            Assert.Equal(Center(closest % size, closest / size), result.Closest);
            Assert.Equal(costs[closest], result.Cost);
        }
    }

    [Fact]
    public void TakesTheUpperDetourAndCannotCutCorners()
    {
        var board = new Board([".....", "..#..", "....."]).Spawn(Center(0, 1));
        var path = board.Plan(Center(4, 1));
        Assert.True(path.Found);
        Assert.Equal(48, path.Cost);
        Assert.Equal(new[] { Center(1, 0), Center(2, 0), Center(3, 0), Center(4, 1) }, board.Walk.Remaining.ToArray());
        board.Travel(Center(4, 1), 1400);
        var corner = new Board([".#", "#."]).Spawn(Center(0, 0), 1);
        Assert.Equal(PathFailure2D.Unreachable, corner.Plan(Center(1, 1)).Reason);
    }

    // Independent uniform tile oracle. A cell-sized box may move diagonally
    // only if both adjacent orthogonal cells and the destination are empty.
    private static int[] Dijkstra(string[] rows, bool diagonals)
    {
        int width = rows[0].Length, height = rows.Length;
        var cost = Enumerable.Repeat(int.MaxValue, width * height).ToArray();
        cost[0] = 0;
        var next = new PriorityQueue<int, int>();
        next.Enqueue(0, 0);
        while (next.TryDequeue(out int id, out int d))
        {
            if (d != cost[id]) continue;
            int x = id % width, y = id / width;
            for (int i = Math.Max(x - 1, 0); i <= Math.Min(x + 1, width - 1); ++i)
            for (int j = Math.Max(y - 1, 0); j <= Math.Min(y + 1, height - 1); ++j)
            {
                bool diagonal = x != i && y != j;
                if (diagonal && (!diagonals || rows[j][x] == '#' || rows[y][i] == '#')) continue;
                int alt = d + (diagonal ? 14 : 10), k = j * width + i;
                if (rows[j][i] == '#' || cost[k] <= alt) continue;
                cost[k] = alt;
                next.Enqueue(k, alt);
            }
        }
        return cost;
    }

    private static string[] Layout(Random rng, int n, int chance)
    {
        string[] rows = new string[n];
        for (int y = 0; y < n; y++)
        {
            char[] row = new char[n];
            for (int x = 0; x < n; x++)
                row[x] = x == y && (x == 0 || x == n - 1) || rng.Next(100) >= chance ? '.' : '#';
            rows[y] = new(row);
        }
        return rows;
    }

    [Fact]
    public void MatchesDijkstraOnFourHundredMaps()
    {
        var rng = new Random(431);
        int reachable = 0;
        for (int i = 0; i < 400; i++)
        {
            int n = rng.Next(4, 15);
            var rows = Layout(rng, n, rng.Next(10, 50));
            bool diagonals = i % 2 == 0;
            var board = new Board(rows, diagonals).Spawn(Center(0, 0));
            var path = board.Plan(Center(n - 1, n - 1));
            int expected = Dijkstra(rows, diagonals)[^1];
            Assert.Equal(expected == int.MaxValue ? -1 : expected, path.Found ? path.Cost : -1);
            if (path.Found) reachable++;
        }
        Assert.InRange(reachable, 100, 350);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(10, false)]
    [InlineData(13, false)]
    [InlineData(4, true)]
    [InlineData(10, true)]
    [InlineData(13, true)]
    public void ActualSlowAndFastStepsFinishForRandomBodies(float width, bool circle)
    {
        var rng = new Random(552);
        int finished = 0;
        // Retain the dense layouts and add more open ones for the oversized actors.
        for (int i = 0; i < 120; i++)
        {
            var rows = Layout(rng, 9, i < 60 ? 12 : 3);
            Vector2 start = Center(0, 0) + new Vector2(rng.NextSingle() - .5f, rng.NextSingle() - .5f) * 6;
            var board = new Board(rows).Spawn(start, width, circle);
            for (int j = 0; j < 5; j++)
                board.World.Spawn($"wall{j}").Add(new CollisionBody2D(
                    new(10 + rng.NextSingle() * 70, 10 + rng.NextSingle() * 70), "door", radius: rng.NextSingle() * 4 + .1f));
            Vector2 goal = Center(8, 8);
            if (!board.Plan(goal).Found) continue;
            finished++;
            board.Travel(goal, 121);
            board.Space.Teleport("hero", start);
            Assert.True(board.Plan(goal).Found);
            board.Travel(goal, 2000);
        }
        log.WriteLine($"Walked {finished} reachable layouts at both speeds");
        Assert.True(finished >= 12, $"Only {finished} walks");
    }

    [Fact]
    public void UsesAnAxisBendFromOffCenterAndRejectsThinBarriers()
    {
        var b = new Board([".."]).Spawn(new(2, 2), 1);
        b.World.Spawn("post").Add(new CollisionBody2D(new(3.5f, 2), "door", radius: .2f));
        Assert.True(b.Plan(Center(1, 0)).Found);
        Assert.Equal(new Vector2(2, 5), b.Walk.Remaining[0]);
        b.Travel(Center(1, 0), 50);
        b.World.Spawn("thin").Add(new CollisionBody2D(new(10, 5), "door", size: new(.01f, 9)));
        var fail = b.Plan(Center(0, 0));
        Assert.Equal(PathFailure2D.Unreachable, fail.Reason);
        Assert.Equal("thin", fail.Blocker?.Entity);
    }

    [Fact]
    public void ObeysOneSidedBlocksIgnoresSelfAndFiltersOnlyPlanning()
    {
        foreach (bool blocks in new[] { false, true })
        {
            var b = new Board([".#.", "..."], blocks: blocks).Spawn(Center(0, 0), 6);
            var door = new CollisionBody2D(Center(1, 1), "door", size: new(8));
            b.World.Spawn("gate").Add(door);
            Assert.Equal(!blocks, b.Plan(Center(2, 0)).Found);
            door.Enabled = false;
            Assert.Equal(blocks ? 40 : 20, b.Plan(Center(2, 0)).Cost);
            door.Enabled = true;
            Assert.Equal(blocks ? 40 : 20, b.Plan(Center(2, 0), 50, "door").Cost);
            if (!blocks) continue;
            Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, 100, 1));
            b.Space.Move("hero", 1);
            Assert.Equal(WalkStatus2D.Blocked, b.Space.Follow("hero", ref b.Walk, 100, 1));
            Assert.Equal("gate", b.Walk.Blocker?.Entity);
        }
        string[] gap = ["..#..", ".....", "..#.."];
        Assert.True(new Board(gap).Spawn(Center(0, 1)).Plan(Center(4, 1)).Found);
        foreach (bool circle in new[] { false, true })
        {
            var big = new Board(gap).Spawn(Center(0, 1), 11, circle);
            Assert.Equal(PathFailure2D.Unreachable, big.Plan(Center(4, 1)).Reason);
        }
    }

    [Fact]
    public void ReportsFailuresAndOnlyFollowsTheClosestPathWhenAsked()
    {
        var b = new Board(["..#.."]).Spawn(Center(0, 0));
        var fail = b.Plan(Center(4, 0));
        Assert.Equal(PathFailure2D.Unreachable, fail.Reason);
        Assert.Equal(Center(1, 0), fail.Closest);
        Assert.Equal(10, fail.Cost);
        Assert.Equal(WalkStatus2D.Blocked, b.Space.Follow("hero", ref b.Walk, 80, 1));
        b.Walk.TakeClosest();
        b.Travel(Center(1, 0), 80);
        fail = b.Plan(Center(2, 0));
        Assert.Equal(PathFailure2D.GoalBlocked, fail.Reason);
        Assert.Equal(0, fail.Blocker?.Tile);
        Assert.Equal(Center(1, 0), fail.Closest);
        Assert.Equal(PathFailure2D.Outside, b.Plan(new(-1, 1)).Reason);
        Assert.Equal(Center(0, 0), b.Plan(new(-1, 1)).Closest);
        fail = b.Plan(Center(0, 0), 1);
        Assert.Equal(PathFailure2D.Limit, fail.Reason);
        Assert.Equal(1, fail.Visited);
        Assert.Equal(Center(1, 0), fail.Closest);
        fail = b.Plan(Center(2, 0), 1);
        Assert.False(fail.Truncated);
        Assert.Equal(PathFailure2D.GoalBlocked, fail.Reason);
        var distant = new Board(["..#"]).Spawn(Center(0, 0));
        fail = distant.Plan(Center(2, 0), 1);
        Assert.True(fail.Truncated);
        Assert.Equal(PathFailure2D.GoalBlocked, fail.Reason);
        Assert.Equal(0, b.Plan(new(11, 8)).Cost);
        Assert.Equal(WalkStatus2D.Arrived, b.Walk.Status);
        b.Space.Teleport("hero", Center(2, 0));
        fail = b.Plan(Center(4, 0));
        Assert.Equal(PathFailure2D.StartBlocked, fail.Reason);
        Assert.Null(fail.Closest);
        Assert.Equal(0, fail.Blocker?.Tile);
        b.Space.Teleport("hero", new(50, 0));
        Assert.Equal(PathFailure2D.Outside, b.Plan(Center(4, 0)).Reason);
        Assert.Throws<ArgumentException>(() => b.Plan(Center(4, 0), 10, "undefinedEntityLayer"));
    }

    [Fact]
    public void EitherInitialBendCanBeSealedWithoutOverlappingTheStart()
    {
        var board = new Board([".."]).Spawn(new(2, 2), 1);
        board.World.Spawn("x").Add(new CollisionBody2D(new(3.5f, 2), "door", radius: .2f));
        board.World.Spawn("y").Add(new CollisionBody2D(new(2, 3.5f), "door", radius: .2f));
        var path = board.Plan(Center(1, 0));
        Assert.Equal(PathFailure2D.StartBlocked, path.Reason);
        Assert.Equal("x", path.Blocker?.Entity);
        Assert.Null(path.Closest);
        Assert.True(board.Walk.Remaining.IsEmpty);
    }

    [Fact]
    public void ABlockedDiagonalInteriorNeedsAnOrthogonalDetour()
    {
        var board = new Board(["..", ".."]).Spawn(Center(0, 0), 2, true);
        board.World.Spawn("pin").Add(new CollisionBody2D(new(10, 10), "door", radius: .01f));
        Assert.Equal(20, board.Plan(Center(1, 1)).Cost);
        board.Travel(Center(1, 1), 2000);
    }

    [Fact]
    public void SearchesAndFollowersDoNotInterfereWhenSharingOneGrid()
    {
        var board = new Board(["....", "...."]).Spawn(Center(0, 0), 4);
        var companion = new CollisionBody2D(Center(3, 1), "unit", size: new(4));
        board.World.Spawn("second").Add(companion);
        PathWalk2D other = default;
        board.Plan(Center(3, 0));
        Assert.True(board.Finder.Find(board.Space, "second", Center(0, 1), ref other).Found);
        var saved = other.Remaining.ToArray();
        board.Travel(Center(3, 0), 200);
        Assert.Equal(saved, other.Remaining.ToArray());
        Assert.Equal(WalkStatus2D.Walking, board.Space.Follow("second", ref other, 100, 1));
        Assert.Equal(Center(3, 1), companion.Center);
        board.Space.Move("second", 1);
        Assert.Equal(Center(0, 1), companion.Center);
    }

    [Fact]
    public void RangeAndLayerErrorsAreActionable()
    {
        var board = new Board([".."]).Spawn(Center(0, 0));
        var grid = new Pathfinder2D(2, 2, 5, new(-2.5f, -2.5f));
        Assert.True(grid.SameCell(new(-1), new(1)));
        Assert.False(grid.SameCell(new(-1), new(2.5f)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pathfinder2D(0, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pathfinder2D(2, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => board.Plan(new(float.NaN, 5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => board.Plan(new(5), 0));
        Assert.Throws<KeyNotFoundException>(() => board.Finder.Find(board.Space, "missing", new(5), ref board.Walk));
        Assert.Throws<ArgumentException>(() => board.Plan(new(5), 20, "missing"));
        Assert.Throws<ArgumentOutOfRangeException>(() => board.Space.Follow("hero", ref board.Walk, 1, 0));
    }

    [Fact]
    public void BodyOrderCannotBreakTiesAndADoorCanInterruptTheRoute()
    {
        Vector2[]? reference = null;
        foreach (bool reverse in new[] { false, true })
        {
            var b = new Board([".....", ".....", "....."]).Spawn(Center(0, 1));
            var a = new CollisionBody2D(Center(2, 1), "door", size: new(10)) { Enabled = false };
            var z = new CollisionBody2D(Center(2, 1), "door", size: new(10)) { Enabled = false };
            if (reverse) b.World.Spawn("z").Add(z);
            b.World.Spawn("a").Add(a);
            if (!reverse) b.World.Spawn("z").Add(z);
            var goal = Center(4, 1);
            Assert.Equal(40, b.Plan(goal).Cost);
            Assert.Equal(WalkStatus2D.Walking, b.Space.Follow("hero", ref b.Walk, 10, 1));
            b.Space.Move("hero", 1);
            a.Enabled = z.Enabled = true;
            Assert.Equal(WalkStatus2D.Blocked, b.Space.Follow("hero", ref b.Walk, 10, 1));
            Assert.Equal("a", b.Walk.Blocker?.Entity);
            Assert.Equal(Vector2.Zero, b.Actor.Velocity);
            Assert.Equal(44, b.Plan(goal).Cost);
            var points = b.Walk.Remaining.ToArray();
            Assert.Equal(new[] { Center(1, 0), Center(2, 0), Center(3, 0), goal }, points);
            if (reference == null) reference = points;
            else Assert.Equal(reference, points);
            Assert.True(b.Finder.SameCell(b.Walk.Goal, new(49, 18)));
            Assert.False(b.Finder.SameCell(b.Walk.Goal, new(39, 18)));
            b.Travel(goal, 120);
        }
    }

    private sealed class Guard
    {
        public PathWalk2D Walk;
        public PathWalk2D Other;
    }

    private sealed class Chase : Simulation<int>
    {
        public readonly Pathfinder2D Finder = new(5, 3, 10);
        public Guard Unit => World.Find("hero").Get<Guard>();
        public Chase() : base(10)
        {
            CollisionSpace2D.Register(Components);
            Components.Register<Guard>("demo.guard");
            CollisionTests.Space(World);
            World.Spawn("hero").Add(new CollisionBody2D(Center(0, 1), "player", radius: 5)).Add(new Guard());
            World.Spawn("gate").Add(new CollisionBody2D(Center(2, 1), "wall", size: new(10)) { Enabled = false });
        }

        protected override void Update(int input)
        {
            var space = CollisionSpace2D.For(World);
            ref var walk = ref Unit.Walk;
            if (Tick == 0 || input == 1) Finder.Find(space, "hero", Center(4, 1), ref walk);
            space.Follow("hero", ref walk, 25, DeltaSeconds);
            space.Move("hero", DeltaSeconds);
            if (Tick == 2) World.Find("gate").Get<CollisionBody2D>().Enabled = true;
        }
    }

    [Fact]
    public void RestoresDefaultMovingInterruptedAndReplannedWalksWithoutSearching()
    {
        var game = new Chase();
        var replay = new Chase();
        var restored = new List<Chase>();
        for (int tick = 0; tick <= 35; tick++)
        {
            if (tick is 0 or 1 or 3 or 6 or 12 or 24 or 35)
            {
                var copy = new Chase();
                copy.RestoreSnapshot(game.SaveSnapshot());
                restored.Add(copy);
            }
            if (tick == 3) Assert.Equal(Center(2, 1), game.Unit.Walk.Remaining[1]);
            if (tick == 6) Assert.Equal("gate", game.Unit.Walk.Blocker?.Entity);
            if (tick == 35) Assert.Equal(WalkStatus2D.Arrived, game.Unit.Walk.Status);
            string hash = game.StateHash();
            int input = tick == 7 ? 1 : 0;
            foreach (var other in restored.Append(replay))
            {
                Assert.Equal(hash, other.StateHash());
                other.Step(input);
            }
            game.Step(input);
        }
    }

    [Fact]
    public void HeadlessQueriesPageBothPathsWithoutTouchingTheSavedGame()
    {
        var game = new Chase();
        game.Step(0);
        string hash = game.StateHash();
        GameCli<Chase, int> Cli(bool on) => new()
        {
            DefaultScene = "unused", Load = _ => game, Inspect = (g, _) => g.Tick,
            Pathfinding = on ? (g, o) => PathQuery2D.Read(g, o, g.Finder, e => e.Get<Guard>().Walk) : null
        };
        JsonElement Call(bool on, int code, params string[] args)
        {
            StringWriter output = new(), error = new();
            int result = Cli(on).Run(args, output, error);
            Assert.True(result == code, error + output.ToString());
            Assert.Equal(hash, game.StateHash());
            return JsonDocument.Parse((code == 0 ? output : error).ToString()).RootElement.Clone();
        }
        foreach (string command in new[] { "--help", "describe" })
        {
            Assert.False(Call(false, 0, command).GetProperty("commands").TryGetProperty("path", out _));
            Assert.True(Call(true, 0, command).GetProperty("commands").TryGetProperty("path", out _));
        }
        for (int i = 0; i < 3; i++)
        {
            var r = Call(true, 0, "path", "--entity", "hero", "--goal", "45,5", "--from", "1", "--limit", "1");
            Assert.Equal(hash, r.GetProperty("hash").GetString());
            Assert.Equal(44, r.GetProperty("cost").GetInt32());
            Assert.Equal("--from 2 --limit 1", r.GetProperty("path").GetProperty("next").GetString());
            var saved = r.GetProperty("walk");
            Assert.Equal(15, saved.GetProperty("goal").GetProperty("y").GetInt32());
            Assert.Equal(25, saved.GetProperty("remaining").GetProperty("items")[0].GetProperty("x").GetInt32());
        }
        var limited = Call(true, 0, "path", "--entity", "hero", "--goal", "45,5", "--max-visited", "1");
        Assert.Equal("limit", limited.GetProperty("reason").GetString());
        Assert.Equal(1, limited.GetProperty("visited").GetInt32());
        var outside = Call(true, 0, "path", "--entity", "hero", "--goal", "50,5");
        Assert.Equal("outside", outside.GetProperty("reason").GetString());
        Assert.Equal(5, outside.GetProperty("grid").GetProperty("columns").GetInt32());
        foreach (var (key, value) in new[] { ("--entity", "unknown"), ("--goal", "NaN,8"),
            ("--goal", "5"), ("--from", "-1"), ("--limit", "0"), ("--max-visited", "0") })
        {
            string[] args = ["path", "--entity", "hero", "--goal", "5,5"];
            if (key == "--entity") args[2] = value;
            else if (key == "--goal") args[4] = value;
            else args = [.. args, key, value];
            Assert.Contains(key, Call(true, 2, args).GetProperty("error").GetString());
        }
    }

    [Fact]
    public void WarmSearchAndFollowDoNotAllocate()
    {
        AllocationCheck.Zero(() =>
        {
            var b = new Board([".....", "..#..", "....."]).Spawn(Center(0, 1), 9, true);
            long search = long.MaxValue, follow = long.MaxValue;
            for (int i = 0; i < 108; i++)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                var path = b.Finder.Find(b.Space, "hero", Center(4, 1), ref b.Walk);
                long split = GC.GetAllocatedBytesForCurrentThread();
                var status = b.Space.Follow("hero", ref b.Walk, 60, 1f / 60);
                long end = GC.GetAllocatedBytesForCurrentThread();
                Assert.Equal(48, path.Cost);
                Assert.Equal(WalkStatus2D.Walking, status);
                if (i < 8) continue;
                search = Math.Min(search, split - start);
                follow = Math.Min(follow, end - split);
            }
            log.WriteLine($"Find {search} B, Follow {follow} B");
            return search + follow;
        }, log.WriteLine);
    }

    [Fact]
    public void MeasureTwoHundredSquare()
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        var barrier = new CollisionBody2D(new(1000, 1000), "wall", size: new(1, 2000)) { Enabled = false };
        world.Spawn("wall").Add(barrier);
        var finder = new Pathfinder2D(200, 200, 10);
        var goal = Center(199, 199);
        string[] ids = new string[100];
        var walks = new PathWalk2D[100];
        for (int i = 0; i < 100; i++)
        {
            ids[i] = $"player{i}";
            world.Spawn(ids[i]).Add(new CollisionBody2D(Center(0, i), "player", radius: 4));
        }
        string[] ignore = ["player"];
        foreach (var (count, blocked, budget) in new[]
            { (1, false, int.MaxValue), (1, true, int.MaxValue), (1, true, 500), (100, false, int.MaxValue) })
        {
            barrier.Enabled = blocked;
            int visited = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                visited = 0;
                bool valid = true;
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                {
                    var path = finder.Find(space, ids[i], goal, ref walks[i], budget, ignore);
                    valid &= path.Reason == (budget == 500 ? PathFailure2D.Limit :
                        blocked ? PathFailure2D.Unreachable : PathFailure2D.None);
                    visited += path.Visited;
                }
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.True(valid);
                Assert.Equal(blocked ? Math.Min(20000, budget) : count * 200, visited);
                if (pass == 1) log.WriteLine($"{count} units, barrier {blocked}, {visited} visits, {elapsed:F3} ms");
            }
        }
    }
}
