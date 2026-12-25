# Offscreen Frame2D rendering

`Engine.Gpu` targets .NET 10. It uses SDL GPU on Vulkan (Linux) or D3D12 (Windows). No window, 3D scene renderer, input, audio or game command is included. The samples and generated games retain their existing dependencies.

Create, use and dispose a `FrameDevice` on the main thread. It owns the device, transfer buffers and all registered textures. Register each image once with a unique name and straight-alpha RGBA8 rows from the top down. The device copies the pixels. Finish recording the frame before rendering.

```csharp
using var device = new Engine.Gpu.FrameDevice();
device.RegisterImage("tiles", width, height, rgba);
var picture = device.Render(frame, 1280, 720);
```

The result owns its RGBA8 array. Its origin is the top left. Omit the output dimensions to use the logical canvas. `Render` fits and centers the canvas, clips to it and clears to the window background (6, 10, 20). Check `SkippedText` before using the image. `DrawCalls` counts consecutive batches with the same image and filtering mode. Each batch keeps the original command order.

Shapes use a 4×4 coverage grid by default. `smooth: false` uses one sample. The radial brush follows the GDI+ path center and approximates its bell curve by numerical integration. Sampling and antialiasing differences are expected near edges.

Sprites test the output pixel center against the destination rectangle, including after rotation. They have no partial coverage at the edges. With `pixelated: true` the sampler uses nearest-neighbor. With `false` or the default, it interpolates premultiplied colors and clamps all four samples to texel centers in the source rectangle. If an axis contains no center, it uses the texel containing the midpoint. Integer-aligned 1:1 sprites preserve the source pixels, and neighboring cells cannot leak into scaled tiles.

## Text

Supply the font bytes you have permission to use. SDL_ttf reads a device-owned copy. The engine never searches system fonts or downloads a default.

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

Installations need a Vulkan ICD such as Mesa lavapipe. Select SDL's offscreen video driver before starting the process. On systems with several ICDs, point `VK_DRIVER_FILES` at the desired ICD manifest. From the repository root run the test program with

```sh
python3 -B tools/gpu_fonts.py
SDL_VIDEO_DRIVER=offscreen dotnet run --project tests/GpuProbe -c Release -- artifacts/gpu
```

On Windows run both commands with `python` and without the environment assignment. The test helper verifies pinned DejaVu, Lato and Nanum Gothic files in `artifacts/fonts`. Text fixtures compare ink bounds and coverage with the same private fonts in GDI+. CI includes full frames of all four games. The Windows probe also records the same lists without text through GDI+, including nearest-neighbor sprites. Both probes compare the bilinear sprite scene to an independent CPU calculation, with a maximum difference of one per RGBA channel for interpolation and rounding. CI compares interior and edge errors separately and exports PNGs. The difference images amplify differences fourfold, with green for interiors and red for edges.

For each reference pixel, any RGB difference above 20 within a 5×5 neighborhood marks an edge. The probe measures the largest absolute RGBA difference per pixel on a 0–255 scale, then averages each region separately. It rejects any interior pixel above 32. See `Comparison.AgainstGdi` in `tests/GpuProbe` for per-scene limits. The Windows-to-Linux comparison uses Windows as its reference and limits the means to 0.2 inside and 0.7 at edges.

## Rebuilding shaders

Edit `src/Engine.Gpu/Shaders/Frame.hlsl` together with the command data layout in `FrameBatch.cs`. On Linux x64 run

```sh
python3 -B tools/gpu_shaders.py
python3 -B tools/gpu_shaders.py --check
```

The script uses the pinned, checksum-verified Microsoft DXC from the platform experiment in a temporary directory. For an existing copy, pass its location with `--dxc`. Commit the HLSL, SPIR-V, DXIL and SHA256SUMS together. Linux CI recompiles both targets. Only the four shader binaries are embedded. Rendering does not invoke DXC.

SDL3-CS, SDL3-CS.Linux and SDL3-CS.Windows are pinned to 3.4.20. The zlib notices for the binding and SDL are in `src/Engine.Gpu/LICENSE-SDL3-CS.txt` and `LICENSE-SDL.txt`.
