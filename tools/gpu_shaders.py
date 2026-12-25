"""Rebuild and verify the four embedded shaders with the pinned Microsoft DXC."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SHADERS = ROOT / "src/Engine.Gpu/Shaders"


def compile_all(dxc, out):
    source = (SHADERS / "Frame.hlsl").read_text(encoding="utf-8").encode()
    (out / "Frame.hlsl").write_bytes(source)
    for entry, profile in (("VSMain", "vs_6_0"), ("PSMain", "ps_6_0")):
        for target, flags in (("dxil", []), ("spv", ["-spirv"])):
            subprocess.run([dxc, "-T", profile, "-E", entry, "-O3", "-WX", *flags,
                            "-Fo", entry + "." + target, "Frame.hlsl"], cwd=out, check=True)
    # Include the normalized source so even edits optimized away by DXC are detected.
    names = sorted(p.name for p in out.iterdir() if p.suffix in {".dxil", ".spv", ".hlsl"})
    lines = [hashlib.sha256((out / n).read_bytes()).hexdigest() + "  " + n for n in names]
    (out / "SHA256SUMS").write_bytes(("\n".join(lines) + "\n").encode())
    return [n for n in names if n != "Frame.hlsl"] + ["SHA256SUMS"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--dxc", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        if args.dxc:
            dxc = args.dxc.resolve()
        else:
            sys.path.insert(0, str(ROOT / "experiments/platform"))
            import run
            dxc = run.prepare(root) / ("dxc.exe" if sys.platform == "win32" else "dxc")
        out = root / "out"
        out.mkdir()
        for name in compile_all(dxc, out):
            actual = (out / name).read_bytes()
            destination = SHADERS / name
            if args.check:
                if not destination.is_file() or destination.read_bytes() != actual:
                    raise SystemExit(f"Stale GPU shader {name}. Run python3 tools/gpu_shaders.py")
            else:
                destination.write_bytes(actual)
    print("Embedded GPU shaders match Frame.hlsl")


if __name__ == "__main__":
    main()
