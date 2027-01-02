"""Run from the repository root. Use the pinned pre-migration checkout only on Windows."""
import json
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import check_input
import check_perf
import check_sound

WINDOWS = os.name == "nt"
TFM = "net10.0-windows" if WINDOWS else "net10.0"
CASES = {"relay-win": [0, 267, 535], "relay-hit": [56], "starter-win": [0, 60, 120],
         "sunpost-win": [0, 205, 410], "sunpost-fall": [103],
         "skyway-win": [0, 190, 380], "skyway-fall": [87]}
OVERLAYS = ["sunpost-paused", "sunpost-hover", "sunpost-note"] + [
    f"skyway-{mode}-{state}" for mode in ("cpu", "warp") for state in ("paused", "hover", "muted")]


def run(*args):
    result = subprocess.run(["dotnet", *args], stdout=subprocess.PIPE, timeout=120)
    if result.returncode:
        print(result.stdout.decode("utf-8", errors="replace")[-2000:])
        result.check_returncode()
    return result.stdout


def build(root, work, label, templates):
    sdk = work / (label + "-sdk")
    run("publish", root / "src/Engine.Tool", "-c", "Release", "-o", sdk)
    apps = {}
    for name in templates:
        project = work / (label + "-" + name)
        run(sdk / "engine.dll", "new", "--name", "TestGame", "--template", name, "--out", project)
        run("build", project, "-c", "Release")
        apps[name] = project / "bin/Release" / TFM / "TestGame.dll"
    if 'relay' in templates:
        sample = root / 'samples/Relay'
        run('build', sample, '-c', 'Release')
        apps['relay_sample'] = sample / 'bin/Release' / TFM / 'Relay.dll'
    return apps


def check_queries(apps):
    for name in ("starter", "relay", "sunpost", "skyway"):
        app = apps[name]
        args = ["--replay", app.parent / "data/win.json", "--ticks", "15"]
        raw = run(app, "frame", *args)
        page = json.loads(raw)
        print(f"{name} compact: {len(raw)} bytes, {len(page['commands'])} of {page['total']} commands")
        if len(page["commands"]) != min(100, page["total"]):
            raise ValueError(f"{name} page size")
        if name == "relay" and (len(raw) > 15000 or len(page["commands"]) != 100):
            raise ValueError("RELAY needs 100 commands in at most 15000 bytes")
        for row in page["commands"]:
            required = {"index", "kind", "bounds", "color"}
            optional = {"entity", "name", "text", "image", "visible"}
            if (not required <= row.keys() <= (required | optional)
                    or any(v is None for v in row.values()) or row.get("visible", False) is not False):
                raise ValueError(f"Unexpected compact fields on {name} command {row['index']}")

        def select(*filters):
            return json.loads(run(app, "frame", *args, *filters))["commands"]
        if name == "sunpost":
            player = select("--entity", "courier")
            if len(player) != 1 or player[0]["entity"] != "courier" or player[0]["kind"] != "sprite":
                raise ValueError("SUNPOST courier should identify only the player")
            if player != select("--name", "player") or select("--at", "840,40")[0]["name"] != "pause":
                raise ValueError("SUNPOST player role or button order")
            if not select("--entity", "postbox") or not select("--entity", "letter-1"):
                raise ValueError("Missing scene tags")
        if name == "skyway":
            at = select("--at", "512,300")
            if len(at) != 1 or at[0]["image"] != "scene3d" or "3D" not in page.get("spritePicking", ""):
                raise ValueError("Expected one flat SKYWAY sprite")
            if "frame3d" not in page["spritePicking"] or "frame3d" not in json.loads(
                    run(app, "describe", "--command", "frame"))["description"]:
                raise ValueError("Missing 3D picking guidance")
            scene = json.loads(run(app, "frame3d", "--groups", "true", "--data", app.parent / "data"))
            keys = {(g.get("entity"), g.get("name")) for g in scene["groups"]}
            if not {("pilot", "pilot"), ("gate", "gate"), ("wall-1", "wall"), ("core-1", "core"),
                    (None, "deck"), (None, "sky")} <= keys:
                raise ValueError("Missing SKYWAY scene labels")


def check_summaries(apps, out):
    for name in ("starter", "relay", "sunpost", "skyway"):
        app = apps[name]
        data = app.parent / "data"
        if not any(c.get("frame") for c in json.loads((data / "checks.json").read_bytes())):
            raise ValueError(f"No example frame check in {name}")
        raw = run(app, "frame", "--replay", data / "win.json", "--ticks", "15", "--groups", "true")
        page = json.loads(raw)
        groups = page["groups"]
        print(f"{name} groups: {len(raw)} bytes, {len(groups)} groups", flush=True)
        if "commands" in page or page["remaining"] or page["total"] != len(groups):
            raise ValueError(f"Incomplete group page for {name}")
        if name == "sunpost":
            keys = {(g["entity"], g["name"]) for g in groups}
            expected = {("courier", "player"), ("postbox", "postbox"), (None, "score"), (None, "pause")}
            expected.update((f"letter-{i}", "letter") for i in range(1, 9))
            if len(raw) > 5000 or not expected <= keys or len(keys) != len(groups):
                raise ValueError("Missing SUNPOST targets, duplicate group or oversized summary")
        (out / f"groups-{name}.jsonl").write_bytes(raw)


def check_broken_views(work, out):
    # Change only the generated copy. Each regression must pass the same state checks.
    project = work / "test-sunpost"
    run(work / "after-sdk" / "engine.dll", "new", "--name", "TestGame", "--template", "sunpost", "--out", project)
    app = project / "bin/Release" / TFM / "TestGame.dll"
    view = project / "CityFrame.cs"
    source = view.read_text(encoding="utf-8")
    replay = project / "data/win.json"
    state = [{"tick": 15, "expect": {"status": "running", "taken": 0}}]
    conditions = [
        {"name": "pause", "inside": {"x": 0, "y": 0, "width": 960, "height": 640}},
        {"name": "score", "text": "0 / 8"},
        {"name": "pause", "topAt": {"x": 840, "y": 40}},
        {"entity": "courier", "visible": True}]
    checks = work / "view.json"
    checks.write_text(json.dumps([dict(state[0], frame=conditions)]), encoding="utf-8")
    original = work / "state.json"
    original.write_text(json.dumps(state), encoding="utf-8")
    changes = [
        ("new(807, 24, 128, 40)", "new(1000, 24, 128, 40)", "inside"),
        ("{game.Taken} / {game.Total}", "999 / {game.Total}", "text"),
        ("DrawHud(ui, game, paused, pointer, note);",
         "DrawHud(ui, game, paused, pointer, note); ui.Rectangle(Pause, Color.Red);", "topAt"),
        ('ui.Sprite("courier",', 'if (game.Tick != 15) ui.Sprite("courier",', "visible")]
    results = []
    for index, (before, after, field) in enumerate(changes):
        if source.count(before) != 1:
            raise ValueError(f"Missing SUNPOST mutation point for {field}")
        view.write_text(source.replace(before, after), encoding="utf-8")
        run("build", project, "-c", "Release")
        args = [app, "verify", "--replay", replay, "--checks"]
        if not json.loads(run(*args, original))["ok"]:
            raise ValueError(f"State changed for {field}")
        result = subprocess.run(["dotnet", *args, checks], capture_output=True, timeout=120)
        if result.returncode != 1 or result.stderr:
            raise ValueError(f"Expected a mismatch for {field}, got exit {result.returncode}")
        row = json.loads(result.stdout)
        if row["path"] != f"frame[{index}].{field}" or row["tick"] != 15:
            raise ValueError(f"Wrong mismatch for {field}")
        print(f"SUNPOST {field}: state passed, frame caught regression", flush=True)
        results.append(result.stdout.rstrip(b"\r\n"))

    # Rebuild the original view and verify the very same file before renaming its entity.
    view.write_text(source, encoding="utf-8")
    run("build", project, "-c", "Release")
    passed = run(app, "verify", "--replay", replay, "--checks", checks)
    if not json.loads(passed)["ok"]:
        raise ValueError("Unmodified SUNPOST view failed")
    results.append(passed.rstrip(b"\r\n"))
    (out / "verify-frame.jsonl").write_bytes(b"\n".join(results) + b"\n")

    scene = project / "data/level.json"
    level = json.loads(scene.read_bytes())
    next(e for e in level["entities"] if e["id"] == "courier")["id"] = "player"
    scene.write_text(json.dumps(level), encoding="utf-8")
    run("build", project, "-c", "Release")
    entities = json.loads(run(app, "inspect", "--entity", "player"))["entities"]
    commands = json.loads(run(app, "frame", "--entity", "player"))["commands"]
    if [e["id"] for e in entities] != ["player"] or [c["entity"] for c in commands] != ["player"]:
        raise ValueError("SUNPOST must keep the actual player ID")
    print("SUNPOST renamed player: inspect and frame passed", flush=True)


def overlay_captures(work, label, apps):
    # Compile the same probe into throwaway projects so it can use their actual internal view classes.
    probes = Path("tests/FrameProbes")
    for name in ("sunpost", "skyway"):
        project = work / f"{label}-{name}"
        define = "#define SUNPOST\n" if name == "sunpost" else ""
        if define:
            (project / "EmptyShapes.cs").write_bytes((probes / "EmptyShapes.cs").read_bytes())
        (project / "Overlay.cs").write_text(define + (probes / "Overlay.cs").read_text(encoding="utf-8"),
                                            encoding="utf-8")
        run("build", project, "-c", "Release", "-p:StartupObject=Overlay")
        print(run(apps[name], work, label).decode("utf-8"), flush=True)


def record(out, work):
    out.mkdir(parents=True, exist_ok=True)
    current = build(Path("."), work, "after", ["relay", "starter", "sunpost", "skyway"])
    check_queries(current)
    check_input.record(current, out)
    check_perf.record(current, out)
    check_perf.regressions(work, TFM, run)
    check_sound.record(current, out)
    check_sound.regressions(work, TFM, run)
    check_summaries(current, out)
    check_broken_views(work, out)
    if WINDOWS:
        base = build(Path(sys.argv[3]), work, "original", ["relay", "starter"])
        base.update(build(Path(sys.argv[4]), work, "before", ["sunpost", "skyway"]))
        # Use the same HLSL and inputs on the same software adapter in both builds.
        sky = current["skyway"].parent / "data"
        for label, programs in (("before", base), ("after", current)):
            run(programs["skyway"], "capture", "--renderer", "warp", "--shader", sky / "Prism.hlsl",
                "--replay", sky / "win.json", "--ticks", "100", "--out", work / f"prism-{label}.png")
        if (work / "prism-before.png").read_bytes() != (work / "prism-after.png").read_bytes():
            raise ValueError("Custom WARP shader output changed")
    pairs = []
    for case, ticks in CASES.items():
        name, replay = case.split("-")
        app = current[name]
        for tick in ticks:
            key = f"{case}-{tick}"
            args = ["--replay", app.parent / "data" / (replay + ".json"), "--ticks", str(tick)]
            raw = run(app, "frame", *args, "--detail", "true", "--limit", "10000")
            frame = json.loads(raw)
            if (not frame["ok"] or frame["tick"] != tick or frame["remaining"] != 0 or
                    frame["total"] != len(frame["commands"]) or not frame["hashChecked"] or
                    not raw.endswith(b"\n") or b"\r" in raw or len(raw.splitlines()) != 1 or
                    not all("visible" in c and "transform" in c and "clips" in c for c in frame["commands"])):
                raise ValueError(f"Invalid frame at {key}")
            (out / f"frame-{key}.jsonl").write_bytes(raw)
            if name == "skyway":
                scene = run(app, "frame3d", *args, "--detail", "true", "--limit", "10000")
                page = json.loads(scene)
                if (page["tick"] != tick or not page["hashChecked"] or page["remaining"]
                        or page["total"] != len(page["objects"]) or b"\r" in scene
                        or sum(page[s] for s in ("visible", "hidden", "outside")) != page["total"]):
                    raise ValueError(f"Invalid 3D frame at {key}")
                (out / f"frame3d-{key}.jsonl").write_bytes(scene)
            if name == "relay":
                if raw != run(current["relay_sample"], "frame", *args, "--detail", "true", "--limit", "10000"):
                    raise ValueError(f"Generated and sample RELAY lists differ at {key}")
                ship = json.loads(run(app, "frame", *args, "--entity", "player"))
                if not ship["commands"] or any(c["entity"] != "player" or c["name"] != "ship"
                                               for c in ship["commands"]):
                    raise ValueError("RELAY player filter must select the ship alone")
            if WINDOWS:
                for mode in (["cpu", "warp"] if name == "skyway" else [None]):
                    title = f"{key}-{mode}" if mode else key
                    pairs.append(title)
                    for label, programs in (("before", base), ("after", current)):
                        options = ["--renderer", mode or "winforms"] if mode or label == "after" else []
                        exe = programs["relay_sample" if name == "relay" else name]
                        capture = json.loads(run(exe, "capture", *args, *options,
                                                 "--out", work / f"{title}-{label}.png"))
                        if mode and capture["renderer"]["backend"] != mode:
                            raise ValueError(f"Unexpected renderer at {title}")
                for command in ("run", "inspect", "snapshot"):
                    sample = "relay_sample" if name == "relay" else name
                    if run(base[sample], command, *args) != run(current[sample], command, *args):
                        raise ValueError(f"{command} changed for {key}")
            print(f"{key} recorded {frame['total']} commands", flush=True)
    if WINDOWS:
        overlay_captures(work, "before", base)
        overlay_captures(work, "after", current)
        # Change just one color in the disposable copy. The same capture oracle must reject it.
        project = work / "after-starter"
        code = project / "DemoFrame.cs"
        old = code.read_text(encoding="utf-8")
        if old.count("Color.Gold") != 1:
            raise ValueError("Missing target color")
        code.write_text(old.replace("Color.Gold", "Color.Red"), encoding="utf-8")
        run("build", project, "-c", "Release")
        run(current["starter"], "capture", "--renderer", "winforms", "--ticks", "0", "--out", work / "changed-after.png")
        subprocess.run(["dotnet", "run", "--project", "tests/FramePixels", "-c", "Release", "--", work,
                        *pairs, *OVERLAYS, "changed"],
                       check=True, timeout=120)


def first_difference(left, right, field="frame"):
    if isinstance(left, dict) and isinstance(right, dict):
        for key in dict.fromkeys([*left, *right]):
            if key not in left or key not in right:
                return f"{field}.{key}"
            if diff := first_difference(left[key], right[key], f"{field}.{key}"):
                return diff
    elif isinstance(left, list) and isinstance(right, list):
        for i, (a, b) in enumerate(zip(left, right)):
            if diff := first_difference(a, b, f"{field}[{i}]"):
                return diff
        if len(left) != len(right):
            return f"{field}[{min(len(left), len(right))}]"
    elif type(left) != type(right) or left != right:
        return field
    return None


def compare(root):
    check_input.compare(root)
    check_perf.compare(root)
    check_sound.compare(root)
    from check_pbr import compare as compare_materials
    compare_materials(root)
    for name in ("groups-starter", "groups-relay", "groups-sunpost", "groups-skyway", "verify-frame"):
        a, b = [(root / f"{system}-traces" / f"{name}.jsonl").read_bytes() for system in ("windows", "linux")]
        if a != b:
            raise ValueError(f"{name} differs between platforms")
        print(f"{name} matched ({len(a)} bytes)")
    for case, ticks in CASES.items():
        for tick in ticks:
            if case.startswith("skyway-"):
                scene = f"frame3d-{case}-{tick}.jsonl"
                a, b = [(root / f"{system}-traces" / scene).read_bytes() for system in ("windows", "linux")]
                if a != b:
                    raise ValueError(f"{scene} differs at {first_difference(json.loads(a), json.loads(b))}")
                print(f"{scene} identical ({len(a)} bytes)")
            name = f"frame-{case}-{tick}.jsonl"
            a, b = [(root / f"{system}-traces" / name).read_bytes() for system in ("windows", "linux")]
            if a != b:
                field = first_difference(json.loads(a), json.loads(b))
                offset = next((i for i, pair in enumerate(zip(a, b)) if pair[0] != pair[1]), min(len(a), len(b)))
                raise ValueError(f"{name} differs at {field or 'JSON encoding'}, byte {offset}")
            print(f"{name} identical ({len(a)} bytes)")


if __name__ == "__main__":
    if sys.argv[1] == "compare":
        compare(Path(sys.argv[2]))
    else:
        with tempfile.TemporaryDirectory() as folder:
            record(Path(sys.argv[2]), Path(folder))
