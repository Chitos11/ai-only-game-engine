"""Build disposable games with a deterministic clock. Only the probe injects SDL events."""
from contextlib import ExitStack
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from window_signals import signals


def run(*args, code=0, env=None):
    result = subprocess.run(["dotnet", *args], capture_output=True, encoding="utf-8",
                            errors="replace", timeout=180, env=env)
    if result.returncode != code:
        raise RuntimeError(f"{args} exited {result.returncode}\n{result.stdout[-1800:]}\n{result.stderr[-1500:]}")
    return result.stderr if code else result.stdout


def default_city_save(player, slot, cleanup):
    if os.name == "nt":
        if os.environ.get("GITHUB_ACTIONS") != "true" or os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted":
            print("SUNPOST Windows default save check skipped outside GitHub-hosted Actions")
            return None
        # Use the same Windows known folder as GameStorage. XDG_DATA_HOME has no effect here.
        player = Path(subprocess.check_output(
            ["pwsh", "-NoProfile", "-Command", "[Environment]::GetFolderPath('LocalApplicationData')"],
            encoding="utf-8", timeout=30).strip())
        if not player.is_absolute() or not player.is_dir():
            raise RuntimeError("Missing LocalApplicationData")

    save = player / slot
    engine = save.parent.parent
    if not engine.is_dir():
        engine.mkdir(parents=True)
        cleanup.callback(engine.rmdir)
    save.parent.mkdir()  # Refuse even an empty pre-existing SUNPOST directory.
    cleanup.callback(save.parent.rmdir)
    return save


def city_test(app, project):
    slot = Path("AIOnlyGameEngine/Sunpost/journey-v2.json")
    player = project / "player"

    def steps(label, root, *args, load_only=False):
        trace = project / (label + ".log")
        env = dict(os.environ, PROBE_CITY="1", PROBE_LOG=str(trace), XDG_DATA_HOME=str(player))
        if root is None:
            env.pop("ENGINE_SAVE_DIR", None)
            if not load_only:
                env.pop("HOME", None)
                env.pop("XDG_DATA_HOME", None)
        else:
            env["ENGINE_SAVE_DIR"] = str(root)
        if load_only:
            env["PROBE_LOAD_EXISTING"] = "1"
        else:
            env.pop("PROBE_LOAD_EXISTING", None)
        run(app, "play", *args, env=env)
        rows = trace.read_text(encoding="utf-8").splitlines()
        assert len(rows) == 80 and rows[18].startswith("18 ") and "True" in rows[20] and "False" in rows[21], rows
        return rows

    with ExitStack() as cleanup:
        original = default_city_save(player, slot, cleanup)
        scratch = project / "sdl-slot"
        scratch.mkdir()
        sdl = steps("sdl", scratch)
        assert "저장 완료" in sdl[65] and "불러오기 완료" in sdl[70] and "True" in sdl[70]
        assert sdl[65].split()[:2] == sdl[70].split()[:2] and "False" in sdl[72]
        assert "꺼짐" in sdl[22] and "켜짐" in sdl[75]
        if original is not None:
            # Valid JSON, with trailing whitespace so a repeat F5 of the same game changes the hash.
            with original.open("xb") as file:
                cleanup.callback(original.unlink, missing_ok=True)
                file.write((scratch / slot).read_bytes() + b"\n")
            digest = hashlib.sha256(original.read_bytes()).digest()

        def checked(label, *args, **kwargs):
            rows = steps(label, *args, **kwargs)
            if original is not None:
                assert hashlib.sha256(original.read_bytes()).digest() == digest, f"{label}: default save changed"
            return rows

        with tempfile.TemporaryDirectory(prefix="desktop-check-") as folder:
            assert checked("isolated", folder, "--renderer", "sdl") == sdl and (Path(folder) / slot).is_file()
        for label, root in (("missing", project / "missing"), ("relative", ".")):
            unavailable = checked(label, root)
            assert "확인" in unavailable[65] and "확인" in unavailable[70]
            assert not (project / "missing").exists()
        if os.name == "nt":
            isolated = project / "desktop-slot"
            isolated.mkdir()
            assert checked("desktop", isolated, "--renderer", "winforms") == sdl, "WinForms and SDL diverged"
        else:
            unavailable = checked("homeless", None)
            assert "확인" in unavailable[65] and "확인" in unavailable[70]
        if original is not None:
            resumed = checked("existing", None, load_only=True)
            assert resumed[70] == sdl[70]
            print("SUNPOST default save hash preserved and existing game loaded without ENGINE_SAVE_DIR")
    print("SUNPOST clicks, pause, mute, save, resume and unavailable storage passed")


def check_watch(app, original, project):
    level = (project / "data/level.json").read_text(encoding="utf-8")
    for case in ("edit", "internal", "close", "asset"):
        replay_app = app if case == "asset" else original
        scene, record = project / f"{case}-level.json", project / f"{case}-record.json"
        scene.write_text(level, encoding="utf-8")
        env = dict(os.environ, PROBE_WATCH=str(scene))
        if case == "close":
            env["PROBE_CLOSE"] = "1"
        if case == "asset":
            env["PROBE_ASSET"] = "1"
        args = ["dotnet", app, "play", "--scene", scene, "--watch", "true"]
        if case == "asset":
            args.extend(["--renderer", "sdl"])
        if case != "internal":
            args.extend(["--record", record])
        p = subprocess.run(args, encoding="utf-8", env=env, capture_output=True, timeout=60)
        assert p.returncode == 0 and len(p.stdout.splitlines()) == 1, (p.stdout, p.stderr)
        end = json.loads(p.stdout)
        if case == "close":
            assert not p.stderr and end["tick"] == 36000 and end["state"]["goal"] == 120, end
            scene.write_text(level, encoding="utf-8")
        else:
            if case == "asset":
                bad, ok = map(json.loads, p.stderr.splitlines())
                error, = bad["errors"]
                assert error["kind"] == "region" and error["entity"] == "player" and "hero/idle" in error["allowed"]
                assert error["path"] == "$.entities[0].components['starter.icon'].region", bad
                assert "hero/idle" in scene.read_text(encoding="utf-8")
            else:
                ok, bad = map(json.loads, p.stderr.splitlines())
                assert scene.read_text() == "{"
                scene.write_text(level.replace('"goal": 120', '"goal": 240'), encoding="utf-8")
            assert ok["ok"] and ok["tick"] == 60 and not ok["finished"] and ok["hash"] == end["hash"]
            assert not bad["ok"] and bad["errors"]
            assert end["state"]["goal"] == 240 and end["state"]["x"] == 60
            assert json.loads(run(replay_app, "validate", "--scene", scene))["sceneHash"] == ok["sceneHash"]
        if case == "internal":
            assert "recording" not in end
            continue
        args = ["--replay", record, "--scene", scene]
        assert json.loads(run(replay_app, "run", *args))["state"] == end["state"]
        assert json.loads(run(replay_app, "snapshot", *args))["hash"] == end["hash"]
    print("watch SDL pixels, asset rejection and repair, result lines, internal inputs, replay and close during 36000 ticks passed")


def check_live_images(app, project):
    import struct
    import zlib

    def solid(width, height, color):
        def chunk(tag, data):
            return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
        row = b"\0" + bytes(color) * width
        return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(row * height, 1)) + chunk(b"IEND", b""))

    data = project / "live"
    data.mkdir()
    shutil.copyfile(project / "data/level.json", data / "level.json")
    green, blue = (0, 255, 0, 255), (0, 0, 255, 255)
    large = solid(1024, 1024, green)
    (data / "hero.png").write_bytes(large)
    (data / "blue.png").write_bytes(solid(1024, 1024, blue))
    (data / "small.png").write_bytes(solid(4, 1, blue))
    (data / "green.png").write_bytes(solid(4, 1, green))
    regions = {name: dict(x=0, y=0, width=1, height=1) for name in ("idle", "0", "1", "2", "3")}
    hero = dict(file="hero.png", regions=regions, clips=dict(walk=dict(fps=3, loop=True, frames=["idle"])))
    sheets = dict(hero=hero)
    for i in range(49):
        name = f"page{i}.png"
        (data / name).write_bytes(large)
        sheets[f"page{i}"] = dict(file=name)
    for name, images in (("images", sheets), ("removed", dict(hero=hero)), ("added", dict(hero=hero, add=dict(file="small.png"))),
                         ("collision", dict(hero=hero, custom=dict(file="small.png"))),
                         ("no-clip", dict(hero=dict(hero, clips={})))):
        (data / (name + ".json")).write_text(json.dumps(dict(format=1, images=images)), encoding="utf-8")
    tape = project / "colors.json"
    p = subprocess.run(["dotnet", app, "play", "--data", data, "--watch", "true", "--record", tape],
                       env=dict(os.environ, PROBE_WATCH=str(data / "level.json"), PROBE_ART=str(data)),
                       capture_output=True, encoding="utf-8", timeout=100)
    assert p.returncode == 0, (p.stdout[-900:], p.stderr[-2000:])
    result = json.loads(p.stdout)
    events = [json.loads(line) for line in p.stderr.splitlines()]
    assert [e["ok"] for e in events] == [True, False, False, False, False, True, True, True] + [True]*100
    assert events[0]["changedFiles"] == ["hero.png"]
    assert events[5]["changedCount"] == 51 and len(events[5]["changedFiles"]) == 20
    assert [e["file"] for e in events if not e["ok"]] == ["hero.png"] + ["images.json"] * 3
    assert all(e["path"] for e in events if not e["ok"])
    assert "already registered" in events[4]["error"]
    assert all(not e["replayed"] and e.get("hash", result["hash"]) == result["hash"] for e in events)
    assert result["ticks"] == result["tick"] == 20 and any("restored" in msg for msg in result["warnings"])
    assert json.loads(run(app, "snapshot", "--data", data, "--replay", tape))["hash"] == result["hash"]
    if os.name == "nt":
        capture = project / "source.png"
        run(app, "capture", "--renderer", "winforms", "--data", data, "--ticks", "20", "--out", capture)
        check = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Drawing
        $image = [System.Drawing.Bitmap]::new($env:SPRITE_CAPTURE)
        try {
            if ($image.GetPixel(148,16).ToArgb() -ne [System.Drawing.Color]::Blue.ToArgb()) { throw "Expected source PNG" }
        } finally { $image.Dispose() }
        """
        subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", check],
                       env=dict(os.environ, SPRITE_CAPTURE=str(capture)), check=True)
        legacy = project / "source-record.json"
        saved = json.loads(run(app, "play", "--renderer", "winforms", "--data", data, "--record", legacy))
        assert saved["ticks"] == json.loads(run(app, "run", "--data", data, "--replay", legacy))["tick"] == 120
        print("WinForms source play and capture passed")
    print("SDL image pixels, failed edits, recovery, device loss and replay passed")
    print((data / "measure.txt").read_text(encoding="utf-8"))
    check_image_input(app, data)


def check_image_input(app, data):
    baseline = None
    for mode in ("control", "apply", "reject", "pad"):
        shutil.copyfile(data / "small.png", data / "hero.png")
        tape = data / f"{mode}.json"
        p = subprocess.run(["dotnet", app, "play", "--data", data, "--watch", "true", "--record", tape],
                           env=dict(os.environ, PROBE_WATCH=str(data / "level.json"), PROBE_ART=str(data), PROBE_TAP=mode),
                           capture_output=True, encoding="utf-8", timeout=30)
        assert p.returncode == 0, (mode, p.stdout[-900:], p.stderr[-1500:])
        result = json.loads(p.stdout)
        events = [json.loads(line) for line in p.stderr.splitlines()]
        assert [e["ok"] for e in events] == ([] if mode == "control" else [mode != "reject"])
        assert all(not e["replayed"] for e in events)
        assert result["tick"] == result["ticks"] == 2
        observed = result["hash"], tape.read_bytes()
        if mode == "control":
            baseline = observed
        assert observed == baseline, mode
    print("SDL clicks, key and pad taps after image edits passed with identical state and recording")


def game(tool, template, project):
    module = template == "action2d"
    run(tool, "new", "--name", "TestGame", "--template", "sunpost" if module else template, "--out", project,
        *(["--modules", "action2d"] if module else []))
    config = project.parent / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")
    run("build", project, "-c", "Release", "--configfile", config)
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
    legacy_mode = "auto" if template == "skyway" else "winforms"
    if os.name == "nt":
        assert legacy_mode in help_data["renderers"]
        error = json.loads(run(original, "play", "--renderer", legacy_mode, "--vsync", "false", code=2))
        assert "--renderer sdl" in error["error"], error
        env = dict(os.environ, SDL_VIDEO_DRIVER="dummy")
        error = json.loads(run(original, "play", code=2, env=env))
        assert "--renderer " + legacy_mode in error["error"], error
        args = ["--replay", project / "data/win.json", "--ticks", "15"]
        default = project / "capture.png"
        portable = project / "render.png"
        capture = json.loads(run(original, "capture", *args, "--out", default))
        render = json.loads(run(original, "render", *args, "--out", portable))
        assert default.read_bytes() == portable.read_bytes() and default.stat().st_size
        assert capture["ok"] and capture["driver"] and capture["device"] and "renderer" not in capture
        # Windows can expand the short name of the temporary directory in GetFullPath.
        for response, target in ((capture, default), (render, portable)):
            image = Path(response.pop("image"))
            assert image.is_absolute() and image.samefile(target)
        assert capture == render, (capture, render)
    else:
        for driver in ("", "offscreen", "dummy"):
            env = dict(os.environ, DISPLAY="", WAYLAND_DISPLAY="", SDL_VIDEO_DRIVER=driver)
            path = project / "invisible.json"
            error = json.loads(run(original, "play", "--record", path, code=2, env=env))
            assert "render" in error["error"] and not path.exists(), error

    if template == "starter":
        signals(original, project)
    # Keep the generated entry point, controls, drawing, data and record path. Wrap only the opener.
    program = project / "Program.cs"
    source = program.read_text(encoding="utf-8")
    hook = next(line for line in source.splitlines() if "Window = SdlWindow.Command" in line)
    value = hook.split(" = ")[1].removesuffix(",")
    if template in ("starter", "relay"):
        value = value.removesuffix(")") + ", registerImages: WindowDriver.Register)"
    source = source.replace(hook, "        Window = WindowDriver.Connect(" + value + "),")
    if template in ("sunpost", "action2d"):
        # Observe the actual save and resume path without rewriting it.
        source = source.replace("return new(() => game, Step, Restart,", """
        void Observe(ControlState actions, Input input)
        {
            Step(actions, input);
            if (actions.Pressed("load") && paused) CheckPosition();
            if (Environment.GetEnvironmentVariable("PROBE_LOG") is string path)
                File.AppendAllText(path, $"{game.Tick} {game.StateHash()} {paused} {Note()}\\n");
        }
        void CheckPosition()
        {
            if (motion.Sample(game, .5) != (game.Player.Center, game.Camera.Center))
                throw new Exception("Stale position after restart or load");
        }
        return new(() => game, Observe, () => { Restart(); CheckPosition(); },""")
        source = source.replace("Click = position => clicked = CityFrame.Pause.Contains(position),", """
            Click = position =>
            {
                if (Environment.GetEnvironmentVariable("PROBE_CITY") == null)
                    throw new Exception("Click survived focus loss, restart or a margin click");
                clicked = CityFrame.Pause.Contains(position);
            },""")
    source = source.replace("=> new GameCli<", "=> WindowDriver.Finish(new GameCli<").replace(
        "}.RunApp(args);", "}.RunApp(args));")
    program.write_text(source, encoding="utf-8")
    desktop = project / "Program.Windows.cs"
    body = desktop.read_text(encoding="utf-8")
    assert body.count("window.Run();") == 1
    desktop.write_text(body.replace("window.Run();", "window.Shown += (_, _) => WindowDriver.Desktop(window);\n        window.Run();"),
                       encoding="utf-8")
    if template == "starter":
        # The existing restart and device-loss sequences must retain the original manifest and pixels.
        shutil.copyfile("tests/WindowWatch.cs", project / "WindowWatch.cs")
        shutil.copyfile("tests/WindowImages.cs", project / "WindowImages.cs")
        code = program.read_text(encoding="utf-8")
        code = code.replace("Controls, CreateSession,", "Controls, (g, t, p) => WindowDriver.Observe(CreateSession(g, t, p)),")
        code = code.replace("        void Step(", """
        if (Environment.GetEnvironmentVariable("PROBE_CLOSE") != null)
            for (int i = 0; i < 36000; i++) { var input = new Input(i == 0); tape!.Append(input); game.Step(input); }
        void Step(""")
        program.write_text(code, encoding="utf-8")
        simulation = project / "Demo.cs"
        source = simulation.read_text(encoding="utf-8")
        source = source.replace("internal sealed class Demo",
                                'internal sealed record Icon([property: AssetReference("region")] string? Region);\n'
                                'internal sealed class Demo').replace("registry.Register<Position>",
                                'registry.Register<Icon>("starter.icon");\n        registry.Register<Position>')
        simulation.write_text(source.replace("if (input.Right)", """
        if (Tick == 300 && Goal == 240 && Environment.GetEnvironmentVariable("PROBE_CLOSE") != null)
        {
            var quit = new SDL3.SDL.Event { Type = (uint)SDL3.SDL.EventType.Quit };
            SDL3.SDL.PushEvent(ref quit);
        }
        if (input.Right)"""), encoding="utf-8")
        from check_images import CLIP_DRAW, add_clip, add_strip
        _, hero = add_strip(project)
        add_clip(project / "data/images.json", hero)
        demo = project / "DemoFrame.cs"
        source = demo.read_text(encoding="utf-8")
        assert source.count("frame.Text(") == 1
        demo.write_text(source.replace("frame.Text(", CLIP_DRAW + """
        var sprite = game.Tick == 4 && Environment.GetEnvironmentVariable("PROBE_FAULT") == "image"
            ? "hero/missing-image" : "hero/idle";
        frame.SpriteRegion(sprite, new(8, 8, 16, 8));
        frame.Text("""), encoding="utf-8")
        for name, marker, fault in (("Demo.cs", "if (input.Right)", "update"),
                                    ("DemoFrame.cs", "frame.Begin(", "draw")):
            file = project / name
            body = file.read_text(encoding="utf-8")
            assert body.count(marker) == 1
            condition = "Tick == 3" if fault == "update" else "game.Tick == 4"
            inject = (f'if ({condition} && Environment.GetEnvironmentVariable("PROBE_FAULT") == "{fault}") '
                      f'throw new InvalidOperationException("{fault}");\n        ')
            file.write_text(body.replace(marker, inject + marker), encoding="utf-8")
    elif template == "relay":
        shutil.copyfile("tests/WindowRelay.cs", project / "WindowRelay.cs")
    shutil.copyfile("tests/WindowDriver.cs", project / "WindowDriver.cs")
    if template == "starter":
        driver = project / "WindowDriver.cs"
        source = driver.read_text(encoding="utf-8")
        driver.write_text(source.replace("            return host;", """
            if (Environment.GetEnvironmentVariable("PROBE_WATCH") is string file)
                Watch((SdlWindow<Starter.Demo, Starter.Input>)(object)host, file, Key);
            return host;"""), encoding="utf-8")
        source = program.read_text(encoding="utf-8")
        program.write_text(source.replace(".RunApp(args)", """.RunApp(args, error:
        Environment.GetEnvironmentVariable("PROBE_WATCH") == null ? null : new WindowDriver.Output(Console.Error))"""),
                           encoding="utf-8")
    run("build", project, "-c", "Release", "-p:AssemblyName=GpuProbe")
    if os.name != "nt":
        run("build", project, "-c", "Release", "-p:AssemblyName=GpuProbe", "-p:EngineHeadless=false")
    app = output / "GpuProbe.dll"
    play = [app, "play"]
    startup = json.loads(run(app))
    assert startup["driver"] and startup["device"], startup
    path = project / "round.json"
    actual = json.loads(run(*play, "--record", path))
    explicit = project / "explicit.json"
    selected = json.loads(run(*play, "--renderer", "sdl", "--record", explicit))
    assert explicit.read_bytes() == path.read_bytes()
    assert startup["hash"] == selected["hash"] == actual["hash"]
    replay = json.loads(run(original, "run", "--replay", path))
    expected = json.loads(run(original, "run", "--replay", project / "data/win.json"))
    assert actual["finished"] and replay == expected
    assert actual["ticks"] == actual["tick"] == expected["tick"] and actual["state"] == expected["state"]
    assert actual["hash"] == json.loads(run(original, "snapshot", "--replay", path))["hash"]
    assert actual["driver"] and actual["device"] and actual["vsync"]
    assert any("restored" in msg for msg in actual["warnings"]), actual
    print(template, actual["driver"], actual["tick"], actual["hash"], "record + run matched")
    if template == "sunpost":
        city_test(app, project)
    if os.name == "nt":
        legacy = project / "desktop.json"
        saved = json.loads(run(*play, "--renderer", legacy_mode, "--record", legacy))
        fields = {"ok", "ticks", "recording"}
        if template == "skyway":
            fields.add("renderer")
            assert saved["renderer"]["backend"] in ("gpu", "cpu")
        assert set(saved) == fields and saved["ticks"] == actual["ticks"]
        assert json.loads(run(original, "run", "--replay", legacy)) == expected
        assert json.loads(legacy.read_bytes()) == json.loads(path.read_bytes())
        print(template, "default, explicit SDL and desktop recordings matched")
    if template == "starter":
        check_watch(app, original, project)
        check_live_images(app, project)
        for fault in ("lost", "draw", "update", "image"):
            path = project / (fault + ".json")
            failure = json.loads(run(*play, "--vsync", "false", "--record", path, code=3,
                                     env=dict(os.environ, PROBE_FAULT=fault)))
            assert failure["phase"] == "play" and failure["tick"] == 4 and failure["recordingSaved"], failure
            assert fault in failure["error"], failure
            if fault == "image":
                assert failure["image"] == "hero/missing-image" and "hero/idle" in failure["allowed"], failure
            assert json.loads(run(original, "run", "--replay", path))["tick"] == 4
        result = json.loads(run(*play, "--vsync", "false"))
        assert not result["vsync"] or any("VSync" in warning for warning in result.get("warnings", []))
    elif template == "relay":
        silent = json.loads(run(*play, env=dict(os.environ, SDL_AUDIO_DRIVER="missing-device")))
        assert silent["hash"] == actual["hash"]
        assert sum("Audio output unavailable" in msg for msg in silent["warnings"]) == 1, silent


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        run("publish", "src/Engine.Tool", "-c", "Release", "-o", root / "sdk")
        from check_particles import window_particles
        window_particles(root / "sdk/engine.dll", root / "sparks")
        from check_timing import window_timing
        window_timing(root / "sdk/engine.dll", root / "patrol")
        from check_ui import window_shop
        window_shop(root / "sdk/engine.dll", root / "shop")
        from check_scenes import check
        check(root / "sdk/engine.dll", root / "scenes", window=True)
        for name in ("starter", "relay", "sunpost", "skyway", "action2d"):
            game(root / "sdk/engine.dll", name, root / name)
