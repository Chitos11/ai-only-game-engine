"""Exercise a generated starter without shipping any fixture artwork."""
import hashlib
import json
import os
import struct
import subprocess
import zlib

from check_platform import WINDOWS, cli, require
from check_render import decode


def strip_png():
    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))
    row = bytes([0, 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 200, 100, 50, 128])
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 4, 1, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(row, level=0)) + chunk(b"IEND", b""))


def add_strip(project):
    data = project / "data"
    manifest = data / "images.json"
    require(manifest.is_file() and json.loads(manifest.read_bytes()) == {"format": 1, "images": {}},
            "starter needs an empty images.json")
    png = strip_png()
    (data / "strip.png").write_bytes(png)
    idle = dict(x=1, y=0, width=2, height=1)
    hero = dict(file="strip.png", regions={"idle": idle})
    manifest.write_text(json.dumps({"format": 1, "images": {"hero": hero}}), encoding="utf-8")
    return png, hero


def add_clip(manifest, hero):
    walk = dict(fps=3, loop=True, frames=[{"from": 0, "to": 3}])
    sheet = dict(hero, grid=dict(width=1, height=1), clips={"walk": walk})
    manifest.write_text(json.dumps({"format": 1, "images": {"hero": sheet}}), encoding="utf-8")


# Adjacent identical sprites. The reference uses the known 60 Hz clock directly.
CLIP_DRAW = """
        if (game.Tick >= 2)
        {
            using var nearestClip = frame.Group(pixelated: true);
            frame.SpriteClip("hero/walk", game.Tick, game.TickRate, new(140, 8, 16, 16), flipX: true);
            frame.SpriteRegion("hero/" + game.Tick / 20 % 4, new(172, 8, 16, 16), flipX: true);
        }
        """


def check_starter(project, output):
    png, hero = add_strip(project)
    manifest = project / "data/images.json"

    demo = project / "DemoFrame.cs"
    code = demo.read_text(encoding="utf-8")
    # Insert after the opaque background, before the UI.
    marker = "frame.Text("
    require(code.count(marker) == 1, "Expected one starter title")
    draw = """
        frame.SpriteRegion("hero/idle", new(8, 8, 16, 8));
        if (game.Tick > 0)
        {
            using var nearest = frame.Group(pixelated: true);
            frame.SpriteRegion("hero/idle", new(32, 8, 16, 8), flipX: true);
            frame.SpriteRegion("hero", new(56, 8, 32, 8), tint: Color.FromArgb(128, 255, 255));
            frame.Sprite("hero", new(3, 0, 1, 1), new(96, 8, 8, 8));
        }
        """
    demo.write_text(code.replace(marker, draw + CLIP_DRAW + marker), encoding="utf-8")
    subprocess.run(["dotnet", "publish", project, "-c", "Release", "-o", output, "-v:q"], check=True)
    app = output / "TestGame.dll"
    require((output / "data/strip.png").read_bytes() == png, "Missing published sprite")
    require((output / "data/images.json").read_bytes() == manifest.read_bytes(), "Changed manifest")

    digest = hashlib.sha256()
    def query(*args):
        raw = subprocess.check_output(["dotnet", app, *args], timeout=90)
        require(raw.count(b"\n") == 1 and raw.endswith(b"\n"), "Expected one JSON line")
        digest.update(raw)
        return json.loads(raw)

    require(query("validate")["images"] == 1, "Wrong number of images")
    entry, = query("images", "--name", "hero")["images"]
    require(entry == dict(name="hero", width=4, height=1, sha256=hashlib.sha256(png).hexdigest(), **hero), entry)
    detail = query("frame", "--detail", "true")
    sprite, = [c for c in detail["commands"] if c["kind"] == "sprite"]
    require(sprite["image"] == "hero" and sprite["source"] == hero["regions"]["idle"], sprite)

    def render(tick):
        path = output / f"tick-{tick}.png"
        result = cli(app, "render", "--ticks", str(tick), "--out", path)
        require(result["driver"].lower() == ("direct3d12" if WINDOWS else "vulkan"), result["driver"])
        return decode(path, 800, 450)

    def pixel(image, x, expected):
        start = 4 * (12 * 800 + x)
        value = image[start:start+4]
        require(max(abs(a-b) for a, b in zip(value, (*expected, 255))) <= 1, (x, list(value), expected))

    green, blue = (0, 255, 0), (0, 0, 255)
    simple = render(0)
    for x in range(8, 24):
        t = min(1, max(0, (x + 0.5 - 8) / 8 - 0.5))
        pixel(simple, x, (0, round(255 * (1-t)), round(255 * t)))
    effects = render(1)
    for x in range(32, 48):
        pixel(effects, x, blue if x < 40 else green)
    pixel(effects, 60, (128, 0, 0))
    pixel(effects, 100, tuple(round((src * 128 + bg * 127) / 255)
                              for src, bg in zip((200, 100, 50), (11, 19, 34))))
    if WINDOWS:
        capture = output / "desktop.png"
        cli(app, "capture", "--renderer", "winforms", "--ticks", "1", "--out", capture)
        # Read GDI+'s own PNG with the desktop runtime. Only check opaque nearest-neighbor pixels.
        script = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Drawing
        $image = [System.Drawing.Bitmap]::new($env:SPRITE_CAPTURE)
        try {
            foreach ($x in 8..23) {
                if ($image.GetPixel($x,12).R -gt 1) { throw "neighbor bled into pixel $x" }
            }
            foreach ($x in 32..47) {
                $pixel = $image.GetPixel($x,12)
                $expected = if ($x -lt 40) { 'Blue' } else { 'Lime' }
                if ($pixel.ToArgb() -ne [System.Drawing.Color]::FromName($expected).ToArgb()) { throw "pixel $x" }
            }
        } finally { $image.Dispose() }
        """
        subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", script],
                       env=dict(os.environ, SPRITE_CAPTURE=str(capture)), check=True)
    add_clip(output / "data/images.json", hero)
    clip = query("images", "--name", "hero", "--clip", "walk")
    require([f["startTick"] for f in clip["frames"]] == [0, 20, 40, 60], clip)
    for i, tick in enumerate((2, 22, 42, 62, 82)):
        commands = query("frame", "--detail", "true", "--ticks", str(tick))["commands"]
        c, = [c for c in commands if c.get("clip") == "hero/walk"]
        require(c["clipIndex"] == i % 4 and c["source"] == clip["frames"][i % 4]["source"], c)
        pixels = render(tick)
        for y in range(8, 24):
            at = 4 * (800 * y + 140)
            require(pixels[at:at+64] == pixels[at+128:at+192], (tick, y))
        if WINDOWS:
            capture = output / f"clip-{tick}.png"
            cli(app, "capture", "--renderer", "winforms", "--ticks", str(tick), "--out", capture)
            compare = """
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Drawing
            $image = [System.Drawing.Bitmap]::new($env:SPRITE_CAPTURE)
            try {
                foreach ($x in 140..155) {
                    foreach ($y in 8..23) {
                        if ($image.GetPixel($x,$y).ToArgb() -ne $image.GetPixel($x+32,$y).ToArgb()) {
                            throw "clip differs at $x,$y"
                        }
                    }
                }
            } finally { $image.Dispose() }
            """
            subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", compare],
                           env=dict(os.environ, SPRITE_CAPTURE=str(capture)), check=True)
    print("starter image queries, publication and sprite pixels passed")
    print("clip pixels matched direct regions at five ticks", "including GDI+" if WINDOWS else "on Linux")
    return digest.hexdigest()
