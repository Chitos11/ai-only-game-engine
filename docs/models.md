# Static models in SKYWAY

Start with a new `skyway` project. Run the following Python 3 script from its root to make a small, orange triangle. It uses only the standard library.

```python
import json
import struct
from pathlib import Path

points = struct.pack("<9f", -1, 0, 0, 1, 0, 0, -1, 2, 0)
doc = {
    "asset": {"version": "2.0"},
    "scene": 0, "scenes": [{"nodes": [0]}], "nodes": [{"mesh": 0}],
    "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "material": 0}]}],
    "materials": [{"pbrMetallicRoughness": {"baseColorFactor": [1, 0.25, 0.003, 1]}}],
    "buffers": [{"byteLength": len(points)}],
    "bufferViews": [{"buffer": 0, "byteLength": len(points)}],
    "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3,
                   "type": "VEC3", "min": [-1, 0, 0], "max": [1, 2, 0]}]
}
text = json.dumps(doc).encode()
text += b" " * (-len(text) % 4)
chunks = (struct.pack("<I4s", len(text), b"JSON") + text
          + struct.pack("<I4s", len(points), b"BIN\0") + points)
Path("data/flag.glb").write_bytes(struct.pack("<4sII", b"glTF", 2, len(chunks) + 12) + chunks)
```

Replace `data/models.json` with this manifest.

```json
{"format":1,"models":{"flag":{"file":"flag.glb"}}}
```

Add this line immediately after `DrawPilot(game.Player, game.Tick);` in `SkyScene.cs`.

```csharp
_renderer.DrawModel(Program.Models["flag"], Matrix4x4.CreateTranslation(-1, 1, 0));
```

Run these commands from the project root. Look for the orange triangle above and to the left of the pilot in `flag.png`. Use a fresh output name for each render.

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

Triangles, strips and fans draw with opaque sRGB base colour. Pass `lit: true` for the existing flat lighting. Normals, UV0, material factors and image metadata are available for inspection. Check `notes` for textures, transparency, vertex colours, skins, animation, morphs, cameras, lights and optional extensions. Export a static pose without required extensions to reproduce it here. Points and lines are unsupported.

Each model may use 64 MiB including its external files, 1,000,000 triangles counting instances, 10,000 nodes and a hierarchy depth of 256 (roots count as one).
