using System.Numerics;
using Engine.Core;
using Engine.ThreeD;

namespace Engine.Tests;

public sealed class ThreeDTests
{
    private static Camera3D Camera => new(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 2, 1, 30);

    [Fact]
    public void PerspectiveProjectsCenterAndRejectsPointsOutsideTheFrustum()
    {
        var view = Camera;
        Assert.True(view.TryProject(new(0, 0, -5), 160, 90, out var point));
        Assert.Equal(80, point.X, 3);
        Assert.Equal(45, point.Y, 3);
        Assert.True(view.TryProject(new(1, 0, -2), 160, 90, out var near));
        Assert.True(view.TryProject(new(1, 0, -4), 160, 90, out var far));
        Assert.True(near.X > far.X && near.Z < far.Z);
        Assert.False(view.TryProject(new(0, 0, 2), 160, 90, out _));
        Assert.False(view.TryProject(new(0, 0, -40), 160, 90, out _));
        Assert.False(view.TryProject(new(100, 0, -5), 160, 90, out _));
        Assert.Throws<ArgumentException>(() => new Camera3D(Vector3.Zero, Vector3.Zero, Vector3.UnitY));
    }

    [Fact]
    public void DepthBufferIsIndependentOfDrawOrder()
    {
        var surface = new Renderer3D(96, 96);
        void Cube(float z, int color) => surface.Draw(Mesh3D.Box, Matrix4x4.CreateTranslation(0, 0, z), color, false);
        surface.Begin(Camera, 0x102030, 0x102030);
        Cube(-5, 0x123456);
        Cube(-3, 0xfedcba);
        var expected = surface.Pixels.ToArray();
        Assert.Equal(0xfedcba, expected[48 * 96 + 48] & 0xffffff);
        surface.Begin(Camera, 0x102030, 0x102030);
        Cube(-3, 0xfedcba);
        Cube(-5, 0x123456);
        Assert.True(surface.Pixels.SequenceEqual(expected));
    }

    [Fact]
    public void TriangleCrossingNearPlaneIsClippedAndBehindCameraIsRejected()
    {
        var triangle = new Mesh3D([new(-1, -1, -2), new(1, -1, -2), new(0, 1, 0.5f)], [0, 1, 2]);
        var renderer = new Renderer3D(64, 64);
        renderer.Begin(Camera, 0, 0);
        renderer.Draw(triangle, Matrix4x4.Identity, 0xff0000, false);
        int count = renderer.Pixels.ToArray().Count(pixel => (pixel & 0xffffff) != 0);
        Assert.InRange(count, 50, 1800);
        renderer.Begin(Camera, 0, 0);
        renderer.Draw(triangle, Matrix4x4.CreateTranslation(0, 0, 4), 0xff0000, false);
        Assert.All(renderer.Pixels.ToArray(), color => Assert.Equal(0, color & 0xffffff));
        Assert.Throws<ArgumentException>(() => new Mesh3D([Vector3.Zero], [0, 2, 3]));
    }

    [Fact]
    public void ClosedMeshesCanCullBackFacesWithoutDroppingVisibleEdges()
    {
        var frame = new Renderer3D(73, 53) { CullBackFaces = true };
        Vector3[] corners = [new(-4, -4, -2), new(4, -4, -2), new(4, 4, -2), new(-4, 4, -2)];
        var front = new Mesh3D(corners, [0, 1, 2, 0, 2, 3]);
        var back = new Mesh3D(corners, [2, 1, 0, 3, 2, 0]);
        frame.Begin(Camera, 0, 0);
        frame.Draw(front, Matrix4x4.Identity, 0xf7f4e1, false);
        frame.Draw(back, Matrix4x4.CreateTranslation(0, 0, .5f), 0xff0044, false);
        Assert.All(frame.Pixels.ToArray(), value => Assert.Equal(0xf7f4e1, value & 0xffffff));
        frame.CullBackFaces = false;
        frame.Draw(back, Matrix4x4.CreateTranslation(0, 0, .5f), 0xff0044, false);
        Assert.All(frame.Pixels.ToArray(), value => Assert.Equal(0xff0044, value & 0xffffff));
    }

    [Fact]
    public void KinematicBoxesRespectAllAxesAndSphereTriggers()
    {
        var body = new BoxBody3D(new(0, 2, 0), Vector3.One) { Velocity = new(40, -10, -90) };
        Box3D[] walls = [new(new(4, 2, 0), new(1, 5, 10)), new(new(0, -1, 0), new(20, 2, 20)),
            new(new(0, 1, -5), new(10, 3, 1))];
        var hits = body.Move(walls, 1);
        Assert.Equal(new Vector3(3, 0.5f, -4), body.Center);
        Assert.Equal(Contact3D.Right | Contact3D.Down | Contact3D.Back, hits);
        Assert.Equal(Vector3.Zero, body.Velocity);
        Assert.True(body.Bounds.TouchesSphere(new(4, 0.5f, -4), 0.5f));
        Assert.False(body.Bounds.TouchesSphere(new(4, 0.5f, -3), 0.5f));
        Assert.False(body.Bounds.Overlaps(walls[2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => body.Move(walls, -1));
        var world = new World();
        world.Spawn("pawn").Add(body);
        Assert.Same(body, world.Read<BoxBody3D>()[0]);
    }
}
