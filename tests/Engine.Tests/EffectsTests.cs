using Engine.TwoD;
using System.Numerics;

namespace Engine.Tests;

public class EffectsTests
{
    [Fact]
    public void CameraSmoothingIsTimeBasedAndShakeDoesNotMoveTheWorld()
    {
        var bounds = new Rect2D(0, 0, 200, 100);
        var camera = new Camera2D(new(20));
        camera.FollowSmooth(new(40, 40), bounds, .5f, .5f);
        Assert.Equal(new Vector2(25), camera.Center);
        var point = Vector2.Transform(new(25), camera.LayerTransform(1, new(2, 3)));
        Assert.Equal(new Vector2(12, 13), point);
        Assert.Equal(new Vector2(10), camera.Project(new(25)));
        Assert.Equal(new Vector2(10), Vector2.Transform(Vector2.Zero, camera.LayerTransform(0)));
        camera.FollowSmooth(new(500), bounds, 1, 0);
        Assert.Equal(new Vector2(190, 90), camera.Center);
    }

    [Fact]
    public void ParticleStorageHasABudgetAndReusesDeadSlotsInStableOrder()
    {
        var system = new ParticleSystem2D(2);
        Assert.True(system.Emit(new(Vector2.Zero, Vector2.UnitX, 1)));
        Assert.True(system.Emit(new(Vector2.Zero, new(0, 4), 2, Sprite: 7)));
        Assert.False(system.Emit(new(Vector2.Zero, Vector2.Zero, 2)));
        system.Step(.5f, new(0, 4));
        Assert.Equal(1, system.Live.Length);
        Assert.Equal(new Vector2(0, 3), system.Live[0].Position);
        Assert.Equal(7, system.Live[0].Sprite);
        Assert.True(system.Emit(new(Vector2.One, Vector2.Zero, 2)));
        system.Step(.5f);
        Assert.Equal(1, system.Live.Length);
        Assert.Equal(Vector2.One, system.Live[0].Position);
        Assert.Throws<ArgumentOutOfRangeException>(() => system.Emit(default));
    }
}
