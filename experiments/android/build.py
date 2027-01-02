"""Build both debug APKs on a Linux runner with an existing Android SDK."""
import hashlib
import os
import shutil
import struct
import subprocess
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OBJ = HERE / "obj"
APP = HERE / "app/Probe.csproj"
DLL = HERE / "desktop/bin/Release/net10.0/GpuProbe.dll"


def run(*args, **options):
    subprocess.run(args, check=True, cwd=ROOT, **options)


def prepare():
    work = OBJ / "reference"
    if work.exists():
        shutil.rmtree(work)
    data = work / "data"
    data.mkdir(parents=True)
    for name, folder in [("relay", "samples/Relay"), ("wick", "games/Wickwharf")]:
        source = ROOT / folder / "data"
        target = data / name
        target.mkdir()
        for file in ("win.json", "level.json"):
            shutil.copy(source/file, target)
    shutil.copy(ROOT/"samples/Relay/data/fonts.json", data)
    shutil.copy(ROOT/"samples/Relay/data/pickup.wav", data/"relay")
    shutil.copytree(ROOT/"assets/fonts", data/"fonts")
    shutil.copy(ROOT/"games/Wickwharf/data/models.json", data/"wick")
    shutil.copytree(ROOT/"games/Wickwharf/data/pier", data/"wick/pier")
    for notice in ["LICENSE", "src/Engine.Models/LICENSE-SharpGLTF.txt",
                   "src/Engine.Models/LICENSE-StbImageSharp.txt", "src/Engine.Tool/ACTION2D-NOTICES.txt",
                   "src/Engine.Gpu/LICENSE-SDL3-CS.txt"]:
        shutil.copy(ROOT/notice, data)
    env = dict(os.environ, SDL_VIDEO_DRIVER="offscreen")
    run("dotnet", "build", HERE/"desktop", "-c", "Release")
    run("dotnet", DLL, "check-rgb")
    run("dotnet", DLL, "record", work, env=env)
    run("dotnet", DLL, "check", work, env=env)
    for name in ("relay", "wick"):
        trace = data / (name + ".ticks")
        good = trace.read_bytes()
        lines = good.splitlines(keepends=True)
        lines[9] = b"0"*64 + b"\n"
        trace.write_bytes(b"".join(lines))
        bad = subprocess.run(["dotnet", DLL, "check", work], capture_output=True, env=env)
        trace.write_bytes(good)
        if bad.returncode != 1 or f"{name} differs at tick 10,".encode() not in bad.stderr:
            raise RuntimeError(f"{name} did not reject tick 10")
        print(name, "rejected deliberately corrupted tick 10")
    pack = OBJ / "probe.zip"
    with zipfile.ZipFile(pack, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(data.rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(work))
    (OBJ/"revision.txt").write_text(hashlib.sha256(pack.read_bytes()).hexdigest())
    print("Desktop references ready", flush=True)


def min_load_alignment(data):
    # Both packaged ABIs use little-endian ELF64.
    if not data.startswith(b"\x7fELF"):
        return None
    if data[4:6] != b"\x02\x01":
        raise ValueError("Expected little-endian ELF64")
    offset, = struct.unpack_from("<Q", data, 32)
    size, count = struct.unpack_from("<HH", data, 54)
    segments = [struct.unpack_from("<I44xQ", data, offset + i*size) for i in range(count)]
    return min((alignment for kind, alignment in segments if kind == 1), default=None)


def zip_alignment(stream, entry):
    if entry.compress_type != zipfile.ZIP_STORED:
        return None
    stream.seek(entry.header_offset + 26)
    name, extra = struct.unpack("<HH", stream.read(4))
    offset = stream.tell() + name + extra
    return offset & -offset


def inspect_alignments(path, rid):
    with zipfile.ZipFile(path) as package, path.open("rb") as stream:
        for entry in package.infolist():
            if not entry.filename.endswith(".so"):
                continue
            load = min_load_alignment(package.read(entry))
            alignment = zip_alignment(stream, entry)
            print("alignment", rid, entry.filename, hex(load) if load is not None else "-",
                  "stored" if alignment else "compressed", hex(alignment) if alignment else "-")
    sdk = os.getenv("ANDROID_HOME") or os.getenv("ANDROID_SDK_ROOT")
    tools = sorted((Path(sdk)/"build-tools").glob("*/zipalign")) if sdk else []
    tool = tools[-1] if tools else shutil.which("zipalign")
    if tool:
        check = subprocess.run([tool, "-c", "-P", "16", "-v", "4", path],
                               capture_output=True, text=True)
        print("zipalign", rid, "exit", check.returncode,
              [line for line in check.stdout.splitlines() if "Verification" in line])
    else:
        print("zipalign", rid, "unavailable")


def apk(rid, abi):
    run("dotnet", "build", APP, "-c", "Debug", "-r", rid, "-t:SignAndroidPackage")
    output = HERE / "app/bin/Debug/net10.0-android36.0" / rid
    signed, = output.glob("*-Signed.apk")
    result = OBJ / ("probe-" + rid + ".apk")
    shutil.copyfile(signed, result)
    with zipfile.ZipFile(result) as package:
        entries = package.infolist()
        libraries = [e.filename for e in entries if e.filename.startswith("lib/") and e.filename.endswith(".so")]
        if not libraries or any(not lib.startswith("lib/"+abi+"/") for lib in libraries):
            raise RuntimeError(f"Unexpected ABI in {rid}")
        for library in ["SDL3", "SDL3_ttf"]:
            if libraries.count(f"lib/{abi}/lib{library}.so") != 1:
                raise RuntimeError(f"Expected one native {library} in {rid}")
        if not any(e.filename.endswith("FreeType-FTL.TXT") for e in entries):
            raise RuntimeError("Missing third-party notices")
        print(result.name, result.stat().st_size, "bytes")
        for e in sorted(entries, key=lambda entry: -entry.file_size)[:5]:
            print("entry", rid, e.filename, e.file_size, "packed", e.compress_size)
    inspect_alignments(result, rid)
    print("Verified", abi, flush=True)


if __name__ == "__main__":
    if sys.argv[1:] not in ([], ["--desktop"]):
        sys.exit("Use build.py [--desktop]")
    prepare()
    if len(sys.argv) == 1:
        apk("android-x64", "x86_64")
        apk("android-arm64", "arm64-v8a")
