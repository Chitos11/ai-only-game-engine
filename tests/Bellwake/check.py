"""Acceptance checks for an overlaid starter project, independent of the game."""
import json
import shutil
import subprocess
import tempfile
import struct
import sys
from pathlib import Path

project = Path(sys.argv[1]).resolve()
app = project / "bin/Release/net10.0/Bellwake.dll"


def cli(*args):
    command = ["dotnet", app, *args]
    completed = subprocess.run(command, cwd=project, capture_output=True, encoding="utf-8")
    if completed.returncode:
        raise AssertionError((args, completed.stdout, completed.stderr))
    result = json.loads(completed.stdout)
    assert result["ok"], result
    return result


def check_title():
    initial = cli("run", "--ticks", "0")
    assert initial.get("scene") == "title", initial
    start = cli("run", "--replay", "data/win.json", "--ticks", "1")
    assert start["scene"] == "quay" and start["state"]["hp"] > 0, start
    assert not start["state"]["open"] and not start["finished"], start


def check_hud():
    items = json.loads((project / "data/ui.json").read_text(encoding="utf-8"))["root"]["children"]
    boss = next(i for i in items if i["name"] == "boss")
    assert boss["y"] >= 540 and boss["y"] + boss["height"] <= 600, "boss label covers the arena"


def check_controls():
    for keys, pad, actions in [
        ("D,W,J,Space,Enter,P", "Pad.Right,Pad.Up,Pad.X,Pad.B,Pad.A,Pad.Start",
         {"up", "right", "attack", "roll", "confirm", "pause"}),
        ("A,S,R,Escape", "Pad.Left,Pad.Down,Pad.Y,Pad.Back", {"left", "down", "restart", "close"}),
    ]:
        keyboard = cli("input", "--keys", keys)
        gamepad = cli("input", "--keys", pad)
        assert keyboard["input"] == gamepad["input"]
        assert set(keyboard["active"]) == set(gamepad["active"]) == actions


def check_scene(folder):
    cli("validate", "--scene", "data/level.json")
    level = folder / "bad"
    shutil.copytree(project / "data", level)
    file = level / "quay.json"
    chart = json.loads(file.read_text(encoding="utf-8"))
    chart["prefabs"]["claw"]["components"]["bell.foe"]["speed"] = 0
    file.write_text(json.dumps(chart), encoding="utf-8")
    run = subprocess.run(["dotnet", app, "validate", "--scene", level / "level.json"],
                         cwd=project, capture_output=True, encoding="utf-8")
    assert run.returncode == 2
    error = json.loads(run.stderr)["errors"][0]
    assert error["scene"] == "quay" and error["path"] == "$.prefabs['claw'].components['bell.foe'].speed"


def check_cases(folder):
    cases = cli("verify", "--cases", "data/cases.json")
    assert cases["failed"] == 0 and {c["name"] for c in cases["results"]} == {"win", "loss", "shell", "pause"}
    trace = folder / "journey.jsonl"
    recording = ["--replay", "data/win.json"]
    assert cli("trace", *recording, "--every", "30", "--out", trace)["tick"] == 3723
    compare = cli("diff", "--before", trace, *recording)
    assert compare["lastEqualTick"] == 3723 and compare["differenceCount"] == 0
    prefix = [*recording, "--ticks", "883"]
    seed = cli("run", *prefix, "--seed", "12")["hash"]
    assert seed == cli("run", *prefix, "--seed", "12")["hash"]
    assert seed != cli("run", *prefix, "--seed", "0")["hash"]


def check_renders(folder):
    scenes = {"title": 0, "quay": 78, "tell": 14, "offer": 883, "reef": 1060, "vault": 2222,
              "boss": 3132, "rage": 3459, "result": 3723, "pause": 5, "loss": 508}
    for name, tick in scenes.items():
        tape = {"pause": "menu", "loss": "loss"}.get(name, "win")
        for lang, size in [("ko", "960x600"), ("en", "1152x640")]:
            target = folder / f"{name}-{lang}.png"
            result = cli("render", "--replay", f"data/{tape}.json", "--ticks", str(tick),
                         "--language", lang, "--size", size, "--out", target)
            assert result["tick"] == tick
            assert not any(result[key] for key in ("skippedText", "truncatedLines", "missingFonts",
                                                    "missingCodePoints")), result
            assert struct.unpack(">II", target.read_bytes()[16:24]) == tuple(map(int, size.split("x")))
            if name == "tell":
                assert result["state"]["telling"]
            if name in ("boss", "rage"):
                assert result["state"]["phase"] == (1 if name == "boss" else 2)
        print("Rendered", name, "at", tick, flush=True)


if __name__ == "__main__":
    check_hud()
    check_title()
    check_controls()
    with tempfile.TemporaryDirectory() as directory:
        temp = Path(directory)
        check_scene(temp)
        check_cases(temp)
        output = Path(sys.argv[2]).resolve() if len(sys.argv) == 3 else temp
        if output != temp:
            output.mkdir()
        check_renders(output)
