"""Exercise the documented one-line form and compare the SDL session with the CLI."""
import json
from pathlib import Path
import re
import shutil

from check_platform import binary, build, cli, require


def form(tool, project, window=False):
    cli(tool, "new", "--template", "starter", "--name", "OrderForm", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/text-input.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    files = {"Program.cs", "data/input.json", "data/ui.json", "data/level.json"}
    require({p for p, _ in blocks} == files | {f"data/languages/{c}.json" for c in ("en", "ko", "ja")},
            "Incomplete form example")
    for path, body in blocks:
        (project / path).parent.mkdir(exist_ok=True)
        (project / path).write_bytes((body + "\n").encode("utf-8"))
    if window:
        source = project / "Program.cs"
        text = source.read_text(encoding="utf-8")
        hook = next(s.split(" = ")[1].removesuffix(",") for s in text.splitlines() if "Window = " in s)
        source.write_text(text.replace(hook, f"InputWindowDriver.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/InputWindowDriver.cs", project / "InputWindowDriver.cs")
    name = "GpuProbe" if window else "OrderForm"
    build(project, "-p:EngineHeadless=true", f"-p:AssemblyName={name}")
    return binary(project, name, False)


def exercise_inputs(tool, project):
    from check_render import ENV
    app = form(tool, project)

    def run(*args, code=0):
        return cli(app, *args, codes=(code,), env=ENV)

    require(run("validate")["missingTranslations"] == 0, "Untranslated prompt")
    require(run("translations")["languages"] == ["en", "ja", "ko"], "Languages")
    for size in ("800x450", "1920x1080", "1080x1920"):
        overflow = run("ui", "--overflow", "true", "--language", "all", "--size", size)
        require(overflow["total"] == 12 and not overflow["elements"], overflow)
    initial = run("ui")["hash"]
    draft = ["--draft", "name", "--text", "한글"]
    page = run("ui", *draft, "--name", "name")
    row, = page["elements"]
    require(page["hash"] == initial and (row["draft"], row["cursor"], row["accept"], row["maxLength"])
            == ("한글", 2, "text", 64), page)
    require("한글" in str(run("frame", *draft, "--name", "name")["commands"]), "No draft in frame")
    run("render", *draft, "--size", "1920x1080", "--out", project / "editing.png")
    run("ui", "--draft", "name", "--text", "한" * 60, "--overflow", "true")
    name, rejected, order = (project / f"{key}.json" for key in ("name", "rejected", "order"))
    for value, reason in [("12345", "tooLong"), ("-1", "notInteger")]:
        failure = run("ui", "--submit", "quantity", "--text", value, "--record", name, code=1)
        require(failure["hash"] == initial and failure["reason"] == reason and not name.exists(), failure)
    first = run("ui", "--submit", "name", "--text", "한글", "--record", name)
    require(first["beforeHash"] == initial and first["input"]["value"] == "한글", first)
    bad = run("ui", "--replay", name, "--submit", "quantity", "--text", "00", "--record", rejected)
    error, = run("ui", "--replay", rejected, "--name", "error")["elements"]
    require(bad["beforeHash"] == first["hash"] and error["text"] == "Use 1 to 99", bad)
    saved = run("ui", "--replay", name, "--draft", "quantity", "--text", "08",
                "--press", "saveCount", "--record", order)
    require(saved["input"]["field"] == "quantity" and saved["input"]["value"] == "08" and
            run("run", "--replay", order)["hash"] == saved["hash"], saved)
    print("Form guide passed translations, overflow, draft, submission, rejection, button and replay")


def window_inputs(tool, project):
    from check_render import ENV, decode
    app = form(tool, project, window=True)
    tape, other = project / "live.json", project / "cli.json"
    live = cli(app, "play", "--record", tape)
    require(live["tick"] > 0 and cli(app, "run", "--replay", tape)["hash"] == live["hash"], live)
    ticks = ["--ticks", str(live["tick"] - 1)]
    sent = cli(app, "ui", *ticks, "--submit", "name", "--text", "한글", "--record", other)
    require(sent["hash"] == live["hash"] and
            json.loads(tape.read_bytes())["inputs"] == json.loads(other.read_bytes())["inputs"], live)
    png = project / "editing.png"
    cli(app, "render", *ticks, "--draft", "name", "--text", "한글", "--size", "1920x1080", "--out", png, env=ENV)
    require(decode(png, 1920, 1080) == (app.parent / "editing.rgba").read_bytes(), "Editing frame differs")
    print("SDL input passed composition, controls, caret placement, draft pixels and replay", live["hash"])
