using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.TwoD;
using Starter;

// Only observe the simulation and return controller inputs. No writes to the world.
internal static partial class Probe
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    static Input Pilot(Demo g, int route)
    {
        var b = g.State;
        if (g.Scene == "title") return new(Confirm: true);
        if (b.Choosing)
        {
            int[] priority = route == 0 ? [0, 2, 1, 3, 5, 4] : [3, 1, 5, 4, 0, 2];
            int pick = priority.First(x => b.Choice.Contains(x));
            return b.Choice[b.Cursor] == pick ? new(Confirm: true) : new(Navigate: 1);
        }
        if (route < 0) return default;
        var p = g.Hero.Center;
        var destination = Demo.Gate;
        bool swing = false, dodge = false;
        if (b.Open)
        {
            if (g.Room.Number == 4) return default;
        }
        else
        {
            float best = float.PositiveInfinity;
            foreach (var f in g.Foes)
            {
                if (f.Unit.Hp <= 0) continue;
                var point = f.Body.Center;
                float d = Vector2.Distance(p, point);
                bool clear = g.Clear(p, point);
                if (clear && d < g.Reach - 1) swing = true;
                if (clear && d < 95 && f.Unit.Mode.Current == "tell" && f.Unit.Timer.Remaining(g.Now) <= 1)
                    dodge = true;
                float score = d + (clear ? 0 : 120);
                if (score < best) { destination = point; best = score; }
            }
            foreach (var shot in b.Bolts)
                if (Vector2.DistanceSquared(shot.Point, p) < 44 * 44 &&
                    Vector2.Dot(shot.Point - p, shot.Speed) < 0) dodge = true;
            dodge &= !g.Active(b.Breath);
            if (dodge)
            {
                var normal = Demo.Unit(destination - p);
                var side = new Vector2(-normal.Y, normal.X);
                var sweep = side * 110;
                if (g.Space.CastCircle(p, 14, sweep, "wall") != null) sweep = -sweep;
                destination = p + sweep;
            }
            else if (swing) destination = p;
        }
        var delta = destination - p;
        if (!dodge && delta != default && g.Space.CastCircle(p, 14, delta, "wall") != null)
            delta = NextCell(g.Room.Rows, p, destination) - p;
        int Axis(float x) => Math.Abs(x) < 3 ? 0 : Math.Sign(x);
        return new(Axis(delta.X), Axis(delta.Y), swing, dodge);
    }

    static Vector2 NextCell(string[] rows, Vector2 start, Vector2 goal)
    {
        static int Cell(Vector2 p) => (int)p.Y / Demo.Cell * Demo.Columns + (int)p.X / Demo.Cell;
        var from = Cell(start);
        int here = Cell(goal);
        Span<int> queue = stackalloc int[Demo.Rows * Demo.Columns];
        Span<int> path = stackalloc int[queue.Length];
        path.Fill(-1);
        path[here] = here;
        queue[0] = here;
        for (int head = 0, end = 1; head < end; head++)
        {
            int cell = queue[head];
            if (cell == from) break;
            foreach (int d in Steps)
            {
                int n = cell + d;
                if (path[n] != -1 || rows[n / Demo.Columns][n % Demo.Columns] == '#') continue;
                path[n] = cell;
                queue[end++] = n;
            }
        }
        int next = path[from];
        Check(next != -1, "unreachable target");
        static Vector2 Center(int k) => new((k % Demo.Columns + .5f) * Demo.Cell, (k / Demo.Columns + .5f) * Demo.Cell);
        var align = Center(from);
        var point = Center(next);
        if (align.X == point.X && MathF.Abs(start.X - align.X) > 4) return new(align.X, start.Y);
        if (align.Y == point.Y && MathF.Abs(start.Y - align.Y) > 4) return new(start.X, align.Y);
        return point;
    }
    static readonly int[] Steps = [1, -1, Demo.Columns, -Demo.Columns];

    sealed record Segment(int Ticks, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Input Input);
    static void Play(long seed, int route, string? file)
    {
        var game = Load(seed);
        List<Segment> inputs = [];
        var marks = new Dictionary<string, long>();
        var picks = new List<int>();
        var movement = new Dictionary<string, (Vector2 At, long Since)>();
        long activity = 0;
        float previous = 0;
        int most = 0;
        while (!game.Finished && game.Tick < 18000)
        {
            var move = Pilot(game, route);
            if (game.State.Choosing && move.Confirm) picks.Add(game.State.Choice[game.State.Cursor]);
            if (file != null)
            {
                if (inputs.Count > 0 && inputs[^1].Input == move)
                    inputs[^1] = new(inputs[^1].Ticks + 1, move);
                else inputs.Add(new(1, move));
            }
            var previousScene = game.Scene;
            game.Step(move);
            if (previousScene != game.Scene) movement.Clear();
            marks.TryAdd(game.Scene!, game.Tick);
            var b = game.State;
            if (b.Choosing) marks.TryAdd("choice", game.Tick);
            if (game.Foes.Any(f => f.Unit.Hp > 0 && f.Unit.Mode.Current == "tell")) marks.TryAdd("tell", game.Tick);
            if (game.Foes.Any(f => f.Unit.Enraged)) marks.TryAdd("phase2", game.Tick);
            int count = b.Bolts.Count + game.Foes.Count(f => f.Unit.Hp > 0);
            if (count > most) { most = count; marks["peak"] = game.Tick; }
            var hp = game.Foes.Sum(f => f.Unit.Hp) + game.Run.Hp;
            if (hp != previous || b.Open) activity = game.Tick;
            previous = hp;
            if (game.Tick - activity > 900)
                throw new Exception($"no progress {seed} {route} {game.Scene} {game.Tick} {game.Hero.Center} " +
                    string.Join(" ", game.Foes.Where(f => f.Unit.Hp > 0).Select(f => f.Body.Center)));
            void Free(string id, CollisionBody2D body, bool shouldMove)
            {
                Check(game.Space.OverlapCircle(body.Center, body.Radius!.Value, [], "wall") == 0, "body inside solid");
                // Also catch an actor pushing into a wall without penetrating it.
                if (!shouldMove || !movement.TryGetValue(id, out var last) ||
                    Vector2.DistanceSquared(body.Center, last.At) > 4)
                    movement[id] = (body.Center, game.Now);
                else if (game.Now - last.Since > 90)
                    throw new Exception($"stuck {seed} {game.Scene} {game.Tick} {id} {body.Center}");
            }
            Free("hero", game.Hero, move.X != 0 || move.Y != 0);
            foreach (var f in game.Foes)
                if (f.Unit.Hp > 0) Free(f.Id, f.Body, f.Unit.Mode.Current == "hunt");
        }
        Check(game.Finished, $"timeout {seed} {route} {game.Scene} {game.Hero.Center}");
        if (file != null) File.WriteAllText(file, JsonSerializer.Serialize(inputs, Json));
        Console.WriteLine(JsonSerializer.Serialize(new { seed, route, game.Tick, game.Run.Won,
            game.Run.Damage, game.Run.Hp, picks, most, marks }));
    }
}
