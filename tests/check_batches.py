"""Check GPU batching. Supply an older tree to also compare pixels with its GPU binary."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def compare(baseline, timings):
    if baseline:
        subprocess.run(["dotnet", "build", baseline / "src/Engine.Gpu", "-c", "Release"], check=True)
    target = "net10.0-windows" if os.name == "nt" else "net10.0"
    probe = Path("tests/GpuProbe/bin/Release") / target
    if not timings:
        for value in (None, "0", "true", "1"):
            env = os.environ.copy()
            env.pop("ENGINE_GPU_DEBUG", None)
            if value is not None:
                env["ENGINE_GPU_DEBUG"] = value
            subprocess.run(["dotnet", probe / "GpuProbe.dll", "debug-mode", str(value == "1")],
                           env=env, check=True)
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        runs = [(probe, "check")]
        if baseline:
            previous = root / "previous"
            shutil.copytree(probe, previous)
            shutil.copyfile(baseline / "src/Engine.Gpu/bin/Release/net10.0/Engine.Gpu.dll",
                            previous / "Engine.Gpu.dll")
            runs = [(previous, "record"), (probe, "compare")]
        for folder, mode in runs:
            if timings:
                print(mode, flush=True)
                subprocess.run(["dotnet", folder / "GpuProbe.dll", "batch-cost"],
                               env=dict(os.environ, ENGINE_GPU_DEBUG="0"), check=True)
            else:
                debug = dict(os.environ, ENGINE_GPU_DEBUG="1")
                subprocess.run(["dotnet", folder / "GpuProbe.dll", "batches", mode, root],
                               env=debug, check=True)
                subprocess.run(["dotnet", folder / "GpuProbe.dll", "render", root / mode],
                               env=debug, check=True)
        if baseline and not timings:
            for game in ("relay", "sunpost", "skyway", "starter"):
                image = game + ".rgba"
                if (root / "record" / image).read_bytes() != (root / "compare" / image).read_bytes():
                    raise RuntimeError(f"Rendered pixels changed in {game}")
            print("All four reference frames match the pre-batching renderer")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path, nargs="?")
    parser.add_argument("--timings", action="store_true")
    args = parser.parse_args()
    if args.timings and not args.baseline:
        parser.error("--timings requires a baseline")
    compare(args.baseline, args.timings)
