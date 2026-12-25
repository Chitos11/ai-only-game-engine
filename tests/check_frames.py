"""Run from the repository root. Use the pinned pre-migration checkout only on Windows."""
import json
from pathlib import Path
import os
import subprocess
import sys
import tempfile

WINDOWS = os.name == "nt"
TFM = "net10.0-windows" if WINDOWS else "net10.0"
CASES = {"relay-win": [0, 267, 535], "relay-hit": [56], "starter-win": [0, 60, 120]}


def run(*args):
    return subprocess.run(["dotnet", *args], check=True, stdout=subprocess.PIPE, timeout=120).stdout


def build(root, work, label):
    relay = root / "samples/Relay"
    run("build", relay, "-c", "Release")
    sdk = work / (label + "-sdk")
    run("publish", root / "src/Engine.Tool", "-c", "Release", "-o", sdk)
    starter = work / (label + "-starter")
    run(sdk / "engine.dll", "new", "--name", "StarterGame", "--template", "starter", "--out", starter)
    run("build", starter, "-c", "Release")
    return {"relay": relay / "bin/Release" / TFM / "Relay.dll",
            "starter": starter / "bin/Release" / TFM / "StarterGame.dll"}


def record(out, work):
    out.mkdir(parents=True, exist_ok=True)
    current = build(Path("."), work, "after")
    base = build(Path(sys.argv[3]), work, "before") if WINDOWS else None
    for case, ticks in CASES.items():
        name, replay = case.split("-")
        app = current[name]
        for tick in ticks:
            key = f"{case}-{tick}"
            args = ["--replay", app.parent / "data" / (replay + ".json"), "--ticks", str(tick)]
            raw = run(app, "frame", *args, "--limit", "1000")
            frame = json.loads(raw)
            if (not frame["ok"] or frame["tick"] != tick or frame["remaining"] != 0 or
                    frame["total"] != len(frame["commands"]) or not frame["hashChecked"] or
                    not raw.endswith(b"\n") or b"\r" in raw or len(raw.splitlines()) != 1):
                raise ValueError(f"Invalid frame at {key}")
            (out / f"frame-{key}.jsonl").write_bytes(raw)
            if name == "relay":
                ship = json.loads(run(app, "frame", *args, "--entity", "player"))
                if not ship["commands"] or any(c["entity"] != "player" or c["name"] != "ship"
                                               for c in ship["commands"]):
                    raise ValueError("RELAY player filter must select the ship alone")
            if WINDOWS:
                for label, programs in (("before", base), ("after", current)):
                    run(programs[name], "capture", *args, "--out", work / f"{key}-{label}.png")
                for command in ("run", "inspect", "snapshot"):
                    if run(base[name], command, *args) != run(app, command, *args):
                        raise ValueError(f"{command} changed for {key}")
            print(f"{key} recorded {frame['total']} commands", flush=True)
    if WINDOWS:
        # Change just one color in the disposable copy. The same capture oracle must reject it.
        project = work / "after-starter"
        code = project / "DemoFrame.cs"
        old = code.read_text(encoding="utf-8")
        if old.count("Color.Gold") != 1:
            raise ValueError("Missing target color")
        code.write_text(old.replace("Color.Gold", "Color.Red"), encoding="utf-8")
        run("build", project, "-c", "Release")
        run(current["starter"], "capture", "--ticks", "0", "--out", work / "changed-after.png")
        subprocess.run(["dotnet", "run", "--project", "tests/FramePixels", "-c", "Release", "--", work],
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
