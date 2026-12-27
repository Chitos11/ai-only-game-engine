# Checking scene assets before play

## Try a typo in a new starter

From the repository root with .NET 10 and Python 3, create a fresh project.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name TestGame --out ../AssetDemo
cd ../AssetDemo
```

Save this as `example.py` inside the new project. Run it once with `python example.py`. It adds one component, a one-pixel PNG, a region and a clip. The player asks for `hero/wlak`.

```python
from pathlib import Path
import json
import struct
import zlib

demo = Path("Demo.cs")
source = demo.read_text(encoding="utf-8")
source = source.replace("namespace Starter;", 'namespace Starter;\n\n'
    'internal sealed record Appearance([property: AssetReference("clip")] string? Sprite);')
source = source.replace("registry.Register<Position>",
    'registry.Register<Appearance>("starter.art");\n        registry.Register<Position>')
demo.write_text(source, encoding="utf-8")

def chunk(tag, body):
    return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body))

data = Path("data")
png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 6, 0, 0, 0))
png += chunk(b"IDAT", zlib.compress(b"\0\x52\xf1\xcb\xff", 0)) + chunk(b"IEND", b"")
(data / "hero.png").write_bytes(png)
hero = dict(file="hero.png", regions={"idle": dict(x=0, y=0, width=1, height=1)},
            clips={"walk": dict(fps=2, loop=True, frames=["idle"])})
(data / "images.json").write_text(json.dumps(dict(format=1, images={"hero": hero})), encoding="utf-8")
path = data / "level.json"
scene = json.loads(path.read_bytes())
scene["entities"][0]["components"]["starter.art"] = {"sprite": "hero/wlak"}
path.write_bytes((json.dumps(scene, indent=2) + "\n").encode())
```

Run `dotnet run -- validate`. It exits with code 2 before opening a window. The error points to `$.entities[0].components['starter.art'].sprite` and suggests `hero/walk`. `dotnet run -- assets --name hero/wlak` also shows the unresolved reference with exit code 1.

Change `hero/wlak` to `hero/walk` in `data/level.json`. You can use this Python command.

```sh
python -c "from pathlib import Path; p=Path('data/level.json'); p.write_bytes(p.read_bytes().replace(b'hero/wlak', b'hero/walk'))"
dotnet run -- validate
dotnet run -- assets --kind clip
dotnet run -- assets --name hero/walk
dotnet run -- assets --entity player
dotnet run -- assets --unused true
```

The clip now has one use. The example leaves the drawing code unchanged. Only values in the scene count as references, so the image and region can appear in the unused results even though the clip depends on them.

## Reference fields

Use `[AssetReference("image")]` on a string member of a registered component or resource. On positional records use the `property:` target as above. The kinds are `image`, `region`, `clip`, `sound` and `music`. Use the complete case-sensitive name, including the image prefix for a region or clip. A nullable string can be null. An empty string is invalid. Lists and maps of names are unsupported. `describe` shows `assetReference` on the field schema.

`validate` and `play` check the effective values after defaults and prefab overrides, including unreachable scenes in a list. A shared error points to its definition once. A failed `play --scene data/level.json --watch true` edit keeps the last game and recording. Use [`play --data data --watch true`](scene-watch.md) to edit source images and their manifest in the open window. Restart for sound and font changes. State-only replay commands skip asset validation. Frame checks still load the images they draw.

## Reading the inventory

- `assets` lists assets in ordinal kind and name order. Select a different scene or list with `--scene FILE`. File paths use `/` relative to the corresponding manifest directory. Font paths are project-relative as in `data/fonts.json`. Each region and clip reports the file of its image.
- `bytes` and `sha256` describe the exact bytes on disk. For scenes compare `sceneHash` with `validate`, or with the per-scene hash for a list. If only `sha256` changes, check for line endings or whitespace changes. Canonical JSON also normalizes key order and equivalent numbers. A different `sceneHash` means the game data changed.
- `useCount` counts effective scene references, including each entity inheriting a prefab field. Scene destinations and the list's `$.start` (or its `--start-scene` override) count as scene uses. `--entity ID` filters the rows. `--name NAME` shows their `uses`, including source path and entity. Add `--kind` to disambiguate names. `--from` starts at 0 and `--limit` defaults to 100. `total`, `remaining` and `next` page through uses for a name query and assets otherwise. Keep any `--scene FILE` option when applying `next`.
- `--unused true` means **not referenced by a scene**. It also lists unregistered PNG, WAV and Ogg files under the data directory with `listed: false`. Code can use names the query cannot see. No files are edited or removed.
- Exit code 0 means the inventory was read successfully. Code 1 indicates a broken entry or unresolved reference, even when filters hide that row. Look for `error` on the affected entries. Missing files have null byte counts and hashes. A manifest that cannot be read or an invalid option returns code 2.
