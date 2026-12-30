"""Rebuild the authored island layouts. The JSON files are editable directly."""
import json
from pathlib import Path
root = Path(__file__).resolve().parent / "data"
root.mkdir(exist_ok=True)
rooms = ["title", "dawn", "port", "dusk", "end"]


def put(name, obj):
    (root / (name + ".json")).write_text(json.dumps(obj, indent=2) + "\n", encoding="utf-8")


def point(x, y, z):
    return dict(x=x, y=y, z=z)


def island(stage):
    items = []
    prefabs = {}
    length = [56, 56, 74, 90, 56][stage]
    sky, mist, fog = [(0x3a7fbc, 0xffdfbc, .017), (0x467aba, 0xffd5a8, .018),
                      (0x196b91, 0x9fe3dc, .025), (0x433875, 0xf4a2b5, .022),
                      (0x3d629a, 0xffd39e, .016)][stage]
    level = dict(stage=stage, next=rooms[(stage + 1) % 5], speed=4.8, jump=8, gravity=20,
                 length=length, sky=sky, mist=mist, fog=fog)
    layers = [dict(name=n, blocks=["solid"] if n in ("hero", "guard") else [], touches=[])
              for n in ("hero", "solid", "prize", "guard", "hazard")]

    def add(id, kind, x, y, d, w, h, l, **fields):
        layer = {"hero": "hero", "guard": "guard", "spike": "hazard", "thread": "prize",
                 "reel": "prize", "gate": "prize"}.get(kind, "solid")
        prefabs[kind] = {"components": {"loom.part": {"kind": kind}, "engine.collision3d": {"layer": layer}}}
        props = {"engine.collision3d": {"center": point(x, y, -d), "size": point(w, h, l)}}
        if fields:
            props["loom.part"] = fields
        items.append(dict(id=id, prefab=kind, components=props))

    def floor(id, start, end, y=0, x=0, w=12):
        add(id, "floor", x, y-1, round((start+end)/2, 4), w, 2, round(end-start, 4))

    add("hero", "hero", 0, .8, 0, .8, 1.6, .8)
    floor("dock", -5, 3)
    floor("rim", 3, 8)
    add("screen", "wall", -5, 1.7, 3.4, 1, 3.4, 5)
    floor("loom", 10, 22)
    add("light-a", "thread", 0, .85, 13, .8, 1, .8)
    side = -1 if stage == 2 else 1
    floor("outcrop", 12, 18, .5, side * 9, 4)
    add("spool-a", "reel", side * 9, 1.35, 15, .8, 1, .8)
    # A foot exactly 0.4 beyond the painted lip still has support.
    floor("quay", 28, 36.01 if stage in (2, 3) else 36)
    if stage == 2:
        floor("strand", 22, 28, 0, 0, 4)
    else:
        add("shuttle", "rail", 6, -.4, 25, 4, .8, 5.8,
            **{"from": point(6,-.4,-25), "to": point(0,-.4,-25), "travel": 60})
        add("wing", "rail", -6, -.4, 25, 2, .8, 5.8,
            **{"from": point(-6,-.4,-25), "to": point(-3.4,-.4,-25), "travel": 26})
    high = 1 if stage in (2, 3) else 0
    if high:
        add("ferry", "boat", 0, -.4, 38.7, 5, .8, 5.2, rider="cargo",
            **{"from": point(0,-.4,-38.7), "to": point(0,.6,-47.3), "travel": 90, "dwell": 48})
        add("cargo", "crate", 1.4, .8, 38.7, 1.4, 1.6, 1.4)
        floor("gallery", 49.99, 70 if stage == 3 else length+4, 1)
        if stage == 3:
            add("last", "rail", -6, .6, 73, 4, .8, 5.8,
                **{"from": point(-6,.6,-73), "to": point(0,.6,-73), "travel": 60})
            floor("crown", 76, length+4, 1)
            add("bristles", "spike", 0, 1.15, 84, 6, .3, 1.4, travel=75)
            add("highwall", "wall", 4, 3.5, 80, 1, 5, 6)
        add("thorns", "spike", 0, 1.15, 54, 4, .3, 1.5, travel=90)
        add("cover", "wall", -2, 2.4, 57, 2.6, 2.8, 1)
        add("chest", "crate", 2.5, 1.9, 59, 1.6, 1.8, 1.6)
        add("eye", "guard", -4, 1.8, 62, .7, 1.6, .7,
            **{"from": point(-4,1.8,-62), "to": point(4,1.8,-62), "travel": 120})
    else:
        floor("gallery", 36, length+4)
        add("shrine", "wall", 3, 2, 40, 3, 4, 3)
        add("sill", "wall", -3.4, .55, 37, 3.5, 1.1, 2)
    floor("roost", length-14, length-8, high+.6, -side * 9, 4)
    add("spool-b", "reel", -side * 9, high+1.45, length-11, .8, 1, .8)
    add("light-b", "thread", 0, high+.85, length-9, .8, 1, .8)
    add("gate", "gate", 0, high+1, length, 2, 2, .4)
    put(rooms[stage], {"format": 1, "resources": {"loom.island": level, "loom.clock": {},
        "engine.layers3d": {"layers": layers}}, "prefabs": prefabs, "entities": items})


put("list", {"format": 1, "start": "title", "scenes": {k: k + ".json" for k in rooms}})
for stage in range(5):
    island(stage)
