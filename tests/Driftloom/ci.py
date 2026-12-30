"""Exercise an assembled Driftloom overlay without reading engine internals."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import shutil


def command(app, *args, codes=(0,), **kwargs):
    r = subprocess.run(["dotnet", app, *args], capture_output=True, text=True, encoding="utf-8", **kwargs)
    assert r.returncode in codes, (args, r.stdout[-1500:], r.stderr[-1500:])
    return json.loads(r.stdout if r.returncode == 0 else r.stderr)


def initial(app):
    title = command(app, "run", "--ticks", "0")
    assert title.get("scene") == "title" and title["state"]["required"] == 0, title


def invalid_data(app):
    with tempfile.TemporaryDirectory() as d:
        root = Path(d) / "data"
        shutil.copytree(app.parent / "data", root)
        path = root / "port.json"
        original = path.read_text(encoding="utf-8")
        for target, name, key, val in [
            ("hero", "engine.collision3d", "center", dict(x=-5, y=1, z=-3)),
            ("ferry", "loom.part", "from", dict(x=0, y=1, z=-38.7)),
            ("ferry", "loom.part", "rider", "missing"),
            ("ferry", "loom.part", "travel", 0),
            ("", "loom.island", "speed", 99),
            ("", "loom.island", "next", "missing"),
        ]:
            data = json.loads(original)
            entities = {e["id"]: e["components"] for e in data["entities"]}
            (entities[target] if target else data["resources"])[name][key] = val
            path.write_text(json.dumps(data), encoding="utf-8")
            r = subprocess.run(["dotnet", app, "validate", "--scene", root / "list.json"],
                               capture_output=True, text=True, encoding="utf-8")
            message = r.stderr + r.stdout
            assert r.returncode != 0 and "port.json" in message and key in message, (key, message[:800])


def traces(app, output):
    data = app.parent / "data"
    output.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory() as temp, output.open("wb") as dst:
        for plan, end in [("basic",1834),("all",2839),("recover",1956),("close",105)]:
            replay = data / (plan+".json")
            command(app,"verify","--replay",replay,"--checks",data/(plan+".checks.json"))
            path = Path(temp) / (plan+".jsonl")
            command(app,"trace","--replay",replay,"--out",path,"--to",str(end))
            with path.open(encoding="utf-8") as stream:
                assert json.loads(next(stream))["tickRate"] == 30
                count = 0
                for line in stream:
                    tick = json.loads(line)
                    if "reason" in tick:
                        assert tick["tick"] == end and count == end+1 and not stream.read().strip(), tick
                        break
                    assert tick["tick"] == count and len(tick["hash"]) == 64
                    dst.write(f'{plan} {count} {tick["hash"]}\n'.encode("ascii"))
                    count += 1
                assert count == end+1, count
            print(plan,count,flush=True)
    with output.open("rb") as src:
        assert sum(1 for line in src if line.endswith(b"\n")) == 6738


def verify(app, output, tmp):
    initial(app)
    invalid_data(app)
    traces(app, output)
    tests = Path(__file__).resolve().parent
    project = app.parents[3]
    harness = tmp / "probe"
    harness.mkdir()
    for path in tests.glob("*.cs*"):
        shutil.copy2(path, harness)
    subprocess.run(["dotnet","build",harness,"-c","Release","-p:Port="+str(project)],check=True)
    probe = harness / "bin" / "Release" / "net10.0" / "Probe.dll"
    for args in [[],["route","basic","all","recover"],["random","4"]]:
        subprocess.run(["dotnet",probe,app.parent/"data",*args],check=True,cwd=harness)
    for plan in ["basic","all","recover"]:
        name = plan+".json"
        assert json.loads((app.parent/"data"/name).read_text(encoding="utf-8")) == json.loads(
            (harness/name).read_text(encoding="utf-8")), plan
    for script in ["screen.py","window.py"]:
        subprocess.run([sys.executable,"-B","-X","utf8",tests/script,app],check=True)


if __name__ == "__main__":
    from assemble import make
    with tempfile.TemporaryDirectory() as d:
        verify(make(Path(d)/"Driftloom"),Path(sys.argv[1]).resolve(),Path(d))
