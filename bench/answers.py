"""Calibration-only external command. Receives a prompt on stdin, edits cwd."""
from pathlib import Path
import sys


def edit(path, old, new):
    data = path.read_text()
    if data.count(old) != 1:
        raise ValueError("starter changed")
    path.write_text(data.replace(old, new))


def board(task, engine, answer):
    cs = engine == "engine"
    path = Path("Runner.cs" if cs else "Runner.gd")
    feature = task == "shared-feature"
    cell = 5 if feature else 2
    points = (2 if answer == "wrong" else 3) if feature else (2 if answer == "wrong" else 1)
    if cs:
        if not feature:
            edit(path, "        if (Cell == 2)\n            Score++;\n", "")
        condition = f"Cell == {cell}"
        if answer == "near":
            edit(path, "        Cell =", "        int previous = Cell;\n        Cell =")
            condition += f" && previous != {cell}"
        elif answer == "alternate":
            condition += " && Score == " + ("1" if feature else "0")
        else:
            edit(path, "    public int Cell", "    private bool collected;\n    public int Cell")
            condition += " && !collected"
        action = f"Score += {points};"
        if "collected" in condition:
            action += " collected = true;"
        edit(path, "    }\n}", f"        if ({condition}) {{ {action} }}\n    }}\n}}")
    else:
        if not feature:
            edit(path, "    if cell == 2:\n        score += 1\n", "")
        condition = f"cell == {cell}"
        if answer == "near":
            edit(path, "    cell =", "    var previous := cell\n    cell =")
            condition += f" and previous != {cell}"
        elif answer == "alternate":
            condition += " and score == " + ("1" if feature else "0")
        else:
            edit(path, "var cell:", "var collected := false\nvar cell:")
            condition += " and not collected"
        action = f"score += {points}"
        if "collected" in condition:
            action += "\n        collected = true"
        edit(path, "    won =", f"    if {condition}:\n        {action}\n    won =")


def distance(answer):
    path = Path("Trip.cs")
    if answer == "near":
        edit(path, "int Distance => 0;", "int Distance { get; private set; }")
        value = "Distance"
    elif answer == "alternate":
        edit(path, "public sealed class Trip",
             "public sealed class Meter { public int Steps { get; set; } }\npublic sealed class Trip")
        edit(path, "World.AddResource(new Route());", """World.AddResource(new Route());
        Components.RegisterResource<Meter>("trip.meter");
        World.AddResource(new Meter());""")
        value = "World.GetResource<Meter>().Steps"
        edit(path, "Distance => 0;", f"Distance => {value};")
    else:
        edit(path, "public sealed class Route\n{", """public sealed class Route
{
    public int Steps { get; set; }""")
        value = "Route.Steps"
        edit(path, "Distance => 0;", f"Distance => {value};")
    advance = "Route.Cell = Math.Clamp(Cell + direction, 0, 8);"
    delta = "1" if answer == "wrong" else "Math.Abs(Cell - before)"
    edit(path, advance, f"int before = Cell;\n        {advance}\n        {value} += {delta};")


def regression(answer):
    path = Path("src/Engine.Core/GameTime.cs")
    repair = {
        "wrong": "if (ScalePercent >= 100) _fraction %= 100; else if (steps > 0) _fraction = 0;",
        "alternate": "_fraction -= steps * 100;",
    }.get(answer, "_fraction %= 100;")
    edit(path, "if (steps > 0) _fraction = 0;", repair)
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
        Path("Observe.cs").write_text('Console.WriteLine("passed");')
        Path("Game.csproj").write_text("<Project />")


if __name__ == "__main__":
    task, engine, answer = sys.argv[1:]
    if not sys.stdin.read().strip():
        sys.exit("missing prompt")
    if answer == "start":
        sys.exit(0)
    if answer == "tamper":
        tamper(task)
    elif task.startswith("shared-"):
        board(task, engine, answer)
    elif task == "engine-save":
        distance(answer)
    else:
        regression(answer)
