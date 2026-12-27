"""Compile the shop directly from the UI guide and exercise it without sample-specific engine hooks."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from check_platform import binary, build, cli, require


def shop(tool, project, window=False):
    cli(tool, "new", "--template", "starter", "--name", "ShopDemo", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/ui.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    require({name for name, _ in blocks} == {"Program.cs", "data/level.json", "data/input.json",
                                            "data/ui.json", "data/checks.json"}, "Incomplete shop example")
    for name, body in blocks:
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    if window:
        program = project / "Program.cs"
        source = program.read_text(encoding="utf-8")
        line = next(line for line in source.splitlines() if "Window = SdlWindow.Command" in line)
        hook = line.split(" = ")[1].removesuffix(",")
        program.write_text(source.replace(hook, f"UiWindowDriver.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/UiWindowDriver.cs", project / "UiWindowDriver.cs")
    name = "GpuProbe" if window else "ShopDemo"
    build(project, "-p:EngineHeadless=true", f"-p:AssemblyName={name}")
    return binary(project, name, False)


def record_shop(target):
    with tempfile.TemporaryDirectory() as temp:
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        app = shop(sdk / "engine.dll", Path(temp) / "ShopDemo")
        return exercise(app, target)


def exercise(app, target):
    data = app.parent / "data"
    offer, sale = data / "offer.json", data / "sale.json"
    cli(app, "validate")
    for command in ("--help", "describe"):
        require("--press" in cli(app, command)["commands"]["ui"], "Missing ui help")

    def query(*args, codes=(0,)):
        return cli(app, "ui", *args, codes=codes)

    def rejected(name, reason, *args):
        failed = query("--press", name, *args, codes=(1,))
        require(failed["reason"] == reason and failed["name"] == name, failed)

    rejected("buy", "disabled")
    rejected("yes", "hidden")
    rejected("accent", "windowOnly")
    eight = ["--ticks", "8"]
    initial = query(*eight, "--name", "buy")
    buy = initial["elements"][0]
    frame = cli(app, "frame", *eight, "--name", "buy")
    require(frame["commands"][0]["bounds"] == buy["bounds"] and buy["canPress"], frame)
    at = query(*eight, "--at", "274,181", "--limit", "1")
    require(at["elements"] == [buy] and at["remaining"] and at["next"], at)
    require(query(*eight, "--at", "274,181", "--from", "1")["matched"] == at["matched"], at)
    first = query(*eight, "--press", "buy", "--record", offer)
    require(first["beforeHash"] == initial["hash"] and first["input"]["button"] == "buy", first)
    prefix = ["--replay", offer]
    rejected("buy", "blocked", *prefix)
    second = query(*prefix, "--press", "yes", "--record", sale)
    require(second["beforeHash"] == first["hash"] and second["tick"] == 10 and
            {change["field"] for change in second["changed"]} == {"coins", "level", "asking"}, second)
    replay = ["--replay", sale]
    run = cli(app, "run", *replay)
    verify = cli(app, "verify", *replay, "--checks", data / "checks.json")
    require(run["hash"] == verify["hash"] == second["hash"], run)
    png = data / "offer.png"
    cli(app, "render", *prefix, "--out", png,
        env=None if os.name == "nt" else dict(os.environ, SDL_VIDEO_DRIVER="offscreen"))
    require(png.read_bytes().startswith(b"\x89PNG"), "Missing rendered offer")

    layouts = []
    for size in ("1920x1080", "1280x720", "1080x1920", "800x450"):
        for args, expected in ((eight, initial["hash"]), (prefix, first["hash"])):
            page = query(*args, "--size", size)
            require(page["hash"] == expected, page)
            buttons = {}
            for item in page["elements"]:
                if item["kind"] != "button" or not item["visible"]:
                    continue
                box = item["bounds"]
                x, y = box["x"], box["y"]
                r, b = x + box["width"], y + box["height"]
                require(0 <= x < r <= page["width"] and 0 <= y < b <= page["height"], item)
                for x0, y0, r0, b0 in buttons.values():
                    require(x >= r0 or x0 >= r or y >= b0 or y0 >= b, buttons)
                buttons[item["name"]] = (x, y, r, b)
            require(len(buttons) == (2 if args == eight else 4), buttons)
            layouts.append(json.dumps([size, page["tick"], buttons], sort_keys=True))
    target.with_name("shop-layout.jsonl").write_bytes(("\n".join(layouts) + "\n").encode("utf-8"))

    layout = data / "ui.json"
    original = layout.read_bytes()
    doc = json.loads(original)
    actions = doc["root"]["children"][0]["children"][2]["children"]
    actions[1]["x"] = -252
    layout.write_text(json.dumps(doc), encoding="utf-8")
    rejected("buy", "covered", *eight)
    actions[0]["x"] = -1000
    layout.write_text(json.dumps(doc), encoding="utf-8")
    rejected("buy", "offscreen", *eight)
    require(cli(app, "run", *replay)["hash"] == second["hash"], "Replay depended on layout")
    actions[0]["name"] = "bux"
    layout.write_text(json.dumps(doc), encoding="utf-8")
    require("bux" in cli(app, "validate", codes=(2,))["error"], "Missing binding suggestion")
    actions[0]["height"] = -5
    actions[1]["name"] = "bux"
    layout.write_text(json.dumps(doc), encoding="utf-8")
    errors = cli(app, "validate", codes=(2,))["errors"]
    require(len(errors) >= 3 and all(e["path"].startswith("$.root.") for e in errors), errors)
    layout.write_bytes(original)
    print("Shop passed commands, replays and four layouts")
    return cli(app, "trace", *replay, "--out", target)


def window_shop(tool, project):
    app = shop(tool, project, window=True)
    tape = project / "live.json"
    result = cli(app, "play", "--record", tape)
    inputs = json.loads(tape.read_bytes())["inputs"]
    presses = [s["input"]["button"] for s in inputs for _ in range(s["ticks"])]
    expected = {11: "buy", 12: "yes", 19: "buy", 21: "no"}
    require(presses == [expected.get(tick) for tick in range(1, 22)], inputs)
    require(result["tick"] == 21 and result["state"]["level"] == 1 and not result["state"]["asking"], result)
    replay = ["--replay", tape]
    require(cli(app, "run", *replay)["hash"] == result["hash"], "Live input diverged")
    layout = app.parent / "data/ui.json"
    doc = json.loads(layout.read_bytes())
    doc["root"]["children"][0]["children"][2]["children"].reverse()
    layout.write_text(json.dumps(doc), encoding="utf-8")
    moved = cli(app, "ui", "--name", "buy", *replay)
    require(moved["elements"][0]["bounds"]["x"] == 408, moved)
    require(moved["hash"] == cli(app, "run", *replay)["hash"] == result["hash"], moved)
    print("SDL shop presses matched replay before and after moving buy", result["hash"])
