"""Build the market guide and check languages with and without an SDL window."""
import json
import os
from pathlib import Path
import re
import shutil
import time

from check_platform import binary, build, cli, require


LAST = "stock/kit-50/price"
CODES = ["en", "ja", "ko"]


def market(tool, project, window=False):
    cli(tool, "new", "--template", "starter", "--name", "Market", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/languages.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    files = {"Program.cs", "data/input.json", "data/ui.json", "data/checks.json"}
    require({name for name, _ in blocks} == files | {f"data/languages/{code}.json" for code in CODES},
            "Incomplete market example")
    for name, body in blocks:
        (project / name).parent.mkdir(exist_ok=True)
        (project / name).write_bytes((body + "\n").encode("utf-8"))
    if window:
        source = project / "Program.cs"
        text = source.read_text(encoding="utf-8")
        hook = next(s.split(" = ")[1].removesuffix(",") for s in text.splitlines() if "Window = " in s)
        source.write_text(text.replace(hook, f"LanguageWindowDriver.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/LanguageWindowDriver.cs", project / "LanguageWindowDriver.cs")
    name = "GpuProbe" if window else "Market"
    build(project, "-p:EngineHeadless=true", f"-p:AssemblyName={name}")
    return binary(project, name, False)


def exercise_languages(tool, project):
    from check_render import ENV
    app = market(tool, project)
    headless = dict(ENV, SDL_VIDEO_DRIVER="unavailable", VK_DRIVER_FILES=str(project / "missing.json"))
    data = project / "data"

    def run(*args, code=0):
        return cli(app, *args, "--data", data, codes=(code,), env=headless)

    def save(path, obj):
        path.write_text(json.dumps(obj, ensure_ascii=False), encoding="utf-8")

    assets = run("assets", "--kind", "language")["assets"]
    require([(a["name"], a["file"]) for a in assets] == [(c, f"languages/{c}.json") for c in CODES], assets)
    require(run("validate")["missingTranslations"] == 0, "missing translation")
    require(run("translations")["languages"] == CODES, "languages")
    en = data / "languages/en.json"
    english = json.loads(en.read_bytes())
    strings = english["strings"].copy()
    del strings["title"]
    save(en, {"strings": strings})
    require(run("validate")["missingTranslations"] == 1, "missing count")
    fallback = run("ui", "--language", "en", "--name", "title")["elements"][0]
    require(fallback["text"] == "여행 상점" and fallback["key"] == "title", fallback)
    strings.update(extra="Extra", coins="{cost}", go="设")
    save(en, {"strings": strings})
    errors = run("translations", code=1)["errors"]
    require({(e["kind"], e["language"], e["file"], e["key"]) for e in errors} == {
        (kind, "en", "languages/en.json", key) for kind, key in
        [("missing", "title"), ("extra", "extra"), ("mismatch", "coins"), ("missingGlyph", "go")]}, errors)
    require(next(e for e in errors if e["key"] == "go")["missingCodePoints"] == ["U+8BBE"], errors)
    for file in (app.parent / "data/fonts/NotoSansKR-Regular.otf",
                 app.parent / ("SDL3_ttf.dll" if os.name == "nt" else "libSDL3_ttf.so")):
        saved = file.with_suffix(".saved")
        file.rename(saved)
        try:
            errors = run("translations", code=1)["errors"]
            require({e["kind"] for e in errors} == {"missing", "extra", "mismatch", "fontsUnavailable"}, errors)
        finally:
            saved.rename(file)
    save(en, english)
    run("translations")
    balance, = run("ui", "--language", "en", "--name", "balance")["elements"]
    require(balance["text"] == "1,000 coins", balance)
    title = run("frame", "--language", "ja", "--name", "title")
    require("旅の店" in str(title["commands"]), title)

    ja = data / "languages/ja.json"
    japanese = json.loads(ja.read_bytes())
    long_text = "最後のセット {number}  {price:F2}  とてもとてもとても長い説明です"
    save(ja, {"strings": dict(japanese["strings"], last=long_text)})
    overflow = ["ui", "--overflow", "true", "--language", "all"]
    verify = ["verify", "--language", "all", "--checks", data / "checks.json", "--reveal", LAST]
    problem, = run(*overflow, code=1)["elements"]
    failure = run(*verify, code=1)
    for item in (problem, failure, *failure["failures"]):
        require((item["language"], item["name"], item["key"]) == ("ja", LAST, "last"), item)
    save(ja, japanese)
    for size in ("1920x1080", "1080x1920"):
        result = run(*overflow, "--size", size)
        require(result["total"] == 54 * 3 and not result["elements"], result)
        require(run(*verify, "--size", size)["languages"] == CODES, size)
    preview = run("ui", "--overflow", "true", "--language", "pseudo", code=1)
    require(any(p["name"] == "go" and p["language"] == "pseudo" and p["key"] == "go"
                for p in preview["elements"]), preview)
    layout = data / "ui.json"
    ui = json.loads(layout.read_bytes())
    next(e for e in ui["root"]["children"] if e["name"] == "go")["width"] = 140
    save(layout, ui)
    run("ui", "--overflow", "true", "--language", "pseudo")
    print("Market guide passed headless translations, fallback, missing glyph, runtime, row 50 and pseudo")

    for code in CODES:
        file = data / f"languages/{code}.json"
        doc = json.loads(file.read_bytes())
        table = doc["strings"]
        for i in range(10000 - len(table)):
            table[f"offer{i}"] = table["offer"] + f" {i}"
        save(file, doc)
    start = time.perf_counter()
    run("translations")
    print(f"Language check 3 x 10000 keys including glyphs and CLI startup: {time.perf_counter() - start:.3f} s")


def check_language_fonts(tool, project, latin):
    """An unused registered Korean face cannot fill a hole in the active font chain."""
    from check_render import ENV, call
    app = market(tool, project)
    data = app.parent / "data"
    languages = data / "languages"
    english = json.loads((languages / "en.json").read_bytes())
    for file in languages.glob("*.json"):
        file.unlink()
    english["strings"].update(go="한글", coins="값 {count:N0}")
    korean = {"name": "Korean", "file": "data/fonts/NotoSansKR-Regular.otf"}
    shutil.copyfile(latin, data / "latin.ttf")
    fonts = {"fonts": [{"name": "Segoe UI", "file": "data/latin.ttf"}, korean]}
    layout = json.loads((data / "ui.json").read_bytes())
    fields = {e["name"]: e for e in layout["root"]["children"]}

    def check(label, expected):
        for path, doc in [(languages / "ko.json", english), (data / "fonts.json", fonts), (data / "ui.json", layout)]:
            path.write_text(json.dumps(doc), encoding="utf-8")
        rendered = call(app, "render", "--language", "ko", "--out", project / (label + ".png"))
        result = cli(app, "translations", codes=(1 if expected else 0,), env=ENV)
        errors = result["errors"]
        require(all(e["kind"] == "missingGlyph" and e["language"] == "ko" and
                    "fallback" in e["message"] for e in errors), errors)
        require({e["key"]: set(e["missingCodePoints"]) for e in errors} == expected, (label, result))
        missing = set().union(*expected.values())
        require(set(rendered.get("missingCodePoints", [])) == missing, (label, rendered, result))

    hangul = {"U+D55C", "U+AE00"}
    check("unused", {"go": hangul, "coins": {"U+AC12"}})
    korean["fallback"] = 1
    check("fallback", {})
    del korean["fallback"]
    # The code-only balance uses an explicit font. Both declarations of go must work independently.
    fields["balance"]["font"] = "Korean"
    fields["title"].update(textKey="go", font="Korean")
    check("shared", {"go": hangul})
    fields["go"]["font"] = "Korean"
    check("explicit", {})
    print("Language glyph diagnostics matched render for unused, fallback, shared and explicit faces")


def window_languages(tool, project):
    from check_render import ENV, decode
    app = market(tool, project, window=True)
    tape = project / "market.json"
    live = cli(app, "play", "--language", "ja", "--record", tape)
    replay = ["--replay", tape]
    require(live["tick"] > 0 and cli(app, "run", *replay)["hash"] == live["hash"], live)
    for code in CODES:
        page = cli(app, "ui", "--language", code, *replay)
        require(page["hash"] == live["hash"] and page["language"] == code, page)
    png = project / "english.png"
    cli(app, "render", "--language", "en", *replay, "--reveal", LAST, "--size", "1920x1080", "--out", png, env=ENV)
    require(decode(png, 1920, 1080) == (app.parent / "english.rgba").read_bytes(), "Switched language differs")
    print("SDL market kept focus and scroll, cancelled held button, matched render and replay in 3 languages", live["hash"])
