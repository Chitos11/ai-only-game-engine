"""Build disposable games with a deterministic clock. Only the probe injects SDL events."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def run(*args, code=0, env=None):
    result = subprocess.run(["dotnet", *args], capture_output=True, encoding="utf-8",
                            errors="replace", timeout=180, env=env)
    if result.returncode != code:
        raise RuntimeError(f"{args} exited {result.returncode}\n{result.stdout[-1800:]}\n{result.stderr[-1500:]}")
    return result.stderr if code else result.stdout


def game(tool, template, project):
    run(tool, "new", "--name", "TestGame", "--template", template, "--out", project)
    run("build", project, "-c", "Release")
    target = "net10.0-windows" if os.name == "nt" else "net10.0"
    output = project / "bin/Release" / target
    published = project.parent / (template + "-original")
    shutil.copytree(output, published)
    original = published / "TestGame.dll"
    help_data = json.loads(run(original, "--help"))
    assert "--vsync" in help_data["commands"]["play"]
    assert "sdl" in help_data["renderers"]
    assert "renderer" in json.loads(run(original, "play", "--renderer", "bad", code=2))["error"]
    assert "vsync" in json.loads(run(original, "play", "--renderer", "sdl", "--vsync", "bad", code=2))["error"]
    if os.name != "nt":
        assert json.loads(run(original)) == help_data
        for driver in ("", "offscreen", "dummy"):
            env = dict(os.environ, DISPLAY="", WAYLAND_DISPLAY="", SDL_VIDEO_DRIVER=driver)
            path = project / "invisible.json"
            error = json.loads(run(original, "play", "--record", path, code=2, env=env))
            assert "render" in error["error"] and not path.exists(), error

    # Keep the generated entry point, controls, drawing, data and record path. Wrap only the opener.
    program = project / "Program.cs"
    source = program.read_text(encoding="utf-8")
    hook = next(line for line in source.splitlines() if "Window = SdlWindow.Command" in line)
    source = source.replace(hook, "        Window = WindowDriver.Connect(" +
                            hook.split(" = ")[1].removesuffix("),") + ", registerImages: WindowDriver.Register)),")
    source = source.replace("=> new GameCli<", "=> WindowDriver.Finish(new GameCli<").replace(
        "}.RunApp(args);", "}.RunApp(args));")
    program.write_text(source, encoding="utf-8")
    desktop = project / "Program.Windows.cs"
    body = desktop.read_text(encoding="utf-8")
    assert body.count("window.Run();") == 1
    desktop.write_text(body.replace("window.Run();", "window.Shown += (_, _) => WindowDriver.Desktop(window);\n        window.Run();"),
                       encoding="utf-8")
    if template == "starter":
        for name, marker, fault in (("Demo.cs", "if (input.Right)", "update"),
                                    ("DemoFrame.cs", "frame.Begin(", "draw")):
            file = project / name
            body = file.read_text(encoding="utf-8")
            assert body.count(marker) == 1
            condition = "Tick == 3" if fault == "update" else "game.Tick == 4"
            inject = (f'if ({condition} && Environment.GetEnvironmentVariable("PROBE_FAULT") == "{fault}") '
                      f'throw new InvalidOperationException("{fault}");\n        ')
            file.write_text(body.replace(marker, inject + marker), encoding="utf-8")
    else:
        shutil.copyfile("tests/WindowRelay.cs", project / "WindowRelay.cs")
    shutil.copyfile("tests/WindowDriver.cs", project / "WindowDriver.cs")
    run("build", project, "-c", "Release", "-p:AssemblyName=GpuProbe")
    if os.name != "nt":
        run("build", project, "-c", "Release", "-p:AssemblyName=GpuProbe", "-p:EngineHeadless=false")
    app = output / "GpuProbe.dll"
    play = [app, "play"]
    if os.name == "nt":
        play.extend(["--renderer", "sdl"])
    path = project / "round.json"
    actual = json.loads(run(*play, "--record", path))
    replay = json.loads(run(original, "run", "--replay", path))
    expected = json.loads(run(original, "run", "--replay", project / "data/win.json"))
    assert actual["finished"] and replay == expected
    assert actual["ticks"] == actual["tick"] == expected["tick"] and actual["state"] == expected["state"]
    assert actual["hash"] == json.loads(run(original, "snapshot", "--replay", path))["hash"]
    assert actual["driver"] and actual["device"] and actual["vsync"]
    assert any("restored" in msg for msg in actual["warnings"]), actual
    print(template, actual["driver"], actual["tick"], actual["hash"], "record + run matched")
    if os.name == "nt":
        legacy = project / "desktop.json"
        saved = json.loads(run(app, "play", "--record", legacy))
        assert set(saved) == {"ok", "ticks", "recording"} and saved["ticks"] == actual["ticks"]
        assert json.loads(run(original, "run", "--replay", legacy)) == expected
        assert json.loads(legacy.read_bytes()) == json.loads(path.read_bytes())
        print(template, "WinForms default and SDL recordings matched")
    if template == "starter":
        for fault in ("lost", "draw", "update"):
            path = project / (fault + ".json")
            failure = json.loads(run(*play, "--vsync", "false", "--record", path, code=3,
                                     env=dict(os.environ, PROBE_FAULT=fault)))
            assert failure["phase"] == "play" and failure["tick"] == 4 and failure["recordingSaved"], failure
            assert fault in failure["error"], failure
            assert json.loads(run(original, "run", "--replay", path))["tick"] == 4
        result = json.loads(run(*play, "--vsync", "false"))
        assert not result["vsync"] or any("VSync" in warning for warning in result.get("warnings", []))
    else:
        silent = json.loads(run(*play, env=dict(os.environ, SDL_AUDIO_DRIVER="missing-device")))
        assert silent["hash"] == actual["hash"]
        assert sum("Audio output unavailable" in msg for msg in silent["warnings"]) == 1, silent


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        run("publish", "src/Engine.Tool", "-c", "Release", "-o", root / "sdk")
        for name in ("starter", "relay"):
            game(root / "sdk/engine.dll", name, root / name)
