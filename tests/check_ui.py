"""Compile the shop directly from the UI guide and exercise it without sample-specific engine hooks."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from check_platform import binary, build, cli, require
from check_languages import exercise_languages, window_languages
from check_text_input import exercise_inputs, window_inputs


def shop(tool, project, window=False, expand=False, scrolling=False):
    cli(tool, "new", "--template", "starter", "--name", "ShopDemo", "--out", project)
    (project / "Program.Windows.cs").unlink()
    base, lists = Path("docs/ui.md").read_text(encoding="utf-8").split("## Build a shop with a scrolling list")
    doc = lists.split("## Measure text and fix overflow")[0] if scrolling else base
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    require({name for name, _ in blocks} == {"Program.cs", "data/level.json", "data/input.json",
                                            "data/ui.json", "data/checks.json"}, "Incomplete shop example")
    for name, body in blocks:
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    program = project / "Program.cs"
    source = program.read_text(encoding="utf-8")
    if expand:
        section = doc.split("## Expand the shop to the window")[1]
        option, method, checks = re.findall(r"```(?:csharp|json)\n(.*?)\n```", section, re.S)
        line = next(line for line in source.splitlines() if "DefaultScene =" in line)
        old = next(line for line in source.splitlines() if "static void Background" in line)
        source = source.replace(line, option + "\n" + line).replace(old, method)
        program.write_text(source, encoding="utf-8")
        (project / "portrait.json").write_text(checks, encoding="utf-8")
    if window:
        line = next(line for line in source.splitlines() if "Window = SdlWindow.Command" in line)
        hook = line.split(" = ")[1].removesuffix(",")
        driver = "ListWindowDriver" if scrolling else "CanvasWindowDriver" if expand else "UiWindowDriver"
        if expand:
            source = source.replace("tape?.Append(input);", "input = CanvasWindowDriver.Resolve(game, input); tape?.Append(input);")
            source = source.replace("WindowButton = name",
                                    "DrawBetweenTicks = (frame, _) => Background(game, frame), WindowButton = name")
        program.write_text(source.replace(hook, f"{driver}.Connect({hook})"), encoding="utf-8")
        shutil.copyfile(f"tests/{driver}.cs", project / f"{driver}.cs")
    name = "GpuProbe" if window else "ShopDemo"
    build(project, "-p:EngineHeadless=true", f"-p:AssemblyName={name}")
    return binary(project, name, False)


def record_shop(target):
    with tempfile.TemporaryDirectory() as temp:
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        app = shop(sdk / "engine.dll", Path(temp) / "ShopDemo")
        result = exercise(app, target)
        expanded = shop(sdk / "engine.dll", Path(temp) / "Expanded", expand=True)
        exercise_expansion(expanded, Path(temp) / "Expanded")
        exercise_list(sdk / "engine.dll", Path(temp) / "Scrolling")
        exercise_text(sdk / "engine.dll", Path(temp) / "Labels")
        exercise_languages(sdk / "engine.dll", Path(temp) / "Market")
        exercise_inputs(sdk / "engine.dll", Path(temp) / "form")
        return result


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
    window_expansion(tool, project.with_name("expanded-window"))
    window_list(tool, project.with_name("scrolling-window"))
    window_text(tool, project.with_name("labels-window"))
    window_languages(tool, project.with_name("market-window"))
    window_inputs(tool, project.with_name("form-window"))


def dimensions(result, width, height, cw, ch):
    require(result["window"] == {"width": width, "height": height}, result)
    require(result["canvas"] == {"width": cw, "height": ch}, result)


def covered(pixels, w, h):
    background = bytes((12, 20, 34, 255))
    # The vector shader blends the outermost samples with the clear color.
    clear = bytes((6, 10, 20, 255))
    for row in (pixels[:4*w], pixels[-4*w:]):
        require(clear not in row, "Empty row")
    require(pixels[4*w+4:8*w-4] == background * (w-2), "Background misses top")
    require(pixels[-8*w+4:-4*w-4] == background * (w-2), "Background misses bottom")
    for y in range(1, h-1):
        left, right = 4*y*w, 4*(y+1)*w
        require(clear not in (pixels[left:left+4], pixels[right-4:right]) and
                pixels[left+4:left+8] == background == pixels[right-8:right-4], f"Empty edge at {y}")


def exercise_expansion(app, project):
    from check_render import decode, ENV
    checks = project / "portrait.json"
    eight = ["--ticks", "8"]
    baseline = cli(app, "ui", *eight)
    dimensions(baseline, 800, 450, 800, 450)
    tape = project / "offer.json"
    offer = cli(app, "ui", *eight, "--press", "buy", "--record", tape, "--size", "1080x1920")
    require(offer["hash"] == cli(app, "run", "--replay", tape)["hash"], offer)
    for w, h, cw, ch in [(1920, 1080, 800, 450), (2560, 1080, 1067, 450), (1080, 1920, 800, 1422),
                         (800, 450, 800, 450), (1024, 768, 800, 600)]:
        size = ["--size", f"{w}x{h}"]
        for args, expected, count in [(eight, baseline["hash"], 2), (["--replay", tape], offer["hash"], 4)]:
            page = cli(app, "ui", *size, *args)
            dimensions(page, w, h, cw, ch)
            require(page["hash"] == expected and (page["width"], page["height"]) == (cw, ch), page)
            boxes = []
            for item in page["elements"]:
                if item["kind"] != "button" or not item["visible"]:
                    continue
                box = item["bounds"]
                x, y = box["x"], box["y"]
                r, b = x + box["width"], y + box["height"]
                require(0 <= x < r <= cw and 0 <= y < b <= ch, item)
                for x0, y0, r0, b0 in boxes:
                    require(x >= r0 or x0 >= r or y >= b0 or y0 >= b, boxes)
                boxes.append((x, y, r, b))
                if item["name"] == "buy" and args == eight:
                    buy = box
            require(len(boxes) == count, boxes)
        frame = cli(app, "frame", *size, *eight, "--name", "buy")
        dimensions(frame, w, h, cw, ch)
        require(frame["commands"][0]["bounds"] == buy and frame["hashChecked"], frame)
        png = project / f"shop-{w}x{h}.png"
        image = cli(app, "render", *size, *eight, "--out", png, env=ENV)
        dimensions(image, w, h, cw, ch)
        rgba = decode(png, w, h)
        covered(rgba, w, h)
        # The two-unit gold focus stroke extends one canvas unit outside the rectangle.
        gold = bytes((255, 204, 100, 255))
        rows = [y for y in range(h) if gold in rgba[y*w*4:(y+1)*w*4] and
                y > (buy["y"]-5)*h/ch]
        require(rows, "Missing button outline")
        line = rgba[rows[0]*w*4:(rows[0]+1)*w*4]
        # Smooth vector samples are centered on integer positions.
        measured = [line.find(gold)//4 - .5, rows[0] - .5, line.rfind(gold)//4 + .5, rows[-1] + .5]
        expected = [(buy["x"]-1)*w/cw, (buy["y"]-1)*h/ch,
                    (buy["x"]+buy["width"]+1)*w/cw, (buy["y"]+buy["height"]+1)*h/ch]
        require(all(abs(a-b) <= 1 for a, b in zip(measured, expected)), (measured, expected))
    portrait = ["--size", "1080x1920"]
    result = cli(app, "verify", "--checks", checks, *portrait)
    dimensions(result, 1080, 1920, 800, 1422)
    require(result["hash"] == baseline["hash"], result)
    cases = project / "cases.json"
    cases.write_text(json.dumps([{"name": "portrait", "replay": str(tape),
                                  "checks": json.loads(checks.read_bytes())}]), encoding="utf-8")
    suite = cli(app, "verify", "--cases", cases, *portrait)
    dimensions(suite["results"][0], 1080, 1920, 800, 1422)
    layout = app.parent / "data/ui.json"
    doc = json.loads(layout.read_bytes())
    doc["root"]["children"][0]["children"][2]["children"][0]["y"] = 900
    layout.write_text(json.dumps(doc), encoding="utf-8")
    failed = cli(app, "verify", "--checks", checks, *portrait, codes=(1,))
    dimensions(failed, 1080, 1920, 800, 1422)
    require("frame[0]" in str(failed), failed)
    print("Expanded shop passed five layouts, PNG bounds, portrait verification and negative control")


def window_expansion(tool, project):
    from check_render import decode, ENV
    app = shop(tool, project, window=True, expand=True)
    tape = project / "window.json"
    play = subprocess.run(["dotnet", app, "play", "--record", tape], text=True, encoding="utf-8",
                          capture_output=True, timeout=90)
    require(play.returncode == 0, play.stderr)
    result = json.loads(play.stdout)
    require(any("Graphics device restored" in w for w in result["warnings"]), result)
    require(result["tick"] == 11 and result["state"]["level"] == 1, result)
    segments = json.loads(tape.read_bytes())["inputs"]
    require([s["input"]["button"] for s in segments for _ in range(s["ticks"])] ==
            [None]*9 + ["buy", "yes"], segments)
    replay = cli(app, "play", env=dict(os.environ, SHOP_REPLAY=str(tape)))
    require(replay["hash"] == result["hash"] == cli(app, "run", "--replay", tape)["hash"], result)
    for label in ("wide", "tall", "recovered"):
        capture, = app.parent.glob(f"{label}-*.rgba")
        size = capture.stem.split("-")[1]
        w, h = map(int, size.split("x"))
        require((w > 2*h if label != "tall" else w < h), (label, w, h))
        png = project / f"{label}.png"
        cli(app, "render", "--size", size, "--out", png, env=ENV)
        pixels = capture.read_bytes()
        covered(pixels, w, h)
        require(decode(png, w, h) == pixels, f"Window and render RGBA mismatch at {label} {size}")
    print("Expanded SDL shop matched render, resize, device recovery and replay", result["hash"])


LAST = "kits/kit-50/buy"


def exercise_list(tool, project):
    app = shop(tool, project, scrolling=True)
    cli(app, "validate")
    layout = app.parent / "data/ui.json"
    checks = app.parent / "data/checks.json"
    first = cli(app, "ui")
    initial = first["hash"]
    require(first["lists"][0]["firstKey"] == "kit-01", first)
    require(not any(e["name"] == LAST for e in first["elements"]), first)
    hidden = cli(app, "ui", "--name", LAST)["elements"][0]
    require(hidden["reason"] == "scrolledOut" and not hidden["canPress"], hidden)
    refused = cli(app, "ui", "--press", LAST, codes=(1,))
    require("--reveal" in refused["hint"], refused)
    reveal = ["--reveal", LAST]
    for size, width, height in [("1920x1080", 800, 450), ("1080x1920", 800, 1422)]:
        seen = set()
        for number in range(1, 51, 7):
            key = f"kits/kit-{number:02}/buy"
            page = cli(app, "ui", "--size", size, "--reveal", key)
            meta, = page["lists"]
            require(meta["total"] == 50 and page["hash"] == initial, meta)
            if number == 50:
                require(meta["lastKey"] == "kit-50", meta)
            box = next(e["bounds"] for e in page["elements"] if e["name"] == "kits")
            x, y = box["x"], box["y"]
            require(0 <= x < x + box["width"] <= width and 0 <= y < y + box["height"] <= height, box)
            buttons = [e for e in page["elements"] if e["kind"] == "button"]
            require(any(e["name"] == key and e["canPress"] for e in buttons), buttons)
            end = None
            for item in buttons:
                b = item["bounds"]
                require(end is None or end <= b["y"], b)
                end = b["y"] + b["height"]
                seen.add(item["name"])
        require(len(seen) == 50, seen)
    result = cli(app, "verify", *reveal, "--checks", checks)
    require(result["hash"] == initial, result)
    cases = project / "scroll.json"
    cases.write_text(json.dumps([{"name": "shop", "inputs": [{"ticks": 1, "input": {"kit": None}}],
                                  "checks": json.loads(checks.read_bytes())}]), encoding="utf-8")
    require(cli(app, "verify", *reveal, "--cases", cases)["results"][0]["hash"] == initial, result)
    frame = cli(app, "frame", *reveal, "--name", LAST)
    buy = cli(app, "ui", *reveal, "--name", LAST)["elements"][0]
    require(frame["commands"][0]["bounds"] == buy["bounds"], frame)
    tape = project / "sale.json"
    sale = cli(app, "ui", *reveal, "--press", LAST, "--record", tape)
    replay = cli(app, "run", "--replay", tape)
    require(sale["beforeHash"] == initial and sale["hash"] == replay["hash"] and
            replay["state"] == {"coins": 4, "last": "kit-50"}, replay)
    doc = json.loads(layout.read_bytes())
    doc["root"]["children"][0]["y"] = 100
    layout.write_text(json.dumps(doc), encoding="utf-8")
    failed = cli(app, "verify", *reveal, "--checks", checks, codes=(1,))
    require("frame[0]" in str(failed), failed)
    print("Scrolling shop passed 50 kits in both orientations, reveal, replay and broken layout control")


def window_list(tool, project):
    from check_render import decode, ENV
    app = shop(tool, project, window=True, scrolling=True)
    tape = project / "list.json"
    result = cli(app, "play", "--record", tape)
    recorded = json.loads(tape.read_bytes())["inputs"]
    require([s["input"]["kit"] for s in recorded for _ in range(s["ticks"])] == ["kit-50"], recorded)
    require(result["state"] == {"coins": 4, "last": "kit-50"} and
            result["hash"] == cli(app, "run", "--replay", tape)["hash"], result)
    for label, key in [("middle", "kits/kit-04/buy"), ("last", LAST)]:
        capture, = app.parent.glob(f"{label}-*.rgba")
        size = capture.stem.split("-")[1]
        w, h = map(int, size.split("x"))
        png = project / f"{label}.png"
        cli(app, "render", "--size", size, "--reveal", key, "--out", png, env=ENV)
        require(decode(png, w, h) == capture.read_bytes(), f"Scrolled capture differs at {label}")
    print("SDL wheel, two scrolled captures and replay matched", result["hash"])


def labels(tool, project, window=False):
    cli(tool, "new", "--template", "starter", "--name", "Labels", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/ui.md").read_text(encoding="utf-8").split("## Measure text and fix overflow")[1]
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    require({name for name, _ in blocks} == {"Program.cs", "data/input.json", "data/ui.json", "data/checks.json"},
            "Incomplete labels example")
    for name, body in blocks:
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    name = "GpuProbe" if window else "Labels"
    if window:
        source = project / "Program.cs"
        text = source.read_text(encoding="utf-8")
        hook = next(s.split(" = ")[1].removesuffix(",") for s in text.splitlines() if "Window = " in s)
        source.write_text(text.replace(hook, f"TextWindowDriver.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/TextWindowDriver.cs", project / "TextWindowDriver.cs")
        fix_labels(project)
    build(project, "-p:EngineHeadless=true", f"-p:AssemblyName={name}")
    return binary(project, name, False)


def fix_labels(project):
    layout = project / "data/ui.json"
    text = layout.read_text(encoding="utf-8").replace('"wrap": false', '"wrap": true')
    layout.write_text(text, encoding="utf-8")


def exercise_text(tool, project):
    from check_render import ENV
    app = labels(tool, project)
    headless = dict(ENV, SDL_VIDEO_DRIVER="unavailable", VK_DRIVER_FILES=str(project / "missing-driver.json"))
    name = "packs/pack-50/title"
    check = project / "data/checks.json"
    tape = project / "step.json"
    verify = ["verify", "--replay", tape, "--reveal", name, "--checks", check]
    initial = cli(app, "ui", "--measure", "true", env=headless)
    require(initial["lists"][0]["firstKey"] == "pack-1" and
            any(e.get("measurement", {}).get("fits") for e in initial["elements"]), initial)
    require(all(e["name"] != name for e in initial["elements"]), initial)
    broken = cli(app, "ui", "--overflow", "true", codes=(1,), env=headless)
    problem, = broken["elements"]
    require(broken["total"] == 51 and problem["name"] == name and problem["measurement"]["overflowX"] > 0 and
            problem["measurement"]["overflowY"] == 0 and initial["hash"] == broken["hash"], broken)
    paged = cli(app, "ui", "--overflow", "true", "--from", "1", codes=(1,), env=headless)
    require(paged["matched"] == 1 and not paged["elements"], paged)
    sale = cli(app, "ui", "--press", "go", "--record", tape, env=headless)
    failed = cli(app, *verify, codes=(1,), env=headless)
    require(failed["path"] == "frame[0].textFits" and failed["actual"]["name"] == name, failed)
    fix_labels(project)
    build(project, "-p:EngineHeadless=true")
    fixed = cli(app, "ui", "--overflow", "true", env=headless)
    require(not fixed["elements"] and fixed["hash"] == initial["hash"], fixed)
    result = cli(app, *verify, env=headless)
    require(result["hash"] == sale["hash"], result)
    field, = cli(app, "ui", "--name", name, "--measure", "true", env=headless)["elements"]
    require(field["measurement"]["lineCount"] > 1 and field["measurement"]["fits"] and
            field["measurement"]["boxWidth"] == 220 and field["reason"] == "scrolledOut", field)
    layout = app.parent / "data/ui.json"
    original = layout.read_bytes()
    doc = json.loads(original)
    doc["root"]["children"][0]["item"]["font"] = "Unregistered"
    layout.write_text(json.dumps(doc), encoding="utf-8")
    result = cli(app, "ui", "--overflow", "true", "--limit", "1", codes=(1,), env=headless)
    require(result["matched"] == 50 and result["elements"][0]["measurement"]["missingFonts"] == ["Unregistered"], result)
    layout.write_bytes(original)

    for file in (app.parent / "data/fonts/NotoSansKR-Regular.otf",
                 app.parent / ("SDL3_ttf.dll" if os.name == "nt" else "libSDL3_ttf.so")):
        saved = file.with_suffix(".saved")
        file.rename(saved)
        try:
            query = cli(app, "ui", env=headless)
            require(any("measurementError" in e for e in query["elements"]), query)
            frame = cli(app, "frame", env=headless)
            require(any("measurementError" in e for e in frame["commands"]), frame)
            for args in (["ui", "--overflow", "true"], verify):
                failure = cli(app, *args, codes=(1,), env=headless)
                require("Restore" in str(failure), failure)
            error = cli(app, "render", "--out", project / "broken.png", codes=(2,), env=ENV)
            require("Restore" in error["error"], error)
        finally:
            saved.rename(file)
    print("UI text guide passed headless 50-row overflow, corrected replay and missing font/runtime controls")


def window_text(tool, project):
    from check_render import decode, ENV
    app = labels(tool, project, window=True)
    cli(app, "play")
    for w, h in [(1920, 1080), (1080, 1920)]:
        size = f"{w}x{h}"
        png = project / f"{size}.png"
        cli(app, "render", "--size", size, "--reveal", "packs/pack-50/title", "--out", png, env=ENV)
        require(decode(png, w, h) == (app.parent / f"{size}.rgba").read_bytes(), f"Labels differ at {size}")
    font = app.parent / "data/fonts/NotoSansKR-Regular.otf"
    saved = font.with_suffix(".saved")
    font.rename(saved)
    try:
        error = cli(app, "play", codes=(2,))
        require("restore" in error["error"].lower() and "fonts.json" in error["error"], error)
    finally:
        saved.rename(font)
    print("SDL wrapped text matched render at 1920x1080 and 1080x1920, missing font diagnosed")
