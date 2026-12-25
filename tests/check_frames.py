"""Run from the repository root. Use the pinned pre-migration checkout only on Windows."""
import json
from pathlib import Path
import os
import subprocess
import sys
import tempfile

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
            player = select("--entity", "player")
            if len(player) != 1 or player[0]["entity"] != "courier" or player[0]["kind"] != "sprite":
                raise ValueError("SUNPOST player should identify only the courier")
            if player != select("--entity", "courier") or select("--at", "840,40")[0]["name"] != "pause":
                raise ValueError("SUNPOST player alias or button order")
            if not select("--entity", "postbox") or not select("--entity", "letter-1"):
                raise ValueError("Missing scene tags")
        if name == "skyway":
            at = select("--at", "512,300")
            if len(at) != 1 or at[0]["image"] != "scene3d" or "3D" not in page.get("spritePicking", ""):
                raise ValueError("Expected one flat SKYWAY sprite")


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
    if WINDOWS:
        base = build(Path(sys.argv[3]), work, "original", ["relay", "starter"])
        base.update(build(Path(sys.argv[4]), work, "before", ["sunpost", "skyway"]))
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
                    options = ["--renderer", mode] if mode else []
                    for label, programs in (("before", base), ("after", current)):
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
        run(current["starter"], "capture", "--ticks", "0", "--out", work / "changed-after.png")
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
    for case, ticks in CASES.items():
        for tick in ticks:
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
