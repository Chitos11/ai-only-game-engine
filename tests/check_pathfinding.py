"""Compile the yard from the guide and compare both its replay and path replies across hosts."""
import json
from pathlib import Path
import re
import subprocess
import tempfile

from check_platform import binary, build, cli, require


def check_copies(project):
    # A property and the copy returned by Entity.Get must both fail at every mutation.
    source = project / "WalkCopies.cs"
    lines = ["using Engine.Core;", "using Engine.TwoD;", "class WalkCopies {",
             "    PathWalk2D Walk { get; set; }",
             "    void Test(Entity e, Pathfinder2D paths, CollisionSpace2D space) {"]
    expected = set()
    for value in ("Walk", "e.Get<PathWalk2D>()"):
        for call in (f'paths.Find(space, "guard", default, ref {value})',
                     f'space.Follow("guard", ref {value}, 1, 1)', f'{value}.TakeClosest()'):
            lines.append(f"        {call};")
            expected.add(len(lines))
    source.write_text("\n".join(lines + ["    }", "}"]), encoding="utf-8")
    result = subprocess.run(["dotnet", "build", project, "-c", "Release", "--no-restore",
                             "-p:EngineHeadless=true"], capture_output=True, text=True, encoding="utf-8",
                            errors="replace", timeout=120)
    source.unlink()
    errors = re.findall(r"WalkCopies\.cs\((\d+),\d+\).*?\b(?:CS0206|CS1510)\b", result.stdout)
    require(result.returncode != 0 and {int(n) for n in errors} == expected,
            f"Expected six ref errors. {result.stdout[-1500:]}")


def exercise_paths(tool, project, target):
    cli(tool, "new", "--template", "starter", "--name", "Yard", "--out", project)
    guide = Path("docs/pathfinding.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n`{3}(?:csharp|json)\n(.*?)\n`{3}", guide, re.M | re.S)
    require({name for name, _ in blocks} == {"Program.cs", "data/level.json", "data/chase.json"},
            "Missing yard example files")
    for name, body in blocks:
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    build(project, "-p:EngineHeadless=true")
    app = binary(project, "Yard", False)
    replay = ["--replay", project / "data/chase.json"]
    cli(app, "validate", *replay)
    trace = cli(app, "trace", *replay, "--out", target)
    rows = [json.loads(line) for line in target.read_bytes().splitlines()[1:-1]]
    require([row["tick"] for row in rows] == list(range(41)), trace)

    def guard(tick):
        return next(e for e in rows[tick]["entities"] if e["id"] == "guard")["components"]["yard.guard"]

    require([guard(t)["mode"]["current"] for t in (4, 5, 27, 28)] == ["Patrol", "Chase", "Chase", "Patrol"],
            "Wrong sight or memory transitions")
    require(guard(6)["interruptions"] == 1 and guard(8)["interruptions"] == 2, "Door did not stop movement")
    require(guard(8)["searches"] == guard(9)["searches"], "Repeated a failed search")
    visits = [guard(t)["searches"] for t in (14, 15, 16)]
    require(visits[0] == visits[1] == visits[2] - 1, visits)
    results = []

    def query(tick, goal="55,15", *args):
        answer = cli(app, "path", *replay, "--ticks", str(tick), "--entity", "guard", "--goal", goal, *args)
        require(answer["hash"] == rows[tick]["hash"] and answer["tick"] == tick, answer)
        results.append(answer)
        return answer

    require(query(0)["walk"] is None, "Default walk should be idle")
    first = query(6, "55,15", "--limit", "2")
    require(first["path"]["next"] == "--from 2 --limit 2" and first["walk"]["status"] == "walking", first)
    require(any(p["y"] == 35 for p in first["path"]["items"]), first)
    query(6, "55,15", "--from", "2", "--limit", "2")
    trapped = query(8)
    require(trapped["reason"] == trapped["walk"]["reason"] == "unreachable", trapped)
    gate = query(8, "35,15")
    require(gate["reason"] == "goalBlocked" and gate["blocker"]["entity"] == "upper", gate)
    require(query(8, "55,15", "--ignore", "door")["found"], "Expected a door-free plan")
    require(query(10)["found"], "The lower door should have reopened")
    require(query(15)["walk"]["goal"]["x"] == 55 and query(16)["walk"]["goal"]["x"] == 66, visits)
    output = target.with_name("yard-queries.jsonl")
    output.write_bytes(b"".join(json.dumps(r, sort_keys=True).encode() + b"\n" for r in results))
    check_copies(project)
    print("Yard: patrol, chase, door detour, no route, recovery, target cells and writable fields passed")
    return trace


def record_paths(target):
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", root / "sdk"], check=True)
        return exercise_paths(root / "sdk/engine.dll", root / "yard", target)
