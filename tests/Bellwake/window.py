"""Only the live scene editor needs a test build. Drive the unmodified game for all play tests."""
import json
from pathlib import Path
import shutil
import subprocess
import sys

project = Path(sys.argv[1]).resolve()
window = project.parent / "Live"
shutil.copytree(project, window, ignore=shutil.ignore_patterns("obj", "bin"))
program = window / "Program.cs"
text = program.read_text(encoding="utf-8")
marker = "Window = SdlWindow.Command"
assert text.count(marker) == 1 and text.count("images: Images)") == 1
program.write_text(text.replace(marker, "Window = WindowCheck.Connect(SdlWindow.Command")
                   .replace("images: Images)", "images: Images))")
                   .replace(".RunApp(args)", ".RunApp(args, error: WindowCheck.Log)"), encoding="utf-8")
shutil.copyfile(Path(__file__).with_name("Window.cs.in"), window / "Window.cs")
subprocess.run(["dotnet", "build", "-c", "Release", "-p:AssemblyName=GpuProbe", "-p:EngineHeadless=true"],
               cwd=window, check=True)
if "--build-only" in sys.argv:
    sys.exit()


def buttons(label, steps):
    script = project.parent / f"{label}.drive.json"
    tape = project.parent / f"{label}.record.json"
    script.write_text(json.dumps({"format": 1, "steps": steps}), encoding="utf-8")
    app = ["dotnet", "bin/Release/net10.0/Bellwake.dll"]
    result = subprocess.check_output([*app, "play", "--vsync", "false", "--drive", script, "--record", tape],
                                     cwd=project, timeout=90)
    live = json.loads(result)
    fresh = json.loads(subprocess.check_output([*app, "snapshot", "--replay", tape], cwd=project, timeout=90))
    assert live["hash"] == fresh["hash"], label
    return live


def tap(key):
    return buttons("tap-" + key, [
        {"down": [key], "ticks": 0}, {"up": [key], "ticks": 0}, {"ticks": 3, "tick": 3}
    ])


keyboard = tap("Enter")
pad = tap("Pad.A")
assert keyboard["scene"] == pad["scene"] == "quay", (keyboard["scene"], pad["scene"])
assert keyboard["hash"] == pad["hash"]
buttons("held", [
    {"down": ["Pad.Start"], "ticks": 1, "expect": {"paused": True}},
    {"ticks": 0}, {"ticks": 2, "expect": {"paused": True}},
    {"ticks": 0}, {"up": ["Pad.Start"], "ticks": 1, "expect": {"paused": True}},
    {"down": ["Pad.Start"], "ticks": 1, "expect": {"paused": False}}
])
print("Zero-tick taps and held buttons passed", flush=True)

for device in ["edit", "restart", "keyboard", "pad"]:
    if device == "edit":
        args = ["dotnet", "bin/Release/net10.0/GpuProbe.dll", "play", "--vsync", "false",
                "--scene", "data/level.json", "--start-scene", "quay", "--watch", "true"]
        cwd = window
    else:
        script = Path(__file__).resolve().with_name(device + ".json")
        args = ["dotnet", "bin/Release/net10.0/Bellwake.dll", "play", "--vsync", "false",
                "--drive", script, "--record", window / (device + ".json")]
        cwd = project
    result = subprocess.run(args, cwd=cwd, capture_output=True, encoding="utf-8", timeout=480)
    if result.returncode:
        raise AssertionError((device, result.stdout[-900:], result.stderr[-1100:]))
    data = json.loads(result.stdout)
    assert data["ok"] and data["device"] and data["driver"]
    if device == "edit":
        events = [json.loads(s) for s in result.stderr.splitlines() if s.startswith("{")]
        failures = [e for e in events if not e["ok"]]
        assert len(failures) == 1 and failures[0]["file"] == "quay.json", events
        assert failures[0]["path"].endswith(".speed"), events
        assert events[-1]["ok"] and events[-1]["replayed"] and data["tick"] == 3, events
    else:
        if device == "restart":
            assert data["state"]["paused"] and data["state"]["volume"] == 0 and data["state"]["language"] == 1
            replay = window / "restart.json"
            menu = subprocess.check_output(["dotnet", "bin/Release/net10.0/Bellwake.dll", "ui",
                                            "--replay", replay, "--name", "option2"], cwd=project)
            layout = json.loads(menu)
            assert layout["language"] == "en" and layout["elements"][0]["text"].endswith(" 0%"), layout
        else:
            assert data["finished"] and data["state"]["won"] and data["state"]["defeated"] == 43
        replay = subprocess.check_output(["dotnet", "bin/Release/net10.0/Bellwake.dll", "snapshot",
                                          "--replay", window / (device + ".json")], cwd=project)
        assert json.loads(replay)["hash"] == data["hash"]
    print(device, data["tick"], "SDL passed", flush=True)
