"""Draw the night sky, Bell Island and its mail ship. Run with Python 3 and Pillow."""
from pathlib import Path
from random import Random
from PIL import Image, ImageDraw

out = Path(__file__).parent / "data"
rng = Random(607)
cream = "#ffe6b4"
mint = "#7de8d1"
brick = "#ec855b"
slate = "#23385a"
ink = "#121e3c"
light = "#a4cfed"
sky = Image.new("RGB", (800, 640))
d = ImageDraw.Draw(sky)
for y in range(640):
    blend = min(1., y / 560)
    d.line((0, y, 800, y), tuple(round(a + blend * (b-a)) for a, b in
                                zip((12, 21, 49), (83, 107, 149))))
for _ in range(580):
    x, y = rng.randrange(800), rng.randrange(560)
    d.point((x, y), rng.choice([cream, "#a5a4c8", light, "#5f8ebc"]))
    if rng.randrange(15) == 0:
        d.line((x-1, y, x+1, y), cream)
        d.line((x, y-2, x, y+2), cream)
for i, color in enumerate(["#475987", "#384c78", "#28385d", "#1b2b4f"]):
    for x in range(-30, 845, 24):
        y = 508 + 40 * i - rng.randrange(45)
        r = rng.randint(21, 70)
        d.ellipse((x-r, y, x+r, y+r), color)
        d.rectangle((x-r, y+r//2, x+r, 700), color)
for i in range(34):
    x, y = rng.randrange(800), rng.randrange(50, 468)
    for j in range(rng.randint(1, 4)):
        d.line((x-4*j, y+j*3, x+23+j*6, y+j*3), "#58698b")
sky.save(out / "sky.png")

def canvas():
    global art, d
    art = Image.new("RGBA", (200, 250))
    d = ImageDraw.Draw(art)


def polygon(color, *coords):
    d.polygon(coords, color)


def box(x, y, w, h, color):
    d.rectangle((x, y, x+w-1, y+h-1), color)


def window(x, y):
    box(x, y, 6, 10, ink)
    box(x+1, y+1, 4, 7, cream)
    box(x, y+4, 6, 1, brick)


def house(x, y, w, h, color):
    box(x, y-h, w, h, color)
    box(x+w-8, y-h, 8, h, slate)
    polygon(ink, x-4, y-h, x+w//2, y-h-17, x+w+5, y-h, x+w+5, y-h+3, x-4, y-h+3)
    polygon(brick, x-4, y-h, x+w//2, y-h-17, x+w//2+7, y-h)
    for u in range(x+4, x+w-10, 9):
        window(u, y-h+7)


canvas()
for i, color in enumerate(["#455889", "#6688a2", "#ead6bc"]):
    r = 49 - 9 * i
    d.ellipse((127-r, 64-r, 127+r, 64+r), color)
for x, y in [(124, 65), (141, 48), (109, 54), (132, 76)]:
    d.ellipse((x, y, x+5, y+3), "#d2bcb0")
for x in range(15, 180, 12):
    y = 158 + rng.randrange(30)
    polygon(rng.choice([ink, "#265273", "#375678"]), x, 140, x+24, 140, x+11, y, x+6, y+8)
for x, h in [(20, 10), (40, 37), (139, 37), (159, 25)]:
    polygon("#265273", x-8, 139, x, 133-h, x+9, 139)
box(36, 141, 133, 7, ink)
box(38, 141, 131, 2, mint)
for x, y in [(47, 151), (63, 154), (156, 150)]:
    box(x, y, 2, 45, "#6fa5b8")
    box(x+2, y, 2, 36, light)
    box(x, y+49, 2, 4, mint)
house(28, 141, 37, 21, "#6998b6")
house(132, 141, 24, 19, "#8b7c97")
house(86, 141, 43, 38, "#b48a90")
polygon("#f2cea6", 64, 140, 71, 71, 87, 71, 94, 140)
polygon("#985f68", 84, 140, 81, 71, 88, 71, 94, 140)
for y in (88, 116):
    box(69, y, 19, 7, brick)
window(75, 100)
box(62, 72, 35, 5, ink)
box(68, 49, 22, 23, ink)
box(70, 51, 18, 19, cream)
box(77, 49, 2, 23, slate)
polygon(brick, 61, 49, 79, 31, 97, 49)
box(78, 22, 2, 11, cream)
polygon(mint, 80, 22, 94, 25, 80, 28)
for x in range(42, 146, 11):
    box(x, 144, 3, 2, cream)
art.save(out / "station.png")

canvas()
for x in (56, 83, 116, 144):
    d.line((x, 112, 96+(x-100)//2, 164), light)
polygon(brick, 17, 53, 63, 70, 55, 112, 10, 123, 26, 88)
polygon("#8a536a", 17, 85, 60, 85, 51, 96, 17, 98)
for i, color in enumerate([ink, "#88526a", brick, "#fdad73", cream]):
    top, bottom = 38+i, 130-i*13
    d.ellipse((28+i, top, 186-i, bottom), color)
for x, w in [(48, 52), (71, 62), (102, 72), (133, 84)]:
    d.arc((x, 39, w+67, 128), 99, 257, "#854c65", width=2)
box(32, 92, 149, 2, cream)
for x in range(49, 174, 16):
    d.ellipse((x, 103, x+6, 109), ink)
    box(x+2, 105, 3, 3, mint)
house(76, 166, 42, 22, "#bc8383")
polygon("#986170", 49, 157, 148, 157, 127, 180, 71, 180)
polygon(slate, 58, 164, 138, 164, 125, 178, 70, 178)
box(46, 157, 107, 3, mint)
for x in range(74, 127, 10):
    box(x, 167, 4, 4, cream)
box(115, 145, 17, 12, cream)
d.line((115, 145, 123, 152, 131, 145), brick, 2)
box(55, 137, 2, 20, cream)
polygon(mint, 55, 137, 29, 141, 55, 147)
for x, length in [(83, 17), (116, 25)]:
    box(x, 180, 1, length, cream)
    d.ellipse((x-3, 178+length, x+3, 187+length), mint)
    box(x, 189+length, 1, 3, cream)
art.save(out / "airship.png")
