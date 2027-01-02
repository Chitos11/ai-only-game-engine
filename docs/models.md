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
dotnet run -- render --out flag.png
```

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
