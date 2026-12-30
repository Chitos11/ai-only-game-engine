"""A room is reset per route; movement is judged by regions, occlusion and contact."""
from math import dist, hypot
from make_games import Case, matches, number


def enemy(x, y, kind="eye", hp=8):
    return dict(x=x, y=y, kind=kind, hp=hp)


def room(x, y, *enemies, **kw):
    return dict(x=x, y=y, enemies=list(enemies) or [enemy(750, 50)], **kw)


def near(frame, x, y, tolerance):
    return all(number(frame[k]) for k in ("x", "y")) and dist((frame["x"], frame["y"]), (x, y)) <= tolerance


def probes():
    def walk(x, y, n):
        return [dict(dx=x, dy=y)] * n

    def move(dx, dy):
        factor = 148 / hypot(dx, dy)
        return Case(room(200, 240), walk(dx, dy, 30),
                    lambda f: near(f[-1], 200 + dx * factor, 240 + dy * factor, 6))

    def wall(x, y, dx, dy, stop):
        return Case(room(x, y), walk(dx, dy, 40),
                    lambda f: near(f[-1], *stop, 1) and all(clear(s) for s in f))

    def clear(p):
        x, y = p["x"], p["y"]
        return number(x) and number(y) and 40 <= x <= 760 and 40 <= y <= 440 and not (400 < x < 440 and 180 < y < 300)

    def chase(f):
        return (all(clear(s["enemies"][0]) for s in f)
                and any(abs(s["enemies"][0]["y"] - 240) >= 60 for s in f)
                and any(s["hp"] < 22 for s in f))

    def contact(distance=0, **kw):
        return room(220, 360, enemy(220 + distance, 360, "claw", 10), **kw)

    def aim(distance):
        return room(100, 100, enemy(100 + distance, 100))

    def second(f):
        end = f[-1]
        claw, eye = end["enemies"]
        return (matches(end, dict(wave=2, door=False)) and matches(claw, dict(kind="claw", hp=10))
                and matches(eye, dict(kind="eye", hp=8)) and near(claw, 260, 360, 1) and near(eye, 640, 360, 1))

    hit = dict(hit=True)
    eye = aim(190)
    return {
        "A1": [move(x, y) for x in (-1, 0, 1) for y in (-1, 0, 1) if x or y],
        "A2": [wall(120, 130, -1, 0, (40, 130)), wall(720, 140, 1, 0, (760, 140)),
               wall(600, 100, 0, -1, (600, 40)), wall(200, 350, 0, 1, (200, 440)),
               wall(300, 240, 1, 0, (400, 240)), wall(420, 340, 0, -1, (420, 300))],
        "A3": [Case(room(190, 110, enemy(268, 110), enemy(150, 110), enemy(269, 110)), [hit]*15,
                    lambda f: [[e["hp"] for e in f[i]["enemies"]] for i in (0, 13, 14)]
                    == [[6, 6, 8], [6, 6, 8], [4, 4, 8]]),
               Case(room(390, 240, enemy(450, 240)), [hit], dict(enemies=[dict(hp=8)]))],
        "A4": [Case(room(100, 110), [dict(roll=True)]*25,
                    lambda f: near(f[7], 100 + 380*8/30, 110, 3)
                    and [s["rolling"] for s in f] == [True]*8 + [False]*16 + [True]),
               Case(room(250, 110), [dict(dx=-1), dict(roll=True)] + [{}]*7,
                    lambda f: near(f[-1], 250 - (148 + 380*8)/30, 110, 3))],
        "A5": [Case(contact(), [{}]*33, lambda f: [s["hp"] for s in f] == [20]*32 + [18]),
               Case(room(750, 110, enemy(755, 110, "claw", 10)), [dict(roll=True)] + [{}]*8,
                    lambda f: [s["hp"] for s in f] == [22]*8 + [20])],
        "A6": [Case(room(510, 240, enemy(300, 240, "claw", 10)), [{}]*150, chase),
               Case(contact(46), [{}], dict(hp=20)), Case(contact(50), [{}], dict(hp=22))],
        "A7": [Case(aim(390), [{}]*30, lambda f: all(matches(s, dict(warning=1, shots=0)) for s in f[:-1])
                    and matches(f[-1], dict(warning=0, shots=1))),
               Case(aim(391), [{}]*30, dict(warning=0, shots=0)),
               Case(room(370, 240, enemy(460, 240)), [{}]*31,
                    lambda f: all(matches(s, dict(warning=0, shots=0)) for s in f)),
               Case(room(370, 70, enemy(470, 200)), [{}]*10 + walk(0, 1, 20),
                    lambda f: f[0]["warning"] == 1 and f[29]["shots"] == 0)],
        "A8": [Case(eye, [{}]*61, lambda f: f[56]["hp"] == 22 and matches(f[60], dict(hp=20, shots=0))),
               Case(eye, [{}]*5 + walk(0, 1, 40) + [{}]*16, dict(hp=22, shots=1))],
        "A9": [Case(room(220, 130, enemy(250, 130, hp=2)), [hit], second),
               Case(room(220, 130, enemy(250, 130, hp=3)), [hit], dict(wave=1, door=False))],
        "A10": [Case(contact(wave=2, sleep=36), [hit]*37,
                     lambda f: all(matches(s, dict(hp=22, enemies=[dict(hp=10)])) for s in f[:36])
                     and matches(f[36], dict(hp=20, enemies=[dict(hp=8)]))),
                Case(room(200, 100, enemy(320, 100), wave=2, sleep=1), [{}, {}],
                     lambda f: [s["warning"] for s in f] == [0, 1])],
        "A11": [Case(room(420+d, 60, enemy(420, 60, hp=2), wave=2), [hit], dict(door=True, status=end))
                for d, end in ((38, "won"), (39, "playing"))]
               + [Case(room(420, 60, enemy(420, 60), wave=2), [{}], dict(door=False, status="playing"))],
        "A12": [Case(contact(hp=2), [{}, dict(dx=1)], lambda f: all(matches(s, dict(hp=0, status="lost")) and near(s,220,360,1) for s in f)),
                Case(contact(hp=3), [{}], dict(hp=1, status="playing"))]
    }

def faults(engine):
    cs = engine == "engine"
    return {
        "A1": ("148f", "120f") if cs else ("148.0", "120.0"),
        "A2": ("new(760,440)", "new(750,440)") if cs else ("(p+delta).clamp(Vector2(40,40),Vector2(760", "(p+delta).clamp(Vector2(40,40),Vector2(750"),
        "A3": ("<= 78", "< 78"),
        "A4": ("rest = 24", "rest = 25"),
        "A5": ("invincible = 32", "invincible = 31"),
        "A6": ("82f/30", "20f/30") if cs else ("82.0/30", "20.0/30"),
        "A7": ("<= 390", "< 390"),
        "A8": ("190f", "140f") if cs else ("190.0", "140.0"),
        "A9": ("260,360", "290,360"),
        "A10": ("sleep > 0", "sleep > 1") if cs else ("sleeping > 0", "sleeping > 1"),
        "A11": ("<= 38", "< 38"),
        "A12": ("hp == 0) status", "hp < 0) status") if cs else ("if hp == 0:", "if hp < 0:")
    }
