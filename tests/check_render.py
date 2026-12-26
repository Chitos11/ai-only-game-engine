"""Run in a fresh process without a window. No third-party image decoder or SDL environment setup."""
import binascii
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

from check_platform import binary, require, WINDOWS

SAMPLES = {"relay": (267, 1200, 760), "sunpost": (205, 960, 640), "starter": (0, 800, 450)}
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
