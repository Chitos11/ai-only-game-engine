"""Check a fresh standalone game, keeping the generator and engine outside it."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

here = Path(__file__).resolve().parent
repo = here.parents[1]
digest = Path(sys.argv[1]).resolve()
digest.parent.mkdir(exist_ok=True, parents=True)
python = [sys.executable, "-B", "-X", "utf8"]


def run(*args, cwd):
    subprocess.run(args, cwd=cwd, check=True)


with tempfile.TemporaryDirectory() as directory:
    root = Path(directory)
    project = root / "Bellwake"
    run("dotnet", "run", "--project", "src/Engine.Tool", "-c", "Release", "-p:EnableWindowsTargeting=true",
        "--", "new", "--template", "starter", "--name", "Bellwake", "--out", project, cwd=repo)
    shutil.copytree(repo / "games/Bellwake", project, dirs_exist_ok=True)
    run("dotnet", "build", "-c", "Release", "-p:EngineHeadless=true", cwd=project)
    if os.name == "nt":
        run("dotnet", "build", "-c", "Release", cwd=project)

    test = root / "Test"
    shutil.copytree(here, test, ignore=shutil.ignore_patterns("obj", "bin", "__pycache__"))
    run("dotnet", "build", "-c", "Release", cwd=test)
    probe = test / "bin/Release/net10.0/Probe.dll"
    run("dotnet", probe, "combat", cwd=project)
    hashes = root / "ticks.txt"
    run("dotnet", probe, "replay", "data/win.json", hashes, cwd=project)
    run("dotnet", probe, "bot", "10", cwd=project)
    run(*python, here / "check.py", project, cwd=repo)
    run(*python, here / "window.py", project, cwd=repo)
    shutil.copyfile(hashes, digest)
