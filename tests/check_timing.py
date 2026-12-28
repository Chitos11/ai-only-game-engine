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


def check_timer_calls(project):
    # The guide and its field-based calls have already compiled successfully.
    calls = ["Start(0, 10)", "Pause(1)", "Resume(2)", "Restart(3)", "Consume(13)", "JustFinished(14)"]
    lines = ["using Engine.Core;", "internal class TimerCalls {",
             "    public TickTimer Timer { get; set; }", "    public void Change(Entity entity) {"]
    expected = set()
    for receiver in ("Timer", "entity.Get<TickTimer>()"):
        for call in calls:
            lines.append(f"        {receiver}.{call};")
            expected.add(len(lines))
    source = project / "TimerCalls.cs"
    source.write_text("\n".join(lines + ["    }", "}"]), encoding="utf-8")
    result = subprocess.run(["dotnet", "build", project, "-c", "Release", "--no-restore",
                             "-p:EngineHeadless=true", "-p:StartupObject=TimingProbe"],
                            capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=90)
    source.unlink()
    errors = re.findall(r"TimerCalls\.cs\((\d+),\d+\).*?\b(?:CS0206|CS1510)\b", result.stdout)
    require(result.returncode != 0 and {int(line) for line in errors} == expected,
            f"Expected a ref error at every timer mutation. {result.stdout[-1500:]}")
    print("Patrol: compiler rejected writes to timer properties and entity copies")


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
    check_timer_calls(project)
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
    from check_render import ENV, decode
    pixels, = app.parent.glob("guard-*.rgba")
    size = pixels.stem.removeprefix("guard-")
    width, height = map(int, size.split("x"))
    png = project / "guard.png"
    cli(app, "render", *scene, "--replay", tape, "--size", size, "--out", png, env=ENV)
    captured = pixels.read_bytes()
    require(decode(png, width, height) == captured, "SDL and render differ at the edited clock time")

    # Both render paths would also match if both silently discarded the saved half tick.
    yard = project / "data/yard.json"
    room = json.loads(yard.read_bytes())
    room["resources"]["demo.clock"]["fraction"] = 0
    yard.write_text(json.dumps(room), encoding="utf-8")
    # The recording is bound to the original scene. Run the same inputs on the control scene.
    control = project / "control.json"
    control.write_text(json.dumps(json.loads(tape.read_bytes())["inputs"]), encoding="utf-8")
    whole = project / "whole.png"
    cli(app, "render", *scene, "--replay", control, "--size", size, "--out", whole, env=ENV)
    require(decode(whole, width, height) != captured, "The guide dropped the clock remainder")
    print("Patrol: SDL live cooldown edit, replay and render pixels matched", live["hash"])
