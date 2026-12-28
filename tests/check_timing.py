"""Compile the timing guide, verify its queries and replay it across both CI platforms."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from check_platform import binary, build, cli, require


def patrol(tool, project, window=False):
    cli(tool, "new", "--template", "starter", "--name", "PatrolDemo", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/gameplay-time.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    files = {"Program.cs", "data/input.json", "data/list.json", "data/yard.json", "data/hall.json", "data/round.json"}
    require({p for p, _ in blocks} == files, "Incomplete timing guide")
    for path, body in blocks:
        (project / path).write_bytes((body + "\n").encode("utf-8"))
    if window:
        source = project / "Program.cs"
        text = source.read_text(encoding="utf-8")
        hook = next(s.split(" = ")[1].removesuffix(",") for s in text.splitlines() if "Window = " in s)
        source.write_text(text.replace(hook, f"WindowTiming.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/WindowTiming.cs", project / "WindowTiming.cs")
        build(project, "-p:EngineHeadless=true", "-p:AssemblyName=GpuProbe")
        return binary(project, "GpuProbe", False)

    shutil.copyfile("tests/TimingProbe.cs", project / "TimingProbe.cs")
    build(project, "-p:EngineHeadless=true", "-p:StartupObject=TimingProbe")
    return binary(project, "PatrolDemo", False)


def exercise_timing(tool, project, target):
    app = patrol(tool, project)
    data = project / "data"
    replay = ["--replay", data / "round.json"]
    cli(app, "validate", *replay)
    description = cli(app, "describe")
    guard, = description["components"]
    fields = guard["schema"]["properties"]
    require(fields["mode"]["properties"]["current"]["type"] == "string", fields)
    require(fields["cooldown"]["properties"]["duration"]["type"] == "integer", fields)
    platform = fields["platform"]["properties"]
    require("quadInOut" in platform["curve"]["enum"] and "pingPong" in platform["loop"]["enum"], platform)
    require(set(platform["from"]["properties"]) == {"x", "y"}, platform)
    full = cli(app, "trace", *replay, "--out", target)
    end = cli(app, "run", *replay)
    rows = [json.loads(line) for line in target.read_bytes().splitlines()[1:-1]]
    require(end["scene"] == "hall" and cli(app, "snapshot", *replay)["hash"] == rows[-1]["hash"], end)
    cli(app, "check-saves", data, target)
    diff = cli(app, "diff", "--before", target, *replay)
    require(diff["comparedTicks"] == 57 and not diff["conditions"], diff)

    selected = project / "guard.jsonl"
    cli(app, "trace", *replay, "--entity", "guard", "--fields",
        "demo.guard.mode.current,demo.guard.why,demo.clock.tick", "--out", selected)
    view = [json.loads(line) for line in selected.read_bytes().splitlines()[1:-1]]
    require([r["hash"] for r in view] == [r["hash"] for r in rows], "Selection changed hashes")

    def actor(result):
        return result["entities"][0]["components"]["demo.guard"]

    attacks = [r["tick"] for r in view if actor(r)["mode"]["current"] == "Attack"]
    require(attacks == [21, 22, 23, 24, 46, 47, 48, 49], attacks)
    for tick, why in [(11, "cooldown"), (12, "ready"), (16, "paused"), (20, "tooEarly"), (26, "hit")]:
        require(actor(view[tick])["why"] == why, view[tick])
    before = cli(app, "inspect", *replay, "--ticks", "20", "--entity", "guard")
    require(actor(before)["mode"] == dict(current="Prepare", previous="Patrol", enteredTick=12)
            and actor(before)["why"] == "tooEarly" and before["resources"]["demo.clock"]["tick"] == 17, before)
    require(rows[32]["scene"] == "hall" and rows[32]["resources"]["demo.clock"]["tick"] == 0, rows[32])
    print("Patrol: snapshots, scene change, pause, attack ticks, missed attack reasons and diff passed")
    return full


def record_timing(target):
    with tempfile.TemporaryDirectory() as temp:
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        return exercise_timing(sdk / "engine.dll", Path(temp) / "patrol", target)


def window_timing(tool, project):
    app = patrol(tool, project, window=True)
    scene = ["--scene", project / "data/list.json"]
    tape = project / "live.json"
    live = cli(app, "play", *scene, "--watch", "true", "--record", tape,
               env=dict(os.environ, TIMING_SCENE=str(project / "data/yard.json")))
    require(live["tick"] == 14 and live["state"]["mode"]["current"] == "Attack", live)
    replay = cli(app, "run", *scene, "--replay", tape)
    saved = cli(app, "snapshot", *scene, "--replay", tape)
    require(saved["hash"] == live["hash"] and replay["state"] == live["state"], live)
    print("Patrol: SDL live cooldown edit and replay matched", live["hash"])
