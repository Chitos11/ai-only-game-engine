"""Build the exact starter example from the collision guide and keep its trace."""
import json
from pathlib import Path
import re
import subprocess
import tempfile

from check_platform import binary, build, cli, require


def record_collision(target):
    with tempfile.TemporaryDirectory() as temp:
        project = Path(temp) / "Lookout"
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        cli(sdk / "engine.dll", "new", "--template", "starter", "--name", "Lookout", "--out", project)
        doc = Path("docs/collision-2d.md").read_text(encoding="utf-8")
        blocks = re.findall(r"^### \x60([\w./]+)\x60\n\x60{3}(?:csharp|json)\n(.*?)\n\x60{3}", doc, re.M | re.S)
        require({name for name, _ in blocks} == {"Program.cs", "data/level.json", "data/walk.json", "data/lookout.json"},
                "Expected all four collision example files")
        for name, body in blocks:
            (project / name).write_bytes((body + "\n").encode("utf-8"))
        build(project, "-p:EngineHeadless=true")
        app = binary(project, "Lookout", False)
        data = project / "data"
        replay = ["--replay", data / "walk.json"]
        cli(app, "validate")
        state = cli(app, "run", *replay)
        require(state["tick"] == 6 and state["state"]["visible"], state)
        cli(app, "verify", "--checks", data / "lookout.json", *replay)
        result = cli(app, "trace", *replay, "--out", target)
        frames = [json.loads(line) for line in target.read_text(encoding="utf-8").splitlines()[1:-1]]
        require([frame["tick"] for frame in frames] == list(range(7)), "Incomplete collision trace")

        def query(tick, *args):
            response = cli(app, "collision", *args, *replay, "--ticks", str(tick))
            require(response["tick"] == tick and response["hash"] == frames[tick]["hash"], response)
            return response

        hero = ["--entity", "hero"]
        first = query(1, *hero, "--limit", "1")
        for key in ("contacts", "overlaps"):
            require(first[key]["items"][0]["entity"] == "coin", first)
        wall = query(3, *hero)
        require(wall["move"]["horizontal"]["entity"] == "brick" and wall["overlaps"]["total"] == 0
                and wall["contacts"]["items"][0]["entity"] == "brick", wall)
        miss = query(3, "--ray", "4,1,10,0", "--layer", "item", "--exclude", "hero")
        require(miss["hit"] is None and miss["reason"] == "layer"
                and miss["excluded"]["target"]["entity"] == "brick", miss)
        guard = query(6, *hero)
        require(guard["contacts"]["items"][0]["entity"] == "guard"
                and guard["move"]["vertical"]["entity"] == "guard", guard)
        rooms = data / "rooms.json"
        rooms.write_text(json.dumps(dict(format=1, start="a", scenes={"a": "level.json", "b": "level.json"})),
                         encoding="utf-8")
        other = cli(app, "collision", *hero, "--data", data, "--scene", rooms, "--start-scene", "b",
                    *replay, "--ticks", "3")
        require(other["scene"] == "b" and other["move"] == wall["move"], other)
        return result
