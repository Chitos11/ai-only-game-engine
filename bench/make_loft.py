"""Landing windows admit both orders of gravity integration, including native physics steps."""
from math import dist, hypot
from make_games import Case, matches, number


def probes():
    jump = dict(jump=True, hold=True)
    hold = dict(hold=True)
    choose = dict(select=True)

    def start(x, z=0, **kw):
        return dict(x=x, z=z, **kw)

    def move(dx, dz=0, n=1):
        return [dict(dx=dx, dz=dz)] * n

    def walk(dx, dz):
        k = 2.4 / hypot(dx, dz)
        return Case({}, move(dx, dz, 15),
                    lambda f: dist((f[-1]["x"], f[-1]["z"]), (dx*k, dz*k)) <= .2 and f[-1]["grounded"] is True)

    def height(f):
        return max(s["y"] for s in f)

    def full(f):
        return (1.4 <= height(f) <= 1.8 and all(s["grounded"] is False for s in f[:21])
                and any(s["grounded"] is True and abs(s["y"]) <= .05 for s in f[21:26]))

    def repeat_jump(delay):
        # A second impulse one tick later can still fit the allowed peak and landing
        # windows. Compare with this game's own jump, allowing either integrator.
        baseline = [jump] + [hold]*25
        retry = baseline.copy()
        retry[delay] = jump
        return Case({}, baseline + [{}]*4 + retry,
                    lambda f: full(f[30:]) and all(abs(a["y"]-b["y"]) <= .05
                                                    for a, b in zip(f[:26], f[30:])))

    def grace(n):
        return Case(start(3.95), move(1) + [{}]*(n-1) + [jump,hold,hold],
                    lambda f: f[0]["grounded"] is False and (f[-1]["y"] > 0 if n <= 3 else f[-1]["y"] < 0))

    def ride(offset):
        def carried(f):
            for i, s in enumerate(f, 1):
                center = 9 - abs(i % 80 - 40)/10
                if (not number(s["ferry"]) or abs(s["ferry"]-center) > .12 or s["grounded"] is not True
                        or dist((s["x"], s["z"]), (s["ferry"]+offset,-2)) > .15):
                    return False
            return True
        return Case(start(5+offset, -2), [{}]*81, carried)

    def collect(x, first, second):
        return Case(start(x), [{}], dict(a=first, b=second))

    def return_home(f):
        for s in f:
            if s["falls"]:
                return (matches(s, dict(falls=1, a=True, b=False, grounded=True, selected=False))
                        and dist((s["x"],s["y"],s["z"]), (0,0,0)) <= .05)
            if s["y"] < -5:
                return False
        return False

    def next_fall(f):
        if not matches(f[29], dict(falls=1,b=True,grounded=True,selected=False)):
            return False
        # Walk off again without jumping or landing first. A jump can mask a stale fall velocity.
        for s in f[30:]:
            if not s["grounded"]:
                return s["falls"] == 1 and -.2 < s["y"] <= 0
        return False

    return {
        "L1": [walk(x,z) for x in (-1,0,1) for z in (-1,0,1) if x or z]
              + [Case(start(0,y=4), move(1,0,15), lambda f: abs(f[-1]["x"]-2.4) <= .2)],
        "L2": [Case({}, [jump]+[hold]*25, full),
               Case({}, [jump]+[hold]*7+[jump]+[hold]*17, full),
               *[repeat_jump(n) for n in (1, 2, 3)]],
        "L3": [Case({}, [jump]+[{}]*15, lambda f: .2 < height(f) <= .7),
               Case({}, [jump]+[hold]*12, lambda f: height(f) >= 1.4)],
        "L4": [grace(1), grace(2), grace(3), grace(4),
               Case(start(0, y=-1.5), [{}]*3, lambda f: all(not s["grounded"] and s["y"] < 0 for s in f)),
               *[Case(start(x,z), [{}], dict(grounded=on)) for x,z,on in (
                   (-6,4,True), (-6.01,0,False), (4,-4,True), (4.01,0,False), (0,-4.01,False),
                   (10,4,True), (9.99,0,False), (18,-4,True), (18.01,0,False), (12,4.01,False),
                   (7,3,True), (7,3.01,False), (8,2,True), (8.01,2,False))]],
        "L5": [ride(0), ride(.5), ride(.9)],
        "L6": [Case(start(-5.05,2), [dict(dx=1,select=True)], dict(selected=True)),
               Case(start(-5,2), [choose], dict(selected=True)),
               Case(start(-5.01,2), [choose], dict(selected=False)),
               Case(start(-5,2), [choose]+move(-1), dict(selected=False))],
        "L7": [Case(start(3,0), [choose], dict(selected=True)),
               Case(start(2,-1), [choose], dict(selected=False)),
               Case(start(2,-1.01), [choose], dict(selected=True)),
               Case(start(-3,0), [choose], dict(selected=False)), Case(start(-3,.02), [choose], dict(selected=True)),
               Case(start(0,0), [choose], dict(selected=False)), Case(start(0,2), [choose], dict(selected=True)),
               Case(start(0,2), [choose]+move(0,-1,12), dict(selected=False))],
        "L8": [Case(start(0,2), [dict(pull=1, select=True)], lambda f: abs(f[0]["shuttle"]-2) <= .02),
               Case(start(0,2), [dict(pull=1)]*10, dict(shuttle=2)),
               Case(start(0,2), [choose]+[dict(pull=1)]*21+[dict(pull=-1)]*21,
                    lambda f: abs(f[10]["shuttle"]-3)<=.11 and abs(f[20]["shuttle"]-4)<=.02
                    and abs(f[21]["shuttle"]-4)<=.02 and abs(f[-1]["shuttle"]-2)<=.02),
               Case(start(7,2), [choose]+[dict(pull=1)]*20,
                    lambda f: f[-1]["grounded"] is True and abs(f[-1]["z"]-4)<.15)],
        "L9": [Case(start(-2,y=2), [{}], dict(a=False,open=False)),
               Case(start(-2,b=True), [{}], dict(a=True,b=True,open=True)),
               Case(start(12,y=2), [{}], dict(b=False,open=False)),
               collect(-1, True, False), collect(-.99, False, False), collect(11, False, True),
               Case(start(11, a=True), [{}], dict(a=True, b=True, open=True)),
               Case(start(10.99, a=True), [{}], dict(a=True, b=False, open=False))],
        "L10": [Case(start(16,y=2,a=True,b=True), [{}], dict(won=False)),
                Case(start(15,a=True,b=True), [{}]+move(-1), lambda f: all(s["won"] is True and abs(s["x"]-15) <= .05 for s in f)),
                Case(start(14.99,a=True,b=True), [{}], dict(won=False)), Case(start(16,b=True), [{}], dict(won=False))],
        "L11": [Case(start(7,0,b=True), [choose]+[{}]*29+move(1,0,34), next_fall),
                Case(start(7,0,a=True), [choose]+[{}]*29, return_home),
                Case(start(7,0,y=-4.9), [{}], dict(falls=0)), Case(start(7,0,y=-5.01), [{}], dict(falls=1))],
        "L12": [Case(start(x,-2), [jump]+[hold]*9,
                     lambda f,x=x: all(s["y"]>0 and dist((s["x"],s["z"]),(x,-2)) <= .12 for s in f))
                for x in (5,5.5)]
    }

def faults(engine):
    cs = engine == "engine"
    return {
        "L1-air": ("if (axis != V.Zero)", "if (grounded && axis != V.Zero)") if cs else
                  ("    p += Vector3(input", "    if grounded: p += Vector3(input"),
        "L2-early": ("if (jump) grace = 0;", "if (jump) grace = 3;") if cs
                    else ("if jump: grace = 0", "if jump: grace = 3"),
        "L2-gravity": ("20f/30", "14f/30") if cs else ("20.0/30", "14.0/30"),
        "L2-double": ("grounded || grace > 0", "grounded || grace > 0 || velocity > 0") if cs
                     else ("grounded or grace > 0", "grounded or grace > 0 or velocity > 0"),
        "L4-below": ("from >= 0 && ", "") if cs else ("height >= 0 and ", ""),
        "L4-late": ("grace = 3", "grace = 4"),
        "L4-land": (">= -6", "> -6") if cs else ("-6 <= p.x", "-6 < p.x"),
        "L4-width": ("Math.Abs(p.Z) <= 4", "Math.Abs(p.Z) < 4") if cs else ("abs(p.z) <= 4", "abs(p.z) < 4"),
        "L4-platform": ("Math.Abs(v.Z-z) <= 1", "Math.Abs(v.Z-z) < 1") if cs
                       else ("abs(p.z-z) <= 1", "abs(p.z-z) < 1"),
        "L5-speed": ("speed = 3", "speed = 2"),
        "L5-edge": ("Touch(p,before,-2)", "Touch(p,before,-2) && Math.Abs(p.X-before) <= .8f") if cs
                   else ("touch(before,-2)", "touch(before,-2) and abs(p.x-before) <= 0.8"),
        "L5-carry": ("p.X += ferry-before", "p.X += 0") if cs else ("p.x += ferry-before", "p.x += 0"),
        "L6-release": ("shuttle)) <= 12;", "shuttle)) <= (selected ? 14 : 12);") if cs
                      else ("shuttle)) <= 12", "shuttle)) <= (14 if selected else 12)"),
        "L7-right": ("p.X <= 2 && ", "") if cs else ("p.x <= 2 and ", ""),
        "L7-release": ("!blocked &&", "(!blocked || selected) &&") if cs
                      else ("and not blocked and", "and (not blocked or selected) and"),
        "L8-limit": ("* .1f, 2, 4", "* .1f, 2, 5") if cs else ("*0.1,2,4", "*0.1,2,5"),
        "L8-carry": ("p.Z += shuttle-old", "p.Z += 0") if cs else ("p.z += shuttle-old", "p.z += 0"),
        "L8-early": ("if (selected) shuttle", 'if (selected || Flag(input,"select")) shuttle') if cs
                    else ("if selected: shuttle", 'if selected or input.get("select",false): shuttle'),
        "L9-second": ("(12,0,0)) <= 1", "(12,0,0)) < 1"),
        "L9-open": ("open=a && b", "open=a || b") if cs else ('"open":a and b', '"open":a or b'),
        "L10-door": ("won = a && b &&", "won = b &&") if cs else ("won = a and b and", "won = b and"),
        "L10-stop": ("if (won) return", "if (won && falls > 9) return") if cs
                    else ("if won: return", "if won and falls > 9: return"),
        "L11-speed": ("grace = 0;\n            Stop();", "grace = 0;") if cs
                     else ("grace = 0\n        stop()", "grace = 0"),
        "L11-thread": ("falls++;", "falls++; b = false;") if cs else ("falls += 1", "falls += 1\n        b = false"),
        "L11-select": ("selected = false;", "selected = true;") if cs
                      else ("        selected = false", "        selected = true"),
        "L1": ("4.8f/30", "4f/30") if cs else ("4.8/30", "4.0/30"),
        "L2": ("velocity = 8;", "velocity = 9;") if cs else ("velocity = 8.0", "velocity = 9.0"),
        "L3": ("Min(velocity, 3)", "Min(velocity, 7)") if cs else ("minf(velocity,3.0)", "minf(velocity,7.0)"),
        "L4": ("grace = 3", "grace = 2"),
        "L5": ("speed = -speed", "speed = 0"),
        "L6": ("<= 12", "< 12"),
        "L7": ("Math.Abs(z) <= 1", "Math.Abs(z) <= 0") if cs else ("abs(z) <= 1", "abs(z) <= 0"),
        "L8": ('N(input,"pull") * .1f', 'N(input,"pull") * .08f') if cs
              else ('input.get("pull",0)*0.1', 'input.get("pull",0)*0.08'),
        "L9": ("new(-2,0,0)) <= 1", "new(-2,0,0)) < 1") if cs else ("(-2,0,0)) <= 1", "(-2,0,0)) < 1"),
        "L10": ("(16,0,0)) <= 1", "(16,0,0)) < 1"),
        "L11": ("< -5", "< -6"),
        "L12": ("if (grounded && !jump)", "if (!grounded && Touch(p,before,-2)) p.X += ferry-before;\n        if (grounded && !jump)")
               if cs else ("if grounded and not jump:", "if not grounded and touch(before,-2): p.x += ferry-before\n    if grounded and not jump:")
    }
