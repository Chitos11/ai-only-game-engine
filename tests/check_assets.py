"""Run the documented repair and include the raw CLI bytes in the OS comparison."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

from check_scenes import run


def check_assets(tool, project):
    run(tool, "new", "--name", "TestGame", "--template", "starter", "--out", project)
    doc = Path("docs/assets.md").read_text(encoding="utf-8")
    script, = re.findall(r"^```python\n(.*?)\n```", doc, re.M | re.S)
    repair, = re.findall(r'^python -c "(.+)"$', doc, re.M)
    subprocess.run([sys.executable, "-c", script], cwd=project, check=True, timeout=20)
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q", "-p:EngineHeadless=true"], check=True)
    app = project / "bin/Release/net10.0/TestGame.dll"
    error, = run(app, "validate", code=2)["errors"]
    assert error["path"] == "$.entities[0].components['starter.art'].sprite" and error["allowed"] == ["hero/walk"]
    assert run(app, "assets", "--name", "hero/wlak", code=1)["uses"][0]["entity"] == "player"
    subprocess.run([sys.executable, "-c", repair], cwd=project, check=True, timeout=20)
    level = project / "data/level.json"
    lines = level.read_bytes().splitlines()
    digest = hashlib.sha256()
    stamps = []
    for end in (b"\n", b"\r\n"):
        raw = end.join(lines) + end
        level.write_bytes(raw)
        flags = ["--scene", level]
        normalized = run(app, "validate", *flags)["sceneHash"]
        for query in ([], ["--kind", "clip"], ["--name", "hero/walk"], ["--entity", "player"], ["--unused", "true"]):
            data = subprocess.check_output(["dotnet", app, "assets", *flags, *query], timeout=90)
            assert data.endswith(b"}\n") and b"\r" not in data and str(project).encode() not in data
            digest.update(data)
            result = json.loads(data)
            assert result["ok"]
            rows = result["assets"]
            if not query:
                assert {row["kind"] for row in rows} == {"scene", "font", "clip", "region", "image"}
                row, = [row for row in rows if row["kind"] == "scene"]
                assert row["bytes"] == len(raw) and row["sha256"] == hashlib.sha256(raw).hexdigest()
                assert row["sceneHash"] == normalized
                stamps.append((row["bytes"], row["sha256"], normalized))
            elif query[0] == "--unused":
                assert rows and all(row["useCount"] == 0 for row in rows)
            else:
                clip, = rows
                assert clip["name"] == "hero/walk" and clip["useCount"] == 1
                if query[0] == "--name":
                    assert result["uses"][0]["component"] == "starter.art"
    a, b = stamps
    assert a[0] != b[0] and a[1] != b[1] and a[2] == b[2], stamps
    print("Asset query sha256=" + digest.hexdigest(), flush=True)
    return digest.hexdigest()
