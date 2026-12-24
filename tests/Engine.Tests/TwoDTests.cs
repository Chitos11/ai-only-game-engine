using System.Numerics;
using Engine.TwoD;

namespace Engine.Tests;

public class TwoDTests
{
    [Fact]
    public void CameraTransformsRoundTripIncludingRotationAndZoom()
    {
        var camera = new Camera2D(new(800, 600)) { Center = new(20, 70), Zoom = 2, Rotation = 0.45f };
        Assert.True(Vector2.Distance(camera.Project(camera.Center), new(400, 300)) < 0.001f);
        var point = new Vector2(231, -152);
        Assert.True(Vector2.Distance(point, camera.Unproject(camera.Project(point))) < 0.001f);
        Assert.Throws<ArgumentOutOfRangeException>(() => camera.Zoom = 0);
        camera.Rotation = 0;
        camera.Follow(new(-30, 800), new(0, 0, 1000, 600));
        Assert.Equal(new Vector2(200, 450), camera.Center);
        camera.Follow(Vector2.Zero, new(0, 0, 100, 50));
        Assert.Equal(new Vector2(50, 25), camera.Center);
    }

    [Fact]
    public void AnimatorUsesGameTicksAndStopsAtLastNonLoopingFrame()
    {
        var run = new SpriteClip(5, 3, 2);
        Assert.Equal([5, 5, 6, 6, 7, 7, 5], Enumerable.Range(0, 7).Select(t => run.Frame(t)));
        Assert.Equal(7, new SpriteClip(5, 3, 2, false).Frame(1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpriteClip(1, 0, 1));
    }

    [Fact]
    public void TileMapRejectsJaggedRowsAndMergesOnlyAdjacentBlocks()
    {
        var map = new TileMap2D(["##.#", ".@.."], 32);
        Assert.Equal(new Vector2(128, 64), map.Size);
        Assert.Equal([new Rect2D(0, 0, 64, 32), new Rect2D(96, 0, 32, 32)], map.Solids.ToArray());
        Assert.Equal(new Vector2(48, 48), Assert.Single(map.Find('@')));
        Assert.Throws<InvalidDataException>(() => new TileMap2D(["#..", "##"], 32));
        Assert.Throws<InvalidDataException>(() => new TileMap2D([], 32));
    }

    [Fact]
    public void SweepStopsAtNearestWallAndSlidesAlongIt()
    {
        var body = new BoxBody2D(new(5, 5), new(10, 10)) { Velocity = new(5000, 10) };
        var hit = body.Move([new(80, 0, 1, 80), new(30, 0, 1, 80)], 1);
        Assert.Equal(Contact2D.Right, hit);
        Assert.Equal(new Vector2(25, 15), body.Center);
        Assert.Equal(new Vector2(0, 10), body.Velocity);
        body.Velocity = new(-100, 0);
        Assert.Equal(Contact2D.Left, body.Move([new(-10, 0, 10, 80)], 1));
        Assert.Equal(5, body.Center.X);
    }

    [Fact]
    public void FloorLandingPersistsUnderGravityAndJumpStopsAtCeiling()
    {
        var body = new BoxBody2D(new(10, 30), new(10, 20));
        Rect2D[] ground = [new(0, 50, 100, 1), new(0, 9, 100, 1)];
        for (int i = 0; i < 30; i++)
        {
            body.Velocity += new Vector2(0, 60);
            Assert.Equal(Contact2D.Down, body.Move(ground, 0.2f));
            Assert.Equal(40, body.Center.Y);
        }
        body.Velocity = new(0, -120);
        Assert.Equal(Contact2D.Up, body.Move(ground, 0.5f));
        Assert.Equal(20, body.Center.Y);
        Assert.False(body.Bounds.Overlaps(ground[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => body.Move(ground, float.NaN));
    }
}
