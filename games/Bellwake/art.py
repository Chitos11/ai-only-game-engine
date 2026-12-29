"""Rebuild Bellwake's original pixel art. Requires Python 3 and Pillow."""
import json
import math
import random
from pathlib import Path

from PIL import Image, ImageDraw

DATA = Path(__file__).parent / "data"
ART = DATA / "art"
ART.mkdir(exist_ok=True)
manifest = {}
rng = random.Random(714)
ink = "#071425"
gold = "#ffbf57"
white = "#fff4c5"
sea = "#31e0cf"
red = "#ff6959"
blue = "#16739b"


def canvas(width, height, color=None):
    global image, d
    image = Image.new("RGBA", (width, height), color)
    d = ImageDraw.Draw(image)


def save(name, scale=2):
    out = image.resize((image.width*scale, image.height*scale), Image.Resampling.NEAREST)
    out.save(ART / (name + ".png"), optimize=True)
    manifest[name] = {"file": "art/" + name + ".png"}


def oval(x, y, rx, ry, color, stroke=None):
    d.ellipse((x-rx, y-ry, x+rx, y+ry), color, stroke)


def rect(x, y, w, h, color):
    d.rectangle((x, y, x+w-1, y+h-1), color)


def points(ps, c, stroke=None):
    d.polygon(ps, c, stroke)


def mix(a, b, ratio):
    return tuple(round(i + (j-i)*ratio) for i, j in zip(a, b))


def star(x, y, color, r=2):
    rect(x-r, y, r*2+1, 1, color)
    rect(x, y-r, 1, r*2+1, color)


def bell(x, y, hot=False):
    bronze, mid, edge, gleam = ("#9b2450", red, gold, white) if hot else ("#704038", "#cd7940", gold, white)
    oval(x, y-11, 6, 6, edge, ink)
    oval(x, y-11, 3, 3, ink)
    for sign in (-1, 1):
        points([(x+sign*8,y-4),(x+sign*19,y-13),(x+sign*18,y-7),
                (x+sign*13,y+1),(x+sign*12,y+9),(x+sign*19,y+14),
                (x+sign*5,y+14)], bronze, ink)
        d.line([(x+sign*12,y-6),(x+sign*18,y-11)], edge, 2)
    oval(x, y+11, 5, 6, edge, ink)
    oval(x, y-1, 12, 11, mid, ink)
    points([(x-11,y-2),(x+11,y-2),(x+13,y+7),(x+16,y+10),(x-16,y+10)], mid)
    rect(x-10, y-3, 3, 10, edge)
    rect(x+6, y-6, 5, 13, bronze)
    rect(x-4, y-10, 8, 2, edge)
    rect(x-12, y-5, 25, 2, edge)
    oval(x, y+10, 16, 4, edge, ink)
    oval(x, y+11, 13, 2, ink)
    for i in (-1, 1):
        rect(x+i*11, y+11, 2, 4, mid)
    points([(x-8,y+1),(x,y-4),(x+8,y+1),(x,y+7)], ink)
    oval(x, y+1, 4, 4, red if hot else sea)
    rect(x-1, y-1, 3, 6, ink)
    rect(x-2, y-1, 2, 2, gleam)
    star(x-8, y-7, gleam)


def diver(x, y, step=0):
    for sign in (-1, 1):
        leg = y+9+step*sign
        rect(x+sign*4-2, leg-2, 6, 5, ink)
        rect(x+sign*4-1, leg, 4, 2, "#bd6740")
    rect(x-6, y, 13, 9, ink)
    rect(x-4, y+1, 9, 6, blue)
    rect(x-1, y+3, 4, 4, sea)
    points([(x-3,y+2),(x-14,y+4-step),(x-10,y+6),(x-14,y+9),(x-3,y+6)], red, ink)
    rect(x-6,y+2,13,2,red)
    oval(x, y-4, 8, 8, "#bd6740", ink)
    oval(x-1, y-5, 6, 6, gold)
    rect(x-3,y-10,6,2,white)
    oval(x+1,y-3,6,5,ink)
    oval(x+1,y-4,5,3,blue)
    rect(x+1,y-5,2,4,white)
    rect(x+5,y-5,1,3,sea)
    rect(x-8,y-5,3,5,gold)
    rect(x-1,y-13,3,3,ink)
    star(x-2,y-12,sea,1)
    d.line([(x+7,y+8),(x+12,y-3)], ink, 4)
    d.line([(x+7,y+8),(x+12,y-3)], white, 2)
    rect(x+6,y+4,6,2,gold)


for step in range(2):
    canvas(32,32)
    diver(16,16,step)
    save("keeper" + str(step))
    canvas(32,32)
    for s in (-1, 1):
        for yy in range(3):
            y = 15+yy*3
            d.line([(16+s*6,y),(16+s*11,y+2),(16+s*11,y+4+step*s)], "#bb3454", 2)
        x = 16+s*10
        y = 12+step*2
        oval(x,y,5,6,red,ink)
        points([(x-3,y-4),(x,y+1),(x+3,y-5)],ink)
        rect(x-3,y+1,3,2,"#ffb579")
    oval(16,17,9,7,"#8f2851",ink)
    oval(16,15,7,5,red)
    rect(11,15,11,5,ink)
    for x in (12,18):
        rect(x,15,3,3,white)
        rect(x+1,17,1,2,ink)
    save("claw" + str(step))
    canvas(32,32)
    y = 14+step*2
    for k in range(3):
        d.line([(10+k*6,y+4),(9+k*6,y+10),(11+k*6,y+14)], "#8c69ff", 2)
    for s in (-1,1):
        points([(16,y-1),(16+14*s,y-8),(16+10*s,y+6)],"#6944ae",ink)
    oval(16,y,10,9,"#a07cff",ink)
    oval(16,y-1,8,6,ink)
    oval(16,y-1,5,5,"#ff91b0")
    rect(14,y-5,5,8,"#47185d")
    rect(13,y-5,3,3,white)
    save("eye" + str(step))
    canvas(32,32)
    for s in (-1,1):
        x=16+s*7
        rect(x-3,17+step*s,6,10,ink)
        rect(x-2,22+step*s,4,3,"#e97645")
        points([(x,14),(16+s*15,2),(16+s*14,15),(x,21)],white,ink)
    oval(16,16,10,10,"#ce5431",ink)
    points([(6,14),(16,4),(26,14),(16,19)],gold,ink)
    rect(14,7,4,13,"#ffe295")
    for s in (-1,1):
        rect(14+5*s,16,5,4,ink)
        rect(15+5*s,17,2,2,red)
    rect(13,21,7,3,ink)
    save("ram" + str(step))
    for phase in range(2):
        canvas(44,44)
        bell(22,22+step,phase)
        save(("angry" if phase else "bell") + str(step))
canvas(32,32)
for x in (11,21):
    oval(x,12,7,7,red,ink)
points([(4,13),(16,27),(28,13)],red)
rect(14,9,4,12,white)
rect(10,13,12,4,white)
save("heart")
canvas(16,16)
oval(8,8,7,7,"#f14565",ink)
oval(8,8,5,5,gold)
oval(8,8,3,3,white)
save("shot")
canvas(32,16)
oval(16,8,15,6,"#030d20ac")
save("shade")
for name,c in [("slash",sea), ("danger",red), ("halo",gold)]:
    canvas(96,96)
    for i,a in enumerate((23,55,185,245)):
        d.ellipse((i+1,i+1,94-i,94-i),None,c+format(a,"02x"),1)
    if name!="slash":
        oval(48,48,43,43,c+"24")
    else:
        d.arc((6,6,89,89),200,350,white,3)
    save(name)
canvas(36,40)
for i in range(4):
    oval(18,14+i*2,16,11,"#183844",ink)
rect(1,14,34,24,ink)
rect(3,14,30,22,"#316071")
oval(18,15,12,9,ink)
rect(6,15,25,21,ink)
for x in (1,29):
    rect(x,14,6,22,"#4b7984")
    rect(x,14,6,3,gold)
    rect(x,32,6,3,"#c17a43")
for open_ in (False,True):
    c=sea if open_ else red
    oval(18,17,10,8,c+"68")
    rect(9,17,19,18,c+"68")
    if open_:
        for y in (15,21,27):
            d.line([(13,y+4),(18,y),(23,y+4)],white,2)
    else:
        for x in (12,18,24):
            rect(x,11,2,23,ink)
        rect(7,19,23,4,ink)
        rect(16,18,5,6,gold)
    save("open" if open_ else "shut")

# Small masonry tiles, with distinct upper edges for solid cells.
for i,(base,light,dark,trim) in enumerate([
    ("#153b4d","#215162","#0f2c40","#48beb0"),
    ("#13454c","#245c5f","#0a2732","#98e06c"),
    ("#363356","#4d476a","#211e3a","#dc91e3"),
    ("#462537","#673948","#2b182b","#ff914d")],1):
    canvas(480,300)
    for y in range(300):
        rect(0,y,480,1,mix((7,17,35),(11,43,57),y/300))
    for k in range(1200):
        x,y = rng.randrange(480),rng.randrange(300)
        rect(x,y,rng.randrange(1,9),1,rng.choice([dark,light,ink]))
    for x in (14,460):
        for y in (53,109,165,221):
            oval(x+2,y+8,12,18,ink)
            rect(x-5,y-6,15,19,dark)
            rect(x-4,y-5,13,15,light)
            rect(x-2,y-1,9,9,ink)
            star(x+2,y+3,trim,3)
    rect(34,27,412,248,ink)
    for y in range(12):
        for x in range(20):
            a,b = 40+20*x,30+20*y
            rect(a,b,20,20,dark)
            rect(a+1,b+1,19,19,base)
            if rng.randrange(4) == 0:
                rect(a+2,b+1,11,1,light)
            for j in range(6):
                rect(a+rng.randrange(2,17),b+rng.randrange(2,19),rng.randrange(1,4),1,rng.choice([light,dark]))
    for r in (59,63,71):
        d.ellipse((240-r,150-r,240+r,150+r),outline=light)
    for theta in range(0,360,15):
        rad = math.radians(theta)
        c,s = math.cos(rad),math.sin(rad)
        d.line([(240+63*c,150+63*s),(240+69*c,150+69*s)],light,2)
    for s in (1,-1):
        points([(240,150),(240+50*s,150),(240+11*s,161),(240,200)],None,light)
        points([(240,150),(240-50*s,150),(240-11*s,139),(240,100)],None,light)
    save("floor"+str(i))
    canvas(20,24)
    rect(0,2,20,22,ink)
    rect(1,4,18,18,dark)
    rect(1,3,18,15,light)
    rect(3,4,14,11,base)
    rect(2,3,16,1,trim)
    rect(1,19,18,1,base)
    for x in [2,16]:
        rect(x,5,2,2,light)
        rect(x,16,2,3,dark)
    points([(5,10),(10,6),(14,10),(10,14)],light)
    rect(9,9,2,2,trim)
    save("block"+str(i))

canvas(480,300)
for y in range(300):
    rect(0,y,480,1,mix((6,19,42),(21,125,143),min(1,y/178)))
for x in range(-30,550,32):
    points([(x,0),(x+rng.randrange(4,18),0),(x-57,188),(x-120,188)],"#116075")
for k in range(250):
    x,y=rng.randrange(480),rng.randrange(200)
    rect(x,y,rng.randrange(1,4),1,rng.choice(["#3da7ad","#a4dadb","#104a64"]))
oval(240,149,69,69,"#247f8a")
oval(240,149,64,64,"#64cfbd")
oval(240,149,60,60,"#86edd2")
for r in (72,78):
    d.ellipse((240-r,149-r,240+r,149+r),outline="#62bfbd")
for depth,shade in enumerate(["#17516b","#103b55","#092840"]):
    for x in range(0,480,13):
        y=rng.randint(115,182)+depth*24-int(abs(x-240)*.21)
        if 167 < x < 311: continue
        rect(x,y,12,260-y,shade)
        rect(x-1,y,14,4,shade)
        if rng.randrange(3)==0:
            rect(x+2,y-15,8,15,shade)
        for w in range(3):
            rect(x+4,y+11+w*9,1,3,"#458b87")
for k in range(6):
    oval(240,195+k*6,120+k*25,12+k*6,["#319992","#16758a","#104d66","#10304e","#091f34",ink][k])
rect(0,238,480,62,ink)
for i in range(200):
    x,y=rng.randrange(480),rng.randrange(182,241)
    rect(x,y,rng.randrange(2,22),1,rng.choice(["#318785","#264664","#0c304c"]))
# A lost bronze bell, its chain and the tiny keeper on the causeway.
for y in range(68,117,7):
    oval(240,y,3,6,"#654449",ink)
    rect(239,y-3,3,6,ink)
    rect(237,y-3,1,5,gold)
for s in (-1,1):
    for j in range(20):
        x=240+s*(25+3*j)
        y=129-int(j*2.1)
        oval(x,y,3,3,ink)
        rect(x-1,y-2,3,2,"#b68955")
    for k in range(6):
        x=240+s*(151+17*k)
        y=rng.randrange(68,164)
        rect(x-9,y,18,240-y,ink)
        rect(x-13,y,26,7,ink)
        rect(x-7,y+9,3,70,"#1a4560")
        for t in range(6):
            oval(x+rng.randint(-12,12),y,4,3,"#23626a")
        for z in range(8):
            d.line([(x,230),(x+rng.randint(-18,19),rng.randint(149,216))],"#17415c",3)
    for k in range(8):
        x=240+s*(156+12*k)
        rect(x-5,0,12,58+k*13,ink)
        for j in range(5):
            rect(x+rng.randrange(-4,5),0,1,rng.randint(57,125)+k*6,ink)
for y in range(194,249,8):
    width=(y-176)*2
    rect(240-width//2,y,width,12,ink)
    rect(241-width//2,y,width-2,2,"#6ec1b4" if y<206 else "#15566a")
    rect(237,y,6,2,gold)
background = image
canvas(44,44)
bell(22,22)
background.alpha_composite(image.resize((114,114),Image.Resampling.NEAREST),(183,103))
image=background
d=ImageDraw.Draw(image)
diver(240,188)
for x,y in ((200,150),(177,137),(281,133),(314,105),(256,183),(118,149),(378,119)):
    star(x,y,white)
# Cut the lettering into a custom stepped gold alphabet.
letters={
    "B":["11110","10001","10001","11110","10001","10001","11110"],
    "E":["11111","10000","10000","11110","10000","10000","11111"],
    "L":["10000"]*6+["11111"],
    "W":["10001"]*4+["10101","10101","01010"],
    "A":["01110","10001","10001","11111","10001","10001","10001"],
    "K":["10001","10010","10100","11000","10100","10010","10001"]
}
for dx,dy,shade,outline in [(0,4,ink,4),(0,0,ink,3),(0,3,"#aa583b",0),(0,0,None,0)]:
    for i,ch in enumerate("BELLWAKE"):
        for j,row in enumerate(letters[ch]):
            for x,bit in enumerate(row):
                if bit=="1":
                    rect(99+36*i+6*x+dx-outline,21+6*j+dy-outline,
                         7+outline*2,6+outline*2,shade or mix((255,247,197),(252,177,67),j/6))
for x in (73,407):
    star(x,42,gold,9)
    star(x,42,white,5)
rect(0,240,480,60,ink)
save("title")
(DATA / "images.json").write_text(json.dumps({"format":1,"images":manifest},indent=2)+"\n")
