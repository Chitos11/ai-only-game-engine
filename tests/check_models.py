"""Exercise the published SKYWAY template. All models are built here or in the shipped guide."""
import base64
import copy
import json
import re
import struct
import subprocess
import sys
import time
from pathlib import Path

from check_platform import WINDOWS, binary, require
from check_render import NATIVE, call, decode


def write_model(folder, name, doc):
    path = folder / (name + ".gltf")
    path.write_text(json.dumps(doc), encoding="utf8")
    return {"file": path.name}


def data_uri(content):
    return "data:application/octet-stream;base64," + base64.b64encode(content).decode()


def examples(folder):
    # The small orange triangle occupies the upper left at z=0. Its mirror is lower right.
    vertices = [(-1, .25, 0), (-.25, .25, 0), (-1, 1, 0)]
    points = b"".join(struct.pack("<3f", *p) for p in vertices)
    doc = {
        "asset": {"version": "2.0"}, "scenes": [{"nodes": [0, 2]}, {"nodes": [3]}],
        "nodes": [{"translation": [1, 0, 0], "children": [1]},
                  {"matrix": [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -1, 0, 0, 1], "mesh": 0},
                  {"scale": [-1, 1, 1], "translation": [0, -1.25, 0], "mesh": 0},
                  {"translation": [99, 0, 0], "mesh": 0}],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "material": 0}]}],
        "materials": [{"pbrMetallicRoughness": {"baseColorFactor": [1, .25, .003, 1]}}],
        "buffers": [{"byteLength": len(points), "uri": data_uri(points)}],
        "bufferViews": [{"buffer": 0, "byteLength": len(points)}],
        "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3",
                       "min": [-1, .25, 0], "max": [-.25, 1, 0]}]
    }
    models = {"pair": write_model(folder, "pair", doc)}
    for size, fmt, component in [(1, "B", 5121), (2, "H", 5123), (4, "I", 5125)]:
        variant = copy.deepcopy(doc)
        blob = b"".join(struct.pack("<8f", *p, 0, 0, 1, 0, 1) for p in vertices)
        blob += struct.pack("<3" + fmt, 0, 1, 2)
        variant["buffers"] = [{"uri": data_uri(blob), "byteLength": len(blob)}]
        variant["bufferViews"] = [{"buffer": 0, "byteLength": 96, "byteStride": 32, "target": 34962},
                                  {"buffer": 0, "byteOffset": 96, "byteLength": 3 * size, "target": 34963}]
        variant["accessors"] += [
            {"bufferView": 0, "byteOffset": 12, "componentType": 5126, "count": 3, "type": "VEC3"},
            {"bufferView": 0, "byteOffset": 24, "componentType": 5126, "count": 3, "type": "VEC2"},
            {"bufferView": 1, "componentType": component, "count": 3, "type": "SCALAR"}]
        prim = variant["meshes"][0]["primitives"][0]
        prim["attributes"].update(NORMAL=1, TEXCOORD_0=2)
        prim["indices"] = 3
        key = f"index{8 * size}"
        models[key] = write_model(folder, key, variant)
    sparse = copy.deepcopy(doc)
    sparse["buffers"] = [{"uri": data_uri(points + bytes(range(3))), "byteLength": 39}]
    sparse["bufferViews"].append({"buffer": 0, "byteOffset": 36, "byteLength": 3})
    del sparse["accessors"][0]["bufferView"]
    sparse["accessors"][0]["sparse"] = {"count": 3, "indices": {"bufferView": 1, "componentType": 5121},
                                        "values": {"bufferView": 0}}
    models["sparse"] = write_model(folder, "sparse", sparse)

    side = copy.deepcopy(variant)
    (folder / "parts").mkdir()
    (folder / "parts/a b.bin").write_bytes(blob)
    side["buffers"][0]["uri"] = "parts/a%20b.bin"
    side["images"] = [{"uri": "parts/dot.png"}]
    (folder / "parts/dot.png").write_bytes(base64.b64decode(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="))
    side["textures"] = [{"source": 0}]
    side["materials"][0]["pbrMetallicRoughness"]["baseColorTexture"] = {"index": 0}
    side["materials"][0].update(doubleSided=True, alphaMode="MASK")
    models["side"] = write_model(folder, "side", side)
    # A farther, green primitive drawn last must not cover the orange face.
    far = copy.deepcopy(doc)
    far["materials"][0]["pbrMetallicRoughness"]["baseColorFactor"] = [0, 1, 0, 1]
    far["nodes"][0]["translation"][2] = -1
    far["nodes"][2]["translation"][2] = -1
    models["far"] = write_model(folder, "far", far)
    return models, doc, variant, points, blob


def failures(app, folder, doc, indexed, points, blob):
    bad, causes = {}, {}

    def add(name, cause, mutate, source=doc):
        case = copy.deepcopy(source)
        mutate(case)
        bad[name] = write_model(folder, name, case)
        causes[name] = cause

    def primitive(case):
        return case["meshes"][0]["primitives"][0]

    add("lines", "lines", lambda x: primitive(x).update(mode=1))
    add("points", "points", lambda x: primitive(x).update(mode=0))
    add("position", "POSITION", lambda x: primitive(x).update(attributes={}))
    add("empty", "triangle", lambda x: x.update(scenes=[{"nodes": []}]))
    add("required", "KHR_texture_transform", lambda x: x.update(extensionsRequired=["KHR_texture_transform"]))
    add("cycle", "cycle", lambda x: x["nodes"][1].update(children=[0]))
    add("nodes", "10001", lambda x: x.update(nodes=[{}] * 10001))
    add("depth", "257", lambda x: x.update(nodes=[{"children": [i+1]} for i in range(256)] + [{}]))
    add("triangles", "1000002", lambda x: x["accessors"][0].update(count=1500003))
    add("nan", "Accessor", lambda x: x["buffers"][0].update(uri=data_uri(struct.pack("<f", float("nan")) + points[4:])))
    add("index", "Accessor", lambda x: x["buffers"][0].update(uri=data_uri(blob[:-4] + struct.pack("<I", 8))), indexed)
    add("short", "Accessor", lambda x: x["bufferViews"][0].update(byteLength=28))
    for name, uri in [("parent", "%2e%2e/a.bin"), ("network", "https://example.invalid/file"), ("absolute", "/data/a.bin")]:
        add(name, "relative", lambda x: x["buffers"][0].update(uri=uri))
    add("missing", "missing.bin", lambda x: x["buffers"][0].update(uri="missing.bin"))
    with (folder / "large.bin").open("wb") as stream:
        stream.truncate(64 * 1024 * 1024)
    add("huge", "67108864", lambda x: x["buffers"][0].update(uri="large.bin"))
    (folder / "cut.glb").write_bytes(b"glTF")
    bad["cut"] = {"file": "cut.glb"}
    causes["cut"] = "GLB"
    manifest = folder / "models.json"
    manifest.write_text(json.dumps({"format": 1, "models": bad}))
    result = call(app, "validate", "--data", folder, error="lines")
    require(result["errorCount"] == len(bad), result)
    for name, cause in causes.items():
        error = next((e for e in result["errors"] if e["path"] == f"$.models['{name}'].file"), None)
        require(error and bad[name]["file"] in error["message"] and cause.lower() in error["message"].lower(), (name, error))
    manifest.write_text('{"format":1,"models":{"a":{"File":"flag.glb"},"a":{"file":"Flag.glb"}}}')
    errors = call(app, "models", "--data", folder, error="Unknown field")["errors"]
    require([e["path"] for e in errors] == ["$.models['a'].File", "$.models['a'].file",
                                             "$.models['a']", "$.models['a'].file"], errors)



def check_models(engine, project):
    call(engine, "new", "--template", "skyway", "--name", "Flags", "--out", project)
    folder = project / "data"
    guide = (project / "docs/models.md").read_text(encoding="utf8")
    code = dict(re.findall(r"```(\w+)\n(.*?)\n```", guide, re.S))
    subprocess.run([sys.executable, "-c", code["python"]], cwd=project, check=True)
    manifest = folder / "models.json"
    manifest.write_text(code["json"])
    scene = project / "SkyScene.cs"
    source = scene.read_text(encoding="utf8")
    pilot = "DrawPilot(game.Player, game.Tick);"
    scene.write_text(source.replace(pilot, pilot + "\n        " + code["csharp"]), encoding="utf8")
    app = binary(project, "Flags")

    def build():
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q"], check=True)

    build()
    require("MIT License" in (app.parent / "LICENSE-SharpGLTF.txt").read_text(), "Missing glTF license")
    require("MIT License" in (app.parent / "LICENSE-StbImageSharp.txt").read_text(), "Missing JPEG license")
    require(call(app, "validate")["models"] == 1, "Missing model count")
    require(call(app, "models")["models"][0]["triangles"] == 1, "GLB triangle")
    require("models" in call(app, "describe", "--section", "models"), "Model schema")
    overview = subprocess.check_output(["dotnet", app, "overview"], cwd=project, encoding="utf8")
    info = json.loads(overview)
    require(info["ok"] and len(overview.strip()) <= 1500 and info["level"] == "data/level.json"
            and "data/models.json" in info["data"], ("SKYWAY overview", len(overview.strip()),
                                                      {k: len(str(v)) for k, v in info.items()}))
    png = project / "flag.png"
    call(app, "render", "--out", png)
    require(decode(png, 1024, 636).count(bytes([255, 137, 10, 255])) > 100, "Guide triangle missing")
    require(decode(png, 1024, 636).count(bytes([32, 218, 191, 255])) > 100, "Guide texture missing")
    scene3d = call(app, "frame3d", "--model", "flag")
    flag = scene3d["objects"][0]
    require(scene3d["matched"] == 1 and flag["model"] == "flag" and flag["triangles"] == 1
            and flag["world"] == {"min": [-2, 1, 0], "max": [0, 3, 0]}
            and flag["state"] == "visible" and flag["pixels"] > 200, flag)
    raw = subprocess.check_output(["dotnet", app, "frame3d"])
    require(len(json.loads(raw)["objects"]) == 100, "Default 3D page")
    print("SKYWAY with flag, default frame3d bytes", len(raw), flush=True)

    require(scene3d["sun"]["shadowDistance"] == 0, "Shadows should start disabled")
    original = scene.read_text(encoding="utf8")
    begin = "_renderer.Begin(camera,"
    setting = re.search(r"`(_renderer\.ShadowDistance = [^`]+;)`", guide)[1]
    scene.write_text(original.replace(begin, setting + "\n        " + begin), encoding="utf8")
    build()
    sun = call(app, "frame3d", "--model", "flag")["sun"]
    require(sun["shadowDistance"] == 40 and sun["ambient"] == .63, sun)
    shadow = project / "shadow.png"
    call(app, "render", "--out", shadow)
    normal, shaded = decode(png, 1024, 636), decode(shadow, 1024, 636)
    darkened = sum(a > b + 5 for a, b in zip(normal[::4], shaded[::4]))
    require(darkened > 500, ("Guide shadows missing", darkened))
    print("SKYWAY guide shadow pixels", darkened, flush=True)
    scene.write_text(original, encoding="utf8")

    # Instrument only this temporary project, after testing the unmodified guide.
    # Capture the query's final IDs for a pixel-wise comparison with the SDL image.
    measure = """
        if (game.Tick == 1)
        {
            _renderer.Begin(new Camera3D(new(0,0,2), Vector3.Zero, Vector3.UnitY, MathF.PI / 2), 0, 0);
            var column = Mesh3D.Column(250);
            for (int i = 0; i < 500; ++i)
                _renderer.Draw(column, Matrix4x4.CreateScale(.14f) *
                    Matrix4x4.CreateTranslation((i % 25 - 12) * .24f, (i / 25 - 9.5f) * .18f, 0), 0);
            return;
        }
"""
    dump = """
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "ids.bin"),
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(_renderer.Pixels).ToArray());
"""
    scene.write_text(scene.read_text(encoding="utf8").replace("var camera = game.Camera;",
                     measure + "        var camera = game.Camera;").replace(code["csharp"], code["csharp"] + dump),
                     encoding="utf8")
    build()
    for lib in NATIVE["win-x64" if WINDOWS else "linux-x64"]:
        (app.parent / lib).unlink()
    query = call(app, "frame3d", "--model", "flag", "--scene", folder / "level.json")
    require(query["objects"] == [flag], "Headless picking differs")
    ids = (app.parent / "ids.bin").read_bytes()
    cpu = {i for i, (v,) in enumerate(struct.iter_unpack("<I", ids)) if v & 0xffffff == flag["index"] + 1}
    colors = {bytes([255,137,10,255]), bytes([32,218,191,255])}
    rgba = decode(png, 1024, 636)
    gpu = {i for i in range(1024*576) if rgba[4*i:4*i+4] in colors}
    require(len(cpu) == flag["pixels"] and len(cpu & gpu) >= .99 * len(cpu | gpu), (len(cpu), len(gpu)))
    for a, b in ((cpu, gpu), (gpu, cpu)):
        require(all(any(i+dx+dy in b for dx in (-1, 0, 1) for dy in (-1024, 0, 1024)) for i in a-b),
                "Flag differs beyond one edge pixel")
    print("Flag pixels, CPU, SDL and symmetric difference", len(cpu), len(gpu), len(cpu ^ gpu), flush=True)
    start_time = time.perf_counter()
    many = call(app, "frame3d", "--ticks", "1", "--groups", "true")
    elapsed = time.perf_counter() - start_time
    require(many["groups"][0]["count"] == 500 and many["groups"][0]["pixels"] > 0, many)
    print(f"frame3d 500 objects, 500000 triangles including startup {elapsed:.3f}s", flush=True)
    models, doc, indexed, points, blob = examples(folder)
    manifest.write_text(json.dumps({"format": 1, "models": models}))
    result = call(app, "models", "--data", folder)
    require(result["total"] == len(models), result)
    for model in result["models"]:
        z = -1 if model["name"] == "far" else 0
        require(model["triangles"] == 2 and model["bounds"] == {"min": [-1, -1, z], "max": [1, 1, z]}, model)
    args = ["models", "--data", folder, "--name", "side"]
    page = call(app, *args, "--limit", "1")
    require(len(page["nodes"]) == 1 and page["next"] and page["nodes"][0]["index"] == 0, page)
    detail = call(app, *args)
    require(detail["nodes"][1]["parent"] == 0 and detail["primitives"][0]["normals"]
            and detail["primitives"][0]["uv0"] and detail["materials"][0]["baseColorImage"] == 0
            and detail["images"][0]["mimeType"] == "image/png" and detail["notes"] == [] and detail["materials"][0]["alphaMode"] == "MASK", detail)
    (folder / "extra.gltf").write_text(json.dumps(doc))
    assets = call(app, "assets", "--kind", "model", "--data", folder, "--unused", "true")
    listed = {x["file"]: x["listed"] for x in assets["assets"]}
    require(listed["parts/a b.bin"] and listed["parts/dot.png"] and not listed["extra.gltf"]
            and not listed["flag.glb"], listed)

    # Inspect renderer pixels before the HUD, using the same camera and mesh on all backends.
    probe = """
        _renderer.CullBackFaces = true;
        _renderer.Begin(new Camera3D(new(0,0,3), Vector3.Zero, Vector3.UnitY), 0, 0);
        _renderer.DrawModel(Program.Models["pair"], Matrix4x4.Identity, lit: false);
        _renderer.DrawModel(Program.Models["far"], Matrix4x4.Identity, lit: false);
        var pixels = _renderer.Pixels;
        int center = _renderer.Width / 2 + _renderer.Width * (_renderer.Height / 2);
        int offset = _renderer.Height / 5;
        int upper = center - (_renderer.Height / 8) * _renderer.Width;
        int lower = center + (_renderer.Height * 23 / 100) * _renderer.Width;
        if ((pixels[upper - offset] & 0xffffff) != 0xff890a ||
            (pixels[lower + offset] & 0xffffff) != 0xff890a ||
            (pixels[upper + offset] & 0xffffff) != 0 ||
            (pixels[lower - offset] & 0xffffff) != 0)
            throw new Exception("Model axes, depth, winding or sRGB mismatch.");
"""
    start = source.index("        var camera = game.Camera;")
    scene.write_text(source[:start] + probe + source[source.index("\n    }", start):], encoding="utf8")
    build()
    call(app, "render", "--out", project / "pair.png")
    if WINDOWS:
        for renderer in ("cpu", "warp"):
            call(app, "capture", "--renderer", renderer, "--out", project / f"{renderer}.png")
    failures(app, folder, doc, indexed, points, blob)
    print("Static model guide, pixels, formats and validation passed", flush=True)
