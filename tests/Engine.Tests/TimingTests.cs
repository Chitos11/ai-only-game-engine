using System.Diagnostics;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit.Abstractions;
using static Engine.Core.StateRule;

namespace Engine.Tests;

public sealed class TimingTests(ITestOutputHelper log)
{
    [Fact]
    public void TimerCountsBoundariesOnceAndRestarts()
    {
        TickTimer timer = default;
        Assert.False(timer.Started);
        Assert.False(timer.IsFinished(100));
        Assert.False(timer.JustFinished(100));
        Assert.Equal(0, timer.Progress(100));
        timer.Start(7, 1);
        Assert.True(timer.Started);
        Assert.Equal(1, timer.Remaining(7));
        Assert.False(timer.JustFinished(7));
        Assert.True(timer.IsFinished(8));
        Assert.True(timer.JustFinished(8));
        Assert.False(timer.JustFinished(8));
        Assert.Equal(0, timer.Consume(30));
        Assert.Equal(1, timer.Progress(30));
        timer.Restart(30);
        Assert.False(timer.IsFinished(30));
        Assert.True(timer.JustFinished(31));

        timer.Start(10, 8_000_000_000);
        timer.Pause(2_000_000_010);
        Assert.Equal(6_000_000_000, timer.Remaining(20_000_000_010));
        Assert.Equal(.25, timer.Progress(20_000_000_010));
        timer.Resume(20_000_000_010);
        Assert.Equal(1, timer.Remaining(26_000_000_009));
        Assert.True(timer.JustFinished(26_000_000_010));
    }

    [Fact]
    public void RepetitionKeepsTheRemainderAndAllMissedPeriods()
    {
        TickTimer timer = default;
        timer.Start(10, 4, repeat: true);
        Assert.Equal(0, timer.Consume(13));
        Assert.Equal(3, timer.Consume(23));
        Assert.Equal(0, timer.Consume(23));
        Assert.Equal(3, timer.Remaining(23));
        Assert.Equal(.25, timer.Progress(23));
        timer.Pause(24);
        Assert.False(timer.JustFinished(40));
        timer.Resume(40);
        Assert.Equal(2, timer.Remaining(40));
        Assert.Equal(1, timer.Consume(42));
        Assert.Equal(0, timer.Progress(42));
        Assert.Equal(4, timer.Remaining(42));
        Assert.False(timer.IsFinished(42));
        timer.Start(0, 1, repeat: true);
        Assert.Equal(long.MaxValue, timer.Consume(long.MaxValue));
        Assert.False(timer.JustFinished(long.MaxValue));
    }

    [Fact]
    public void InvalidTimesAndOverflowDoNotWrapOrPartiallyAdvance()
    {
        Assert.Equal(2, TickTimer.FromSeconds(.025m, 60));
        Assert.Equal(1, TickTimer.FromSeconds(.024m, 60));
        Assert.Throws<OverflowException>(() => TickTimer.FromSeconds(decimal.MaxValue, 60));
        TickTimer timer = default;
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.Start(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.Start(-1, 2));
        timer.Start(0, 2);
        Assert.Throws<OverflowException>(() => timer.Restart(long.MaxValue));
        timer.Pause(1);
        Assert.Throws<OverflowException>(() => timer.Resume(long.MaxValue));
        Assert.Equal(1, timer.Remaining(long.MaxValue));
        var clock = new GameClock(tick: long.MaxValue, fraction: 50);
        Assert.Throws<OverflowException>(() => clock.Advance());
        Assert.Equal((0L, 50), (clock.UnscaledTick, clock.Fraction));
        Assert.Throws<OverflowException>(() => new GameClock(unscaledTick: long.MaxValue).Advance());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameClock(fraction: 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameClock(scalePercent: -1));
        Assert.Throws<OverflowException>(() => new Tween<float>(1, 2, long.MaxValue, 1));
    }

    private static StateRules MakeRules() => new("idle",
        On("idle", "go", "attack"), On("attack", "go", "attack"),
        After("attack", 3, "idle"), Any("hit", "hurt"), After("hurt", 2, "idle"));

    [Fact]
    public void SignalsWinEvenOnReentryAndStepsExplainMisses()
    {
        var rules = MakeRules();
        var state = rules.Start(7);
        Assert.Equal(TransitionReason.NoRule, rules.Step(ref state, 8, "stop").Reason);
        Assert.True(rules.Step(ref state, 9, "go").Changed);
        Assert.Equal(TransitionReason.TooEarly, rules.Step(ref state, 11).Reason);
        var again = rules.Step(ref state, 12, "go");
        Assert.Equal((true, "attack", "attack", TransitionReason.Signal),
            (again.Changed, again.From, again.To, again.Reason));
        Assert.Equal(new StateValue("attack", "attack", 12), state);
        Assert.True(rules.Step(ref state, 15, "hit").Changed);
        Assert.Equal(new StateValue("hurt", "attack", 15), state);
        Assert.Equal(TransitionReason.Elapsed, rules.Step(ref state, 99).Reason);
        Assert.Equal(new StateValue("idle", "hurt", 99), state);
        var end = new StateRules("open", After("open", 1, "closed"), End("closed"));
        var door = end.Start(0);
        Assert.True(end.Step(ref door, 1).Changed);
        Assert.False(end.Step(ref door, 2).Changed);
    }

    [Fact]
    public void BadRulesAndStaleStateGiveTheName()
    {
        static void Invalid(string name, params StateRule[] rules) =>
            Assert.Contains(name, Assert.ThrowsAny<ArgumentException>(() => new StateRules("idle", rules)).Message);
        Invalid("idle", On("idle", "go", "idle"), On("idle", "go", "idle"));
        Invalid("idle", After("idle", 1, "idle"), After("idle", 2, "idle"));
        Invalid("idle", On("idle", "go", "idle"));
        Invalid("idle", On("idle", "go", "idle"), Any("go", "idle"));
        Invalid("idle", Any("go", "idle"), On("idle", "go", "idle"));
        Invalid("idle", Any("go", "idle"), Any("go", "idle"));
        Invalid("lost", End("idle"), On("lost", "go", "idle"));
        Invalid("stuck", On("idle", "go", "stuck"));
        Invalid("idle", End("idle"), After("idle", 1, "idle"));
        Invalid("idle", After("idle", 0, "idle"));
        Invalid("idle", After("idle", -1, "idle"));
        var rules = MakeRules();
        foreach (var saved in new[] { new StateValue("gone"), new StateValue("idle", "gone") })
        {
            var state = saved;
            Assert.Contains("gone", Assert.Throws<InvalidOperationException>(() => rules.Step(ref state, 1)).Message);
        }
    }

    [Fact]
    public void TenThousandSignalsMatchIndependentReference()
    {
        var rules = MakeRules();
        var actual = rules.Start(0);
        string?[] signals = [null, "hit", "go", "other", null];
        var random = new Random(444);
        string current = "idle";
        string? previous = null;
        long entered = 0;
        for (int tick = 1; tick <= 10_000; tick++)
        {
            string? signal = signals[random.Next(signals.Length)];
            string? next = signal switch
            {
                "hit" => "hurt",
                "go" when current != "hurt" => "attack",
                _ when current == "attack" && tick - entered >= 3 => "idle",
                _ when current == "hurt" && tick - entered >= 2 => "idle",
                _ => null
            };
            if (next != null) (previous, current, entered) = (current, next, tick);
            Assert.Equal(next != null, rules.Step(ref actual, tick, signal).Changed);
            Assert.Equal(new StateValue(current, previous, entered), actual);
        }
    }

    [Fact]
    public void DefaultTimersTweensAndColorsRoundTrip()
    {
        var game = new TimeGame();
        game.Components.Register<Empty>("game.empty");
        var value = new Empty(default, default, default, default, default, default);
        game.World.Spawn("hero").Add(value);
        byte[] snapshot = game.SaveSnapshot();
        game.RestoreSnapshot(snapshot);
        Assert.Equal(snapshot, game.SaveSnapshot());
        var copy = game.World.Find("hero").Get<Empty>();
        Assert.Equal(value, copy);
        Assert.False(copy.Timer.Started);
        Assert.False(copy.Amount.Started);
        Assert.True(new Tween<float>(0, 1, 0, 1).Started);
        Assert.Contains("Initialize", Assert.Throws<InvalidOperationException>(() => copy.Amount.At(0)).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(1, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 0, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 0, 0, 0, Ease.QuadIn));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 0, 0, 0, loop: TweenLoop.Repeat));
    }

    private sealed record Empty(TickTimer Timer, Tween<float> Amount, Tween<Vector2> Point,
        Tween<Vector3> Position, Tween<Rgba> Tint, Rgba Color);

    [Fact]
    public void DefaultStateAndTransitionRoundTripButCannotStepAnUnnamedState()
    {
        var game = new TimeGame();
        game.Components.Register<StateValue>("game.state");
        game.Components.Register<Transition>("game.transition");
        game.World.Spawn("hero").Add(default(StateValue)).Add(default(Transition));
        byte[] snapshot = game.SaveSnapshot();
        game.RestoreSnapshot(snapshot);
        Assert.Equal(snapshot, game.SaveSnapshot());
        var state = game.World.Find("hero").Get<StateValue>();
        Assert.Equal(default, state);
        Assert.Equal(default, game.World.Find("hero").Get<Transition>());
        Assert.Throws<InvalidOperationException>(() => MakeRules().Step(ref state, 1));
    }

    [Fact]
    public void AGlobalSelfLoopCannotHideAMissingExit()
    {
        var end = new StateRules("done", End("done"));
        var done = end.Start(0);
        Assert.False(end.Step(ref done, 1, "hit").Changed);
        var error = Assert.Throws<ArgumentException>(() => new StateRules("Patrol",
            On("Patrol", "ready", "Attack"), After("Attack", 3, "Patrol"), Any("hit", "Hurt")));
        Assert.Contains("Hurt", error.Message);
        Assert.Contains("trap", Assert.Throws<ArgumentException>(() => new StateRules("a",
            After("a", 1, "trap"), After("trap", 2, "trap"))).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalSignalWinsRegardlessOfDefinitionOrder(bool localFirst)
    {
        var local = On("Guard", "hit", "Guard");
        var global = Any("hit", "Hurt");
        var rules = new StateRules("Guard", localFirst ? local : global, localFirst ? global : local,
            After("Guard", 1, "Open"), On("Open", "block", "Guard"), After("Hurt", 2, "Guard"));
        var state = rules.Start(0);
        Assert.True(rules.Step(ref state, 1, "hit").Changed);
        Assert.Equal(new StateValue("Guard", "Guard", 1), state);
        Assert.True(rules.Step(ref state, 2).Changed);
        Assert.Equal("Open", state.Current);
        Assert.True(rules.Step(ref state, 3, "hit").Changed);
        Assert.Equal("Hurt", state.Current);
    }

    [Fact]
    public void IgnoreIsDistinctFromMissAndBlocksTheGlobalSignalAndTimeout()
    {
        var rules = new StateRules("Guard", Ignore("Guard", "hit"), Any("hit", "Hurt"),
            After("Guard", 1, "Open"), After("Hurt", 1, "Guard"));
        var state = rules.Start(0);
        Assert.Equal(TransitionReason.NoRule, rules.Step(ref state, 0, "absent").Reason);
        var ignored = rules.Step(ref state, 1, "hit");
        Assert.False(ignored.Changed);
        Assert.Equal(TransitionReason.Ignored, ignored.Reason);
        Assert.Equal(new StateValue("Guard"), state);
        Assert.Equal("Open", rules.Step(ref state, 2).To);
        Assert.Equal("Hurt", rules.Step(ref state, 3, "hit").To);

        Assert.Contains("idle", Assert.Throws<ArgumentException>(() => new StateRules("idle",
            Ignore("idle", "hit"), On("idle", "hit", "idle"))).Message);
        Assert.Contains("block", Assert.Throws<ArgumentException>(() => new StateRules("open",
            Any("hit", "hurt"), After("open", 1, "block"), Ignore("block", "hit"),
            After("hurt", 1, "open"))).Message);
        Assert.Contains("hidden", Assert.Throws<ArgumentException>(() => new StateRules("open",
            Any("hit", "hidden"), Ignore("open", "hit"), After("open", 1, "done"),
            End("done"), End("hidden"))).Message);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(0)]
    public void DrawTimeJoinsTheNextStepIncludingRemaindersAndFreeze(int speed)
    {
        var clock = new GameClock(scalePercent: speed);
        var motion = new Tween<float>(0, 100, 0, 100);
        float last = 0;
        for (int input = 0; input < 32; input++)
        {
            if (input == 7) clock.Freeze(3);
            var start = clock.DrawTime(0);
            Assert.Equal(clock.Tick, start.Tick);
            Assert.Equal(clock.Fraction / 100d, start.Fraction);
            for (int sub = 0; sub <= 128; sub++)
            {
                var time = clock.DrawTime(sub / 128d);
                Assert.InRange(time.Fraction, 0, 1);
                if (clock.FrozenTicks > 0 || speed == 0) Assert.Equal(start, time);
                float value = motion.At(time.Tick, time.Fraction);
                Assert.True(value >= last);
                last = value;
            }
            var end = clock.DrawTime(1);
            clock.Advance();
            Assert.Equal(end, clock.DrawTime(0));
        }
        Assert.Equal(speed * 29 / 100f, last);
    }

    [Fact]
    public void DrawTimePreservesLargeIntegerTicksAndRejectsBadFractions()
    {
        var clock = new GameClock(tick: long.MaxValue - 2, fraction: 75, scalePercent: 250);
        Assert.Equal((long.MaxValue, 0d), clock.DrawTime(.5));
        Assert.Throws<OverflowException>(() => clock.DrawTime(1));
        foreach (double invalid in new[] { -1, double.NaN, double.PositiveInfinity, 1.001 })
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.DrawTime(invalid));
        clock.ScalePercent = 0;
        Assert.Equal((long.MaxValue - 2, .75), clock.DrawTime(.9));
    }

    [Fact]
    public void EveryCurveHasExactLandmarks()
    {
        (Ease Curve, float Quarter, float Half)[] expected =
        [
            (Ease.Linear, .25f, .5f),
            (Ease.QuadIn, .0625f, .25f), (Ease.QuadOut, .4375f, .75f), (Ease.QuadInOut, .125f, .5f),
            (Ease.CubicIn, .015625f, .125f), (Ease.CubicOut, .578125f, .875f), (Ease.CubicInOut, .0625f, .5f),
            (Ease.BackOut, .7890625f, 1.0625f), (Ease.BounceOut, .47265625f, .765625f)
        ];
        Assert.Equal(Enum.GetValues<Ease>(), expected.Select(e => e.Curve));
        foreach (var (curve, quarter, half) in expected)
        {
            var tween = new Tween<float>(0, 1, 9, 4, curve);
            foreach (var (tick, value) in new[] { (8, 0f), (9, 0f), (10, quarter), (11, half), (13, 1f), (99, 1f) })
                Assert.Equal(BitConverter.SingleToInt32Bits(value), BitConverter.SingleToInt32Bits(tween.At(tick)));
        }
    }

    [Fact]
    public void TweenUsesExactEndpointsAndIntegerCyclesAndRetargetsWithoutJumping()
    {
        var motion = new Tween<Vector2>(new(1, -1), new(5, 7), 4, 4, loop: TweenLoop.PingPong);
        Assert.Equal(new Vector2(1.5f, 0), motion.At(4, .5f));
        Assert.Equal(motion.To, motion.At(7, 1));
        Assert.Equal(motion.From, motion.At(12));
        Assert.Equal(new Vector2(4, 5), motion.At(9));
        Assert.Equal(motion.At(9), motion.Retarget(9, new(99), 10).At(9));
        var repeat = new Tween<Vector3>(Vector3.Zero, new(4, 8, -4), 0, 4, loop: TweenLoop.Repeat);
        Assert.Equal(new Vector3(3, 6, -3), repeat.At(long.MaxValue));
        Assert.Equal(Vector3.Zero, repeat.At(4));
        var color = new Tween<Rgba>(new(0, 20, 100), new(255, 100, 0, 0), 0, 2);
        Assert.Equal(new Rgba(128, 60, 50, 128), color.At(1));
        var precise = new Tween<float>(float.MaxValue, -0f, 0, 10, Ease.BackOut);
        Assert.Equal(int.MinValue, BitConverter.SingleToInt32Bits(precise.At(10)));
        Assert.Equal(precise.At(3), precise.Retarget(3, -1, 10).At(3));
        Assert.Equal(0, new Tween<float>(float.MaxValue, float.MinValue, 0, 2).At(1));
    }

    [Fact]
    public void InvalidTweenInputsAndUnrepresentableOvershootAreRejected()
    {
        foreach (var x in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(x, 1, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<Vector2>(default, new(0, x), 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<Vector3>(new(0, 0, x), default, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 1, 0, 1).At(0, x));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tween<float>(0, 1, 0, 1, (Ease)77));
        Assert.Throws<OverflowException>(() => new Tween<float>(0, float.MaxValue, 0, 2, Ease.BackOut).At(1));
    }

    private sealed class TimeGame : Simulation<int>
    {
        public GameClock Clock => World.GetResource<GameClock>();
        public int Steps { get; private set; }

        public TimeGame() : base(60)
        {
            Components.RegisterResource<GameClock>("game.clock");
            World.AddResource(new GameClock());
        }

        protected override void Update(int scale)
        {
            Clock.ScalePercent = scale;
            if (Tick % 71 == 19) Clock.Freeze(4);
            Steps = Clock.Advance();
        }
    }

    [Fact]
    public void EveryClockSnapshotContinuesWithTheSameStepsAndHashes()
    {
        var original = new TimeGame();
        var restored = new TimeGame();
        // Use total active hundredths as an independent reference, without carrying a remainder.
        int total = 0;
        int[] speeds = [30, 100, 250, 0, 30, 30, 250];
        var snapshots = new byte[1000][];
        var expected = new (int Speed, int Steps, string Hash)[snapshots.Length];
        for (int i = 0; i < snapshots.Length; i++)
        {
            snapshots[i] = original.SaveSnapshot();
            int speed = speeds[i % speeds.Length];
            int before = total / 100;
            int phase = i % 71;
            if (phase is < 19 or > 22) total += speed;
            original.Step(speed);
            Assert.Equal(total / 100 - before, original.Steps);
            Assert.Equal(total / 100, original.Clock.Tick);
            Assert.Equal(total % 100, original.Clock.Fraction);
            Assert.Equal(i + 1, original.Clock.UnscaledTick);
            Assert.Equal(phase is >= 19 and <= 22 ? 22 - phase : 0, original.Clock.FrozenTicks);
            expected[i] = (speed, original.Steps, original.StateHash());
        }

        // Start again at every possible cut, including pauses inside a freeze.
        for (int cut = 0; cut < snapshots.Length; cut++)
        {
            restored.RestoreSnapshot(snapshots[cut]);
            Assert.Equal(snapshots[cut], restored.SaveSnapshot());
            for (int i = cut; i < snapshots.Length; i++)
            {
                restored.Step(expected[i].Speed);
                // Still hash every continuation. Avoid the assertion library's string
                // comparison and formatting path on half a million matching pairs.
                if (expected[i].Steps != restored.Steps)
                    Assert.Fail($"Cut {cut}, tick {i}: expected {expected[i].Steps} steps, got {restored.Steps}");
                string hash = restored.StateHash();
                if (expected[i].Hash != hash)
                    Assert.Fail($"Cut {cut}, tick {i}: expected {expected[i].Hash}, got {hash}");
            }
        }
    }

    private sealed record Saved(StateValue Mode, TickTimer Timer, Tween<Vector2> Position,
        Tween<Vector3> WorldPosition, Tween<Rgba> Tint, Tween<float> Number);

    [Fact]
    public void NestedTypesSurviveSnapshotsIncludingPauseAndConsumedCycles()
    {
        TickTimer timer = default;
        timer.Start(0, 5, repeat: true);
        Assert.Equal(2, timer.Consume(11));
        timer.Pause(12);
        var value = new Saved(new("hurt", "idle", 7), timer,
            new(new(1, 2), new(3, 4), 2, 20, Ease.QuadIn), new(default, new(1, 2, 3), 0, 40),
            new(new(1, 2, 3), new(4, 5, 6), 5, 10), new(1, 2, 3, 4));
        var game = new TimeGame();
        game.Components.Register<Transition>("game.transition");
        var transition = new Transition("idle", "hurt", TransitionReason.Signal);
        game.World.Spawn("last").Add(transition);
        game.Components.Register<Saved>("game.saved");
        game.World.Spawn("hero").Add(value);
        var bytes = game.SaveSnapshot();
        game.RestoreSnapshot(bytes);
        Assert.Equal(bytes, game.SaveSnapshot());
        var actual = game.World.Find("hero").Get<Saved>();
        Assert.Equal(value, actual);
        Assert.Equal(transition, game.World.Find("last").Get<Transition>());
        timer = actual.Timer;
        timer.Resume(50);
        Assert.Equal(0, timer.Consume(52));
        Assert.Equal(1, timer.Consume(53));
    }

    private struct Actor
    {
        public StateValue State;
        public TickTimer Timer;
        public Tween<Vector2> Motion;
        public Vector2 Position;
    }

    [Fact]
    public void AThousandEntitiesAllocateNothing() => AllocationCheck.Zero(() =>
    {
        var rules = MakeRules();
        var world = new World();
        TickTimer timer = default;
        timer.Start(0, 1, repeat: true);
        for (int i = 0; i < 1000; i++)
            world.Spawn($"enemy{i}").Add(new Actor
            {
                State = rules.Start(0), Timer = timer,
                Motion = new(default, Vector2.One, 0, 7, Ease.CubicInOut, TweenLoop.PingPong)
            });
        long tick = 0;
        int transitions = 0;
        ComponentAction<Actor> update = (Entity _, ref Actor actor) =>
        {
            if (actor.Timer.JustFinished(tick) && rules.Step(ref actor.State, tick, "go").Changed)
                transitions++;
            actor.Position = actor.Motion.At(tick);
        };
        for (int i = 0; i < 50; i++) { tick++; world.ForEach(update); }
        transitions = 0;
        const int count = 200;
        long start = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) { tick++; world.ForEach(update); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / count;
        Assert.Equal(count * 1000, transitions);
        log.WriteLine($"1,000 entities, {count} ticks: {ms:F4} ms/tick, {bytes} bytes total.");
        return bytes;
    }, log.WriteLine);
}
