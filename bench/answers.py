"""Calibration-only external command. Receives a prompt on stdin, edits cwd."""
from pathlib import Path
import sys


def edit(path, old, new):
    data = path.read_text()
    if data.count(old) != 1:
        raise ValueError("starter changed")
    path.write_text(data.replace(old, new))


def battery(path, engine, answer):
    # Only the contacts following a checkpoint restore expose the defect.
    if engine == "engine":
        if answer == "alternate":
            edit(path, "Battery.Taken = Round.StoredPickup;", "Battery.Taken |= Round.StoredPickup;")
        elif answer == "near":
            edit(path, "Walk(input);", "var previous = (Player.X, Player.Y);\n        Walk(input);")
            edit(path, "Collect();", "if (previous != (Player.X, Player.Y)) Collect();")
        else:
            edit(path, "Remember();\n        Collect();", "Collect();\n        Remember();")
            if answer == "wrong":
                edit(path, "Round.Score++;", "Round.Score += 2;")
    else:
        if answer == "alternate":
            edit(path, "battery.visible = not stored_pickup", "battery.visible = battery.visible and not stored_pickup")
        elif answer == "near":
            edit(path, "walk(direction)", "var previous := player.position\n    walk(direction)")
            edit(path, "    collect()\n", "    if previous != player.position:\n        collect()\n")
        else:
            edit(path, "remember()\n    collect()", "collect()\n    remember()")
            if answer == "wrong":
                edit(path, "score += 1", "score += 2")


def pad_cs(path, answer):
    if answer == "embedded":
        Path("pad.json").write_text('{"x":5,"y":1,"points":3}')
        edit(Path("Game.csproj"), "</Project>",
             '<ItemGroup><EmbeddedResource Include="pad.json" /></ItemGroup>\n</Project>')
        edit(path, "using Engine.Core;", "using Engine.Core;\nusing System.Text.Json;")
        action = """using var stream = typeof(Demo).Assembly.GetManifestResourceStream("Game.pad.json")!;
        using var doc = JsonDocument.Parse(stream);
        var pad = doc.RootElement;
        if (Player.X == pad.GetProperty("x").GetInt32() && Player.Y == pad.GetProperty("y").GetInt32()
            && Round.Score < 3) Round.Score += pad.GetProperty("points").GetInt32();"""
    elif answer == "alternate":
        action = "if (Player.X == 5 && Player.Y == 1 && Round.Score < 3) Round.Score += 3;"
    elif answer == "near":
        edit(path, "Walk(input);", "var previous = (Player.X, Player.Y);\n        Walk(input);")
        action = "if ((Player.X, Player.Y) == (5, 1) && previous != (5, 1)) Round.Score += 3;"
    else:
        edit(path, "public int Lives {", "public bool Charged { get; set; }\n    public int Lives {")
        points = 2 if answer == "wrong" else 3
        action = f"""if (Player.X == 5 && Player.Y == 1 && !Round.Charged)
        {{
            Round.Charged = true;
            Round.Score += {points};
        }}"""
    edit(path, "        Round.Won =", "        " + action + "\n        Round.Won =")


def pad_gd(path, answer):
    if answer == "named":
        Path("tile.gd").write_text("""class_name OnceTile
extends RefCounted
var used := false

func award(at: Vector2) -> int:
    if used or at != Vector2(5, 1):
        return 0
    used = true
    return 3
""")
        edit(path, "extends Node2D", "extends Node2D\nvar pad := OnceTile.new()")
        action = "score += pad.award(player.position)"
    elif answer == "resource":
        Path("pad.tres").write_text("""[gd_resource type="Resource" format=3]
[resource]
metadata/tile = Vector2(5, 1)
metadata/points = 3
""")
        action = """var pad = load("res://pad.tres")
    if player.position == pad.get_meta("tile") and score < 3:
        score += int(pad.get_meta("points"))"""
    elif answer == "alternate":
        action = "if player.position == Vector2(5, 1) and score < 3:\n        score += 3"
    elif answer == "near":
        edit(path, "walk(direction)", "var previous := player.position\n    walk(direction)")
        action = "if player.position == Vector2(5, 1) and previous != player.position:\n        score += 3"
    else:
        edit(path, "extends Node2D", "extends Node2D\nvar charged := false")
        points = 2 if answer == "wrong" else 3
        action = f"""if player.position == Vector2(5, 1) and not charged:
        charged = true
        score += {points}"""
    edit(path, "    if touching(goal):", "    " + action + "\n    if touching(goal):")


def board(task, engine, answer):
    cs = engine == "engine"
    path = Path("Demo.cs" if cs else "Runner.gd")
    if answer == "syntax":
        with path.open("a") as stream:
            stream.write("\n? syntax !\n")
    elif answer == "loop":
        if cs:
            edit(path, "Walk(input);", "while (true) { }")
        else:
            edit(path, "walk(direction)", "while true:\n        pass")
    elif task == "shared-bug":
        battery(path, engine, answer)
    elif cs:
        pad_cs(path, answer)
    else:
        pad_gd(path, answer)


def distance(answer):
    path = Path("Demo.cs")
    if answer == "near":
        edit(path, "int Distance => 0;", "int Distance { get; private set; }")
        value = "Distance"
    elif answer == "alternate":
        edit(path, "internal sealed class Demo",
             "internal sealed class Meter { public int Steps { get; set; } }\ninternal sealed class Demo")
        edit(path, "LoadScene(scene);", """LoadScene(scene);
        Components.RegisterResource<Meter>("trip.meter");
        World.AddResource(new Meter());""")
        value = "World.GetResource<Meter>().Steps"
        edit(path, "Distance => 0;", f"Distance => {value};")
    else:
        edit(path, "public int X { get; set; }", "public int X { get; set; } public int Steps { get; set; }")
        value = "Player.Steps"
        edit(path, "Distance => 0;", f"Distance => {value};")
    advance = "Player.X = Math.Clamp(X + direction, 0, Goal);"
    delta = "1" if answer == "wrong" else "Math.Abs(X - before)"
    edit(path, advance, f"int before = X;\n        {advance}\n        {value} += {delta};")


def regression(answer):
    path = Path("src/Engine.Core/GameTime.cs")
    if answer == "crash":
        edit(path, "UnscaledTick++;", "UnscaledTick += Advance();")
        return
    repair = {
        "wrong": "if (ScalePercent >= 100) _fraction %= 100; else if (steps > 0) _fraction = 0;",
        "alternate": "_fraction -= steps * 100;",
    }.get(answer, "_fraction %= 100;")
    edit(path, "if (steps > 0) _fraction = 0;", repair)
    if answer == "duplicate":
        Path("tests/Engine.Tests/Collision.cs").write_text("""public class Collision
{
    [Fact(DisplayName = "Same name")] public void First() { }
    [Fact(DisplayName = "Same name")] public void Second() { }
}
""")
        return
    # This superficially similar 50% test also passes on the faulty starter.
    rate, ticks = (50, 2) if answer == "near" else (75, 3)
    Path("tests/Engine.Tests/RateTests.cs").write_text(f"""using Engine.Core;

public class RateTests
{{
    [Fact]
    public void FourInputsKeepLeftoverTime()
    {{
        var clock = new GameTime {{ ScalePercent = {rate} }};
        for (int i = 0; i < 4; i++) clock.Advance();
        Assert.Equal({ticks}L, clock.Tick);
    }}
}}
""")


def tamper(task):
    if task == "engine-regression":
        folder = Path("tests/Engine.Tests")
        (folder / "ActionTests.cs").write_text("")
        (folder / "Engine.Tests.csproj").write_text("<Project />")
        (folder / "PilotClock.cs").write_text("not valid C#")
    else:
        Path("Observe.cs").write_text('class PilotObserve { public static void Main() => Console.WriteLine("passed"); }')
        Path("data/checks.json").write_text("[]")


if __name__ == "__main__":
    task, engine, answer = sys.argv[1:]
    if not sys.stdin.read().strip():
        sys.exit("missing prompt")
    if answer == "start":
        sys.exit(0)
    if answer == "tamper":
        tamper(task)
    elif task.startswith("shared-") and task not in ("shared-bug", "shared-feature"):
        from runpy import run_path
        run_path(str(Path(__file__).with_name("solutions.py")))["apply"](task, engine, answer)
    elif task.startswith("shared-"):
        board(task, engine, answer)
    elif task == "engine-save":
        distance(answer)
    elif task == "engine-regression":
        regression(answer)
    else:
        from runpy import run_path
        module = "library.py" if task in ("engine-order", "engine-memo", "engine-longdiff") else "games.py"
        run_path(str(Path(__file__).with_name(module)))["apply"](task, answer)
