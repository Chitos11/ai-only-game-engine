"""Scripted answers for standalone projects. Runs outside the runner's import path."""
from pathlib import Path


def change(file, *pairs):
    path = Path(file)
    text = path.read_text()
    for old, new in pairs:
        if text.count(old) != 1:
            raise ValueError(f"unexpected starter in {file}")
        text = text.replace(old, new)
    path.write_text(text)


def apply(task, answer):
    actions = {"engine-loot": loot, "engine-platform": platform, "engine-trace": trace, "engine-dash": dash,
               "engine-rooms": rooms, "engine-links": links, "engine-gate3d": gate3d}
    actions[task](answer)


def dash(answer):
    factor = 2 if answer == "wrong" else 3
    trigger = "input.Dash" if answer == "near" else "input.Dash && !Progress.Held"
    move = f"""float speed = Rules.Speed * ({trigger} ? {factor} : 1);
        Progress.Held = input.Dash;
        Ship.Velocity = direction == Vector2.Zero ? direction : Vector2.Normalize(direction) * speed;"""
    if answer == "alternate":
        move = """Ship.Velocity = direction == Vector2.Zero ? direction : Vector2.Normalize(direction) * Rules.Speed;
        if (!Progress.Held && input.Dash) Ship.Velocity *= 3;
        Progress.Held = input.Dash;"""
    change("RelayGame.cs",
           ("public Move(int x, int y)", "public Move(int x, int y, bool dash = false)"),
           ("public int Y { get; }", "public int Y { get; }\n    public bool Dash { get; }"),
           ("Y = y;", "Y = y;\n        Dash = dash;"),
           ("public string? HitBy { get; set; }", """public string? HitBy { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Held { get; set; }"""),
           ("Ship.Velocity = direction == Vector2.Zero ? direction : Vector2.Normalize(direction) * Rules.Speed;", move))


def gate3d(answer):
    crosses = "start <= -2 && Player.Center.Z > -2"
    if answer == "near":
        crosses += " && start >= -2.2f"
    if answer == "wrong":
        crosses += " || input.Fast && start >= -2 && Player.Center.Z < -2"
    move = f"""float start = Player.Center.Z;
        Player.Move(_solids, DeltaSeconds);
        if ({crosses})
        {{
            Player.Center = Player.Center with {{ Z = -2 }};
            Player.Velocity = Player.Velocity with {{ Z = 0 }};
        }}"""
    if answer == "alternate":
        move = """if (Player.Center.Z <= -2 && Player.Velocity.Z > 0)
            Player.Velocity = Player.Velocity with { Z = Math.Min(Player.Velocity.Z, (-2 - Player.Center.Z) / DeltaSeconds) };
        Player.Move(_solids, DeltaSeconds);
        if (Player.Center.Z == -2 && Player.Velocity.Z > 0)
            Player.Velocity = Player.Velocity with { Z = 0 };"""
    change("SkyGame.cs",
           ("public int Z { get; }", "public int Z { get; }\n    public bool Fast { get; }"),
           ("public Drive(int x, int z)", "public Drive(int x, int z, bool fast = false)"),
           ("(X, Z) = (x, z);", "(X, Z, Fast) = (x, z, fast);"),
           ("direction * 6 +", "direction * (input.Fast ? 240 : 6) +"),
           ("Player.Move(_solids, DeltaSeconds);", move))


def platform(answer):
    carry = "Player.Velocity += new Vector2(dx / DeltaSeconds, 0);"
    if answer == "wrong":
        carry = "dx = 0;"
    elif answer == "near":
        carry = "Player.Center += new Vector2(dx, 0);"
    position = "240 - Math.Abs(t % 96 - 48)"
    if answer == "alternate":
        position = "192 + (t % 96 <= 48 ? t % 96 : 96 - t % 96)"
    motion = """static float Center(long t) => POSITION;
        bool Over(float x) => Player.Bounds.Right > x - 12 && Player.Bounds.X < x + 12;
        float bottom = Player.Bounds.Bottom;
        bool eligible = Layout.Ferry && bottom <= 144 && Player.Velocity.Y >= 0;
        if (eligible && bottom == 144 && Over(Center(Tick)))
        {
            float dx = Center(Tick + 1) - Center(Tick);
            CARRY
        }
        progress.Grounded = Player.Move(Map.Solids, DeltaSeconds).HasFlag(Contact2D.Down);
        if (eligible && Over(Center(Tick + 1)) && Player.Bounds.Bottom >= 144)
        {
            Player.Center = Player.Center with { Y = 144 - Player.Size.Y / 2 };
            Player.Velocity = Player.Velocity with { Y = 0 };
            progress.Grounded = true;
        }""".replace("POSITION", position).replace("CARRY", carry)
    if answer == "alternate":
        motion = motion.replace("progress.Grounded = Player.Move(Map.Solids, DeltaSeconds).HasFlag(Contact2D.Down);",
            """Rect2D[] walls = [.. Map.Solids];
        if (eligible)
            walls = [.. walls, new Rect2D(Center(Tick + 1) - 12, 144, 24, 2)];
        progress.Grounded = Player.Move(walls, DeltaSeconds).HasFlag(Contact2D.Down);""").split("\n        if (eligible && Over")[0]
    change("CourierGame.cs", ("progress.Grounded = Player.Move(Map.Solids, DeltaSeconds).HasFlag(Contact2D.Down);", motion))


def loot(answer):
    source = 'random.GetStream("sparks")'
    if answer == "near":
        source = 'random.GetStream(count > 1 ? "loot" : "sparks")'
    elif answer == "alternate":
        source = 'new RandomStreams(random.Seed ^ state.Particles).GetStream("colors")'
    elif answer == "wrong":
        change("Treasure.cs", ('random.GetStream("loot")', 'new RandomStreams(random.Seed).GetStream("loot")'))
    change("Effects.cs", ('random.GetStream("loot")', source))


def rooms(answer):
    pocket = "    private readonly int[] _keys = new int[2];\n"
    if answer == "alternate":
        change("Rooms.cs", (pocket, ""),
               ("_keys[Room];", "Map.Collected.Count(x => x) - Map.Unlocked.Count(x => x);"),
               ("            _keys[Room]++;\n", ""), ("            _keys[Room]--;\n", ""))
        return
    if answer == "near":
        change("Rooms.cs", (pocket, "    private int _keys;\n"))
        key = "_keys"
    else:
        shared = answer != "wrong"
        store = "public int Count { get; set; }" if shared else "public int[] Count { get; set; } = new int[2];"
        change("Rooms.cs", (pocket, ""), ("public int Room {", store + "\n    public int Room {"))
        key = "Map.Count" if shared else "Map.Count[Room]"
    path = Path("Rooms.cs")
    path.write_text(path.read_text().replace("_keys[Room]", key))


def links(answer):
    valid = 'world.Entities.Any(e => e.Id == portal.Target && e.Has<Portal>())'
    field = ', "target"'
    if answer == "near":
        valid = 'world.Entities.Any(e => e.Id == portal.Target)'
    if answer == "wrong":
        field = ""
    if answer == "alternate":
        change("Portals.cs", ("foreach (var source", """var ids = world.Entities.Where(e => e.Has<Portal>()).Select(e => e.Id).ToHashSet();
        foreach (var source"""))
        valid = "ids.Contains(portal.Target)"
    change("Portals.cs", ("if (portal.X < 0)", f"""if (portal.Target == source.Id || !{valid})
                errors.EntityError(source.Id, "port.link", "Bad destination."{field});
            if (portal.X < 0)"""))


def trace(answer):
    if answer == "correct":
        change("Shift.cs", ("""var shipment = new Manifest(State);
        State.Receive(input.Receive);""", """State.Receive(input.Receive);
        var shipment = new Manifest(State);"""))
    elif answer == "alternate":
        change("Manifest.cs", ("private readonly int _quantity = stock.Cargo;", "private int Quantity => stock.Cargo;"),
               ("Close(_quantity)", "Close(Quantity)"))
    else:
        condition = "== 1" if answer == "near" else "> 1"
        change("Shift.cs", ("if (input.Dispatch)", f"""if (input.Receive {condition}) shipment = new Manifest(State);
        if (input.Dispatch)"""))
