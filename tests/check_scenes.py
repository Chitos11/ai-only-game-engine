"""Exercise the documentation and the same four scenes in both CI window jobs."""
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path


def run(*args, code=0, cwd=None):
    result = subprocess.run(["dotnet", *args], cwd=cwd, capture_output=True, timeout=120)
    assert result.returncode == code, (args, result.stdout[-900:], result.stderr[-900:])
    return json.loads(result.stderr if code >= 2 else result.stdout)


def install(tool, project, window):
    run(tool, "new", "--name", "TestGame", "--out", project, "--template", "starter")
    doc = Path("docs/scenes.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### \x60([\w./]+)\x60\n\x60{3}(?:csharp|json)\n(.*?)\n\x60{3}", doc, re.M | re.S)
    assert {name for name, body in blocks} == {"Demo.cs", "data/one.json", "data/two.json", "data/list.json"}
    for name, body in blocks:
        (project / name).write_text(body + "\n", encoding="utf-8")
    music = Path("docs/music.md").read_text(encoding="utf-8")
    script, entry = re.findall(r"^```(?:python|csharp)\n(.*?)\n```", music, re.M | re.S)
    subprocess.run([sys.executable, "-c", script], cwd=project, check=True, timeout=20)
    (project / "Program.cs").write_text(entry + "\n", encoding="utf-8")
    flags = ["-p:EngineHeadless=true"]
    target = "net10.0"
    if window:
        program = project / "Program.cs"
        code = program.read_text(encoding="utf-8")
        hook = next(line for line in code.splitlines() if "Window = SdlWindow.Command" in line)
        code = code.replace(hook, "        Window = WindowScenes.Connect(" + hook.split(" = ")[1].removesuffix(",") + "),")
        code = code.replace("        void Step(", """
        var track = WindowScenes.Sounds.Start(game);
        void Step(""").replace("game.Step(input);", """
            game.Step(input);
            WindowScenes.CheckSound(game, track);
        """).replace("game = game.Restart();", "game = game.Restart(); track = WindowScenes.Sounds.Start(game);")
        code = code.replace("            Replace =", """
            DrawBetweenTicks = (frame, fraction) =>
            {
                if (game.Tick == game.SceneStartTick) throw new Exception("Stale interpolation");
                DemoFrame.Draw(game, frame);
            },
            Replace =""")
        program.write_text(code, encoding="utf-8")
        shutil.copyfile("tests/WindowScenes.cs", project / "WindowScenes.cs")
        flags = ["-p:AssemblyName=GpuProbe"]
        if os.name == "nt":
            target += "-windows"
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q", *flags], check=True)
    app = project / "bin/Release" / target / ("GpuProbe.dll" if window else "TestGame.dll")
    demo = run(app, "run", "--scene", project / "data/list.json", "--replay", project / "data/win.json")
    assert demo["scene"] == "two" and demo["state"]["score"] == 6 and demo["finished"], demo
    return app


def music_checks(app, project):
    args = ["--scene", "data/list.json", "--replay", "data/win.json"]
    assert run(app, "validate", *args, cwd=project)["ok"]
    assert run(app, "verify", "--cases", "data/rooms.json", cwd=project)["count"] == 2
    # The 220 Hz signal crosses zero thousands of times without an audible gap.
    replay = project / "continuous.json"
    replay.write_text('[{"ticks":3600,"input":{"right":false}}]', encoding="utf-8")
    continuous = run(app, "sound", "--scene", "data/list.json", "--replay", replay,
                     "--out", project / "continuous.wav", cwd=project)
    mix = continuous["mix"]
    assert continuous["musicCount"] == 1 and mix["frames"] == 3601 * 800
    assert mix["silence"] == [] and mix["silenceCount"] == mix["silentFrames"] == 0
    data = app.parent / "data"
    manifest = data / "sounds.json"
    original = manifest.read_bytes()
    digests = {}
    try:
        for kind in ("wav", "ogg"):
            if kind == "ogg":
                shutil.copyfile("tests/audio/probe-44100.ogg", data / "probe.ogg")
                doc = json.loads(original)
                doc["music"]["one"].update(file="probe.ogg", loopStart=137)
                manifest.write_text(json.dumps(doc), encoding="utf-8")
            first, second = [project / (kind + suffix + ".wav") for suffix in ("", "-again")]
            result = run(app, "sound", *args, "--out", first, cwd=project)
            assert result["music"] == [dict(tick=0, name="one"), dict(tick=3, name="two")], result
            assert result["sounds"] == [dict(tick=3, name="door")], result
            assert result["mix"]["frames"] == 5600 and result["mix"]["clippedSamples"] == 0, result
            assert run(app, "sound", *args, "--out", second, cwd=project) == result
            raw = first.read_bytes()
            assert raw[:4] == b"RIFF" and raw == second.read_bytes()
            digests[kind] = hashlib.sha256(raw).hexdigest()
            print("Music WAV from", kind, "sha256=" + digests[kind], flush=True)
    finally:
        manifest.write_bytes(original)
    return digests


def check(tool, project, window=False):
    app = install(tool, project, window)
    audio = music_checks(app, project)
    names = ["title", "one", "two", "result"]
    files = {name: name + ".json" for name in names}
    manifest = dict(format=1, start="title", scenes=files)
    scene = project / "list.json"

    def write(name, value):
        (project / name).write_text(json.dumps(value), encoding="utf-8")

    write("list.json", manifest)
    for i, name in enumerate(names):
        components = {"starter.position": {"x": 3 * i}}
        if i < 3:
            components["starter.door"] = {"target": names[i+1]}
        write(files[name], dict(format=1, resources={"starter.rules": {"goal": 3*i + 3}},
                                entities=[dict(id=name, components=components)]))

    def call(command, *args, code=0):
        return run(app, command, "--scene", scene, *args, code=code)

    summary = call("validate")
    assert set(summary["scenes"]) == set(names) and summary["unreachable"] == [], summary
    assert call("scene", "--start-scene", "one", "--entity", "one")["scene"] == "one"
    # Lists support watching now. A malformed watch value must still fail before opening the window.
    assert "--watch" in call("play", "--renderer", "sdl", "--watch", "invalid", code=2)["error"]
    if window:
        watched = project / "watched.json"
        result = call("play", "--watch", "true", "--start-scene", "one", "--record", watched)
        assert result["driver"] and json.loads(watched.read_bytes())["startScene"] == "one"
        assert call("snapshot", "--replay", watched)["hash"] == result["hash"]
    hashes = []
    for index in (0, 1):
        start = names[index]
        option = ["--start-scene", start] if index else []
        ticks = (4-index)*3
        tape = project / (start + "-round.json")
        if window:
            saved = call("play", "--record", tape, *option)
            assert saved["driver"] and not saved.get("warnings"), saved
            assert json.loads(tape.read_bytes())["startScene"] == start
            option = []  # Pick up the recorded override.
        else:
            write(tape.name, [dict(ticks=ticks, input={"right": True})])
        playback = ["--replay", tape, *option]
        trace = project / (start + ".jsonl")
        assert call("trace", "--out", trace, *playback)["scene"] == "result"
        rows = [json.loads(line) for line in trace.read_bytes().splitlines()][1:-1]
        assert [r["scene"] for r in rows] == [names[min(3, index+t//3)] for t in range(ticks+1)]
        hashes.append([r["hash"] for r in rows])
        result = call("run", *playback)
        assert result["scene"] == "result" and result["state"]["score"] == ticks
        if window:
            assert saved["state"] == result["state"] and saved["hash"] == rows[-1]["hash"]
            assert "start" in call("run", *playback, "--start-scene", "two", code=2)["error"].lower()
        for query in ("frame", "inspect", "snapshot"):
            assert call(query, "--ticks", "3", *playback)["scene"] == names[index+1]
        assert call("diff", "--before", trace, *playback)["comparedTicks"] == ticks + 1
        write("checks.json", [dict(tick=r["tick"], scene=r["scene"]) for r in rows])
        assert call("verify", "--checks", project / "checks.json", *playback)["ok"]
        write("checks.json", [dict(tick=3, scene="title")])
        assert call("verify", "--checks", project / "checks.json", *playback, code=1)["tick"] == 3
        if window:
            # Even a scene not reached from the recorded override is part of the fingerprint.
            original = project / files["title"]
            data = json.loads(original.read_bytes())
            original.write_text(json.dumps(data, indent=3), encoding="utf-8")
            original.rename(project / "renamed.json")
            files["title"] = "renamed.json"
            write("list.json", manifest)
            assert call("run", *playback) == result
            data["resources"]["starter.rules"]["goal"] += 1
            write(files["title"], data)
            assert "title" in call("run", *playback, code=2)["error"]
            data["resources"]["starter.rules"]["goal"] -= 1
            write(files["title"], data)
            (project / "renamed.json").rename(original)
            files["title"] = original.name
            write("list.json", manifest)
    write("steps.json", [dict(ticks=2, input={"right": True})])
    diff = call("diff", "--before", project / "title.jsonl", "--replay", project / "steps.json", code=1)
    assert diff["tick"] == 3 and diff["differences"][0]["kind"] == "scene", diff
    first = json.loads((project / files["title"]).read_bytes())
    door = first["entities"][0]["components"]["starter.door"]
    door["target"] = "two"
    write(files["title"], first)
    # A changed component at tick 0 must not hide the later scene divergence.
    write("all.json", [dict(ticks=12, input={"right": True})])
    changed = call("diff", "--before", project / "title.jsonl", "--replay", project / "all.json", code=1)
    assert changed["tick"] == 0 and changed["firstSceneTick"] == 3, changed
    assert call("scene")["unreachable"] == ["one"]
    door["target"] = "missing"
    write(files["title"], first)
    error = call("validate", code=2)["errors"][0]
    assert error["scene"] == "title" and error["path"].endswith(".target") and "one" in error["allowed"]
    door["target"] = "title"
    write(files["title"], first)
    assert len(call("validate")["unreachable"]) == 3
    for bad in ("absent.json", "../one.json", "One.json"):
        write("list.json", dict(manifest, scenes=dict(files, one=bad)))
        issue = call("validate", code=2)["errors"][0]
        assert issue["scene"] == "one" and "one" in issue["path"], issue
    write("list.json", dict(manifest, start="missing"))
    assert call("validate", code=2)["errors"][0]["path"] == "$.start"
    scene.write_text('{"format":1,"start":"one","scenes":{"one":"one.json","one":"two.json"}}', encoding="utf-8")
    assert "one" in call("validate", code=2)["errors"][0]["path"]
    print("Four scenes, replay and validation passed", "with SDL pixels, music transitions, restart and sound requests" if window else "headless")
    return {"hashes": hashes, "audio": audio}
