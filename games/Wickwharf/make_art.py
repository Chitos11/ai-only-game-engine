"""Generate all original meshes, material maps and sound effects with Python 3."""
import binascii
import json
import math
import struct
import wave
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent / "data"
ART = ROOT / "pier"
ART.mkdir(parents=True, exist_ok=True)
catalog = {}
faces = {}
sin, cos, tau = math.sin, math.cos, math.tau
navy, cream, gold, orange = "142f43", "fff1c9", "ffbf35", "ed682a"
red, steel, pine, aqua = "cf433a", "42667a", "147372", "70e1cf"
wood, dark, roof, black = "bd7245", "633e35", "266594", "0b1b32"


def pixel(layer, x, y):
    vein = abs(x - 16) < 1 or (x + y) % 12 < 2
    if layer == "leaf":
        # Cut individual leaf pairs and a central stalk from a transparent card.
        v = 32 - y
        u = abs(x - 16)
        pair = (v - u * .55) % 9
        on = u <= 1 or (u < 15 - .18 * v and 1 < pair < 7 and v > u * .54)
        return (132 if vein else 66, 205, 115, 255 if on else 0)
    seam = min(x, y, 31-x, 31-y) <= 1
    return {
        "base": (255, 231, 152, 255) if seam else (255, 255, 246, 255),
        "metal": (0, 200, 20, 255) if seam else (0, 139, 105, 255),
        "normal": (145 if seam else 128, 128, 254, 255),
        "shade": (157 if seam else 255, 255, 255, 255),
        "light": (255, 182, 70, 255) if seam else (255, 247, 173, 255)
    }[layer]


def png(layer):
    def chunk(key, data):
        return struct.pack(">I", len(data)) + key + data + struct.pack(">I", binascii.crc32(key+data))
    rows = b"".join(b"\0" + bytes(c for x in range(32) for c in pixel(layer, x, y)) for y in range(32))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 32, 32, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def face(colour, *points):
    # Flat normals are derived from counterclockwise faces by the public model loader.
    faces.setdefault(colour, []).append(points)


def box(c, centre, size, angle=0):
    x, y, z = centre
    a, b, d = (s/2 for s in size)
    def point(i, j, k):
        return x + i*a*cos(angle) - j*b*sin(angle), y + i*a*sin(angle) + j*b*cos(angle), z + k*d
    p = [point(i,j,k) for k in (-1,1) for j in (-1,1) for i in (-1,1)]
    for order in [(4,5,7,6),(1,0,2,3),(6,7,3,2),(0,1,5,4),(5,1,3,7),(0,4,6,2)]:
        face(c, *(p[i] for i in order))


def lathe(c, centre, rings, depth=1, sides=12):
    x, y, z = centre
    def ring(h, r):
        return [(x + cos(tau*i/sides)*r, y+h, z + sin(tau*i/sides)*r*depth) for i in range(sides)]
    bands = [ring(h, r) for h, r in rings]
    for lo, hi in zip(bands, bands[1:]):
        for i in range(sides):
            face(c, lo[i-1], hi[i-1], hi[i], lo[i])
    for i in range(sides):
        face(c, (x,y+rings[0][0],z), bands[0][i-1], bands[0][i])
        face(c, (x,y+rings[-1][0],z), bands[-1][i], bands[-1][i-1])


def drum(c, x, y, z, r, height, depth=1, sides=12):
    lathe(c, (x,y,z), [(0,r),(height,r)], depth, sides)


def oval(c, x, y, z, w, h, d):
    lathe(c, (x,y,z), [(h*sin(a), w*cos(a)) for a in (-1.35,-.83,-.35,.35,.83,1.35)], d/w)


def save(name):
    data, views, accessors, primitives, materials, maps = bytearray(), [], [], [], [], []
    def add(raw):
        data.extend(b"\0" * (-len(data) % 4))
        views.append(dict(buffer=0, byteOffset=len(data), byteLength=len(raw)))
        data.extend(raw)
        return len(views)-1

    def texture(key):
        if key not in maps:
            maps.append(key)
        return dict(index=maps.index(key))

    def attribute(values, size):
        raw = b"".join(struct.pack("<"+"f"*size, *v) for v in values)
        a = dict(bufferView=add(raw), componentType=5126, count=len(values), type="VEC"+str(size))
        if size == 3:
            a.update(min=list(map(min, zip(*values))), max=list(map(max, zip(*values))))
        accessors.append(a)
        return len(accessors)-1

    for colour, polygons in faces.items():
        code = {"lens":"ffad20","glass":"4ae1e0","leaf":"ffffff"}.get(colour, colour)
        rgb = [(i/255)**2.2 for i in bytes.fromhex(code)]
        pbr = dict(baseColorFactor=rgb+[1], metallicFactor=0, roughnessFactor=.84)
        material = dict(name=colour, pbrMetallicRoughness=pbr)
        if colour in ("lens", "glass"):
            pbr.update(baseColorTexture=texture("base"), metallicRoughnessTexture=texture("metal"),
                       roughnessFactor=1, metallicFactor=1)
            material.update(normalTexture=texture("normal"), occlusionTexture=texture("shade"),
                            emissiveTexture=texture("light"),
                            emissiveFactor=[1,.55,.08] if colour == "lens" else [.1,.66,.87])
        if colour == "leaf":
            pbr["baseColorTexture"] = texture("leaf")
            material.update(alphaMode="MASK", alphaCutoff=.5, doubleSided=True)
        points, uv = [], []
        for poly in polygons:
            for i in ([0,1,2,0,2,3] if len(poly) == 4 else [0,1,2]):
                points.append(poly[i])
                uv.append([(0,1),(1,1),(1,0),(0,0)][i])
        primitives.append(dict(attributes={"POSITION":attribute(points,3),"TEXCOORD_0":attribute(uv,2)},
                               material=len(materials)))
        materials.append(material)

    doc = dict(asset={"version":"2.0"}, scene=0, scenes=[{"nodes":[0]}], nodes=[{"mesh":0}],
               meshes=[dict(primitives=primitives)], accessors=accessors, bufferViews=views, materials=materials)
    if maps:
        doc.update(images=[dict(bufferView=add(png(k)),mimeType="image/png") for k in maps],
                   textures=[dict(source=i) for i in range(len(maps))])
    doc["buffers"] = [dict(byteLength=len(data))]
    header = json.dumps(doc,separators=(",",":")).encode()
    header += b" " * (-len(header) % 4)
    data.extend(b"\0" * (-len(data) % 4))
    body = struct.pack("<I4s",len(header),b"JSON")+header+struct.pack("<I4s",len(data),b"BIN\0")+data
    (ART / (name+".glb")).write_bytes(struct.pack("<4sII",b"glTF",2,12+len(body))+body)
    catalog[name] = {"file":"pier/"+name+".glb"}
    faces.clear()


def keeper():
    # Oilskin, knitted hat and white cheek patches face +Z.
    oval(gold,0,.51,0,.38,.43,.32)
    drum(orange,0,.28,0,.35,.065,.88)
    oval(navy,0,.98,0,.41,.41,.36)
    for side in (-1,1):
        oval(cream,.144*side,1.053,.288,.197,.235,.113)
        oval(black,.144*side,1.153,.385,.052,.077,.043)
        oval("ffffff",.144*side-.012,1.19,.421,.019,.019,.014)
    box(red,(0,.75,0),(.69,.106,.64))
    box(red,(.18,.615,.31),(.12,.32,.07),.25)
    lathe(orange,(0,1.034,.432),[(-.045,.064),(.012,.118),(.066,.04)],1.36,8)
    drum(red,0,1.262,-.078,.416,.102,.95,16)
    lathe(red,(0,1.352,-.078),[(0,.37),(.15,.28),(.205,.11)],.94,16)
    drum(cream,0,1.409,-.078,.342,.045,.94,16)
    oval(cream,0,1.582,-.078,.117,.12,.117)
    save("keeper")
    oval(navy,0,-.15,0,.116,.259,.137)
    oval("2a566b",0,-.27,0,.094,.112,.12)
    save("flipper")
    oval(orange,0,.085,.06,.164,.086,.239)
    save("boot")


def crab():
    oval(red,0,.43,0,.54,.325,.39)
    oval(orange,0,.4,.26,.46,.17,.146)
    for side in (-1,1):
        for y, r, col in [(.68,.063,orange),(.82,.14,cream)]:
            drum(col,.21*side,y,.119,r,.18)
        oval(black,.21*side,.923,.247,.061,.084,.048)
        for z in (-.19,.04,.27):
            box(red,(.46*side,.226,z),(.48,.107,.126),-.68*side)
    drum(gold,0,.66,-.16,.039,.29)
    for x in (-.084,.084):
        drum(gold,x,.915,-.16,.088,.05)
    save("clockCrab")
    box(orange,(.153,0,0),(.34,.138,.132))
    oval(red,.29,.081,0,.204,.233,.18)
    for x in (.17,.416):
        box(red,(x,.285,0),(.12,.24,.19),.32 if x<.3 else -.32)
    save("claw")


def lights():
    for name, shade in (("lantern","lens"),("beacon","glass")):
        drum(navy,0,0,0,.29,.09)
        drum(gold,0,.072,0,.253,.069)
        drum(shade,0,.14,0,.217,.416)
        for side in (-1,1):
            box(dark,(.23*side,.347,0),(.055,.45,.067))
        lathe(navy,(0,.53,0),[(0,.29),(.065,.305),(.155,.131)])
        drum(gold,0,.682,0,.085,.065)
        for side in (-1,1):
            box(gold,(side*.119,.76,0),(.038,.2,.05),side*.31)
        box(gold,(0,.846,0),(.207,.04,.05))
        save(name)


def dock():
    box("116782",(0,-.26,0),(1,.45,1))
    save("water")
    box("70d9d6",(0,0,0),(.58,.016,.046))
    box("3fbac5",(.28,0,.088),(.34,.016,.04))
    save("ripple")
    box(dark,(0,-.35,0),(1,.63,1))
    save("timber")
    for i, tint in enumerate(["ca9363","d6a779","dea975","cb9869"]):
        box(tint,(0,-.048,0),(.996,.095,.958))
        for side in (-1,1):
            box("855639",(.473*side,0,0),(.009,.01,.095))
        box("b1815b",(-.13,0,.29),(.236,.004,.022))
        for j in range(3):
            box("ffe2a8",(((j+2*i)%5-2)*.15,.001,(j-1)*.234),(.054+j*.038,.004,.018))
        save("board"+str(i))
    box(wood,(0,.225,0),(1,.45,1))
    box("f2cc89",(0,.463,0),(1,.07,1))
    for k in (-1,1):
        box(dark,(k*.412,.255,0),(.11,.51,1))
    box("f5e0ac",(0,.385,.482),(.64,.099,.024))
    for k in (-1,0,1):
        box(red,(k*.243,.491,.484),(.119,.115,.018))
    save("rail")
    drum(dark,0,-.53,0,.21,1.28)
    for y, c in [(.09,cream),(.213,red),(.46,cream),(.583,red)]:
        drum(c,0,y,0,.221,.124)
    drum(cream,0,.724,0,.236,.066)
    drum(navy,0,.788,0,.18,.042)
    save("post")
    for i in (-1,0,1):
        x = i*.41
        face("leaf",(-.32,0,.04),(.32,0,.04),(x+.31,1.15-abs(x),-abs(x)),(x-.31,1.15-abs(x),-abs(x)))
    drum(red,0,-.04,0,.26,.28)
    drum(orange,0,.22,0,.31,.082)
    save("fern")
    for c, roof_tint, name in [(cream,roof,"boathouse"),("b4e2da",red,"store")]:
        box(c,(0,.653,0),(.95,1.306,.93))
        box(dark,(0,.099,0),(.983,.2,.966))
        for side in (-1,1):
            box(roof_tint,(side*.248,1.53,0),(.584,.119,1),-side*.615)
            box(cream,(side*.245,1.476,.486),(.553,.073,.028),-side*.615)
            box(wood,(side*.438,.652,.46),(.059,1.3,.072))
            box(gold,(side*.295,.763,.489),(.164,.42,.022))
            box(steel,(side*.295,.763,.506),(.02,.42,.02))
        for j in range(-3,4):
            for side in (-1,1):
                box(steel if name == "boathouse" else "ac322e",
                    (side*.246,1.591,j*.136),(.568,.035,.019),-side*.615)
        box(cream,(0,1.735,0),(.065,.127,1))
        box(roof_tint,(0,.531,.476),(.284,1.06,.037))
        box(cream,(0,.91,.502),(.174,.093,.018))
        box(navy,(-.232,1.68,-.24),(.132,.72,.188))
        box(red,(-.232,2.06,-.24),(.156,.119,.233))
        save(name)
    drum(pine,0,.006,0,1.109,.05,1,32)
    drum(cream,0,.064,0,1.035,.025,1,32)
    drum(aqua,0,.096,0,.936,.016,1,32)
    drum(pine,0,.112,0,.738,.01,1,32)
    for side in (-1,1):
        for z in (-.21,.225):
            box(cream,(side*.17,.154,z),(.378,.028,.146))
    box(pine,(0,.179,0),(.17,.015,.82))
    drum(gold,0,.2,0,.116,.024)
    save("pad")
    drum(wood,0,0,0,.54,.072)
    drum(cream,0,.074,0,.458,.035)
    drum(gold,0,.112,0,.372,.03)
    save("spot")
    # A weathered brass bollard with two loose turns of rope.
    drum(navy,0,.023,0,.196,.333)
    drum(gold,0,.35,0,.257,.108)
    for y in (.112,.203):
        drum(cream,0,y,0,.237,.081)
    save("cleat")

def effects():
    # Short mechanical effects, each with its own pitch envelope.
    sounds = {}
    for event, start, end, duration in [("lift",432,1024,.135),("lower",660,210,.18),
            ("hit",175,56,.17),("fog",206,68,.56),("lit",690,1760,.48)]:
        samples = bytearray()
        for i in range(int(44100 * duration)):
            t = i / 44100
            u = t / duration
            phase = tau * (start + .5 * (end-start) * u) * t
            wavelet = sin(phase) + .26*sin(2.03*phase) + .18*sin(3.02*phase)
            samples.extend(struct.pack("<h",int(10500 * wavelet * (1-u)**2 * min(1,i/90))))
        sounds[event] = event + ".wav"
        with wave.open(str(ROOT / sounds[event]), "wb") as out:
            out.setparams((1,2,44100,0,"NONE","NONE"))
            out.writeframes(samples)
    write("sounds", {"format":1,"sounds":sounds})


def write(name, value):
    (ROOT / (name+".json")).write_text(json.dumps(value,indent=2)+"\n", encoding="utf8")


if __name__ == "__main__":
    keeper()
    crab()
    lights()
    dock()
    write("models",{"format":1,"models":catalog})
    effects()
