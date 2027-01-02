"""Standalone Wickwharf integration checks. Run from the repository root."""
import json
import shutil
import subprocess
import struct
import sys
import tempfile
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
GAME = ROOT / "games/Wickwharf"


def invalid_data(run, data, work):
    for case, names in [
        ("unknown", ["level.json","pip","unknown-lamp"]),
        ("inside", ["level.json","pip","wall"]),
        ("pace", ["level.json","quay.tide","pace"]),
        ("broken", ["keeper","keeper.glb"])
    ]:
        folder = work / case
        shutil.copytree(data, folder)
        level = folder / "level.json"
        scene = json.loads(level.read_text())
        player = scene["entities"][0]["components"]["quay.place"]
        if case == "unknown":
            player["model"] = "unknown-lamp"
        elif case == "inside":
            player["z"] = -162
        elif case == "pace":
            scene["resources"]["quay.tide"]["pace"] = 1000
        else:
            (folder / "pier/keeper.glb").write_bytes(b"truncated")
        level.write_text(json.dumps(scene))
        result = run("validate", "--scene", level, "--data", folder, bad=True)
        assert all(name in json.dumps(result) for name in names), (case, result["error"])
    print("Invalid model, GLB, start and pace rejected with file and name")


def commands(project):
    dll = project / "bin/Release/net10.0/Wickwharf.dll"
    def run(*args, bad=False):
        p = subprocess.run(["dotnet",dll,*map(str,args)], cwd=project, capture_output=True, encoding="utf8")
        if (p.returncode != 0) != bad:
            raise RuntimeError(f"{args[0]} exit {p.returncode}: {(p.stdout+p.stderr)[-1200:]}")
        result = json.loads(p.stdout if p.stdout.strip() else p.stderr)
        assert result["ok"] != bad
        return result
    return run


def drive(run, project, work, pad):
    # Translate game inputs back to button edges, then check how SDL resolved them.
    pressed = set()
    steps = []
    for part in json.loads((project / "data/win.json").read_text()):
        state = part["input"]
        held = set()
        for axis, low, high in [("x","Left","Right"),("z","Up","Down")]:
            if state[axis]:
                held.add(("Pad." if pad else "") + (low if state[axis] < 0 else high))
        if state["act"]:
            held.add("Pad.A" if pad else "Space")
        step = {"ticks":part["ticks"]}
        if held-pressed:
            step["down"] = sorted(held-pressed)
        if pressed-held:
            step["up"] = sorted(pressed-held)
        steps.append(step)
        pressed = held
    steps[-1].update(tick=1273, expect={"status":"clear","lit":4,"hits":1})
    label = "pad" if pad else "keyboard"
    script = work / (label+".json")
    record = work / (label+"-tape.json")
    script.write_text(json.dumps({"format":1,"steps":steps}))
    run("play","--drive",script,"--record",record,"--vsync","false")
    run("verify","--replay",record,"--checks","data/checks.json")
    print(label,"completed a shift through SDL",flush=True)


def inventory(run):
    models = run("models")
    assert models["remaining"] == 0 and models["total"] >= 8
    primitives, textured, masked = {}, set(), set()
    maps = ["baseColor", "metallicRoughness", "normal", "occlusion", "emissive"]
    for model in models["models"]:
        name = model["name"]
        detail = run("models", "--name", name)
        assert detail["remaining"] == 0
        primitives[name] = len(detail["primitives"])
        for m in detail["materials"]:
            if all(m[k+"Image"] is not None for k in maps):
                textured.add((name, m["name"]))
            if m["alphaMode"] == "MASK":
                masked.add(name)
    assert len(textured) >= 2 and "fern" in masked
    print(len(primitives), "models, five maps", sorted(textured), "MASK", sorted(masked))
    return primitives


def walls(scene, objects):
    physical = {e["id"]: e["components"]["quay.place"] for e in scene["entities"]
                if e["components"]["quay.place"].get("role") == "wall"}
    visible = {o["entity"]: o["world"] for o in objects if o["name"] == "wall"}
    assert visible.keys() == physical.keys() and len(visible) == 9
    for name, box in visible.items():
        p = physical[name]
        error = []
        for index, axis, size in [(0, "x", "w"), (2, "z", "d")]:
            left, right = box["min"][index], box["max"][index]
            centre, extent = p.get(axis, 0)/100, p[size]/100
            error.append(round(abs(right-left-extent), 4))
            assert abs(left-(centre-extent/2)) <= .2 and abs(right-(centre+extent/2)) <= .2
        print(name, "width/depth error (m)", error)
        assert max(error) <= .2
    return visible


def inspect_route(run, data):
    primitives = inventory(run)
    scene = json.loads((data/"level.json").read_text())
    mirror = run("frame3d", "--entity", "westHouse", "--detail", "true")["objects"]
    assert mirror[0]["transform"][0] < 0 and mirror[0]["pixels"] > 0
    ticks = set(range(1, 1274, 20))
    end = 0
    for part in json.loads((data/"win.json").read_text()):
        end += part["ticks"]
        ticks.add(end)
    ticks.update([17, 225, 354, 660, 964, 1268, 1272])
    samples = []
    for tick in sorted(ticks):
        frame = run("frame3d", "--replay", "data/win.json", "--ticks", tick, "--limit", 500)
        items = frame["objects"]
        assert frame["tick"] == tick and frame["sun"]["shadowDistance"] == 35
        assert 100 <= len(items) == frame["objectsTotal"] <= 500
        assert all(o["entity"] and o["name"] for o in items)
        if tick == 1:
            assert {o["model"] for o in items} == set(primitives)
            count = sum(primitives[o["model"]] for o in items)
            print(len(items), "models placed,", count, "primitives per pass,", frame["visible"], "visible")
            obstacles = walls(scene, items)
        coat, = [o for o in items if o["entity"] == "pip" and o["name"] == "coat"]
        samples.append((coat["pixels"], tick))
        assert coat["pixels"] > 0, tick
        lights = [o for o in items if o["name"] in ("waiting", "carried", "lit")]
        assert len(lights) == 4
        for light in lights:
            box = light["world"]
            assert light["state"] != "outside", (tick, light)
            for name, wall in obstacles.items():
                assert any(box["max"][k] <= wall["min"][k] or box["min"][k] >= wall["max"][k]
                           for k in [0, 2]), (tick, light["entity"], name)
    print(len(ticks), "visibility samples, minimum (pixels, tick)", min(samples), flush=True)


def rgba(path):
    # Engine render writes unfiltered RGBA8 scanlines. Deflate streams may vary.
    source = path.read_bytes()
    assert source[:8] == b"\x89PNG\r\n\x1a\n" and source[12:16] == b"IHDR"
    assert struct.unpack_from(">IIBBBBB", source, 16) == (1280, 720, 8, 6, 0, 0, 0)
    stream = bytearray()
    i = 8
    while i < len(source):
        size, tag = struct.unpack_from(">I4s", source, i)
        chunk = source[i+4:i+8+size]
        assert zlib.crc32(chunk) == struct.unpack_from(">I", source, i+8+size)[0]
        if tag == b"IDAT":
            stream.extend(chunk[4:])
        i += 12 + size
    raw = zlib.decompress(stream)
    stride = 1 + 1280 * 4
    assert len(raw) == 720 * stride and not any(raw[::stride])
    return b"".join(raw[i+1:i+stride] for i in range(0, len(raw), stride))


def compare(run, work):
    path = work / "carrying.png"
    report = run("render", "--replay", "data/win.json", "--ticks", 225, "--out", path)
    assert report["tick"] == 225 and report["state"]["carry"] == 0
    for field in ["warnings", "skippedText", "truncatedLines", "missingCodePoints", "missingFonts"]:
        assert not report.get(field), (field, report.get(field))
    actual, expected = rgba(path), rgba(GAME / "reference.png")
    delta = bytes(abs(a-b) for a, b in zip(actual, expected))
    mean = sum(delta)/len(delta)
    different = sum(max(delta[i:i+4]) > 12 for i in range(0, len(delta), 4)) / (1280*720)
    print(f"Frame 225 mean RGBA error {mean:.4f}, pixels over 12 levels {different:.3%}", flush=True)
    assert mean <= 1.5 and different <= .015


def check(output):
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp).resolve()
        sdk, project, audit = work / "sdk", work / "Wickwharf", work / "audit"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk],
                       cwd=ROOT, check=True)
        subprocess.run(["dotnet", sdk/"engine.dll", "new", "--template", "skyway",
                        "--name", "Wickwharf", "--out", project], cwd=work, check=True)
        shutil.copytree(GAME, project, dirs_exist_ok=True)
        subprocess.run(["dotnet", "build", "-c", "Release", "-p:EngineHeadless=true"],
                       cwd=project, check=True)
        data = project / "data"
        run = commands(project)
        run("validate")
        invalid_data(run, data, work)
        results = run("verify", "--cases", "data/cases.json")["results"]
        assert [(r["tick"], r["finished"]) for r in results] == [(1273, True), (2201, True)]
        print("Verified both tapes", flush=True)
        subprocess.run(["dotnet", project/"bin/Release/net10.0/Wickwharf.dll", "audit", audit],
                       cwd=project, check=True)
        for name in ("win.json", "fall.json"):
            assert json.loads((audit/name).read_text()) == json.loads((data/name).read_text())
        hashes = (audit/"ticks.txt").read_bytes()
        assert len(hashes.splitlines()) == 3474
        perf = run("perf", "--replay", "data/win.json")
        print("Median us, step and HUD", perf["step"]["medianUs"], perf["draw"]["medianUs"])
        inspect_route(run, data)
        compare(run, work)
        for pad in [False, True]:
            drive(run, project, work, pad)
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_bytes(hashes)


if __name__ == "__main__":
    check(Path(sys.argv[1]))
