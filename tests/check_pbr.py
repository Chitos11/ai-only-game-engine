"""Independent glTF fixtures and linear-light reference values for the SDL model path."""
import base64
import binascii
import copy
import json
import math
import shutil
import struct
import subprocess
import zlib
from pathlib import Path

from check_platform import WINDOWS, binary, require
from check_render import ENV, call


def png(width, height, rgba):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", binascii.crc32(kind + data))

    rows = b"".join(b"\0" + rgba[y:y+4*width] for y in range(0, len(rgba), 4*width))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def uri(data, mime="application/octet-stream"):
    return "data:" + mime + ";base64," + base64.b64encode(data).decode()


def plane(*, metal=0, rough=1, color=(.5, .3, .2, 1), tangent=False, uv=(1, 1), offset=0,
          normal=(0, 0, 1), scale=(1, 1, 1), vertex=None, textures=None, sampler=None, invert_v=False):
    blob, views, accessors = bytearray(), [], []

    def add(kind, array, **fields):
        data = struct.pack("<" + ("H" if kind == "SCALAR" else "f") * len(array), *array)
        views.append(dict(buffer=0, byteOffset=len(blob), byteLength=len(data)))
        blob.extend(data)
        accessors.append(dict(type=kind, count=6 if kind == "SCALAR" else 4, bufferView=len(views)-1,
                              componentType=5123 if kind == "SCALAR" else 5126, **fields))
        return len(views)-1

    v0, v1 = (uv[1], 0) if invert_v else (0, uv[1])
    attrs = dict(POSITION=add("VEC3", [-1,-1,0, 1,-1,0, 1,1,0, -1,1,0], min=[-1,-1,0], max=[1,1,0]),
                 TEXCOORD_0=add("VEC2", [offset,v0, uv[0]+offset,v0, uv[0]+offset,v1, offset,v1]))
    if normal:
        attrs["NORMAL"] = add("VEC3", normal * 4)
    if tangent:
        attrs["TANGENT"] = add("VEC4", [1, 0, 0, 1 if invert_v else -1] * 4)
    if vertex:
        attrs["COLOR_0"] = add("VEC4", vertex * 4)
    prim = dict(material=0, attributes=attrs, indices=add("SCALAR", [0,1,2,0,2,3]))
    pbr = dict(baseColorFactor=color, metallicFactor=metal, roughnessFactor=rough)
    mat = dict(pbrMetallicRoughness=pbr)
    doc = dict(asset={"version": "2.0"}, scenes=[dict(nodes=[0])], nodes=[dict(mesh=0, scale=scale)],
               meshes=[dict(primitives=[prim])], materials=[mat], bufferViews=views, accessors=accessors,
               buffers=[dict(byteLength=len(blob), uri=uri(blob))])
    if textures:
        doc.update(textures=[], images=[], samplers=[sampler or {}])
        for name, data in textures.items():
            slot = pbr if name in ("baseColor", "metallicRoughness") else mat
            slot[name + "Texture"] = dict(index=len(doc["textures"]))
            doc["textures"].append(dict(source=len(doc["images"]), sampler=0))
            doc["images"].append(dict(uri=uri(data, "image/png")))
    return doc


def large_count():
    # Small indexed GLB with implicit zero positions. Reject before materialising a single vertex.
    obj = dict(asset={"version":"2.0"}, scenes=[dict(nodes=[0])], nodes=[dict(mesh=0)],
               meshes=[dict(primitives=[dict(attributes={"POSITION":0}, indices=1)])],
               buffers=[dict(byteLength=4)], bufferViews=[dict(buffer=0, byteLength=3)],
               accessors=[dict(componentType=5126, count=400000000, type="VEC3", min=[0]*3, max=[0]*3),
                          dict(componentType=5121, count=3, type="SCALAR", bufferView=0)])
    data = json.dumps(obj, separators=(",", ":")).encode()
    assert len(data) <= 492
    return struct.pack("<4sIII4s", b"glTF", 2, 524, 492, b"JSON") + data.ljust(492) + struct.pack("<I4s4B", 4, b"BIN\0", 0, 1, 2, 0)


def rejection(app, folder):
    manifest = folder / "models.json"
    bad = {}

    def put(name, doc, *expected):
        (folder / (name + ".gltf")).write_text(json.dumps(doc))
        bad[name] = expected

    (folder / "budget.glb").write_bytes(large_count())
    bad["budget"] = ("Accessor[0]", "400000000", "3000000")
    doc = plane()
    doc["accessors"][0]["count"] = 1500001
    doc["meshes"][0]["primitives"] *= 2
    put("total", doc, "3000002", "3000000")
    one = png(1, 1, b"\xff"*4)
    for name, data, mime, reason in [
            ("wide", png(8193, 1, b""), "image/png", "8193"),
            ("wrongType", one, "image/jpeg", "image/jpeg"),
            ("truncated", one[:-6], "image/png", "PNG"),
            ("interlaced", one[:28]+b"\1"+one[29:], "image/png", "PNG"),
            ("broken", b"not an image", "image/png", "image"),
            ("shortJpeg", b"\xff\xd8\xff\xe0\0\4JF", "image/jpeg", "JPEG")]:
        doc = plane()
        (folder / (name+".dat")).write_bytes(data)
        doc["images"] = [dict(uri=name+".dat", mimeType=mime)]
        put(name, doc, "Image[0]", reason, *(["8192"] if name == "wide" else []))
    doc = plane()
    doc["images"] = [dict(uri=uri(png(8000, 4001, b""), "image/png"))] * 2
    put("pixels", doc, "Image[1]", "64016000", "64000000")
    files = {k: {"file": k + (".glb" if k == "budget" else ".gltf")} for k in bad}
    manifest.write_text(json.dumps({"format":1, "models": files}))
    for command in ("validate", "models"):
        result = call(app, command, "--data", folder, error="400000000")
        require(result["errorCount"] == len(files), result)
        for name, expected in bad.items():
            msg = next(e["message"] for e in result["errors"] if e["path"] == f"$.models['{name}'].file")
            require(all(word in msg for word in (*expected, name, files[name]["file"]))
                    and "Model generated by" not in msg, (command, name, msg))


def rgb(linear):
    def convert(v):
        return round(255 * (v*12.92 if v <= .0031308 else 1.055*min(1, v)**(1/2.4) - .055))
    return tuple(convert(v) for v in linear)


def linear(value):
    x = value / 255
    return x / 12.92 if x <= .04045 else ((x + .055) / 1.055)**2.4


def reference(metal, rough, ao=1, emission=(0, 0, 0), albedo=(.5, .3, .2)):
    # At the centre of an odd-sized image N=V=(0,0,1). Evaluate Cook–Torrance
    # with separable Smith masking and pi units of incident radiance.
    nl = .32 / math.sqrt(.6**2 + 1 + .32**2)
    nh = math.sqrt((1 + nl) / 2)
    a2 = rough**4
    distribution = a2 / (math.pi * (1 + nh*nh*(a2-1))**2)
    masking = 2 * nl / (nl + math.sqrt(a2 + (1-a2)*nl*nl))
    result = []
    for base, e, top, bottom in zip(albedo, emission, (132, 200, 255), (38, 24, 16)):
        f0 = .04*(1-metal) + base*metal
        f = f0 + (1-f0)*(1-nh)**5
        lambert = base*(1-metal)/math.pi
        direct = math.pi * nl * (lambert + distribution*masking*f/(4*nl))
        sky = (linear(top) + linear(bottom)) / 2
        indirect = base*(1-metal) + sky*f0*(1-.5*rough)
        result.append(.65*direct + .35*ao*indirect + e)
    return rgb(result)


def lights(folder):
    white = (1,1,1,1)
    def solid(*values):
        return png(1, 1, bytes(values) + b"\xff")
    corners = png(2, 2, bytes.fromhex("ff0000ff 00ff00ff 0000ffff ffff00ff"))
    cases = {}
    expected = {}
    for m in (0, 1):
        for i, r in enumerate((.2, .5, 1)):
            name = f"m{m}r{i}"
            cases[name] = plane(metal=m, rough=r)
            expected[name] = reference(m, r)
    cases["channels"] = plane(metal=1, textures={"metallicRoughness": solid(42, 128, 192)})
    expected["channels"] = reference(192/255, 128/255)
    cases["ao"] = plane(textures={"occlusion": solid(64, 250, 1)})
    cases["ao"]["materials"][0]["occlusionTexture"]["strength"] = .75
    expected["ao"] = reference(0, 1, .25 + .75*64/255)
    cases["glow"] = plane(textures={"emissive": solid(100, 145, 245)})
    cases["glow"]["materials"][0]["emissiveFactor"] = [.1,.3,.4]
    expected["glow"] = reference(0, 1, emission=(.1*linear(100),.3*linear(145),.4*linear(245)))
    cases["u_product"] = plane(textures={"baseColor": solid(220, 172, 123)}, vertex=[.25,.7,.8,1])
    expected["u_product"] = rgb([.5*.25*linear(220),.3*.7*linear(172),.2*.8*linear(123)])
    cases["flat"] = plane(normal=None)
    expected["flat"] = reference(0, 1)
    cases["back"] = plane(normal=(0, 0, -1))
    cases["back"]["materials"][0]["doubleSided"] = True
    cases["back"]["buffers"][0]["uri"] = uri(base64.b64decode(cases["back"]["buffers"][0]["uri"].split(",")[1])[:-12]
                                               + struct.pack("<6H", 2,1,0,3,2,0))
    expected["back"] = reference(0, 1)
    for name, wrap, offset in (("uv",10497,0), ("repeat",10497,1), ("clamp",33071,1), ("mirror",33648,1)):
        cases["u_"+name] = plane(color=white, textures={"baseColor":corners}, offset=offset,
                                  sampler=dict(wrapS=wrap, magFilter=9728))
    for name, cutoff in (("keep",.5), ("drop",.501)):
        cases["u_"+name] = plane(color=(1,0,0,.5))
        cases["u_"+name]["materials"][0].update(alphaMode="MASK", alphaCutoff=cutoff)
    expected["u_keep"] = (255,0,0)
    cases["u_mips"] = plane(color=white, uv=(16,16), textures={"baseColor":png(64,64,
        b"".join(bytes([255*((i+j)%2)])*3+b"\xff" for j in range(64) for i in range(64)))})
    expected["u_mips"] = rgb([.5]*3)
    for name, scale in (("regular",(1,1,1)), ("flip",(-1,1,1)), ("stretch",(2,.7,1))):
        for axis in ("x","y"):
            for sign in (-1,1):
                for t in (False,True):
                    value = (128+sign*100,128,207) if axis == "x" else (128,128+sign*100,207)
                    key = f"{name}_{axis}{sign}_{int(t)}"
                    cases[key] = plane(scale=scale, tangent=t, textures={"normal":solid(*value)}, invert_v=True)
                    cases[key]["materials"][0]["normalTexture"]["scale"] = .75
    # Mirroring the UVs rather than the object reverses the supplied or derived bitangent.
    for t in (False, True):
        cases[f"uvflip{int(t)}"] = plane(tangent=t, textures={"normal":solid(128, 228, 207)})
        cases[f"uvflip{int(t)}"]["materials"][0]["normalTexture"]["scale"] = .75
    cases["tilt"] = plane(normal=(-.6,0,.8), scale=(2,1,.5))
    length = math.hypot(.3, 1.6)
    cases["explicit"] = plane(normal=(-.3/length,0,1.6/length))
    cases["nScale"] = plane(tangent=True, textures={"normal": solid(240,128,190)})
    cases["nScale"]["materials"][0]["normalTexture"]["scale"] = 0
    expected["nScale"] = reference(0,1)
    # Share a single source image between colour and data bindings.
    cases["shared"] = plane(color=white, textures={"baseColor":solid(128,128,128)})
    cases["shared"]["materials"][0]["occlusionTexture"] = {"index":0}
    cases["shared"]["materials"][0]["pbrMetallicRoughness"]["metallicFactor"] = 0
    v = linear(128)
    expected["shared"] = reference(0, 1, 128/255, albedo=(v, v, v))
    for name, tint in (("red",(1,0,0,1)), ("green",(0,1,0,1))):
        doc = plane(color=tint, textures={"baseColor":solid(255,255,255)})
        mat = doc["materials"][0]
        mat["pbrMetallicRoughness"]["metallicRoughnessTexture"] = {"index":0}
        for key in ("emissive", "normal", "occlusion"):
            mat[key+"Texture"] = {"index":0}
        cases[name] = doc
        masked = copy.deepcopy(doc)
        masked["materials"][0]["alphaMode"] = "MASK"
        cases["mask"+name] = masked
    # The left half is transparent. The second model also fails the vertex alpha test on the right.
    mask = png(2, 1, bytes.fromhex("ffffff00 ffffffff"))
    for name, alpha in (("cutout", 1), ("vertexHole", .6)):
        doc = plane(color=(1,1,1,.8), vertex=[1,1,1,alpha], textures={"baseColor": mask},
                    sampler={"magFilter":9728, "minFilter":9728})
        doc["materials"][0].update(alphaMode="MASK", alphaCutoff=.5)
        cases[name] = doc
    cases["twoSided"] = plane()
    cases["twoSided"]["materials"][0]["doubleSided"] = True
    models = {}
    for name, obj in cases.items():
        (folder/(name+".gltf")).write_text(json.dumps(obj))
        models[name] = {"file":name+".gltf"}
    (folder/"models.json").write_text(json.dumps({"format":1,"models":models}))
    return expected


def compare(root):
    # Same 65x65 metallic surface on a full-screen plane. Allow a 2-code
    # difference for sRGB conversion, fused shader arithmetic and UNORM rounding.
    paths = [root / (os+"-traces") / "gpu/pbr.rgba" for os in ("windows","linux")]
    a, b = (path.read_bytes() for path in paths)
    require(len(a) == len(b) == 65*65*4, "Missing PBR reference pixels")
    worst = max(abs(x-y) for x,y in zip(a,b))
    require(worst <= 2, ("Cross-platform PBR delta",worst))
    print("Maximum PBR channel delta", worst, flush=True)
    compare_shadows(*(path.with_name("shadow.rgba").read_bytes() for path in paths))


def compare_shadows(first, second):
    require(len(first) == len(second) == 193 * 193 * 4, "Missing shadow pixels")
    deltas = [max(abs(x-y) for x, y in zip(first[i:i+4], second[i:i+4])) for i in range(0, len(first), 4)]
    # Allow 2 UNORM levels, plus 0.5% rasterization/PCF edge pixels.
    large = sum(d > 2 for d in deltas)
    require(large <= len(deltas) // 200, ("Shadow delta", max(deltas), large))
    print("Shadow reference max delta, pixels >2", max(deltas), large, flush=True)


def check_pbr(app, folder, trace):
    rejection(app, folder)
    expected = lights(folder)
    subprocess.run(["dotnet", binary(Path("tests/GpuProbe"), "GpuProbe"), "pbr", folder],
                   check=True, env=ENV if WINDOWS else dict(ENV, SDL_VIDEO_DRIVER="offscreen"), timeout=120)

    def pixel(name, x=32, y=32):
        data = (folder / (name+".rgba")).read_bytes()
        i = (x+y*65)*4
        return tuple(data[i:i+3])

    def close(a, b, name):
        require(len(a)==len(b)==3 and max(abs(x-y) for x,y in zip(a,b)) <= 2, (name,a,b))
    for name, value in expected.items():
        close(pixel(name),value,name)
    require(pixel("u_drop") != pixel("u_keep"), "MASK cutoff")
    for name in ("u_uv","u_repeat"):
        for (x,y), color in zip(((16,48),(48,48),(16,16),(48,16)),
                                ((255,0,0),(0,255,0),(0,0,255),(255,255,0))):
            close(pixel(name,x,y), color, name)
    close(pixel("u_clamp",48,48), (0,255,0), "clamp right")
    close(pixel("u_clamp",16,48), (0,255,0), "clamp left")
    close(pixel("u_mirror",48,48), (255,0,0), "mirrored repeat")
    for t in (0,1):
        close(pixel(f"uvflip{t}"), pixel("regular_y-1_1"), "glTF normal Y on mirrored UVs")
    close(pixel("tilt"), pixel("explicit"), "inverse transpose")
    for shape in ("regular","flip","stretch"):
        for axis in ("x","y"):
            for sign in (-1,1):
                key = f"{shape}_{axis}{sign}_"
                close(pixel(key+"0"),pixel(key+"1"),key)
            s = -1 if axis == "x" and shape != "flip" else 1
            lit = pixel(f"{shape}_{axis}{s}_0")
            dark = pixel(f"{shape}_{axis}{-s}_0")
            require(lit[0] > dark[0]+12, (shape,axis,lit,dark))
    trace.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(folder/"m1r1.rgba", trace)
    subprocess.run(["dotnet", binary(Path("tests/GpuProbe"), "GpuProbe"), "shadows", folder],
                   check=True, env=ENV if WINDOWS else dict(ENV, SDL_VIDEO_DRIVER="offscreen"), timeout=180)
    from check_render import decode
    compare_shadows(decode(Path("tests/GpuProbe/shadow.png"), 193, 193), (folder/"shadow.rgba").read_bytes())
    shutil.copyfile(folder/"shadow.rgba", trace.with_name("shadow.rgba"))
    print("PBR lighting, UV, tangent frames, masking, sampling, budgets and 600 draws passed",flush=True)
