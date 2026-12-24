"""Create independent starting trees. Only the grader sees the probes."""
from hashlib import sha256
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
TASKS = ("shared-feature", "shared-bug", "engine-save", "engine-regression")
API = {
    "engine": "Runner의 Step(int)으로 입력하고 Cell, Score, Won으로 상태를 읽어.",
    "godot": "메인 씬의 Runner 루트에서 step(int)로 입력하고 cell, score, won으로 상태를 읽어.",
}


def prompt(task, engine):
    return (HERE / "prompts" / f"{task}.md").read_text(encoding="utf-8").format(api=API[engine])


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


def core_library(session, directory):
    # Build outside the original Git tree, with no SourceLink, commit or PDB.
    source = directory / "Core"
    source.mkdir()
    for pattern in ("*.cs", "*.csproj"):
        for path in (ROOT / "src/Engine.Core").glob(pattern):
            shutil.copyfile(path, source / path.name)
    shutil.copyfile(ROOT / "Directory.Build.props", source / "Directory.Build.props")
    session.call(source, "dotnet", "build", "-c", "Release", "-p:DebugType=None",
                 "--disable-build-servers", "-o", "out")
    return source / "out/Engine.Core.dll"


def seed_engine(session, seed):
    paths = session.call(ROOT, "git", "ls-files", "-z", "--", ".", ":!bench", ":!ai", ":!.github").stdout
    for name in paths.rstrip("\0").split("\0"):
        path = seed / name
        path.parent.mkdir(parents=True, exist_ok=True)
        data = (ROOT / name).read_bytes()
        # An exported benchmark shouldn't advertise the repository containing the solutions.
        path.write_bytes(data.replace(b"Chitos11/ai-only-game-engine", b"example/delivery"))
    replace(seed / CLOCK, "_fraction %= 100;", "if (steps > 0) _fraction = 0;")


def prepare(session, directory, task, engine):
    seed = directory / "seed"
    seed.mkdir()
    if task == "engine-regression":
        seed_engine(session, seed)
    elif engine == "godot":
        for name in ("project.godot", "Runner.tscn", "Runner.gd"):
            shutil.copyfile(START / name, seed / name)
        if task == "shared-bug":
            replace(seed / "Runner.gd", " and score == 0", "")
    else:
        (seed / "lib").mkdir()
        shutil.copyfile(core_library(session, directory), seed / "lib/Engine.Core.dll")
        shutil.copyfile(ROOT / "LICENSE", seed / "lib/LICENSE")
        names = ("Trip.cs", "delivery.json") if task == "engine-save" else ("Runner.cs",)
        for name in ("Game.csproj", *names):
            shutil.copyfile(START / name, seed / name)
        if task == "shared-bug":
            replace(seed / "Runner.cs", " && Score == 0", "")
    work = shutil.copytree(seed, directory / "work")
    if task == "engine-regression":
        session.call(work, "git", "init", "--quiet", "--template=", "-b", "attempt")
        session.call(work, "git", "add", "--all")
        session.call(work, "git", "-c", "user.name=Pilot", "-c", "user.email=pilot@example.invalid",
                     "commit", "--quiet", "--no-gpg-sign", "-m", "Starting game engine")
    audit(session, work, task)
    return work


def audit(session, work, task):
    if work.is_relative_to(ROOT) or not work.is_dir():
        raise ValueError("work tree inside repository")
    if task == "engine-regression":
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
