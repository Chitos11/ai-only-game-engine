"""Exercise the same games in both build modes. Run from the repository root."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import tempfile


WINDOWS = os.name == "nt"
GAMES = {
    "Relay": {"win": (535, "won"), "hit": (56, "hit")},
    "Sunpost": {"win": (410, "delivered"), "fall": (103, "fell")},
    "Skyway": {"win": (380, "won"), "fall": (87, "fell")},
}
COMMANDS = {"api", "overview", "describe", "validate", "assets", "scene", "run", "verify", "inspect", "snapshot", "trace", "diff", "report", "frame", "input", "perf"}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def cli(*args, codes=(0,), env=None):
    run = subprocess.run(["dotnet", *args], capture_output=True, encoding="utf-8", errors="replace", timeout=90, env=env)
    require(run.returncode in codes, f"{args} exited {run.returncode}\n{run.stdout}\n{run.stderr}")
    data = json.loads(run.stderr if run.returncode == 2 else run.stdout)
    require(data["ok"] == (run.returncode == 0) and not data.get("warnings"), data)
    return data


def build(project, *options):
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q", *options], check=True)


def binary(project, name, desktop=WINDOWS):
    return project / "bin/Release" / ("net10.0-windows" if desktop else "net10.0") / f"{name}.dll"


def check_portable(app, tool=False, sounds=True, render=True, window=False, images=False, models=False):
    require(app.exists(), f"Missing portable build of {app.name}")
    config = app.with_suffix(".runtimeconfig.json").read_text(encoding="utf-8")
    deps = app.with_suffix(".deps.json").read_text(encoding="utf-8")
    require("Microsoft.NETCore.App" in config and "WindowsDesktop" not in config, config)
    for prefix in ("Engine.Windows", "Engine.Audio", "Engine.Direct3D11", "Vortice", "SharpGen",
                   "NAudio", "System.Windows.Forms", "System.Drawing.Common"):
        require(prefix not in deps and (tool or not list(app.parent.rglob(prefix + "*.dll"))),
                f"{app.name} depends on {prefix}")
    # The same managed Vorbis decoder now plays music on both OSes. NAudio stays Windows-only.
    require("NVorbis" in deps and (app.parent / "NVorbis.dll").is_file(), "Missing portable NVorbis")
    notice = (app.parent / "LICENSE-NVorbis.txt").read_text(encoding="utf-8")
    require("NVorbis 0.10.5" in notice and "MIT License" in notice, "Missing Vorbis license")
    if tool:
        return
    help_text = cli(app, "--help")
    expected = COMMANDS | ({"sound"} if sounds else set()) | ({"render"} if render else set())
    if window:
        expected.add("play")
    if images:
        expected.add("images")
    if models:
        expected.update(("models", "frame3d"))
    for file in ("Engine.Models.dll", "SharpGLTF.Core.dll", "LICENSE-SharpGLTF.txt", "StbImageSharp.dll", "LICENSE-StbImageSharp.txt", "data/models.json"):
        require((app.parent / file).is_file() == models, (app.name, file, models))
    require(set(help_text["commands"]) == expected and help_text["renderers"] == (["sdl"] if window else []), help_text)
    require((app.parent / "data/pickup.wav").is_file() == sounds, "Unexpected WAV inventory")
    require(not list(app.parent.rglob("*.hlsl")), "Headless games must exclude shaders")
    if window:
        hidden = dict(os.environ, SDL_VIDEO_DRIVER="dummy")
        error = cli(app, codes=(2,), env=hidden)
        require(error == cli(app, "play", codes=(2,), env=hidden), error)
        require("Play needs a visible desktop. Use render --out frame.png without a display." in error["error"]
                and "--help" in error["error"], error)
    else:
        require(cli(app) == help_text, "Headless startup must show help")
    for name in ("play", "capture"):
        if window and name == "play":
            error = cli(app, name, "--renderer", "unavailable", codes=(2,))
            require("sdl" in error["error"], error)
        else:
            error = cli(app, name, codes=(2,))
            require("Windows build" in error["error"], error)


def verify(app, data, relay):
    replay = data / ("hit.json" if relay else "win.json")
    extra = ["--entity", "player"] if relay else []
    cli(app, "verify", "--checks", data / "checks.json", "--replay", replay, *extra)


def check_cases(app, project, recordings):
    """Run from the project directory, with the file of cases stored elsewhere."""
    cases = json.loads((project / "data/cases.json").read_text())
    require({c["replay"] for c in cases} == {f"data/{r}.json" for r in recordings}, cases)

    def execute(*args, code=0):
        run = subprocess.run(["dotnet", app.resolve(), "verify", *args], cwd=project, capture_output=True,
                             encoding="utf-8", timeout=90)
        require(run.returncode == code and not run.stderr and len(run.stdout.splitlines()) == 1,
                (run.returncode, run.stdout, run.stderr))
        return json.loads(run.stdout)

    with tempfile.TemporaryDirectory() as folder:
        suite = Path(folder) / "suite.json"
        path = Path(folder) / "checks.json"
        for code in (0, 1):
            expected = []
            for case in cases:
                checks = case["checks"]
                if isinstance(checks, str):
                    checks = json.loads((project / checks).read_text())
                if code:
                    checks[0]["expect"] = {"intentionallyMissing": 1}
                    case["checks"] = checks
                path.write_text(json.dumps(checks))
                extra = ["--entity", case["entity"]] if "entity" in case else []
                single = execute("--replay", case["replay"], "--checks", path, *extra, code=code)
                single.pop("issueGuide", None)
                expected.append(dict(single, name=case["name"]))
            suite.write_text(json.dumps(cases))
            batch = execute("--cases", suite if code else "data/cases.json", code=code)
            require(batch["count"] == len(recordings) and batch["failed"] == code * len(recordings), batch)
            require(batch["results"] == expected, (batch, expected))


def check_repository_guide():
    guide = Path("AGENTS.md").read_text(encoding="utf-8")
    readme = Path("README.md").read_text(encoding="utf-8")
    for doc in ("docs/ui.md", "docs/collision-2d.md"):
        require(f"]({doc})" in readme and Path(doc).is_file(), f"Missing guide link to {doc}")
    rows = [line.split("|") for line in guide.splitlines() if line.startswith("|") and "dotnet test" in line]
    require(len(rows) >= 7, "Missing engine navigation table")
    for row in rows:
        require(len(row) == 6, row)
        for cell in row[2:4]:
            paths = re.findall(r"`([^`]+)`", cell)
            require(paths and all(Path(p).is_file() for p in paths), cell)


def check_links(project):
    docs = project / "docs"
    require(docs.is_dir(), "Generated projects need their own API guides")
    for page in [*project.glob("*.md"), *docs.glob("*.md")]:
        require("roadmap" not in page.name and page.name != "issue-review.md", page.name)
        text = page.read_text(encoding="utf-8")
        for name in re.findall(r"\]\(([^)# ]+)", text):
            if "://" not in name:
                target = (page.parent / name).resolve()
                require(target.is_relative_to(project.resolve()) and target.is_file(), (page.name, name))
        if page.name == "AGENTS.md":
            require("fresh folder" not in text, "Use the same --render directory")
            for name in re.findall(r"docs/[\w.-]+\.md", text):
                require((project / name).is_file(), name)


def check_guide(project, template, extra, blank=False):
    check_links(project)
    guide = (project / "AGENTS.md").read_text(encoding="utf-8")
    limit = {"starter": 3103, "relay": 3078, "sunpost": 3135, "skyway": 3525}[template]
    if extra:
        limit += len("\nSee ACTION2D.md for physics on both systems and Windows-only audio and D3D11.")
    android = "\nFor an APK run engine android --project ."
    require(guide.endswith(android), "Missing Android setup command")
    require(len(guide.removesuffix(android).encode()) <= limit, (template, len(guide.encode()), limit))
    intro = "\n".join(guide.splitlines()[:30])
    for name in ("CollisionSpace", "Pathfinder2D", "SaveSlot", "GameClock", "UiProfile", "SoundProfile",
                 "Rectangle(", "Down(", "Pressed(", "dotnet run -- api", "dotnet run -- verify --cases data/cases.json --render out"):
        require(name in intro, (template, name))
    snippets = re.findall(r"^```csharp\n(.*?)\n```", guide, re.M | re.S)
    require(snippets and len(snippets) == guide.count("```csharp"), "Missing C# examples")
    (project / "GuideExamples.cs").write_text("\n".join(snippets), encoding="utf-8")
    require("dotnet publish -c Release -o ../game-build" in guide, "Missing publish command")
    for phrase in ("World", "Load", "static", "files", "--case ", "leak"):
        require(phrase in guide, f"{template} needs case isolation guidance: {phrase}")
    require("SDL is the default" in guide and "play --scene" in guide and "Alt+Enter" in guide, "Missing SDL play instructions")
    require("dotnet run -- play --data data --watch true" in guide, "Missing source data example")
    require(any(all(word in line for word in ("GameCli.Ui", "button", "layout", "docs/ui.md"))
                for line in guide.splitlines()), "Missing button layout and UI registration guidance")
    if template != "skyway":
        require("collision --entity" not in guide, "Disabled collision example")
        require(any("GameCli.Collision" in line and "docs/collision-2d.md" in line
                    for line in guide.splitlines()), "Missing collision registration guidance")
    require("Only starter and RELAY" not in guide, "Stale frame guidance")
    tape = "" if blank else "--replay data/win.json "
    require(f"dotnet run -- frame {tape}--ticks 15 --groups true" in guide, "Missing group example")
    require("--entity" in guide and "--name" in guide, "Missing group selectors")
    require((project / "lib/Engine.Rendering.dll").is_file(), "Missing portable drawing library")
    require((project / "lib/Engine.Controls.dll").is_file(), "Missing portable input library")
    require("data/input.json" in guide and "input --keys" in guide, "Missing input guidance")
    linux, heading, windows = guide.partition("## Windows")
    commands = [shlex.split(line.strip()) for line in linux.splitlines() if line.startswith("    dotnet ")]
    perf = "--ticks 30" if blank else "--replay data/win.json"
    require(f"dotnet run -c Release -- perf {perf}".split() in commands, "Missing Release CPU example")
    require(heading and "EngineHeadless=false" in windows and "mktemp" not in linux, template)
    basic, separator, features = linux.partition("## New features")
    require(separator and "small edit" in basic and "| Built in |" in features, guide)
    quick = [shlex.split(line) for line in basic.splitlines() if line.startswith("    dotnet ")]
    require(quick == [c.split() for c in ("dotnet run -- overview",
                                         "dotnet run -- verify --cases data/cases.json",
                                         "dotnet run -- describe --section checks")], quick)
    require(commands[:3] == quick, commands)
    require("dotnet run -- verify --cases data/cases.json --render out".split() in commands, commands)
    expected = COMMANDS | ({"sound"} if template != "starter" else {"images"})
    expected.add("render")
    if blank:
        expected -= {"inspect", "snapshot", "trace", "diff"}
    def game_command(cmd):
        return cmd[:3] == ["dotnet", "run", "--"] or cmd[:5] == ["dotnet", "run", "-c", "Release", "--"]

    require({cmd[cmd.index("--") + 1] for cmd in commands if game_command(cmd)} == expected, commands)
    if not WINDOWS and (not extra or blank):
        for cmd in commands:
            run = subprocess.run(cmd, cwd=project, capture_output=True, encoding="utf-8", timeout=120)
            require(run.returncode == 0, (template, cmd, run.stderr[-500:]))
            if game_command(cmd):
                require(json.loads(run.stdout.splitlines()[-1])["ok"], (template, cmd))


def check_workflow(project, app, template):
    """Check the live game's own API, then render the final tick through both commands."""
    def query(*args):
        raw = subprocess.check_output(["dotnet", app.resolve(), *args], cwd=project, timeout=90).decode()
        if args == ("overview",):
            require(len(raw) <= 3000, (template, len(raw)))
        result = json.loads(raw)
        require(result["ok"], result)
        return result

    info = query("overview")
    full = query("describe")
    require("truncated" not in info and info["tick"] == 0 and
            info["state"] == query("run", "--ticks", "0")["state"], info)
    require(info["input"] == full["input"] and "Program.cs" in info["sources"], info)
    require("data/win.json" in info["replays"] and "data/checks.json" in info["checks"], info)
    require(info["check"] == ["verify", "--cases", "data/cases.json"], info)
    require("--render" in info["render"], info)
    for args in [info["check"], info["render"], *info["details"]]:
        query(*args)
    if template == "starter":
        with tempfile.TemporaryDirectory(dir=project, prefix="Systems") as folder:
            root = Path(folder)
            enemy = root / "Enemy.cs"
            enemy.touch()
            for name in ("bin", "obj", "lib", ".hidden"):
                (root / name).mkdir()
                (root / name / "Ignored.cs").touch()
            sources = query("overview")["sources"]
            require(enemy.relative_to(project).as_posix() in sources, sources)
            require(not any(f.endswith("/Ignored.cs") for f in sources), sources)
            for i in range(100):
                (root / f"More{i}.cs").touch()
            require("sources" in query("overview")["truncated"], template)
            require(len(query("overview", "--full", "true")["sources"]) == len(sources) + 100, template)
    names = [k for k in full if k != "ok"]
    require(query("describe", *(arg for k in names for arg in ("--section", k))) == full, template)
    output = []
    collision = "CollisionSpace3D" if template == "skyway" else "CollisionSpace2D"
    types = [collision, "SaveSlot", "GameClock", "Frame2D", "ControlState", "UiProfile", "SoundProfile"]
    if template != "skyway":
        types.append("Pathfinder2D")
    for args in [[], ["--find", "recTangle"], *[[t] for t in types]]:
        line = subprocess.check_output(["dotnet", app, "api", *args], timeout=90)
        require(len(line.decode()) <= 4000 and line.endswith(b"\n"), args)
        page = json.loads(line)
        require(page["ok"] and page["items"], args)
        if len(args) == 1:
            require(page["guide"].startswith("docs/") and (project / page["guide"]).is_file(), page)
            if args == ["Frame2D"]:
                require(not page["remaining"] and all(f" {name}(" in line.decode()
                        for name in ("Rectangle", "Text", "Sprite")), page)
        output.append(line)
    # FrameDevice is present in every template. Its 3D hook requires an optional assembly.
    has_scene = (project / "lib/Engine.ThreeD.dll").exists()
    device = cli(app, "api", "FrameDevice", "--limit", "500")
    require(any(" RegisterImage(" in item for item in device["items"]), device)
    require(any(" RegisterScene(" in item for item in device["items"]) == has_scene, device)
    hits = cli(app, "api", "--find", "RegisterScene")
    require(("Engine.Gpu.FrameDevice.RegisterScene" in hits["items"]) == has_scene, hits)
    for name in ("Simulation", "SystemSimulation", "GameCli", "DrawCommand", "TickTimer", "UiLayout"):
        line = subprocess.check_output(["dotnet", app, "api", name], timeout=90)
        require(len(line.decode()) <= 4000 and b"\\u003C" not in line and b"\\u003E" not in line, name)
        require(json.loads(line)["declaration"].startswith("public "), name)
        output.append(line)
    with tempfile.TemporaryDirectory() as tmp:
        flags = ["verify", "--cases", "data/cases.json", "--case", "win"]
        original = query(*flags)
        combined = query(*flags, "--render", tmp)
        row, = combined["results"]
        image = Path(row.pop("image"))
        require(combined == original, (combined, original))
        # Windows can expand a short TEMP path when the CLI computes the full name.
        require(image.is_absolute() and image.name == "win.png" and image.samefile(Path(tmp) / "1/win.png"),
                "Expected the selected case PNG in the first numbered directory")
        next_image = Path(query(*flags, "--render", tmp)["results"][0]["image"])
        require(next_image.samefile(Path(tmp) / "2/win.png") and image.read_bytes() == next_image.read_bytes(),
                "Repeating the same command must retain both images")
        other = Path(tmp) / "other.png"
        query("render", "--replay", "data/win.json", "--ticks", str(row["tick"]), "--out", other)
        require(image.read_bytes().startswith(b"\x89PNG") and image.read_bytes() == other.read_bytes(), template)
    return hashlib.sha256(b"".join(output)).hexdigest()


def check_blank(tool, directory):
    import sys
    from unittest.mock import patch
    sys.path.insert(0, str(Path("bench").resolve()))
    from make_games import blank
    from processes import Session
    directory.mkdir()
    project = directory / "blank"
    with patch.dict(os.environ, PILOT_ENGINE_TOOL=str(tool)):
        blank(Session(180), directory, project, "engine")
    check_guide(project, "starter", ["action2d"], blank=True)


def samples():
    check_repository_guide()
    for name, recordings in GAMES.items():
        project = Path("samples") / name
        data = project / "data"
        build(project)
        build(project, f"-p:EngineHeadless={str(WINDOWS).lower()}")
        check_portable(binary(project, name, False), render=True, window=True, models=name == "Skyway")
        require(binary(project, name, True).exists(), f"Missing Windows {name}")
        build(project, "--no-restore")
        app = binary(project, name)
        help_text = cli("run", "--project", project, "-c", "Release", "--no-build", "--", "--help")
        expected = COMMANDS | {"sound"} | ({"play", "capture"} if WINDOWS else set())
        expected.update(("play", "render"))
        if name == "Skyway":
            expected.update(("models", "frame3d"))
        require(set(help_text["commands"]) == expected, help_text)
        cli(app, "describe")
        cli(app, "validate", "--scene", data / "level.json")
        verify(app, data, name == "Relay")
        check_cases(app, project, recordings)
        for key, (tick, status) in recordings.items():
            replay = data / f"{key}.json"
            state = cli(app, "run", "--replay", replay)
            require(state["finished"] and (state["tick"], state["state"]["status"]) == (tick, status), state)
            for command in ("inspect", "snapshot"):
                result = cli(app, command, "--replay", replay)
                require(result["tick"] == tick, result)
        if name == "Relay":
            # Windows play --record received 56 D inputs through the window step callback.
            tape = Path("tests/PlatformProbe/relay-windows.json")
            cli(app, "validate", "--replay", tape)
            require(cli(app, "run", "--replay", tape) == cli(app, "run", "--replay", data / "hit.json"),
                    "Windows v2 did not reproduce the v1 collision")
        with tempfile.TemporaryDirectory() as temp:
            report = Path(temp) / "issue.md"
            result = cli(app, "report", "--out", report)
            require(not result["published"] and report.is_file(), result)
            if not WINDOWS:
                require("dotnet run -- run" in report.read_text(encoding="utf-8"), "Missing portable reproduction")
            trace = Path(temp) / "win.jsonl"
            win = data / "win.json"
            cli(app, "trace", "--replay", win, "--out", trace)
            diff = cli(app, "diff", "--before", trace, "--replay", win)
            require(diff["comparedTicks"] == recordings["win"][0] + 1, diff)
        print(f"{name} passed both builds and the native CLI")


PHYSICS = """
using Engine.Physics2D;
using Engine.TwoD;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
internal static class PhysicsProbe
{
    [ModuleInitializer]
    internal static void Run()
    {
        var body = new CollisionBody2D(Vector2.Zero, "hero", radius: 1);
        var names = body.GetType().Assembly.GetExportedTypes().Select(t => t.Name);
        if (typeof(PhysicsWorld2D).Assembly.GetExportedTypes().Any(t => names.Contains(t.Name)))
            throw new Exception("Ambiguous public type in action2d");
        var world = new PhysicsWorld2D(new(0, 10));
        var ball = world.Create("ball", Vector2.Zero, Motion.Dynamic);
        ball.Circle(1);
        world.Step(1f / 60);
        if (ball.Position.Y <= 0) throw new Exception("Physics step failed");
    }
}
"""


def prefab_queries(app, level, copy):
    """Run all three queries on a disposable scene. Compare raw stdout across OSes."""
    doc = json.loads(level.read_bytes())
    first = doc["entities"][0]
    components = first.pop("components")
    doc["prefabs"] = {"base": {"components": components}, "child": {"prefab": "base"}}
    first["prefab"] = "child"
    copy.write_text(json.dumps(doc), encoding="utf-8")
    cli(app, "validate", "--scene", copy)
    outputs = []
    for flags in ([], ["--prefab", "base"], ["--entity", first["id"]]):
        output = subprocess.check_output(["dotnet", app, "scene", "--scene", copy, *flags], timeout=90)
        require(output.endswith(b"\n") and output.count(b"\n") == 1, flags)
        outputs.append(output)
    summary, prefab, entity = map(json.loads, outputs)
    require(summary["entityCount"] == len(doc["entities"]) and summary["prefabs"]["base"]["uses"] == 1, summary)
    require(prefab["components"] == components and prefab["entities"] == [first["id"]], prefab)
    require(entity["entity"] == first["id"] and set(entity["components"]) == set(components), entity)
    require(any(path.startswith("$.prefabs['base']") for path in entity["sources"].values()), entity)
    return hashlib.sha256(b"".join(outputs)).hexdigest()


def projects():
    with tempfile.TemporaryDirectory() as temp:
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        tool = sdk / "engine.dll"
        check_portable(tool, tool=True)
        templates = cli(tool, "templates")["templates"]
        require(set(templates) == {"starter", "relay", "sunpost", "skyway"}, templates)
        if not WINDOWS:
            check_blank(tool, Path(temp) / "blank-guide")
        manifest = {}
        from check_scenes import check
        from check_assets import check_assets
        queries = {"scene-tick-hashes": check(tool, Path(temp) / "scenes"),
                   "asset-bytes": check_assets(tool, Path(temp) / "assets")}
        for key in [*templates, "action2d"]:
            project = Path(temp) / ("New " + key)
            template = "sunpost" if key == "action2d" else key
            extra = ["--modules", "action2d"] if key == "action2d" else []
            cli(tool, "new", "--template", template, "--name", "TestGame", "--out", project, *extra)
            # Compare all relative names and every text byte, before adding test code or building.
            for file in project.rglob("*"):
                if file.is_file():
                    path = key + "/" + file.relative_to(project).as_posix()
                    manifest[path] = None if file.suffix == ".dll" else hashlib.sha256(file.read_bytes()).hexdigest()
            check_guide(project, template, extra)
            if key == "action2d":
                (project / "PhysicsProbe.cs").write_text(PHYSICS, encoding="utf-8")
            # Use the native Linux default and exercise the override on Windows.
            build(project, *(["-p:EngineHeadless=true"] if WINDOWS else []))
            app = binary(project, "TestGame", False)
            check_portable(app, sounds=template != "starter", render=True, window=True, images=template == "starter",
                           models=template == "skyway")
            data = project / "data"
            replay = data / "win.json"
            cli(app, "validate")
            queries[key + "-api"] = check_workflow(project, app, template)
            queries[key] = prefab_queries(app, data / "level.json", Path(temp) / f"{key}-scene.json")
            state = cli(app, "run", "--replay", replay)
            verify(app, data, template == "relay")
            trace = Path(temp) / f"{key}.jsonl"
            cli(app, "trace", "--replay", replay, "--out", trace)
            result = cli(app, "diff", "--before", trace, "--replay", replay)
            require(result["comparedTicks"] == state["tick"] + 1 and state["finished"], result)
            build(project, "-p:EngineHeadless=false")
            build(project, "-p:EngineHeadless=true", "--no-restore")
            if key == "starter":
                require("--clip" in cli(app, "--help")["commands"]["images"], "Missing --clip")
                fields = cli(app, "describe")["images"]["properties"]["images"]["additionalProperties"]["properties"]
                require("grid" in fields and "clips" in fields, "Missing image schema")
                from check_images import check_starter
                queries["starter-images"] = check_starter(project, Path(temp) / "published-images")
            print(f"{key} passed standalone checks")
        digest = hashlib.sha256(json.dumps([manifest, queries], sort_keys=True).encode()).hexdigest()
        print(f"Generated files ({len(manifest)}) and scene and image query digest {digest}")
        if "GITHUB_OUTPUT" in os.environ:
            with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
                print(f"projects={digest}", file=output)


PROBES = {"random": 600, "physics": 600, "camera": 600}


def trace_cases():
    yield "dock", 26, True
    yield "yard", 40, True
    yield "particles", 42, True
    yield "patrol", 56, True
    yield "shop", 10, True
    yield "collision", 6, True
    for name, runs in GAMES.items():
        for key, (tick, _) in runs.items():
            yield f"{name}-{key}", tick, True
    for name, tick in PROBES.items():
        yield name, tick, name == "random"


def record_parallel(target):
    guide = Path("docs/parallel.md").read_text(encoding="utf-8")
    program, = re.findall(r"^```csharp\n(.*?)\n```", guide, re.M | re.S)
    with tempfile.TemporaryDirectory() as root:
        project = Path(root) / "Lookouts"
        tool = Path("src/Engine.Tool/bin/Release/net10.0/engine.dll").resolve()
        cli(tool, "new", "--template", "starter", "--name", "Lookouts", "--out", project)
        (project / "Program.Windows.cs").unlink()
        (project / "Program.cs").write_text(program + "\n", encoding="utf-8")
        build(project, "-p:EngineHeadless=true")
        app = binary(project, "Lookouts", False)
        for workers in (1, 2, 4, 8):
            rows = subprocess.check_output(["dotnet", app, str(workers)], text=True, timeout=90).splitlines()
            require(len(rows) == 100, len(rows))
            for tick, row in enumerate(rows, 1):
                require(re.fullmatch(rf"{tick} [0-9]+ [0-9a-f]{{64}}", row), row)
            draws = {int(row.split()[1]) for row in rows}
            require(0 in draws and any(0 < n < 20 for n in draws), draws)
            if workers == 1:
                reference = rows
            require(rows == reference, f"Parallel sight queries differ at {workers} workers")
        trace = [dict(tick=int(tick), draws=int(n), hash=h) for tick, n, h in (line.split() for line in reference)]
        target.write_bytes(b"".join(json.dumps(row).encode() + b"\n" for row in trace))
        print("Sight queries matched serial draws and hashes for 100 ticks at 1, 2, 4 and 8 workers")


def record(folder):
    folder.mkdir(parents=True, exist_ok=True)
    record_parallel(folder / "parallel.jsonl")
    probe = Path("tests/PlatformProbe")
    build(probe)
    for name, tick, _ in trace_cases():
        target = folder / f"{name}.jsonl"
        if name == "dock":
            from check_collision3d import record_dock
            result = record_dock(target)
        elif name == "yard":
            from check_pathfinding import record_paths
            result = record_paths(target)
        elif name == "particles":
            from check_particles import record_particles
            result = record_particles(target)
        elif name == "patrol":
            from check_timing import record_timing
            result = record_timing(target)
        elif name == "shop":
            from check_ui import record_shop
            result = record_shop(target)
        elif name == "collision":
            from check_collision import record_collision
            result = record_collision(target)
        elif name in PROBES:
            options = ["--seed", "314159"] if name == "random" else []
            result = cli(binary(probe, "PlatformProbe", False), name, "trace", "--out", target,
                         "--to", str(tick), *options)
            # Counted frames alone could hide an unregistered or idle probe.
            lines = target.read_text(encoding="utf-8").splitlines()
            first, last = json.loads(lines[1]), json.loads(lines[-2])
            require(first["entities"] and first["entities"] != last["entities"], f"Inactive {name} probe")
            if name == "random":
                streams = last["resources"]["engine.random"]
                require(streams["seed"] == 314159 and set(streams["streams"]) == {"loot", "spawn"}, streams)
            elif name == "physics":
                motion = last["entities"][0]["components"]["probe.motion"]
                require(motion["collisions"] > 0 and motion["angle"] != 0, motion)
        else:
            game, replay = name.split("-")
            project = Path("samples") / game
            result = cli(binary(project, game), "trace", "--out", target,
                         "--replay", project / "data" / f"{replay}.json")
        require(result["tick"] == tick and result["ticks"] == tick + 1, result)
        print(f"{name} recorded {tick + 1} ticks")


def compare(before, after):
    require((before / "parallel.jsonl").read_bytes() == (after / "parallel.jsonl").read_bytes(),
            "Sight query draws or hashes differ between platforms")
    print("Sight queries matched across platforms for 100 ticks")
    dock = "dock-queries.jsonl"
    require((before / dock).read_bytes() == (after / dock).read_bytes(), "Dock collision queries differ")
    print("Dock collision queries matched, including blockers, contacts and filtered rays")
    queries = "yard-queries.jsonl"
    require((before / queries).read_bytes() == (after / queries).read_bytes(), "Yard path queries differ")
    print("Yard path queries matched, including partial routes and stored walks")
    particles = "particle-frames.jsonl"
    require((before / particles).read_bytes() == (after / particles).read_bytes(), "Particle frames differ")
    print("Nine detailed particle frames matched, including paused and stopped effects")
    layout = "shop-layout.jsonl"
    require((before / layout).read_bytes() == (after / layout).read_bytes(), "Shop button bounds differ")
    print("Shop button bounds matched at four sizes with the dialog open and closed")
    app = binary(Path("samples/Relay"), "Relay")
    # The yard guide records its alternative waiting policy alongside the main replay.
    for name, tick, required in [*trace_cases(), ("yard-wait", 81, True)]:
        file = f"{name}.jsonl"
        result = cli(app, "diff", "--before", before / file, "--after", after / file, codes=(0, 1))
        require(result["comparedTicks"] == tick + 1 and not result["conditions"], result)
        if result["ok"]:
            print(f"{name} matched {tick + 1} ticks")
        else:
            print(f"{name} first mismatch {json.dumps(result)}", flush=True)
            require(not required, f"{name} diverged at tick {result['tick']}")

    # Change just one resource value at tick 1, leaving the recorded hash alone.
    source = before / "Relay-hit.jsonl"
    lines = source.read_text(encoding="utf-8").splitlines()
    lines[2] = lines[2].replace('"speed":240', '"speed":241', 1)
    with tempfile.TemporaryDirectory() as temp:
        changed = Path(temp) / "changed.jsonl"
        changed.write_text("\n".join(lines) + "\n", encoding="utf-8")
        diff = cli(app, "diff", "--before", source, "--after", changed, codes=(1,))
        require(diff["tick"] == 1 and diff["differenceCount"] == 1 and diff["differences"][0]["path"] == "speed", diff)
        print("Changed RELAY speed rejected at tick 1")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    checks = parser.add_subparsers(dest="check", required=True)
    checks.add_parser("samples")
    checks.add_parser("projects")
    checks.add_parser("record").add_argument("folder", type=Path)
    diff = checks.add_parser("compare")
    diff.add_argument("before", type=Path)
    diff.add_argument("after", type=Path)
    args = parser.parse_args()
    if args.check == "samples":
        samples()
    elif args.check == "projects":
        projects()
    elif args.check == "record":
        record(args.folder)
    else:
        compare(args.before, args.after)
