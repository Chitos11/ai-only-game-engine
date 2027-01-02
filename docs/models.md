# Static models in SKYWAY

Start with a new `skyway` project. Run the following Python 3 script from its root to make a small orange and turquoise triangle. It uses only the standard library.

```python
import binascii
import json
import struct
import zlib
from pathlib import Path

def chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", binascii.crc32(kind + data))

# Two rows of RGBA colours. The first row is the top of the image.
orange, turquoise = bytes.fromhex("ff890aff"), bytes.fromhex("20dabfff")
rows = b"\0" + orange + turquoise + b"\0" + turquoise + orange
image = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 2, 8, 6, 0, 0, 0))
         + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
points = struct.pack("<9f", -1, 0, 0, 1, 0, 0, -1, 2, 0)
uv = struct.pack("<6f", 0, 1, 1, 1, 0, 0)
binary = points + uv + image
doc = {
    "asset": {"version": "2.0"},
    "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"mesh": 0}],
    "meshes": [{"primitives": [{"attributes": {"POSITION": 0, "TEXCOORD_0": 1}, "material": 0}]}],
    "materials": [{"pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "metallicFactor": 0}}],
    "images": [{"bufferView": 2, "mimeType": "image/png"}],
    "textures": [{"source": 0, "sampler": 0}],
    "samplers": [{"magFilter": 9728, "minFilter": 9728}],
    "buffers": [{"byteLength": len(binary)}],
    "bufferViews": [{"buffer": 0, "byteLength": len(points)},
                    {"buffer": 0, "byteOffset": 36, "byteLength": len(uv)},
                    {"buffer": 0, "byteOffset": 60, "byteLength": len(image)}],
    "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3,
                   "type": "VEC3", "min": [-1, 0, 0], "max": [1, 2, 0]},
                  {"bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC2"}]
}
binary += b"\0" * (-len(binary) % 4)
text = json.dumps(doc).encode()
text += b" " * (-len(text) % 4)
chunks = (struct.pack("<I4s", len(text), b"JSON") + text
          + struct.pack("<I4s", len(binary), b"BIN\0") + binary)
Path("data/flag.glb").write_bytes(struct.pack("<4sII", b"glTF", 2, len(chunks) + 12) + chunks)
```

Replace `data/models.json` with this manifest.

```json
{"format":1,"models":{"flag":{"file":"flag.glb"}}}
```

Add this line immediately after `DrawPilot(game.Player, game.Tick);` in `SkyScene.cs`.

```csharp
_renderer.DrawModel(Program.Models["flag"], Matrix4x4.CreateTranslation(-1, 1, 0), lit: false);
```

Run these commands from the project root. Look for the two-colour triangle above and to the left of the pilot in `flag.png`. Use a fresh output name for each render.

```sh
dotnet run -- validate
dotnet run -- models
dotnet run -- models --name flag
dotnet run -- assets --kind model
dotnet run -- frame3d --model flag
dotnet run -- render --out flag.png
```

## Turn on sunlight shadows

In a new `skyway` project, add `_renderer.ShadowDistance = 40;` immediately before `_renderer.Begin(camera, ...)` in `SkyScene.cs`. Run `dotnet run -- render --out shadows.png` to see the walls, trees and pilot cast shadows on the road. Use `dotnet run -- frame3d --limit 1` to check `sun.direction`, `sun.ambient` and `sun.shadowDistance`. The query reports the settings at `Begin` and counts object pixels without tracing shadows.

The default distance is zero. SDL allocates a single 2048×2048 depth map when you first enable shadows. Use the shortest useful distance in metres from the camera for sharper edges. Shadows fade over the last 10%. Only lit meshes and models cast and receive shadows, so remove `lit: false` from the flag example if you want its shadow. Both sides cast, including mirrored models. `MASK` uses the base colour factor, texture and vertex alpha. Ambient light, sky reflections and emission remain visible in shadow.

Set `_renderer.SunDirection` before `Begin` to change the direction **towards** the sun. Its default is `new Vector3(-.6f, 1, .32f)`. The renderer normalizes it. `Begin` rejects zero or non-finite directions and negative or non-finite distances. CPU and Direct3D 11 apply the direction to lighting and ignore the distance after validation. Direct3D 11 shares the setting with `LightDirection`.

## Find an object without opening a window

Run `dotnet run -- frame3d --model flag`. Expect one visible model with one triangle, a world box from `[-2,1,0]` to `[0,3,0]` and a positive `pixels` count. Try these queries in the same project.

- `dotnet run -- frame3d --entity pilot --detail true` shows each part of the pilot.
- `dotnet run -- frame3d --at 512,300` returns the front object in `at`, or `null` for sky. Use integer **3D scene pixels**, starting at the top left. SKYWAY uses 1024 by 576. A game can place or scale this scene anywhere in its 2D frame. HUD elements do not affect the result.
- `dotnet run -- frame3d --replay data/win.json --ticks 190 --state visible --groups true` sums visible draws by entity and name. Add `--name wall` to narrow the query.

SKYWAY uses `SceneProfile.Create<SkyGame>` in `Program.cs`. Pass its width, height and draw callback to the window and render hosts and set `GameCli.Scene3D` to the same profile. Use `using (renderer.Group(entity: id, name: "wall"))` around draws to label them. Nested groups inherit any missing label. A group has no effect on normal rendering.

Each `Draw` or `DrawModel` produces one zero-based row in draw order. `world` covers all referenced vertices after node and instance transforms. `distance` measures from the camera to the box center. `screen` is the projected box after clipping and before culling or occlusion. It is null for `outside` objects. `hidden` means the object intersects the view but owns zero pixels, including back faces or subpixel triangles. The camera uses a vertical field of view in radians.

Combine `--scene`, `--data`, `--replay` and `--ticks` as for `frame`. Filters use exact names and apply after visibility is resolved. A non-finite object matrix or world box fails the query even if the filters exclude it. The error identifies the index, model, entity and name. `objectsTotal` and the state counts cover the entire scene. `total` counts objects or groups before filters. Groups sum pixels and union screen boxes for matching members. The default page contains up to 100 rows. Append `next` to the same command to continue. Use `--detail true` separately from `--groups true` for the row-major transform, base color, lighting and effective two-sided setting. A mixed model reports null for a setting that differs between parts.

The CPU renderer uses opaque IDs, up to 16,777,215 objects per scene. It ignores material pulses and alpha holes in `MASK` surfaces. Edge pixels can differ slightly from GPU rendering. No SDL device is needed.

## Loading and inspection

The project connects a single `Engine.Models.ModelProfile` to `GameCli.Models`. Use the same profile in the view to reuse meshes across frames. A component can declare a name with `[AssetReference("model")]` on a string. Validation and play check these references before opening a window. Keep geometry out of simulation state and choose collision shapes separately.

Use exact case for names and files. Put each `.glb` or `.gltf` under `data`. Put its external buffers and images beside the model or in subdirectories. Embedded `data:` resources work too. Absolute paths, parent paths, links and network locations are rejected. Use `--data data` to inspect source assets without rebuilding. Restart `play --watch` after a model file, sidecar or registration changes.

Use `describe --section models` for the manifest schema. `models` reports instance triangle counts, world bounds and note counts. `models --name flag --from 0 --limit 10` pages through nodes, primitives, materials, images and notes together. Append the flags in `next` to `models` for the next page. Node, mesh, material and image numbers refer to the source file. `assets --kind model --unused true` also finds unregistered model files.

## Coordinates and limits

A unit is one metre, +Y is up and the coordinate system is right-handed. The model faces +Z. To face along SKYWAY's −Z, use `Matrix4x4.CreateRotationY(MathF.PI) * translation`. The default scene (or the first scene) determines the visible nodes. Row-vector transforms apply the node world matrix before your transform. Mirroring either one preserves the outside face. Double-sided materials temporarily disable back-face culling.

## Materials

SDL uses metallic-roughness lighting by default. Remove `lit: false` in the example to see sunlight, a roughness-dependent reflection of the sky gradient, ambient light and fog. Leaving it in shows base colour times the texture and vertex colour. CPU and D3D11 compatibility renderers use the base colour factor with their existing lighting. Use SDL for textured materials.

Use UV0 for all maps. The colour and emissive maps use sRGB, while the normal, metallic (blue), roughness (green) and occlusion (red) channels use linear values. The default sampler repeats with linear filtering and mipmaps. Supply normals for smooth shading and tangents for authored normal maps. Missing normals use triangle faces. Missing tangents come from the position and UV derivatives. `MASK` drops pixels below the cutoff. `BLEND` draws opaque.

Export PNG or JPEG. For unsupported PNGs, re-export a non-interlaced, single-frame 8-bit RGBA image. Both `validate` and `models` decode images. Check `notes` for other UV sets, blending, skins, animation, morphs, cameras, lights and optional extensions. Export a static pose without required extensions. Triangles, strips and fans are supported.

Each model may use 64 MiB including its external files, 1,000,000 triangles counting instances, 10,000 nodes and a hierarchy depth of 256 (roots count as one). Each accessor is limited to 3,000,000 entries. The sum of vertices across the active primitives is limited to 3,000,000, counting a shared mesh once. Images are limited to 8,192 pixels per side and 64,000,000 pixels in total per model.
