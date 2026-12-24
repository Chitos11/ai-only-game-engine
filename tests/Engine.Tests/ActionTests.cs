using System.Numerics;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public class ActionTests
{
    [Fact]
    public void EventsFollowFrameDurationsEvenWithNonIntegralTicksAndSpeedChanges()
    {
        var player = new Animator2D(50);
        List<string> log = [];
        player.Marker += log.Add;
        player.Completed += () => log.Add("done");
        player.Play(new AnimationClip2D(20, [new(8, 1, "start"), new(5, 2, "open"), new(11, 1, "close")]));
        Assert.Equal(["start"], log);
        for (int i = 0; i < 2; i++) player.Advance();
        Assert.Equal(8, player.Sprite);
        player.Advance();
        Assert.Equal(5, player.Sprite);
        player.SpeedPercent = 0;
        player.Advance();
        player.SpeedPercent = 200;
        for (int i = 0; i < 5; i++) player.Advance();
        Assert.True(player.Finished);
        Assert.Equal(11, player.Sprite);
        Assert.Equal(["start", "open", "close", "done"], log);
    }

    [Fact]
    public void ALoopCanSkipTheIntroAndAHandlerCanReplaceTheClipMidTick()
    {
        var animator = new Animator2D(30);
        var idle = new AnimationClip2D(10, [new(3), new(4)], loopStart: 0);
        var markers = new List<string>();
        animator.Marker += mark =>
        {
            markers.Add(mark);
            if (markers.Count == 4) animator.Play(idle);
        };
        animator.Play(new AnimationClip2D(180, [new(1, 1, "a"), new(7, 1, "b"), new(2, 1, "c")], loopStart: 1));
        animator.Advance();
        Assert.Equal(["a", "b", "c", "b"], markers);
        Assert.Equal(3, animator.Sprite);
        animator.Advance();
        animator.Advance();
        Assert.Equal(3, animator.Sprite);
        animator.Advance();
        Assert.Equal(4, animator.Sprite);
        animator.Stop();
        animator.Advance();
        Assert.False(animator.Playing);
    }

    [Fact]
    public void SlowMotionAndHitStopPreserveFractionAndUnscaledTime()
    {
        var time = new GameTime { ScalePercent = 50 };
        Assert.Equal(0, time.Advance());
        time.Freeze(2);
        time.Freeze(1);
        Assert.Equal(0, time.Advance());
        Assert.Equal(0, time.Advance());
        Assert.Equal(1, time.Advance());
        Assert.Equal(4, time.UnscaledTick);
        Assert.Equal(1, time.Tick);
        time.ScalePercent = 200;
        Assert.Equal(2, time.Advance());
        Assert.Equal(3, time.Tick);
        Assert.Throws<ArgumentOutOfRangeException>(() => time.ScalePercent = -1);
    }

    [Fact]
    public void TransitionsCancelOldStateTimersAndDeferEventsFromHandlers()
    {
        var machine = new StateMachine<string, string>("idle");
        machine.On("idle", "see", "track");
        machine.On("track", "lost", "idle");
        machine.On("track", "fire", "cooldown");
        machine.On("cooldown", "reset", "idle");
        machine.Changed += (_, state) =>
        {
            if (state == "track") machine.After(2, "fire");
            if (state == "cooldown") machine.Post("reset");
        };
        machine.Post("see");
        machine.Step();
        machine.Post("lost");
        machine.Step();
        machine.Post("see");
        machine.Step();
        machine.Step();
        Assert.Equal("track", machine.State);
        machine.Step();
        Assert.Equal("cooldown", machine.State);
        machine.Step();
        Assert.Equal("idle", machine.State);
        Assert.Throws<ArgumentException>(() => machine.On("idle", "see", "error"));
    }

    [Fact]
    public void HierarchyUsesChildThenParentAndRejectsLoops()
    {
        var parent = new Transform2D { Position = new(10, 2), Rotation = MathF.PI / 2 };
        var child = new Transform2D { Position = new(2, 0), Parent = parent, Scale = new(-1, 1) };
        var point = Vector2.Transform(new(1, 0), child.World);
        Assert.InRange(Vector2.Distance(point, new(10, 3)), 0, .00001f);
        Assert.Throws<ArgumentException>(() => parent.Parent = child);
        child.Parent = null;
        Assert.Equal(new Vector2(1, 0), Vector2.Transform(new(1, 0), child.World));
    }
}
