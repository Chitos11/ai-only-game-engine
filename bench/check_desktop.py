"""Publish the actual benchmark starters in the Windows job. Keep all output temporary."""
from pathlib import Path
import subprocess
import tempfile

from fixtures import GAMES, SAMPLES, configure_game


def check():
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        sdk = root / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        for task in GAMES:
            project = root / task
            subprocess.run(["dotnet", sdk / "engine.dll", "new", "--template", SAMPLES.get(task, "starter"),
                            "--name", "Game", "--out", project], check=True)
            configure_game(project, task)
            bundle = root / (task + "-publish")
            subprocess.run(["dotnet", "publish", "-c", "Release", "-p:EngineHeadless=false", "-o", bundle],
                           cwd=project, check=True)
            game = bundle / "Game.dll"
            verify = ["verify", "--replay", "data/win.json", "--checks", "data/checks.json"]
            if task == "engine-dash":
                verify = ["verify", "--replay", "data/hit.json", "--entity", "player", "--checks", "data/checks.json"]
            subprocess.run(["dotnet", game, *verify], cwd=bundle, check=True)
            shader = ["--renderer", "warp", "--shader", "data/Prism.hlsl"] if task == "engine-gate3d" else []
            frame = bundle / "preview.png"
            subprocess.run(["dotnet", game, "capture", "--replay", "data/win.json", "--ticks", "15",
                            "--out", frame, *shader], cwd=bundle, check=True)
            if not frame.read_bytes().startswith(b"\x89PNG\r\n\x1a\n"):
                raise ValueError(task + " produced an invalid frame")
            print(task, "desktop publish, verify and capture passed")


if __name__ == "__main__":
    check()
