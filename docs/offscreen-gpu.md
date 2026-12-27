# Offscreen Frame2D rendering

`Engine.Gpu` targets .NET 10. It uses SDL GPU on Vulkan (Linux) or D3D12 (Windows). All four templates support PNG output and SDL windows on x64. SKYWAY draws the 1024×576 scene into a color texture with a D32 depth target on the same device. The 2D pass samples that texture as `scene3d` before adding the HUD. Only games that register a scene allocate these resources. Windows default play and capture keep their original renderers and system fonts.

## Save a PNG

From a generated game folder, run

```sh
dotnet run -- render --scene data/level.json --replay data/win.json --ticks 120 --out frame.png
```

Use a new file name with a `.png` extension. A completed file moves into place only after encoding. The default size is the logical frame. Set `--size 1280x720` to fit it to another canvas (1 to 16384 per axis, subject to available device memory). The CLI applies the same replay, scene mismatch and optional seed rules as capture. It checks for mutations during drawing with the same guard as `frame`. The response includes `tick`, `finished`, `state`, `hashChecked`, absolute `image`, `width`, `height`, `driver` and `device`. Keep machine paths private when reporting results.

Read `warnings` for fixes when text is skipped, substituted by name, missing glyphs or shortened. Inspect `skippedText`, `truncatedLines`, `missingFonts`, `missingCodePoints`, `fallbacks` and `syntheticBoldFonts` for details. Listed names and synthetic bold are expected. Missing native libraries or a missing driver produce exit code 2. Other CLI commands can run without SDL.

In a game with a `DrawFrame` callback, set `Render = Engine.Gpu.Offscreen.Command()` on the CLI. For sprites pass a registration callback such as `device => device.RegisterImage("tiles", width, height, rgba)`. SDL loads on demand. SUNPOST supplies the same RGBA bytes for the Windows bitmap and the offscreen sprite.

### Configure game fonts

Edit `data/fonts.json` and rebuild to copy game data, or edit the published copy. The `fonts` schema is part of `describe`. A minimal mapping looks like this.

```json
{
  "fonts": [
    { "name": "Segoe UI", "file": "data/fonts/NotoSansKR-Regular.otf", "bold": false, "fallback": 1 },
    { "name": "Malgun Gothic", "file": "data/fonts/NotoSansKR-Regular.otf" },
    { "name": "Consolas", "file": "data/fonts/NotoSansKR-Regular.otf" }
  ]
}
```

Paths are relative to the deployed game root. Keep files inside it without symbolic links. Omit `bold` for a regular face. Assign positive, unique `fallback` numbers in search order, once per family. Missing configuration skips text with a warning. Broken entries fail with a line or entry location.

The SDK and samples bundle the unchanged [Noto Sans KR Regular](../assets/fonts/NOTICE.txt) from Sans2.004 under the [SIL Open Font License 1.1](../assets/fonts/LICENSE). They copy the same source bytes at build time. No font download is needed for the game.

## Direct device use

Create, use and dispose a `FrameDevice` on the main thread. It owns the device, transfer buffers and all registered textures. Register each image once with a unique name and straight-alpha RGBA8 rows from the top down. The device copies the pixels. Finish recording the frame before rendering.

```csharp
using var device = new Engine.Gpu.FrameDevice();
device.RegisterImage("tiles", width, height, rgba);
var picture = device.Render(frame, 1280, 720);
```

The result owns its RGBA8 array. Its origin is the top left. Omit the output dimensions to use the logical canvas. `Render` fits and centers the canvas, clips to it and clears to the window background (6, 10, 20). Check `SkippedText` before using the image. `DrawCalls` counts 2D batches. A batch holds up to four distinct textures, including glyph atlas pages. A fifth texture starts a new batch. Reusing a texture with a different filtering mode and drawing untextured shapes take no additional slots. Commands retain their original order, including translucent overlaps.

SDL GPU debug validation defaults to off in the engine, generated projects and published games. Set `ENGINE_GPU_DEBUG=1` before starting the process to request validation. The driver and installed layers determine the available checks. Leave the variable unset for performance measurements.

Shapes use a 4×4 coverage grid by default. `smooth: false` uses one sample. The radial brush follows the GDI+ path center and approximates its bell curve by numerical integration. Sampling and antialiasing differences are expected near edges.

Sprites test the output pixel center against the destination rectangle, including after rotation. They have no partial coverage at the edges. With `pixelated: true` the sampler uses nearest-neighbor. With `false` or the default, it interpolates premultiplied colors and clamps all four samples to texel centers in the source rectangle. If an axis contains no center, it uses the texel containing the midpoint. Integer-aligned 1:1 sprites preserve the source pixels, and neighboring cells cannot leak into scaled tiles.

## Text

Supply the font bytes you have permission to use. SDL_ttf reads a device-owned copy. Family names mapped to the same file in `data/fonts.json` share the file bytes. Each family keeps its own stream, size and style. The engine never searches system fonts or downloads a default.

```csharp
device.RegisterFont("UI", regular);
device.RegisterFont("UI", bold, bold: true);
device.RegisterFont("Korean", hangul);
device.AddFallbackFont("Korean");
var result = device.Render(frame);
foreach (var name in result.MissingFonts) Console.WriteLine($"Unregistered {name}");
foreach (var item in result.Fallbacks)
    Console.WriteLine($"U+{item.CodePoint:X4} used {item.Font} for {item.Requested}");
foreach (int code in result.MissingCodePoints) Console.WriteLine($"Missing U+{code:X4}");
```

Names are case-sensitive. The requested weight takes priority, followed by the other face in the family. A bold request with only the regular face uses synthetic bold, reported in `SyntheticBoldFonts`. Add fallback families in search order. With no usable family the command increments `SkippedText`. A missing scalar in a usable family produces a hollow square. `TruncatedLines` counts rows that did not fit the available width. Each result reports distinct values and remains valid after the next render.

Labels use centered vertical alignment, explicit line breaks and a single-line ellipsis per row. A point anchor positions text relative to the center of its box without clipping to the box. The renderer composes Hangul jamo before lookup. It lays out horizontal glyphs in input order without bidirectional shaping or color emoji. Tabs and unsupported control characters appear as squares and are reported in `MissingCodePoints`.

Axis-aligned text, including reflections and quarter turns, snaps to output pixels after viewport fitting and translation. The rasterizer accepts fractional sizes and scales each axis independently. Angled and sheared text uses the larger axis and bilinear filtering. Above 1024 pixels per em, the renderer stretches the capped mask to the requested size. Large zooms can soften edges.

Up to four 512×512 RGBA atlas pages (4 MiB per CPU or GPU copy, up to 2048 glyphs) survive a render. A large frame can temporarily pin additional pages until readback.

See `src/Engine.Gpu/LICENSE-SDL_ttf.txt` for the native library notices.

## Linux without a display

Installations need a Vulkan ICD such as Mesa lavapipe. On Debian or Ubuntu install `mesa-vulkan-drivers` and `libvulkan1` for software rendering. The game command chooses SDL offscreen when `SDL_VIDEO_DRIVER` is unset. The direct device probe below chooses it explicitly. On systems with several ICDs, point `VK_DRIVER_FILES` at the desired ICD manifest. From the repository root run the test program with

```sh
python3 -B tools/gpu_fonts.py
SDL_VIDEO_DRIVER=offscreen dotnet run --project tests/GpuProbe -c Release -- artifacts/gpu
```

On Windows run both commands with `python` and without the environment assignment. The test helper verifies pinned DejaVu, Lato and Nanum Gothic files in `artifacts/fonts`. Test downloads retry connection errors and HTTP 5xx after 1, 2 and 4 seconds. A digest mismatch fails immediately. CI caches verified files. Text fixtures compare ink bounds and coverage with the same private fonts in GDI+. CI includes full frames of all four games. The Windows probe also records the same lists without text through GDI+, including nearest-neighbor sprites. Both probes compare the bilinear sprite scene to an independent CPU calculation, with a maximum difference of one per RGBA channel for interpolation and rounding. CI compares interior and edge errors separately and exports PNGs. The difference images amplify differences fourfold, with green for interiors and red for edges.

For each reference pixel, any RGB difference above 20 within a 5×5 neighborhood marks an edge. The probe measures the largest absolute RGBA difference per pixel on a 0–255 scale, then averages each region separately. It rejects any interior pixel above 32. See `Comparison.AgainstGdi` in `tests/GpuProbe` for per-scene limits. The Windows-to-Linux comparison uses Windows as its reference and limits the means to 0.2 inside and 0.7 at edges.

SKYWAY has a separate comparison at ticks 0, 100, 190 and 380. Compare the 1024×576 scene
before the HUD, first D3D11 WARP against SDL D3D12 and then SDL D3D12 against Vulkan.
The gate posts stop at the bottom of the crossbar to avoid coplanar depth ties.
Windows default play and capture retain the original overlap for compatibility. A second
WARP versus D3D12 comparison checks that original geometry too.
Outside edges, allow up to two 8-bit levels per channel for floating-point rounding in
lighting and fog. An edge requires an RGB change above two in the reference pixel's
3×3 neighborhood. This covers triangle boundaries where a subpixel shift can change
which face wins the depth test. Limit differences above two to 0.5% of the image so a
shifted object can't pass just because it has many edges. CI records the maximum and
changed fraction and writes difference PNGs with the largest channel error amplified
16 times in red.

## Rebuilding shaders

Edit `src/Engine.Gpu/Shaders/Frame.hlsl` together with the command data layout in `FrameBatch.cs`. On Linux x64 run

```sh
python3 -B tools/gpu_shaders.py
python3 -B tools/gpu_shaders.py --check
```

The script uses the pinned, checksum-verified Microsoft DXC from the platform experiment in a temporary directory. For an existing copy, pass its location with `--dxc`. Commit the HLSL, SPIR-V, DXIL and SHA256SUMS together. Linux CI recompiles both targets. The twelve binaries cover both stages and both backends for Frame, Sky and Surface. The last two use the D3D11 HLSL sources with SDL register spaces and input semantics. Rendering does not invoke DXC.

SDL3-CS, SDL3-CS.Linux and SDL3-CS.Windows are pinned to 3.4.20. The zlib notices for the binding and SDL are in `src/Engine.Gpu/LICENSE-SDL3-CS.txt` and `LICENSE-SDL.txt`.
