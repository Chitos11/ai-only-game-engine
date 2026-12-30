"""Build a clean starter with the Dewpost overlay and compare it with a console player."""
from pathlib import Path
import hashlib
import os
import shutil
import subprocess
import sys
import tempfile
from check import check

repo = Path(__file__).resolve().parents[2]
result = Path(sys.argv[1]).resolve()
result.parent.mkdir(parents=True, exist_ok=True)


def dotnet(*args):
    subprocess.run(["dotnet", *args], cwd=repo, check=True)


with tempfile.TemporaryDirectory() as directory:
    temp = Path(directory)
    app = temp / "Dewpost"
    probe = temp / "probe"
    os.environ["DEWPOST_HOME"] = str(temp / "unused")
    dotnet("run", "--project", "src/Engine.Tool", "-c", "Release", "-p:EnableWindowsTargeting=true",
           "--", "new", "--template", "starter", "--name", "Dewpost", "--out", app)
    shutil.copytree(repo / "games/Dewpost", app, dirs_exist_ok=True)
    dotnet("build", app, "-c", "Release", "-p:EngineHeadless=true")
    probe.mkdir()
    for file in Path(__file__).parent.glob("*.cs*"):
        shutil.copyfile(file, probe / file.name)
    dotnet("build", probe, "-c", "Release", "-p:Port=" + str(app))
    checker = probe / "bin/Release/net10.0/Checks.dll"
    dotnet(checker, app, "hash", result)
    # The approved M4-7b Payback run writes one LF-terminated state hash per tick.
    baseline = result.read_bytes()
    assert len(baseline.splitlines()) == 46859
    assert hashlib.sha256(baseline).hexdigest() == "08fc192b5a7b10932375c99fbe19678ab8f59759bbb9422ae79c009b3e1ef003"
    seed = temp / "initial"
    dotnet(checker, app, "seed", seed)
    check(app, temp, seed / "post.json")
    if len(sys.argv) == 3:
        images = Path(sys.argv[2])
        images.mkdir(parents=True, exist_ok=False)
        for path in temp.glob("*.png"):
            shutil.copyfile(path, images / path.name)
    if os.name == "nt":
        dotnet("build", app, "-c", "Release", "-p:EngineHeadless=false")
