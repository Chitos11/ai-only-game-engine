"""Run the documented SKYWAY replacement and compare its deterministic queries."""
import json
from pathlib import Path
import re
import subprocess
import tempfile

from check_platform import binary, build, cli, require


def exercise_dock(tool, project, target):
    cli(tool, "new", "--template", "skyway", "--name", "Dock", "--out", project)
    guide = Path("docs/collision-3d.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n`{3}(?:csharp|json)\n(.*?)\n`{3}", guide, re.M | re.S)
    require({name for name, _ in blocks} == {"Program.cs", "data/level.json", "data/jump.json"},
            "Missing dock example files")
    for name, body in blocks:
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    build(project, "-p:EngineHeadless=true")
    app = binary(project, "Dock", False)
    replay = ["--replay", project / "data/jump.json"]
    cli(app, "validate")
    trace = cli(app, "trace", *replay, "--out", target)
    rows = [json.loads(line) for line in target.read_bytes().splitlines()[1:-1]]
    require([row["tick"] for row in rows] == list(range(27)), trace)

    def state(tick):
        return cli(app, "run", *replay, "--ticks", str(tick))["state"]

    jump, landing, closed, opened = map(state, [7, 13, 22, 26])
    require(jump["y"] > 3 and not jump["grounded"] and not jump["collected"], jump)
    require(landing["y"] == 1.5 and landing["grounded"] and landing["collected"], landing)
    require(closed["x"] == 1.25 and not closed["visible"] and closed["occluder"] == "door"
            and closed["pointedAt"] == "door", closed)
    require(opened["x"] == 2.25 and opened["visible"] and opened["collected"], opened)

    picture = project / "jump.png"
    cli(app, "render", *replay, "--ticks", "7", "--out", picture)
    require(picture.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n", "Missing dock render")

    results = []

    def query(tick, *args):
        response = cli(app, "collision", *args, *replay, "--ticks", str(tick))
        require(response["tick"] == tick and response["hash"] == rows[tick]["hash"], response)
        result = {key: response.get(key) for key in
                  ("tick", "hash", "contacts", "overlaps", "move", "body", "hit", "reason", "excluded")}
        results.append(result)
        return result

    hero = ["--entity", "hero"]
    require(query(13, *hero)["move"]["vertical"]["tile"] == 1, "Expected landing on platform")
    stop = query(22, *hero, "--limit", "1")
    require(stop["contacts"]["total"] == 2 and stop["move"]["horizontal"]["entity"] == "door", stop)
    page = query(22, *hero, "--from", "1", "--limit", "1")
    require(page["contacts"]["items"][0]["entity"] == "door" and page["overlaps"]["total"] == 0, page)
    ray = ["--ray", "3,1.5,0,-3,0,0", "--exclude", "guard"]
    require(query(22, *ray)["hit"]["target"]["entity"] == "door", "Guard saw through door")
    miss = query(22, *ray, "--layer", "item")
    require(miss["hit"] is None and miss["reason"] == "layer"
            and miss["excluded"]["target"]["entity"] == "door", miss)
    require(query(26, *ray)["hit"]["target"]["entity"] == "hero", "Door still blocks sight")
    require(query(22, *hero, "--limit", "1") == stop, "Repeated query changed the response")
    bad = cli(app, "collision", "--ray", "1,2,3,4", codes=(2,))
    require("--ray x,y,z,dx,dy,dz" in bad["error"], bad)
    target.with_name("dock-queries.jsonl").write_bytes(
        "".join(json.dumps(row, sort_keys=True) + "\n" for row in results).encode("utf-8"))
    print(f"Dock: landed, collected, blocked, picked and reopened. {len(results)} collision queries")
    return trace


def check_mixed(tool, project):
    cli(tool, "new", "--template", "starter", "--name", "Mixed", "--out", project, "--modules", "action2d")
    source = project / "MixedSpaces.cs"
    code = """using Engine.Core;
using Engine.TwoD;
using Engine.ThreeD;

static class MixedSpaces
{
    public static void Register(ComponentRegistry registry)
    {
        CollisionSpace2D.Register(registry);
        CollisionSpace3D.Register(registry);
    }
}
"""
    source.write_text(code, encoding="utf-8")
    build(project, "-p:EngineHeadless=true")
    source.write_text(code + """
static class InvalidPosition
{
    public static void Write(CollisionBody3D b) => b.Center = default;
}
""", encoding="utf-8")
    result = subprocess.run(["dotnet", "build", project, "-c", "Release", "--no-restore", "-p:EngineHeadless=true"],
                            capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)
    require(result.returncode != 0 and re.search(r"MixedSpaces\.cs\(.*?CS0200", result.stdout),
            f"Expected a read-only Center. {result.stdout[-1000:]}")
    print("Mixed: both collision spaces registered, external Center assignment rejected")


def record_dock(target):
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        sdk = root / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        check_mixed(sdk / "engine.dll", root / "Mixed")
        return exercise_dock(sdk / "engine.dll", root / "Dock", target)
