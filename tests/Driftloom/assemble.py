"""Assemble a game against the public DLLs from two fresh engine projects."""
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

repo = Path(__file__).resolve().parents[2]


def make(project):
    if project.exists():
        raise FileExistsError("Choose an unused destination for Driftloom.")
    tool = repo / "src" / "Engine.Tool"
    subprocess.run(["dotnet", "build", tool, "-c", "Release", "-p:EnableWindowsTargeting=true"], check=True)
    engine = tool / "bin" / "Release" / "net10.0" / "engine.dll"

    def create(template, directory):
        subprocess.run(["dotnet", engine, "new", "--template", template, "--name", directory.name,
                        "--out", directory], check=True)

    create("skyway", project)
    with tempfile.TemporaryDirectory() as tmp:
        library = Path(tmp) / "ThreadPack"
        create("starter", library)
        shutil.copy2(library / "lib" / "Engine.TwoD.dll", project / "lib")
    shutil.copytree(repo / "games" / "Driftloom", project, dirs_exist_ok=True)
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-p:EngineHeadless=true"], check=True)
    return project / "bin" / "Release" / "net10.0" / "Driftloom.dll"


if __name__ == "__main__":
    make(Path(sys.argv[1]).resolve() / "Driftloom")
