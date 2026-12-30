"""Play standalone projects on an SDL desktop. No test hooks in generated code."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading

from check_platform import binary, build, cli, require
from check_text_input import form
from check_ui import shop


def drive(app, steps, label, *options, failure=False):
    path = app.parent / (label + ".drive.json")
    path.write_text(json.dumps({"format": 1, "steps": steps}), encoding="utf-8")
    tape = app.parent / (label + ".record.json")
    command = ["dotnet", app, "play", "--drive", path, "--record", tape, "--vsync", "false", *options]
    result = subprocess.run(command, capture_output=True, encoding="utf-8", timeout=90)
    if failure:
        assert result.returncode != 0, result.stdout
        error = json.loads(result.stderr)
        assert "step 2" in error["error"] and "expected" in error["error"] and "actual" in error["error"], error
        return error["error"]
    assert result.returncode == 0, result.stderr
    data = json.loads(result.stdout)
    assert data["ok"] and data["device"] and data["driver"], data
    fresh = cli(app, "snapshot", "--replay", tape)
    assert data["hash"] == fresh["hash"] and data["tick"] == fresh["tick"], (data, fresh)
    print(label, data["tick"], data["hash"], flush=True)
    return data, tape


def starter(app):
    steps = [
        {"down": ["D"], "ticks": 3, "tick": 3, "expect": {"x": 3}},
        {"focus": False, "ticks": 200, "tick": 3},
        {"focus": True, "ticks": 2, "tick": 5, "expect": {"x": 3}},
        {"down": ["Pad.Right"], "sticks": {"Pad.LeftX": 0.9}, "ticks": 1, "expect": {"x": 4}},
        {"minimized": True, "ticks": 50, "tick": 6},
        {"minimized": False, "ticks": 3, "tick": 9, "expect": {"x": 4}},
        {"down": ["Right"], "ticks": 17, "tick": 26, "expect": {"x": 21}},
    ]
    results = []
    stop = threading.Event()

    def load():
        while not stop.is_set():
            sum(range(50000))

    busy = threading.Thread(target=load)
    try:
        for i in range(3):
            if i == 2:
                busy.start()
            data, _ = drive(app, steps, f"starter-{i}")
            results.append(data["hash"])
    finally:
        stop.set()
        if busy.is_alive():
            busy.join()
    assert len(set(results)) == 1
    error = drive(app, [steps[0], {"ticks": 1, "tick": 999}], "wrong-tick", failure=True)
    assert "999" in error and "focus" not in error, error
    assert "state.x" in drive(app, [steps[0], {"ticks": 1, "expect": {"x": 999}}], "wrong-state", failure=True)
    assert "missing" in drive(app, [steps[0], {"ticks": 1, "expect": {"oops": 1}}], "missing", failure=True)
    # No SDL device should be opened while validating a later step.
    for row, field in [({"down": ["NoKey"], "ticks": 1}, "down"), ({"ticks": -1}, "ticks"),
                       ({"extra": True, "ticks": 1}, "extra"), ({"ticks": 100000}, "ticks")]:
        path = app.parent / "bad.json"
        path.write_text(json.dumps({"format": 1, "steps": [steps[0], row]}), encoding="utf-8")
        result = cli(app, "play", "--drive", path, codes=(2,), env=dict(os.environ, SDL_VIDEO_DRIVER="absent"))
        assert "step 2" in result["error"] and field in result["error"], result


def point(x, y, button=None, **options):
    p = {"x": x, "y": y}
    if button:
        p["button"] = button
    return {"pointer": p, "ticks": 1, **options}


def expanded(tool, project):
    app = shop(tool, project, expand=True)
    box = cli(app, "ui", "--ticks", "8", "--name", "buy", "--size", "640x480")["elements"][0]["bounds"]
    x, y = box["x"] + box["width"] // 2, box["y"] + box["height"] // 2
    drive(app, [
        {"ticks": 8}, point(x, y, "down", resize={"width": 640, "height": 480}),
        point(x, y, "up", expect={"asking": True})
    ], "expanded")


def examples(tool, root):
    app = shop(tool, root / "shop")
    drive(app, [
        {"ticks": 8, "expect": {"coins": 8}},
        point(274, 181, "down"), point(2, 2), point(2, 2, "up", expect={"asking": False}),
        point(274, 181, "down"), point(274, 181, "up", expect={"asking": True}),
        point(284, 326, "down"), point(284, 326, "up", expect={"level": 1, "asking": False}),
        {"resize": {"width": 640, "height": 480}, "ticks": 12},
        point(274, 181, "down"), point(274, 181, "up", expect={"asking": True})
    ], "shop")
    error = drive(app, [{"ticks": 8}, {"down": ["Left"], "ticks": 1, "expect": {"coins": 1234}}],
                  "button-focus", failure=True)
    assert "focus before: accent, after: buy" in error, error
    layout = app.parent / "data" / "ui.json"
    # Keep the shop UI and bindings, but move the action buttons offscreen.
    doc = json.loads(layout.read_bytes())
    doc["root"]["children"][0]["x"] = -1000
    layout.write_text(json.dumps(doc), encoding="utf-8")
    error = drive(app, [{"ticks": 1}, {"ticks": 1, "tick": 1234}], "no-focus", failure=True)
    assert "focus before: none, after: none" in error, error
    expanded(tool, root / "expanded")
    app = shop(tool, root / "list", scrolling=True)
    drive(app, [
        {"resize": {"width": 800, "height": 450}, "ticks": 1},
        {"pointer": {"x": 400, "y": 225, "wheel": -60}, "ticks": 1},
        point(600, 372, "down"), point(600, 372, "up", expect={"last": "kit-50", "coins": 4})
    ], "wheel")
    error = drive(app, [{"ticks": 1}, {"down": ["Down"], "ticks": 1, "tick": 1000}],
                  "row-focus", failure=True)
    assert "focus before: kits/kit-01/buy, after: kits/kit-02/buy" in error, error
    app = form(tool, root / "form")
    drive(app, [
        {"resize": {"width": 800, "height": 450}, "ticks": 1},
        point(310, 165, "down"), point(310, 165, "up"),
        {"text": "한글", "ticks": 1}, {"down": ["Enter"], "ticks": 1, "expect": {"name": "한글"}}
    ], "text", "--language", "en")


def preferences(tool, project):
    cli(tool, "new", "--template", "starter", "--name", "Preferences", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/drive.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    require({name for name, _ in blocks} == {
        "Program.cs", "data/level.json", "data/particles.json", "data/input.json", "data/ui.json",
        "data/languages/ko.json", "data/languages/en.json", "preferences.json"}, "Incomplete drive guide")
    for name, body in blocks:
        target = project / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes((body + "\n").encode("utf-8"))
    build(project, "-p:EngineHeadless=true")
    app = binary(project, "Preferences", False)
    script = json.loads((project / "preferences.json").read_text(encoding="utf-8"))
    live, tape = drive(app, script["steps"], "preferences", "--language", "ko")
    assert live["tick"] == 2 and live["state"] == {"volume": 0, "alternate": True}, live
    replay = ["--replay", tape]
    for start, end, label in [("ko", "en", "Settings"), ("en", "ko", "설정")]:
        page = cli(app, "ui", "--language", start, *replay, "--name", "title")
        assert page["language"] == end and page["elements"][0]["text"] == label, page
        assert page["hash"] == live["hash"], page
    # Compare two offline renders, with the same camera position and different initial languages.
    def render(name, language, *args):
        png = project / (name + ".png")
        cli(app, "render", "--language", language, *args, "--out", png)
        return png.read_bytes()

    english = render("english", "en", "--ticks", "2")
    assert render("switched", "ko", *replay) == english != render("korean", "ko", "--ticks", "2")
    for tick in [0, 2]:
        frame = cli(app, "frame", "--ticks", str(tick), "--detail", "true")
        rect = frame["commands"][0]["bounds"]
        assert rect["x"] == 96 - 10 * tick and rect["y"] == 86, rect


def main():
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        tool = Path(sys.argv[1]).resolve()
        project = root / "starter"
        cli(tool, "new", "--template", "starter", "--name", "StarterDrive", "--out", project)
        build(project, "-p:EngineHeadless=true")
        starter(binary(project, "StarterDrive", False))
        examples(tool, root)
        preferences(tool, root / "preferences")


if __name__ == "__main__":
    main()
