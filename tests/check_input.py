"""Exercise generated games. Save the actual CLI bytes for comparison across operating systems."""
import json
from pathlib import Path
import subprocess
import sys


def invoke(app, *args, code=0):
    p = subprocess.run(["dotnet", app, *args], capture_output=True, timeout=30)
    if p.returncode != code or (p.stdout if code else p.stderr):
        raise ValueError(f"{args}: expected {code}, got {p.returncode}, {p.stderr[:300]!r}")
    raw = p.stderr if code else p.stdout
    if len(raw.splitlines()) != 1 or json.loads(raw)["ok"] != (code == 0):
        raise ValueError(f"Expected a single JSON result for {args}")
    return raw


def original_keys(name):
    # The keyboard bindings used by the four original Windows entry points.
    bindings = {"restart": ["R"], "close": ["Escape"]}
    if name == "starter":
        return dict(bindings, right=["Right", "D"])
    bindings["mute"] = ["M"]
    if name != "relay":
        bindings["pause"] = ["P"]
    if name == "sunpost":
        bindings.update(jump=["Space", "Up"], save=["F5"], load=["F9"])
    return bindings


def record(apps, out):
    for name in ("starter", "relay", "sunpost", "skyway"):
        app = apps[name]
        raw = invoke(app, "input")
        listing = json.loads(raw)
        bindings = listing["bindings"]
        if bindings != json.loads((app.parent / "data/input.json").read_bytes()) or listing["overlaps"]:
            raise ValueError(f"{name}: unexpected bindings or shared controls")
        if not (app.parent / "Engine.Controls.dll").is_file():
            raise ValueError("Missing portable input library")
        records = [raw]
        keys = original_keys(name)
        for button, expected in keys.items():
            actual = [key for key in bindings["buttons"][button] if not key.startswith("Pad.")]
            if sorted(actual) != sorted(expected):
                raise ValueError(f"{name}: {button} changed")
        samples = ["D,Space", "Pad.Right,Pad.A", "D,Right", "A,D", "W,S"]
        samples += [key for names in keys.values() for key in names]
        if name != "starter":
            samples += ["Left", "A", "Right", "D"]
        if name in ("relay", "skyway"):
            samples += ["Up", "W", "Down", "S"]
        for selection in samples:
            line = invoke(app, "input", "--keys", selection)
            records.append(line)
            state = json.loads(line)
            down = selection.split(",")
            x = int(any(k in down for k in ("Right", "D", "Pad.Right"))) - int("A" in down or "Left" in down)
            y = int("S" in down or "Down" in down) - int("W" in down or "Up" in down)
            jump = any(k in down for k in ("Space", "Up", "Pad.A"))
            expected = {"starter": {"right": any(k in down for k in ("D", "Right", "Pad.Right"))},
                        "relay": {"x": x, "y": y}, "skyway": {"x": x, "z": y},
                        "sunpost": {"x": x, "jump": jump}}[name]
            active = {b for b, bindings_for_button in keys.items() if set(down).intersection(bindings_for_button)}
            if "Pad.Right" in down and name == "starter":
                active.add("right")
            if "Pad.A" in down and name == "sunpost":
                active.add("jump")
            if state["input"] != expected or set(state["active"]) != active:
                raise ValueError(f"{name}: {selection} did not match {expected}, {active}")
        if any(b"\r" in line or not line.endswith(b"\n") for line in records):
            raise ValueError(f"{name}: input requires LF")
        (out / f"input-{name}.jsonl").write_bytes(b"".join(records))
        print(f"{name} input: {len(records)} queries passed", flush=True)
    check_sunpost(apps["sunpost"])


def check_sunpost(app):
    sample = json.loads(invoke(app, "input", "--keys", "D,Space"))
    if sample["input"] != {"x": 1, "jump": True} or sample["axes"]["move"] != 1:
        raise ValueError("SUNPOST needs the resolved game input and axis value")
    path = app.parent / "data/input.json"
    old = path.read_bytes()
    run = ("run", "--replay", app.parent / "data/win.json")
    before = invoke(app, *run)
    scene = invoke(app, "validate")
    try:
        data = json.loads(old)
        data["buttons"]["jump"] = ["J"]
        path.write_text(json.dumps(data), encoding="utf-8")
        for key, wanted in (("J", True), ("Space", False)):
            row = json.loads(invoke(app, "input", "--keys", key))
            if row["input"]["jump"] != wanted:
                raise ValueError("Rebinding jump must not require a rebuild")
        if before != invoke(app, *run) or scene != invoke(app, "validate"):
            raise ValueError("Input config changed old replay or scene hash")
        del data["buttons"]["jump"]
        path.write_text(json.dumps(data), encoding="utf-8")
        for command in ("input", "validate"):
            error = json.loads(invoke(app, command, code=2))["error"]
            if "$.buttons.jump" not in error:
                raise ValueError(error)
    finally:
        path.write_bytes(old)
    print("SUNPOST: jump rebound, missing action detected, replay and scene unchanged", flush=True)


def compare(root):
    for name in ("starter", "relay", "sunpost", "skyway"):
        files = [(root / f"{system}-traces/input-{name}.jsonl").read_bytes() for system in ("windows", "linux")]
        if not files[0] or files[0] != files[1]:
            raise ValueError(f"Different input response bytes for {name}")
        print(f"input-{name} matched ({len(files[0])} bytes)")


if __name__ == "__main__":
    check_sunpost(Path(sys.argv[1]))
