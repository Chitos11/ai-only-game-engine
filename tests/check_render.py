"""Run in a fresh process without a window. No third-party image decoder or SDL environment setup."""
import binascii
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zlib

from check_platform import binary, require, verify, WINDOWS

SAMPLES = {"skyway": (190, 1024, 636), "relay": (267, 1200, 760), "sunpost": (205, 960, 640), "starter": (0, 800, 450)}
ENV = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SDL_VIDEO_DRIVER"}}


def call(app, *args, error=None, env=ENV):
    p = subprocess.run(["dotnet", app, *args], capture_output=True, encoding="utf-8", env=env, timeout=90)
    require(p.returncode == (2 if error else 0), (app.name, args, p.returncode, p.stderr[-600:]))
    result = json.loads(p.stderr if error else p.stdout)
    if error:
        require(not result["ok"] and error.lower() in result["error"].lower(), result)
    else:
        require(result["ok"], result)
    return result


def decode(path, width, height):
    data = path.read_bytes()
    require(data[:8] == b"\x89PNG\r\n\x1a\n", "PNG signature")
    pos = 8
    compressed = bytearray()
    while pos < len(data):
        size, kind = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + size
        payload = data[pos + 8:end]
        require(binascii.crc32(data[pos + 4:end]) == struct.unpack_from(">I", data, end)[0], "PNG CRC")
        if kind == b"IHDR":
            require(struct.unpack(">IIBBBBB", payload) == (width, height, 8, 6, 0, 0, 0), "RGBA8 header")
        if kind == b"IDAT":
            compressed.extend(payload)
        pos = end + 4
    require(kind == b"IEND" and pos == len(data), "PNG end")
    raw = zlib.decompress(compressed)
    stride = 1 + width * 4
    require(len(raw) == height * stride and not any(raw[::stride]), "Unfiltered scanlines")
    return b"".join(raw[i + 1:i + stride] for i in range(0, len(raw), stride))


def check_game(app, name, out, reference=None):
    tick, w, h = SAMPLES[name]
    data = app.parent / "data"
    options = ["--scene", data / "level.json", "--replay", data / "win.json"]
    desc = call(app, "describe")
    require("render" in desc["commands"] and "fonts" in desc, "Missing render or fonts schema")
    out.mkdir(parents=True, exist_ok=True)
    png = out / (name + ".png")
    times = []
    for i in range(2):
        path = png if i == 0 else out / (name + "-again.png")
        start = time.monotonic()
        result = call(app, "render", *options, "--ticks", str(tick), "--out", path)
        times.append(round((time.monotonic() - start) * 1000, 1))
        require(result["image"] == str(path.resolve()) and result["driver"] and result["device"], result)
        require((result["width"], result["height"]) == (w, h) and result["hashChecked"], result)
        require(not any(result.get(k) for k in ("skippedText", "truncatedLines", "missingFonts",
                                                "missingCodePoints", "warnings")), result)
        require(path.read_bytes() == png.read_bytes(), "PNG is not deterministic")
    rgba = decode(png, w, h)
    if reference:
        require(rgba == (reference / (name + ".rgba")).read_bytes(), name + " differs from FrameDevice")
    print(f"render {name} {w}x{h} first/second ms {times}", flush=True)
    for n in (tick, 0, 5000):
        args = [*options, "--ticks", str(n)]
        if n != tick:
            result = call(app, "render", *args, "--size", "321x179", "--out", out / f"{name}-{n}.png")
            decode(out / f"{name}-{n}.png", 321, 179)
        state = call(app, "run", *args)
        require(all(result[k] == state[k] for k in ("tick", "finished", "state")), (name, n, result))
        require(result["finished"] == (n == 5000) and not result.get("warnings"), result)


NATIVE = {"linux-x64": ["libSDL3.so", "libSDL3_ttf.so"], "win-x64": ["SDL3.dll", "SDL3_ttf.dll"]}
NOTICES = ["LICENSE-SDL.txt", "LICENSE-SDL3-CS.txt", "LICENSE-SDL_ttf.txt"]
FONTS = {"NotoSansKR-Regular.otf": "69975a0ac8472717870aefeab0a4d52739308d90856b9955313b2ad5e0148d68",
         "LICENSE": "6a73f9541c2de74158c0e7cf6b0a58ef774f5a780bf191f2d7ec9cc53efe2bf2"}
TEMPLATES = [*SAMPLES, "action2d"]


def inventory(folder, generated=False):
    expected = ({f"lib/native/{rid}/{file}" for rid, files in NATIVE.items() for file in files}
                if generated else set(NATIVE["win-x64" if WINDOWS else "linux-x64"]))
    files = {f.relative_to(folder).as_posix() for f in folder.rglob("*") if f.is_file()
             and (f.name.startswith("libSDL") or f.name in NATIVE["win-x64"] or "native" in f.parts[-3:])}
    require(files == expected, (expected, files))
    for name in NOTICES + ["data/fonts/NOTICE.txt", "data/fonts.json"]:
        require((folder / name).stat().st_size, name)
    for name, digest in FONTS.items():
        require(hashlib.sha256((folder / "data/fonts" / name).read_bytes()).hexdigest() == digest, name)


def failure(app, folder, message, *args, env=ENV, filename="bad.png"):
    before = set(folder.iterdir())
    call(app, "render", *args, "--out", folder / filename, error=message, env=env)
    require(before == set(folder.iterdir()), "Failed render left a file")


def diagnostics(app, folder):
    folder.mkdir()
    for size in ("0x100", "3", "-1x2", "200x50x3", "1x16385"):
        failure(app, folder, "16384" if size == "1x16385" else "WxH", "--size", size)
    call(app, "render", error="--out")
    failure(app, folder, ".png", filename="photo.jpg")
    existing = folder / "occupied.png"
    existing.write_bytes(b"original")
    failure(app, folder, "exists", filename=existing.name)
    require(existing.read_bytes() == b"original", "Overwrote existing PNG")
    if not WINDOWS:
        failure(app, folder, "lavapipe", env=dict(ENV, VK_DRIVER_FILES=str(folder / "absent.json")))
        failure(app, folder, "SDL", env=dict(ENV, SDL_VIDEO_DRIVER="invalid-driver"))

    config = app.parent / "data/fonts.json"
    original = config.read_bytes()
    config.write_text('{\n"fonts":[}', encoding="utf-8")
    failure(app, folder, "line 2")
    for file in ("data/missing.otf", "../outside.ttf", str(existing), "data/level.json"):
        config.write_text(json.dumps({"fonts": [{"name": "A", "file": file}]}), encoding="utf-8")
        failure(app, folder, "fonts[0]")
    if not WINDOWS:
        (config.parent / "external").symlink_to(existing)
        config.write_text(json.dumps({"fonts": [{"name": "A", "file": "data/external"}]}), encoding="utf-8")
        failure(app, folder, "symbolic")
    config.unlink()
    skipped = call(app, "render", "--out", folder / "skipped.png")
    require(skipped["skippedText"] and "data/fonts.json" in skipped["warnings"][0], "Skipped text")
    entry = json.loads(original)["fonts"][0]
    entry["name"] = "Replacement"
    config.write_text(json.dumps({"fonts": [entry]}), encoding="utf-8")
    alias = call(app, "render", "--out", folder / "alias.png")
    require(alias["missingFonts"] and alias["fallbacks"] and alias["warnings"] and not alias["skippedText"], "Alias")
    shutil.copyfile("artifacts/fonts/DejaVuSansMono.ttf", config.parent / "test.ttf")
    fonts = json.loads(original)
    for spec in fonts["fonts"]:
        spec["file"] = "data/test.ttf"
    config.write_text(json.dumps(fonts), encoding="utf-8")
    missing = call(app, "render", "--out", folder / "missing.png")
    require(missing["warnings"] and missing["missingCodePoints"] and not missing["missingFonts"]
            and all(cp.startswith("U+") for cp in missing["missingCodePoints"]), "Missing Hangul")
    config.write_bytes(original)
    normal = call(app, "render", "--out", folder / "normal.png")
    require(not normal.get("warnings") and normal["syntheticBoldFonts"], "Default bold")
    for name in NATIVE["win-x64" if WINDOWS else "linux-x64"]:
        (app.parent / name).unlink()
    call(app, "run")
    verify(app, app.parent / "data", True)
    call(app, "frame")
    failure(app, folder, "SDL")
    print("Output, device, font diagnostics and CLI without native libraries passed", flush=True)


def fingerprint(projects):
    hashes = {}
    for f in projects.rglob("*"):
        require(not f.is_symlink(), "Unexpected link in project")
        if f.is_file():
            hashes[f.relative_to(projects).as_posix()] = hashlib.sha256(f.read_bytes()).hexdigest()
    return hashlib.sha256(json.dumps(hashes, sort_keys=True).encode()).hexdigest()


def publish(project, out, config):
    subprocess.run(["dotnet", "publish", project, "-c", "Release", "--configfile", config,
                    "-o", out, "-v:q"], check=True, timeout=180)
    return out / "TestGame.dll"


def standalone(projects, work, images=None, reference=None):
    config = work / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")
    # Include the producer's save in the project digest and continue it on the opposite OS.
    probe = work / "journey"
    shutil.copytree(projects / "sunpost", probe)
    shutil.copyfile("tests/JourneyProbe.cs", probe / "JourneyProbe.cs")
    subprocess.run(["dotnet", "build", probe, "-c", "Release", "--configfile", config, "-v:q",
                    "-p:StartupObject=JourneyProbe", "-p:EngineHeadless=true"], check=True, timeout=180)
    subprocess.run(["dotnet", binary(probe, "TestGame", False), projects / "journey-v2.json",
                    "write" if images else "read"], check=True, timeout=60)
    for key in TEMPLATES:
        name = "sunpost" if key == "action2d" else key
        project = work / key
        shutil.copytree(projects / key, project)
        inventory(project, generated=True)
        app = publish(project, work / ("publish-" + key), config)
        built = binary(project, "TestGame")
        inventory(built.parent)
        inventory(app.parent)
        # The generated game and its published build must ship the exact device
        # implementation tested by the local probe, including its debug default.
        gpu = (project / "lib/Engine.Gpu.dll").read_bytes()
        for folder in (built.parent, app.parent):
            require((folder / "Engine.Gpu.dll").read_bytes() == gpu, "Changed game GPU runtime")
        if images:
            probe = binary(Path("tests/GpuProbe"), "GpuProbe")
            require((probe.parent / "Engine.Gpu.dll").read_bytes() == gpu, "Changed generated GPU runtime")
        call(built, "render", "--out", work / (key + "-build.png"))
        results = work / ("images-" + key)
        check_game(app, name, results, reference)
        if images and key == "starter":
            shutil.copyfile(results / "starter.png", images / "starter.png")
        if images and key == "relay":
            diagnostics(app, work / "errors")
        if images and key == "sunpost":
            code = project / "Program.cs"
            source = code.read_text(encoding="utf-8")
            require(source.count('RegisterImage("courier"') == 1, "Missing sprite binding")
            code.write_text(source.replace('RegisterImage("courier"', 'RegisterImage("other"'), encoding="utf-8")
            failure(publish(project, work / "no-sprite", config), results, "courier")
    print("Offline builds and published render passed for all five projects", flush=True)


def local(projects, work):
    reference = work / "pixels"
    subprocess.run(["dotnet", binary(Path("tests/GpuProbe"), "GpuProbe"), "render", reference],
                   check=True, env=ENV, timeout=180)
    images = Path("artifacts/renders")
    images.mkdir(parents=True, exist_ok=True)
    for name in ("relay", "sunpost", "skyway"):
        app = binary(Path("samples") / name.title(), name.title())
        check_game(app, name, work / "samples", reference)
        shutil.copyfile(work / "samples" / (name + ".png"), images / (name + ".png"))
    sky = binary(Path("samples/Skyway"), "Skyway")
    require("render" in call(sky, "--help")["commands"], "SKYWAY missing render")
    failure(sky, work, "warp", "--renderer", "sdl", "--shader", "custom.hlsl")
    call(sky, "play", "--renderer", "sdl", "--shader", "custom.hlsl", error="warp")
    sdk = work / "sdk"
    subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk, "-v:q"], check=True)
    from check_models import check_models
    check_models(sdk / "engine.dll", work / "Flags")
    from check_pbr import check_pbr
    check_pbr(binary(work / "Flags", "Flags"), work / "Flags/data", Path("artifacts/traces/gpu/pbr.rgba"))
    from check_languages import check_language_fonts
    check_language_fonts(sdk / "engine.dll", work / "market", Path("artifacts/fonts/DejaVuSansMono.ttf"))
    projects.mkdir(parents=True)
    for key in TEMPLATES:
        options = ["--template", "sunpost", "--modules", "action2d"] if key == "action2d" else ["--template", key]
        call(sdk / "engine.dll", "new", *options, "--name", "TestGame", "--out", projects / key)
    standalone(projects, work, images, reference)
    if "GITHUB_OUTPUT" in os.environ:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print("digest=" + fingerprint(projects), file=output)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        projects = Path(sys.argv[2])
        if sys.argv[1] == "local":
            local(projects, Path(temp))
        elif sys.argv[1] == "import":
            require(fingerprint(projects) == sys.argv[3], "Downloaded scaffold differs from producer")
            standalone(projects, Path(temp))
        else:
            raise ValueError("Expected local or import")
