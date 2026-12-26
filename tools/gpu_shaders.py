"""Rebuild and verify the embedded shaders with the pinned Microsoft DXC."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SHADERS = ROOT / "src/Engine.Gpu/Shaders"


def compile_all(dxc, out):
    for shader in ("Frame", "Sky", "Surface"):
        folder = SHADERS if shader == "Frame" else ROOT / "src/Engine.Direct3D11/Shaders"
        source = (folder / (shader + ".hlsl")).read_text(encoding="utf-8")
        (out / (shader + ".hlsl")).write_text(source, encoding="utf-8", newline="\n")
        for entry, profile, space in (("VSMain", "vs_6_0", 1), ("PSMain", "ps_6_0", 3)):
            # SDL maps the position attribute to TEXCOORD0 and vertex/fragment uniforms to sets 1/3.
            name = shader + ".hlsl"
            prefix = ""
            if shader != "Frame":
                prefix = shader
                name = "stage.tmp"
                stage = source.replace(": POSITION)", ": TEXCOORD0)")
                for slot in (0, 1):
                    stage = stage.replace(f"register(b{slot})", f"register(b{slot}, space{space})")
                (out / name).write_bytes(stage.encode())
            for target, flags in (("dxil", []), ("spv", ["-spirv"])):
                subprocess.run([dxc, "-T", profile, "-E", entry, "-O3", "-WX", *flags,
                                "-Fo", prefix + entry + "." + target, name], cwd=out, check=True)
    # Include the normalized source so even edits optimized away by DXC are detected.
    names = sorted(p.name for p in out.iterdir() if p.suffix in {".dxil", ".spv", ".hlsl"})
    lines = [hashlib.sha256((out / n).read_bytes()).hexdigest() + "  " + n for n in names]
    (out / "SHA256SUMS").write_bytes(("\n".join(lines) + "\n").encode())
    return [n for n in names if not n.endswith(".hlsl")] + ["SHA256SUMS"]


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
    print("Embedded GPU shaders match the frame and scene sources")


if __name__ == "__main__":
    main()
