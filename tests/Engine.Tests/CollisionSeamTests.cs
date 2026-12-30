using System.Numerics;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public sealed class CollisionSeamTests
{
    // Orient a strip so positive local Y can point into any of the four walls.
    private static Contact2D Direction(int side) => side switch
    {
        0 => Contact2D.Down, 1 => Contact2D.Up, 2 => Contact2D.Right, _ => Contact2D.Left
    };

    private static Vector2 Axes(int side, float along, float across) => side switch
    {
        0 => new(along, across), 1 => new(along, -across),
        2 => new(across, along), _ => new(-across, along)
    };

    private static CollisionSpace2D Strip(World world, int side, int kind, float cell, float face,
        Random random, float? passage = null)
    {
        var space = CollisionTests.Space(world, true);
        var tiles = new List<Rect2D>();
        bool pixels = cell >= 10;
        int length = passage == null ? 8 : 4;
        for (int row = 0; row < (passage == null ? 1 : 2); row++)
        {
            int normal = side ^ row;
            float surface = row == 0 ? face : passage!.Value - face;
            for (int i = 0; i < length; i++)
            {
                float along = (i - length / 2) * cell;
                bool thick = (i + row) % 2 == 0;
                float depth = pixels
                    ? (thick ? random.Next(1000, 10001) : random.Next(10, 501)) / 10f
                    : (thick ? random.Next(50, 1001) : random.Next(1, 21)) / 10f;
                var size = Vector2.Abs(Axes(normal, cell, depth));
                if (kind == 1 || kind == 2 && i % 2 == 0)
                {
                    var corner = Axes(normal, along, surface + (normal % 2 == 0 ? 0 : depth));
                    tiles.Add(new(corner.X, corner.Y, size.X, size.Y));
                }
                else
                {
                    var center = Axes(normal, along + cell / 2, surface + depth / 2);
                    world.Spawn($"w{row}-{i}").Add(new CollisionBody2D(center, "wall", size: size));
                }
            }
        }
        space.RegisterTiles("wall", tiles.ToArray());
        return space;
    }

    private static CollisionBody2D Spawn(World world, Vector2 center, float r, bool circle)
    {
        var p = circle ? new CollisionBody2D(center, "player", radius: r)
            : new CollisionBody2D(center, "player", new(r * 2));
        world.Spawn("p").Add(p);
        return p;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WalkBothWaysAlongMixedDepthStrips(bool circle, bool pixels)
    {
        var random = new Random(9267);
        for (int i = 0; i < 1500; ++i)
        {
            int side = i < 1200 ? 0 : 1 + (i - 1200) / 100;
            float cell = pixels ? random.Next(10, 97) : random.Next(3, 31) / 10f;
            float face = pixels ? random.Next(-10000, 10001) / 10f : random.Next(-30, 31) / 10f;
            float r = cell * random.Next(2, 9) / 10;
            var world = new World();
            var space = Strip(world, side, i % 3, cell, face, random);
            var start = Axes(side, -3.5f * cell, face - r);
            var body = Spawn(world, start, r, circle);
            for (int tick = 0; tick < 224; tick++)
            {
                body.Velocity = Axes(side, tick < 112 ? cell : -cell, cell / 8);
                var move = space.Move("p", 1f / 16);
                if (move.StartedOverlapping || move.Blocked != Direction(side) ||
                    Math.Abs(body.Center[side < 2 ? 1 : 0] - start[side < 2 ? 1 : 0]) > (pixels ? .00025f : .00001f))
                    Assert.Fail($"Scene {i} side {side} tick {tick} cell {cell} face {face} r {r}: {body.Center} {move}");
            }
            Assert.InRange(Vector2.Distance(body.Center, start), 0, .0003f);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.000001f)]
    [InlineData(.0001f)]
    [InlineData(.1f)]
    public void TightPassagesKeepBothSidesSolid(float gap)
    {
        var random = new Random(614);
        for (int i = 0; i < 2000; i++)
        {
            var world = new World();
            int side = i / 2 % 2 * 2;
            float cell = random.Next(3, 31) / 10f;
            float r = cell * .3f, face = random.Next(-30, 31) / 10f;
            var space = Strip(world, side, i % 3, cell, face, random, 2 * r + gap);
            float near = face - r, far = near - gap;
            var body = Spawn(world, Axes(side, -1.5f * cell, near), r, i % 2 == 0);
            var first = Axes(side, cell, 4);
            var second = Axes(side, cell, -4);
            var front = Direction(side);
            var back = Direction(side + 1);
            for (int tick = 0; tick < 96; tick++)
            {
                bool reverse = tick >= 48;
                body.Velocity = reverse ? second : first;
                var move = space.Move("p", 1f / 32);
                float expected = reverse ? far : near;
                if (move.StartedOverlapping || move.Blocked != (reverse ? back : front) ||
                    Math.Abs(body.Center[side < 2 ? 1 : 0] - expected) > .00001f)
                    Assert.Fail($"Scene {i}, tick {tick}, {cell}, {r}, {face}, {body.Center}: {move}");
            }
            Assert.Equal(1.5f * cell, body.Center[side < 2 ? 0 : 1], 4);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SlideOntoALipUnderGravityButStopAtAMillimeter(bool circle)
    {
        foreach (float step in new[] { .00003f, .001f })
        {
            var world = new World();
            var space = CollisionTests.Space(world, true);
            space.RegisterTiles("wall", [new(-2, 0, 2, 100)]);
            world.Spawn("next").Add(new CollisionBody2D(new(1, .5f - step), "wall", new(2, 1)));
            var p = Spawn(world, new(-.6f, -.5f), .5f, circle);
            Vector2 travel = new(1, 0);
            var hit = circle ? space.CastCircle(p.Center, .5f, travel, "wall")
                : space.CastBox(p.Center, Vector2.One, travel, "wall");
            Assert.Equal(step > .0001f, hit.HasValue);
            for (int tick = 0; tick < 650; tick++)
            {
                p.Velocity = new(.001f, .1f);
                var move = space.Move("p", 1);
                Assert.False(move.StartedOverlapping);
                Assert.True(move.Blocked.HasFlag(Contact2D.Down));
                if (step < .0001f) Assert.Null(move.Horizontal);
            }
            if (step > .0001f) Assert.Equal("next", space.LastMove("p")?.Horizontal?.Entity);
            else Assert.Equal(.05f, p.Center.X, 4);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PressIntoACornerOrDiskForSuccessiveTicks(bool disk)
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        var obstacle = disk ? new CollisionBody2D(default, "wall", radius: .3f)
            : new CollisionBody2D(new(-.5f, -.5f), "wall", Vector2.One);
        world.Spawn("wall").Add(obstacle);
        var p = Spawn(world, new(.3f, .4f), disk ? .2f : .5f, true);
        foreach (var start in new[] { new Vector2(.3f, .4f), new Vector2(.7f, .004f) })
        {
            space.Teleport("p", start);
            for (int tick = 1; tick <= 64; tick++)
            {
                p.Velocity = new(-.25f, -.2f);
                var move = space.Move("p", 1);
                Assert.False(move.StartedOverlapping);
                Assert.Equal(Contact2D.Left | Contact2D.Up, move.Blocked);
                Assert.InRange(p.Center.Length(), .4999998f, .5000002f);
            }
        }
        // A near miss at a curved feature has no fixed face allowance.
        space.Teleport("p", new(.300006f, .400008f));
        space.StepContacts(1);
        Assert.True(space.Events.IsEmpty);
        Assert.Equal(1, space.OverlapCircle(new(.299994f, .399992f), p.Radius!.Value, [], "wall"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RaysCannotSlipPastRoundedJoins(int kind)
    {
        var rng = new Random(19391);
        for (int i = 0; i < 1200; i++)
        {
            double seam = i == 0 ? 1.4 : rng.Next(-1000, 1001) / 10d;
            double width = i == 0 ? .7 : rng.Next(3, 61) / 10d;
            float s = (float)seam, w = (float)width;
            var world = new World();
            var space = CollisionTests.Space(world, true);
            var boxes = new List<Rect2D>();
            void Add(int x, int y)
            {
                if (kind == 1 || kind == 2 && x < 0)
                    boxes.Add(new((float)(seam + (x < 0 ? -width : 0)), (float)(seam + (y < 0 ? -width : 0)), w, w));
                else
                    world.Spawn($"w{x}_{y}").Add(new CollisionBody2D(
                        new((float)(seam + x * width / 2), (float)(seam + y * width / 2)), "wall", new(w)));
            }
            Add(-1, 1);
            Add(1, -1);
            bool full = i % 2 == 1;
            if (full) { Add(1, 1); Add(-1, -1); }
            space.RegisterTiles("wall", boxes.ToArray());
            foreach (var c in new[] { MathF.BitDecrement(s), s, MathF.BitIncrement(s) })
            {
                // With just the two opposite quadrants only the common
                // corner closes the diagonal. Shoot across it both ways.
                Vector2 offset = new(w * .75f);
                foreach (var d in new[] { offset, -offset })
                    Assert.NotNull(space.Raycast(new Vector2(c, s) - d, d * 2));
                if (full)
                {
                    Assert.NotNull(space.Raycast(new(c, s - w * 2), new(0, w * 4)));
                    Assert.NotNull(space.Raycast(new(s - w * 2, c), new(w * 4, 0)));
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RaysStartingOnBoxFacesAndCornersOnlyHitAnEnteringFace(bool tile)
    {
        var world = new World();
        var space = CollisionTests.Space(world, tile);
        if (tile) space.RegisterTiles("wall", [new(-1, -1, 2, 2)]);
        else world.Spawn("box").Add(new CollisionBody2D(default, "wall", new(2)));

        void Enters(Vector2 start, Vector2 delta, Vector2 normal)
        {
            var hit = space.Raycast(start, delta)!.Value;
            Assert.Equal(0, hit.Fraction);
            Assert.Equal(start, hit.Point);
            Assert.Equal(normal, hit.Normal);
        }

        foreach (var n in new[] { Vector2.UnitX, Vector2.UnitY, -Vector2.UnitX, -Vector2.UnitY })
        {
            var tangent = new Vector2(-n.Y, n.X);
            Assert.Null(space.Raycast(n, 3 * n));
            Assert.Null(space.Raycast(n, n + tangent));
            Assert.Null(space.Raycast(n, tangent));
            Assert.Null(space.Raycast(n, -tangent));
            Enters(n, -n, n);
            Enters(n, tangent - n, n);

            var corner = n + tangent;
            Assert.Null(space.Raycast(corner, corner));
            Assert.Null(space.Raycast(corner, n));
            Assert.Null(space.Raycast(corner, tangent));
            // Starting along one face can enter the other at its endpoint.
            Enters(corner, -n, n);
            Enters(corner, -tangent, tangent);
            Enters(corner, -corner, new(corner.X, 0));

            var graze = space.Raycast(n + 2 * tangent, -4 * tangent)!.Value;
            Assert.Equal(.25f, graze.Fraction);
            Assert.Equal(corner, graze.Point);
            Assert.Equal(tangent, graze.Normal);

            var incoming = tangent - 4 * n;
            var impact = space.Raycast(3 * n, incoming)!.Value;
            Assert.Equal(n, impact.Normal);
            Assert.Equal(n + .5f * tangent, impact.Point);
            Assert.Null(space.Raycast(impact.Point, Vector2.Reflect(incoming, impact.Normal)));
        }
    }

    [Fact]
    public void GridIncludesContactsOutsideTheUsualNeighborCellsAndKeepsTieOrder()
    {
        var world = new World();
        var space = CollisionTests.Space(world, true);
        const float size = .00001f;
        space.RegisterTiles("wall", [new(.000045f, -size / 2, size, size)]);
        foreach (string id in new[] { "z", "a" })
            world.Spawn(id).Add(new CollisionBody2D(new(.00005f, 0), "wall", new(size)));
        Spawn(world, default, size / 2, false);
        space.StepContacts(0);
        var contacts = space.Events.ToArray();
        Assert.Equal(3, contacts.Length);
        Assert.Equal(0, contacts[0].A.Tile);
        Assert.Equal(new[] { "z", "a" }, contacts.Skip(1).Select(e => e.A.Entity));
        Assert.Equal(0, space.OverlapBox(default, new(size), [], "wall"));
        space.Teleport("p", new(-.001f, 0));
        space.StepContacts(1);
        Assert.All(space.Events.ToArray(), e => Assert.Equal(TouchPhase2D.Exit, e.Phase));
    }

    [Fact]
    public void RealGapsStayOpenAndRaysDoNotUseTheFixedMargin()
    {
        foreach (float gap in new[] { .001f, .00004f })
        {
            var world = new World();
            var space = CollisionTests.Space(world, true);
            space.RegisterTiles("wall", [new(-1, 0, 1, 1)]);
            world.Spawn("right").Add(new CollisionBody2D(new(.5f + gap, .5f), "wall", Vector2.One));
            Assert.Null(space.Raycast(new(gap / 2, -1), new(0, 3)));
            var p = Spawn(world, new(-.5f, -.5f - gap), .5f, false);
            space.StepContacts(0);
            Assert.Equal(gap > .0001f, space.Events.IsEmpty);
            if (gap > .0001f)
            {
                p.Velocity = new(0, .0005f);
                Assert.Equal(Contact2D.None, space.Move("p", 1).Blocked);
            }
        }
    }

    private sealed class Scene : Simulation<int>
    {
        public Scene() : base(60) => CollisionSpace2D.Register(Components);
        protected override void Update(int input) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreOnTheJoinAndInsideAnExactPassage(bool passage)
    {
        var game = new Scene();
        var space = CollisionTests.Space(game.World, true);
        Rect2D[] terrain = [new(-2, .1f, 2, 100)];
        space.RegisterTiles("wall", terrain);
        game.World.Spawn("floor").Add(new CollisionBody2D(new(1, .59998f), "wall", new(2, 1)));
        if (passage) game.World.Spawn("ceiling").Add(new CollisionBody2D(new(0, -1.4f), "wall", new(4, 1)));
        var actor = Spawn(game.World, new(-.006f, -.4f), .5f, !passage);
        actor.Velocity = new(.002f, .1f);
        Assert.Equal(Contact2D.Down, space.Move("p", 1).Blocked);
        space.StepContacts(0);
        var copy = new Scene();
        copy.RestoreSnapshot(game.SaveSnapshot());
        var replay = CollisionSpace2D.For(copy.World);
        replay.RegisterTiles("wall", terrain);
        for (int tick = 1; tick <= 80; tick++)
        {
            var velocity = new Vector2(tick <= 40 ? .002f : -.002f, passage && tick % 2 == 0 ? -.1f : .1f);
            actor.Velocity = copy.World.Find("p").Get<CollisionBody2D>().Velocity = velocity;
            var move = space.Move("p", 1);
            Assert.False(move.StartedOverlapping);
            Assert.Null(move.Horizontal);
            Assert.Equal(move, replay.Move("p", 1));
            space.StepContacts(tick);
            replay.StepContacts(tick);
            Assert.Equal(space.Events.ToArray(), replay.Events.ToArray());
            Assert.Equal(game.StateHash(), copy.StateHash());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARouteAgainstAnEntityWallCrossesItsJoins(bool circle)
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        // Decimal wall thicknesses round the left edge to either side of x = 10.
        for (int i = 0; i < 8; ++i)
        {
            float depth = i % 2 == 0 ? .3f : 87.3f;
            world.Spawn($"wall{i}").Add(new CollisionBody2D(new(10 + depth / 2, i * 10 + 5), "wall", new(depth, 10)));
        }
        var p = Spawn(world, new(5, 5), 5, circle);
        var finder = new Pathfinder2D(1, 8, 10);
        PathWalk2D walk = default;
        Assert.True(finder.Find(space, "p", new(5, 75), ref walk).Found);
        for (int tick = 0; tick <= 140; ++tick)
        {
            var state = space.Follow("p", ref walk, 30, 1f / 60);
            if (state == WalkStatus2D.Arrived) break;
            Assert.Equal(WalkStatus2D.Walking, state);
            var result = space.Move("p", 1f / 60);
            Assert.False(result.StartedOverlapping);
            Assert.Equal(Contact2D.None, result.Blocked);
        }
        Assert.Equal(WalkStatus2D.Arrived, walk.Status);
        Assert.Equal(new Vector2(5, 75), p.Center);
    }

    [Fact]
    public void SmallCircleCastHitsTheMiddleOfAFaceEvenWhenItsRadiusIsBelowTheMargin()
    {
        var world = new World();
        var space = CollisionTests.Space(world, true);
        space.RegisterTiles("wall", [new(-1, 0, 2, 1)]);
        var start = new Vector2(0, -1);
        Vector2 delta = new(0, 2);
        var hit = space.CastCircle(start, .00001f, delta);
        Assert.Equal(0, hit?.Target.Tile);
        Assert.Equal(-Vector2.UnitY, hit?.Normal);
        var p = Spawn(world, start, .00001f, true);
        p.Velocity = delta;
        var move = space.Move("p", 1);
        Assert.Equal(Contact2D.Down, move.Blocked);
        Assert.Equal(hit!.Value.Fraction, (p.Center.Y - start.Y) / delta.Y, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedDiagonalPressureRespectsTheRoundingBound(bool disk)
    {
        var random = new Random(5709);
        float Number() => random.Next(1, 31) / 10f;
        Vector2 Point() => new(Number(), Number());
        for (int i = 0; i < 2048; i++)
        {
            var world = new World();
            var space = CollisionTests.Space(world);
            var center = Point() - Vector2.One;
            var wall = disk ? new CollisionBody2D(center, "wall", radius: Number())
                : new CollisionBody2D(center, "wall", Point());
            world.Spawn("wall").Add(wall);
            var approach = Point() * new Vector2(i % 2 == 0 ? 1 : -1, i % 3 == 0 ? 1 : -1);
            var p = Spawn(world, center + Vector2.Normalize(approach) * 7, Number(), true);
            Vector2 velocity = (center - p.Center) * .1f;
            double r = (double)p.Radius!.Value + (wall.Radius ?? 0);
            Vector2 half = (wall.Size ?? default) / 2;
            for (int tick = 0; tick < 32; tick++)
            {
                p.Velocity = velocity;
                var move = space.Move("p", 1);
                double x = Math.Max(0, Math.Abs((double)p.Center.X - center.X) - half.X);
                double y = Math.Max(0, Math.Abs((double)p.Center.Y - center.Y) - half.Y);
                double ex = (Math.Abs(p.Center.X) + Math.Abs((double)center.X) + half.X + r) / 8388608;
                double ey = (Math.Abs(p.Center.Y) + Math.Abs((double)center.Y) + half.Y + r) / 8388608;
                if (move.StartedOverlapping || r - Math.Sqrt(x * x + y * y) > Math.Sqrt(ex * ex + ey * ey))
                    Assert.Fail($"Scene {i}, tick {tick}, {p.Center}, {velocity}, radius {r}, {center}, {half}: {move}");
            }
        }
    }
}
