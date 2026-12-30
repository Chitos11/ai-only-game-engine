"""Create independent starting trees. Only the grader sees the probes."""
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
START = HERE / "start"
GODOT = "4.8-stable"
BINARY = "Godot_v4.8-stable_linux.x86_64"
URL = f"https://github.com/godotengine/godot/releases/download/{GODOT}/{BINARY}.zip"
ARCHIVE_SHA = "df6cc1aa1dab73ae61bfe9607a4cbcd8e9d8312f1c2792bc7234c2c3bb3b8893"
BINARY_SHA = "282e94c68452b889e85f8ce42bc08ddc3bab8fce0633c567ddd4856c02e1942a"
CLOCK = Path("src/Engine.Core/GameTime.cs")
TESTS = Path("tests/Engine.Tests")
HARBOR = ("shared-gate", "shared-sight", "shared-crate", "shared-save")
RIDGE = ("shared-shield", "shared-stage")
LIBRARY = ("engine-regression", "engine-order", "engine-memo", "engine-longdiff")
GAMES = ("engine-platform", "engine-loot", "engine-dash", "engine-trace",
         "engine-rooms", "engine-gate3d", "engine-links")
SAMPLES = {"engine-dash": "relay", "engine-platform": "sunpost", "engine-gate3d": "skyway"}
TASKS = ("shared-feature", "shared-bug", "engine-save", *LIBRARY, *HARBOR, *RIDGE, *GAMES)
MAKE = ("make-arena", "make-idle", "make-loft")
API = {
    "engine": "Demo의 Input은 Left, Right, Up, Down이고, Player와 Enemy의 X, Y 및 Score, Lives, Won을 유지해.",
    "godot": "Runner의 입력 액션은 left, right, up, down이고, Player와 Enemy의 position 및 루트의 score, lives, won을 유지해.",
}


def prompt(task, engine):
    prompts = HERE / "prompts"
    text = (prompts / f"{task}.md").read_text(encoding="utf-8")
    if task in MAKE:
        return text + "\n" + (prompts / "make.md").read_text(encoding="utf-8")
    if task in HARBOR + RIDGE:
        base = "harbor" if task in HARBOR else "ridge"
        return text + "\n" + (prompts / f"{base}.md").read_text(encoding="utf-8")
    return text.format(api=API[engine])


def godot(session, directory):
    tools = directory / "tools"
    tools.mkdir(exist_ok=True)
    path = tools / "godot"
    if path.exists():
        if path.is_symlink() or sha256(path.read_bytes()).hexdigest() != BINARY_SHA:
            raise ValueError("Godot binary digest")
        return path
    archive = directory / "godot.zip"
    if "GODOT_ZIP" in os.environ:
        archive = Path(os.environ["GODOT_ZIP"]).resolve()
    else:
        session.call(directory, "curl", "-fsSL", "--retry", "2", "--proto", "=https",
                     "--proto-redir", "=https", "-o", archive, URL)
    if sha256(archive.read_bytes()).hexdigest() != ARCHIVE_SHA:
        raise ValueError("Godot ZIP digest")
    with zipfile.ZipFile(archive) as z:
        binary = z.read(BINARY)
    if sha256(binary).hexdigest() != BINARY_SHA:
        raise ValueError("Godot binary digest")
    path.write_bytes(binary)
    path.chmod(0o700)
    version = session.call(directory, path, "--version").stdout.strip()
    if version != "4.8.stable.official.6b1d9928d":
        raise ValueError("Godot version")
    return path


def replace(path, old, new):
    data = path.read_text()
    if data.count(old) != 1:
        raise ValueError(f"outdated fixture: {path.name}")
    path.write_text(data.replace(old, new))


def export_engine(session, seed):
    paths = session.call(ROOT, "git", "ls-files", "-z", "--", ".", ":!bench", ":!ai", ":!.github",
                         ":!games", ":!tests/Bellwake", ":!tests/Dewpost", ":!tests/Driftloom",
                         ":!docs/*roadmap*.md", ":!docs/issue-review.md").stdout
    for name in paths.rstrip("\0").split("\0"):
        path = seed / name
        path.parent.mkdir(parents=True, exist_ok=True)
        data = (ROOT / name).read_bytes()
        if name in ("README.md", "docs/drive.md"):
            from manuals import public_text
            data = public_text(data.decode()).encode()
        # An exported benchmark shouldn't advertise the repository containing the solutions.
        path.write_bytes(data.replace(b"Chitos11/ai-only-game-engine", b"example/delivery"))


def build_tool(session, directory):
    # Build the stock generator outside Git so the DLLs carry no original paths or commit.
    source = directory / "generator"
    export_engine(session, source)
    session.call(source, "dotnet", "build", "src/Engine.Tool", "-c", "Release",
                 "-p:DebugType=None", "-p:EnableWindowsTargeting=true", "--disable-build-servers")
    return source / "src/Engine.Tool/bin/Release/net10.0/engine.dll"


def create_game(session, directory, seed, task):
    tool = os.environ.get("PILOT_ENGINE_TOOL") or build_tool(session, directory)
    template = SAMPLES.get(task, "starter")
    session.call(directory, "dotnet", tool, "new", "--template", template, "--name", "Game", "--out", seed)
    if task in GAMES:
        configure_game(seed, task)
        return
    if task != "engine-save":
        # Board, Harbor and Ridge replace the entire starter scene, controls and view.
        # Drop both hooks into the discarded DemoFrame, including the starter's play session.
        (seed / "DemoFrame.cs").unlink()
        program = seed / "Program.cs"
        source = program.read_text()
        start = source.index("    private static PlaySession<Demo, Input> CreateSession(")
        end = source.index("    [STAThread]", start)
        replace(program, source[start:end], "")
        replace(program, "        DrawFrame = DemoFrame.Draw,\n", "")
        replace(program, '        Window = SdlWindow.Command<Demo, Input>("First run", DemoFrame.Size, Controls, CreateSession, images: Images),\n', "")
        # These views keep their own Draw(Graphics, Demo) instead of the starter's bitmap set.
        replace(program, "        Capture = Capture\n",
                "        Capture = (game, path) => GameWindow.SavePng(Size, path, g => Draw(g, game))\n")
    if task in HARBOR + RIDGE:
        add_game(seed, task, "engine")
        return
    rules = START / ("save" if task == "engine-save" else "board")
    shutil.copytree(rules, seed, dirs_exist_ok=True)
    if task == "shared-bug":
        replace(seed / "Demo.cs", "Collect();\n        Remember();", "Remember();\n        Collect();")


def configure_game(seed, task):
    if task == "engine-platform":
        replace(seed / "CourierGame.cs", "string[] Rows)", "string[] Rows, bool Ferry = false)")
        scene = json.loads((seed / "data/level.json").read_text())
        scene["resources"]["sunpost.map"]["ferry"] = True
        (seed / "data/ferry.json").write_text(json.dumps(scene, indent=2))
    if task in SAMPLES:
        return
    rules = START / task.removeprefix("engine-")
    shutil.copytree(rules, seed, dirs_exist_ok=True)
    demo = seed / "Demo.cs"
    replace(demo, "internal readonly record struct Input(bool Right);\n", "")
    replace(demo, "sealed class Demo", "sealed partial class Demo")
    replace(demo, 'registry.Register<Position>', 'RegisterGame(registry);\n        registry.Register<Position>')
    replace(demo, "if (input.Right)", "Advance(input);\n        if (input.Right)")
    replace(demo, "goal = Goal,", "goal = Goal, game = State,")
    if task == "engine-links":
        replace(demo, "world.Entities.Count != 1", "world.Entities.Count(e => e.Has<Position>()) != 1")
        replace(demo, '''else if (!world.Entities[0].Has<Position>())
                errors.EntityError(world.Entities[0].Id, "starter.position", "Provide a starting position.");''',
                "ValidateLinks(world, errors);")
    else:
        replace(demo, "        });", "        });\n        StartRound();")
    if task == "engine-loot":
        replace(seed / "AGENTS.md", """This template has no random resource. To support --seed, supply GameCli.LoadWithSeed and
initialize engine.random from the supplied seed. V2 restores it automatically.""",
                "Use --seed to initialize engine.random. V2 restores the recorded seed automatically.")
        replace(seed / "Program.cs", "        Inspect =", """        LoadWithSeed = (file, seed) =>
        {
            var game = new Demo(File.ReadAllText(file));
            game.World.SetResource(new Engine.Core.RandomStreams(seed));
            return game;
        },
        Inspect =""")


def add_game(seed, task, engine):
    source = START / ("harbor" if task in HARBOR else "ridge")
    shutil.copytree(source / engine, seed, dirs_exist_ok=True)
    cs = engine == "engine"
    if not cs:
        shutil.copyfile(START / "project.godot", seed / "project.godot")
        replace(seed / "project.godot", '"Delivery"', f'"{source.name.title()}"')
        if task in RIDGE:
            replace(seed / "project.godot", "[input]", '[display]\nwindow/size/viewport_width=76\n'
                    'window/size/viewport_height=52\nwindow/size/window_width_override=760\n'
                    'window/size/window_height_override=520\nwindow/stretch/mode="canvas_items"\n\n'
                    '[input]\npause={"deadzone":0.5,"events":[Object(InputEventKey,"physical_keycode":80)]}')
    if task == "shared-crate":
        if cs:
            replace(seed / "Dock.cs", "chain[^1].X + dx;", "first.X + dx;")
        else:
            replace(seed / "Dock.gd", "chain[-1].position + direction", "first.position + direction")
    if task == "shared-shield":
        if cs:
            replace(seed / "Demo.cs", "if (input.Pause) return;\n        Clock.Advance();",
                    "Clock.Advance();\n        if (input.Pause) return;")
        else:
            replace(seed / "Runner.gd", 'if Input.is_action_pressed("pause"):\n        return\n    advance()',
                    'advance()\n    if Input.is_action_pressed("pause"):\n        return')
    if task == "shared-save":
        if cs:
            shutil.copyfile(source / "Slot.cs", seed / "Slot.cs")
            shutil.copyfile(source / "legacy.json", seed / "data/legacy.json")
        else:
            shutil.copyfile(source / "legacy.cfg", seed / "legacy.cfg")
            with (seed / "Runner.gd").open("a") as f:
                f.write("\n\n" + (source / "slot.gd").read_text())


def prepare(session, directory, task, engine):
    seed = directory / "seed"
    if task in MAKE:
        from make_games import blank
        blank(session, directory, seed, engine)
    elif task in LIBRARY:
        export_engine(session, seed)
        if task == "engine-regression":
            replace(seed / CLOCK, "_fraction %= 100;", "if (steps > 0) _fraction = 0;")
        else:
            from library import seed_project
            seed_project(task, seed)
    elif engine == "godot" and task in HARBOR + RIDGE:
        add_game(seed, task, engine)
    elif engine == "godot":
        seed.mkdir()
        for name in ("project.godot", "Runner.tscn", "Runner.gd"):
            shutil.copyfile(START / name, seed / name)
        if task == "shared-bug":
            replace(seed / "Runner.gd", "collect()\n    remember()", "remember()\n    collect()")
    else:
        create_game(session, directory, seed, task)
    work = shutil.copytree(seed, directory / "work")
    if task in LIBRARY:
        session.call(work, "git", "init", "--quiet", "--template=", "-b", "attempt")
        session.call(work, "git", "add", "--all")
        session.call(work, "git", "-c", "user.name=Pilot", "-c", "user.email=pilot@example.invalid",
                     "commit", "--quiet", "--no-gpg-sign", "-m", "Starting game engine")
    audit(session, work, task)
    return work


def audit(session, work, task):
    if work.is_relative_to(ROOT) or not work.is_dir():
        raise ValueError("work tree inside repository")
    if task in LIBRARY:
        if (session.call(work, "git", "rev-list", "--count", "--all").stdout.strip() != "1"
                or session.call(work, "git", "remote").stdout.strip()
                or session.call(work, "git", "status", "--porcelain").stdout):
            raise ValueError("expected clean root commit with no remotes")
    elif (work / ".git").exists():
        raise ValueError("unexpected repository")
    banned = {"bench", "answers.py", "probes", "grade.py", "Board.gd", "Board.cs", "Clock.cs", "Save.cs"}
    for path in work.rglob("*"):
        if path.is_symlink() or path.name in banned:
            raise ValueError("unexpected starter file")
        if path.is_file():
            data = path.read_bytes()
            if os.fsencode(ROOT) in data or b"Chitos11/ai-only-game-engine" in data:
                raise ValueError("source path in starter")
