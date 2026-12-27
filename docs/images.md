# PNG sprites in the starter

The starter reads `data/images.json`. Use `images --data data` to inspect the source and [`play --data data --watch true`](scene-watch.md) to refresh the open window. A name in this file is enough to identify a whole image or one rectangular region. You can inspect the image dimensions, source rectangle and file hash before opening a window.

## Draw a two-color sprite

From the repository root with the .NET 10 SDK, choose a fresh project folder.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name FirstSprite --out ../FirstSprite
cd ../FirstSprite
```

For this example, save the following as `make_strip.py` in the project and run `python3 make_strip.py` (or `py -3 make_strip.py` on Windows). It writes four pixels in one row using only the Python standard library.

```python
from pathlib import Path
import struct
import zlib

def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

header = struct.pack(">IIBBBBB", 4, 1, 8, 6, 0, 0, 0)
row = bytes.fromhex("00 ff0000ff 00ff00ff 0000ffff c8643280")
png = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
       + chunk(b"IDAT", zlib.compress(row)) + chunk(b"IEND", b""))
Path("data/strip.png").write_bytes(png)
```

Replace the empty `data/images.json` with this manifest. The region covers just the green and blue pixels in the middle.

```json
{
  "format": 1,
  "images": {
    "hero": {
      "file": "strip.png",
      "regions": {
        "idle": { "x": 1, "y": 0, "width": 2, "height": 1 }
      }
    }
  }
}
```

In `DemoFrame.cs`, insert one line in `DemoFrame.Draw` between the background rectangle and `frame.Text`.

```csharp
frame.SpriteRegion("hero/idle", new(8, 8, 16, 8));
```

Run the following in the generated project. The first four queries work without a graphics device. For `render`, see [offscreen setup](offscreen-gpu.md). Use fresh output names.

```sh
dotnet run -- describe
dotnet run -- validate
dotnet run -- images --name hero
dotnet run -- frame --detail true
dotnet run -- render --out hero.png
dotnet publish -c Release -o ../FirstSprite-build
```

Expect `"images":1` from `validate`, a 4×1 file from `images`, and a sprite with `image` set to `hero` and `source` equal to the `idle` rectangle from `frame`. The top left of `hero.png` shows a 16×8 green-to-blue strip at (8, 8). Publishing copies both files into the output's `data` directory.

On a desktop, run `dotnet run -- play`. Both systems open SDL. Windows also supports `dotnet run -- play --renderer winforms` and `dotnet run -- capture --renderer winforms --out desktop.png` for the original view.

## Walk cycle from a grid

Start in the repository root. These commands create a fresh starter called Walker. The example uses Python 3 and the standard library to draw four original 16×16 poses. It needs no asset downloads.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name Walker --out ../Walker
cd ../Walker
```

Save this block as `walk.py` inside Walker. It creates a PNG and a manifest, then replaces the starter's player square with a walker. Run it once on the fresh project.

```python
from pathlib import Path
import json, struct, zlib

manifest = Path("data/images.json")
source = Path("DemoFrame.cs")
code = source.read_text(encoding="utf-8")
square = "frame.Rectangle(new(84 + 600 * fraction, 241, 32, 32), mint);"
assert square in code and not json.loads(manifest.read_bytes())["images"]

rows = [bytearray(64 * 4) for _ in range(16)]
for i, stride in enumerate((3, 0, -3, 0)):
    def box(x, y, w, h, rgb):
        start = 4 * (i * 16 + x)
        for row in rows[y:y+h]:
            row[start:start+4*w] = bytes.fromhex(rgb + "ff") * w

    bob = i % 2
    for dx, color in ((-stride, "6389b8"), (stride, "cbedff")):
        box(7 + dx, 11 + bob, 2, 4 - bob, color)
        box(7 + dx, 14, 4, 2, color)
    box(2, 7 + bob, 4, 5, "bd5428")
    box(5, 6 + bob, 7, 6, "28c9b3")
    box(5, 5 + bob, 8, 3, "ff7738")
    box(5, bob, 7, 6, "ffca52")
    box(4, 1 + bob, 10, 4, "ffca52")
    box(8, 2 + bob, 6, 3, "173655")
    box(11, 2 + bob, 2, 1, "e2faff")
    box(7 - stride, 9 + bob, 3, 3, "ffe28a")

def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

header = struct.pack(">IIBBBBB", 64, 16, 8, 6, 0, 0, 0)
raw = b"".join(b"\0" + row for row in rows)
png = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
       + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))
with Path("data/walker.png").open("xb") as out:
    out.write(png)
hero = {
    "file": "walker.png", "grid": {"width": 16, "height": 16},
    "clips": {"walk": {"fps": 7, "loop": True, "frames": [{"from": 0, "to": 3}]}}
}
manifest.write_text(json.dumps({"format": 1, "images": {"hero": hero}}, indent=2), encoding="utf-8")
draw = '''using (frame.Group(pixelated: true))
                frame.SpriteClip("hero/walk", game.Tick, game.TickRate,
                    new(76 + 600 * fraction, 230, 48, 48));'''
source.write_text(code.replace(square, draw), encoding="utf-8")
```

```sh
python3 walk.py
dotnet run -- validate
dotnet run -- images
dotnet run -- images --name hero --clip walk
dotnet run -- frame --replay data/win.json --ticks 18 --detail true
dotnet run -- render --replay data/win.json --ticks 18 --out step.png
```

On Windows you can use `py -3 walk.py`. At tick 18, look for `"clip":"hero/walk"`, `"clipIndex":2` and a source rectangle starting at (32, 0). The first pass starts its four poses at ticks 0, 9, 18 and 26. Open the game with `dotnet run -- play` and hold D to walk.

### Grid and clip rules

- Keep `format` at 1. A grid has positive integer cell dimensions in pixels. Each side must divide the sheet exactly. Numbering starts at `"0"` and runs left to right, then top to bottom. The maximum is 4,096 cells per image. You can add explicit `regions` too. The names of cells, regions and clips on an image must be distinct.
- Use a positive integer `fps`, a boolean `loop` and a nonempty `frames` array. A string names a region on the same image. A duration counts units of 1/fps and defaults to 1. Ranges are inclusive, ascending grid indices. An optional duration applies to each cell in the range. Use at most 65,536 expanded frames across an image's clips.
- For example, `"frames":["0",{"region":"1","duration":3},{"from":2,"to":3}]` takes six units. Entries may repeat. With `"loop":false`, the final pose stays visible when playback finishes.
- `images` summarizes the grid and clips and lists only explicitly named regions. With `--name hero --clip walk` the ordered `frames` include the region, source rectangle, duration, cumulative `startUnits`, first-pass `startTick` and `skipped`. Each page defaults to 100 frames. Append `next` to `images` while `remaining` is positive. It includes both names, `--from` and `--limit`. A wrong name on any sheet reports the nearest choices first, at most 20, plus `allowedCount`.
- The query uses the default scene's `tickRate`. Each boundary is `ceil(cumulativeUnits × tickRate / fps)`. The exact length is `lengthUnits / fps` seconds. `lengthTicks` describes only the first pass. At 60 Hz the example loops at ticks 35, 69, 103 and 138. Intervals can vary by one tick. Compute each boundary from cumulative units across all passes. Adding 35 ticks repeatedly would drift. A frame whose start and end round up to the same tick has `skipped: true` in the first pass. A faster clip is valid.
- `frame.SpriteClip(name, elapsedTicks, tickRate, destination, flipX, flipY, tint)` accepts the same optional flips and tint as `SpriteRegion`. Pass a nonnegative tick count and a positive tick rate. Use `frame.Images!.GetClip("hero/walk").IndexAt(elapsed, game.TickRate)` or `.Finished(elapsed, game.TickRate)` for visual queries. A loop never finishes.

### Start an animation on a game event

The walker above uses `game.Tick` directly. To start on a particular update, keep the origin in a registered component. For example, add `public long WalkStart { get; set; }` to the starter's `Position` and give it an initial `"walkStart":0` in the scene. On the transition into walking in `Demo.Update`, set `Player.WalkStart = Tick + 1;` for the pose at the end of that update. Expose `public long WalkStart => Player.WalkStart;` on `Demo`. Then draw using the elapsed ticks.

```csharp
frame.SpriteClip("hero/walk", game.Tick - game.WalkStart, game.TickRate,
    new(76 + 600 * fraction, 230, 48, 48));
```

The registered origin participates in snapshots and state hashes. Replaying inputs or applying a live scene edit reproduces the transition. Keep hits, attack windows and movement on the simulation clock. An artist can then edit the poses and durations without changing gameplay.

## Format and queries

- Use format 1 and an `images` object. Each entry requires a `file`. Omit `regions` to use the whole image. Each name must be unique in its object, case-sensitive and nonblank. The slash separates an image and a region, so it cannot be part of either name.
- File paths are relative to the manifest folder. Match the case of every component, even on Windows. Use `art/hero.png` for a subfolder. Absolute paths, parent traversal and symbolic links are rejected.
- Region coordinates are integers in source pixels, measured right and down from the top left. Both origins must be nonnegative. Width and height must be positive and the rectangle must fit inside the PNG. The destination uses logical frame coordinates.
- `describe` includes the manifest schema under `images`. `validate` checks all entries, including unused ones. An empty starter manifest preserves the original validation output. Use `images` to read `total` even when it is zero.
- `images` returns one JSON line in manifest order, including the relative file, width, height, regions and lowercase SHA-256 of the file bytes. Select one image with `--name hero`. For pages, start with `images --from 0 --limit 10` and follow `next` while `remaining` is positive. The default limit is 100.
- Draw the entire file with `frame.SpriteRegion("hero", destination)`. For explicit coordinates use `frame.Sprite("hero", new(1, 0, 2, 1), destination)`. Both accept `flipX`, `flipY` and a multiplicative `tint`. Games without an image profile can continue to resolve direct `Sprite` calls themselves.

## PNG input and scaling

Export a single non-interlaced PNG. Supported inputs are 8-bit grayscale, grayscale with alpha, RGB and RGBA, and 1-, 2-, 4- or 8-bit indexed color. All five PNG row filters and applicable `tRNS` transparency are supported. Convert 16-bit images, low-bit grayscale, interlaced images and APNG to single-frame 8-bit RGBA. Each dimension must be between 1 and 8192 and the image must contain at most 64,000,000 pixels.

The managed reader checks chunk boundaries and CRC, enforces the order of image data, streams consecutive `IDAT` payloads and verifies the exact expanded size before allocating the output pixels. For 8-bit grayscale and RGB, only the low byte of each `tRNS` sample determines transparency. The reader checks the lengths and CRCs of `gAMA`, `iCCP` and `sRGB` like other unused ancillary chunks. It ignores their contents, repetition and relative order. No color correction is applied.

Samples are top-down RGBA with straight alpha. A profile loads its files once per launch. Restarting a game reuses the pixels. Relaunch the process after editing the files.

For sharp pixel art, use a group with nearest-neighbor sampling.

```csharp
using (frame.Group(pixelated: true))
    frame.SpriteRegion("hero/idle", new(32, 8, 16, 8), flipX: true);
```

By default SDL and `render` interpolate premultiplied samples and clamp each lookup to the source rectangle. The optional WinForms window and `capture --renderer winforms` use GDI+ bilinear scaling on an isolated region with mirrored edges. The two paths can round differently and produce different softness on translucent edges or at fractional scales. Neither should pick up red from the neighboring cell in this example.

## Diagnose failures

An invalid manifest or PNG exits with code 2. Inspect `errorCount` and the first 20 entries of `errors` on stderr. An entry includes `allowed` when there is a list of choices. Changing the example width to 4 would produce this entry.

```json
{"path":"$.images['hero'].regions['idle'].width","message":"Region exceeds image width."}
```

An unknown sprite or an out-of-bounds source rectangle exits with code 3. The CLI checks the requested frame before saving an image and the initial frame before opening a window. A sprite first drawn later reports its draw tick. For example, a call to `hero/walk` in a `player` group could produce these fields.

```json
{"ok":false,"tick":4,"phase":"frame","index":1,"entity":"player","image":"hero/walk","allowed":["hero","hero/idle"]}
```

The index is zero-based. Use `images --name hero` to check the spelling and `frame --ticks 4 --detail true` to inspect the resolved source after fixing the call.
