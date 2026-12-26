# PNG sprites in the starter

The starter reads `data/images.json`. A name in this file is enough to identify a whole image or one rectangular region. You can inspect the image dimensions, source rectangle and file hash before opening a window.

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

On a desktop, run `dotnet run -- play`. Windows opens the original WinForms window. Use `dotnet run -- play --renderer sdl` to select SDL on Windows, or `dotnet run -- capture --out desktop.png` for a WinForms capture. Linux uses SDL for play.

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

By default SDL and `render` interpolate premultiplied samples and clamp each lookup to the source rectangle. WinForms and `capture` use GDI+ bilinear scaling on an isolated region with mirrored edges. The two paths can round differently and produce different softness on translucent edges or at fractional scales. Neither should pick up red from the neighboring cell in this example.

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
