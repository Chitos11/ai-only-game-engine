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

    def leave(x, y, dx, dy):
        # A cardinal half-second walk starts exactly on a wall or pillar face.
        return Case(room(x, y), walk(dx, dy, 15),
                    lambda f: near(f[-1], x + dx * 74, y + dy * 74, 6))

    def clear(p):
        x, y = p["x"], p["y"]
        return number(x) and number(y) and 40 <= x <= 760 and 40 <= y <= 440 and not (400 < x < 440 and 180 < y < 300)

    def roll_barrier(x, y, dx, dy, same_side=None):
        steps = [dict(roll=True, dx=dx, dy=dy)] + [{}]*7
        return Case(room(x, y), steps, lambda f: all(clear(s) and (same_side is None or same_side(s)) for s in f))

    def defeated(kind, windup):
        # Keep another enemy alive, outside warning range, to avoid a wave change.
        start = room(120, 100, enemy(145, 100, kind, 2), enemy(700, 100))
        return Case(start, [{}]*windup + [dict(hit=True)] + [{}]*35,
                    lambda f: all(s["enemies"][0]["hp"] == 0 and matches(s, dict(hp=22, warning=0, shots=0))
                                  for s in f[windup:]))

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

    def shot(x, y, age=0):
        return dict(x=x, y=y, dx=1, dy=0, age=age)

    def playthrough(f):
        first = f[0]
        claw, eye = first["enemies"]
        return (near(first, 420, 420, 1) and matches(first, dict(hp=22, wave=1, door=False, status="playing"))
                and near(claw, 160, 120, 4) and matches(claw, dict(kind="claw", hp=10))
                and near(eye, 640, 120, 1) and matches(eye, dict(kind="eye", hp=8))
                and any(s["wave"] == 2 and not s["door"] for s in f)
                and matches(f[-1], dict(wave=2, door=True, status="won")))

    def victory():
        # Fight beside the stationary eyes, then approach the north door from the east.
        path = walk(1,0,45) + walk(0,-1,60) + [{}]*210 + walk(0,1,48) + [{}]*205
        return Case({}, [{}] + [dict(move, hit=True) for move in path] + walk(0,-1,61) + walk(-1,0,45),
                    playthrough, integration=True)

    def first_flight(f, ticks=1):
        # Anchor to the first visible shot so warning duration is tested only by A7.
        for i, s in enumerate(f[:-ticks]):
            if s["shots"]:
                return (all(matches(frame, dict(shots=1, hp=22)) for frame in f[i:i+ticks])
                        and matches(f[i+ticks], dict(shots=0, hp=20)))
        return False

    def cleared(wave):
        return room(260, 360, enemy(270, 360, hp=2), wave=wave, bullets=[shot(120, 100)])

    def wake(f):
        return (all(s["enemies"] == f[0]["enemies"] and s["hp"] == 22 and s["warning"] == 0 and not s["rolling"]
                    for s in f[:37])
                and matches(f[37], dict(hp=20, warning=1, enemies=[dict(hp=8), dict(hp=8)])))

    hit = dict(hit=True)
    eye = aim(190)
    return {
        "A1": [move(x, y) for x in (-1, 0, 1) for y in (-1, 0, 1) if x or y],
        "A2": [wall(120, 130, -1, 0, (40, 130)), wall(720, 140, 1, 0, (760, 140)),
               wall(600, 100, 0, -1, (600, 40)), wall(200, 350, 0, 1, (200, 440)),
               wall(300, 240, 1, 0, (400, 240)), wall(420, 340, 0, -1, (420, 300)),
               wall(520, 240, -1, 0, (440, 240)), wall(420, 100, 0, 1, (420, 180)),
               leave(400, 240, -1, 0), leave(400, 240, 0, -1), leave(440, 240, 1, 0),
               leave(420, 180, 0, -1), leave(420, 300, 0, 1), leave(40, 130, 1, 0),
               leave(760, 140, -1, 0), leave(300, 40, 0, 1), leave(300, 440, 0, -1),
               Case(room(130, 120, enemy(170, 120)), walk(1, 0, 15), lambda f: f[-1]["x"] > 180),
               roll_barrier(360, 240, 1, 0, lambda s: s["x"] <= 400),
               roll_barrier(480, 240, -1, 0, lambda s: s["x"] >= 440),
               roll_barrier(420, 140, 0, 1, lambda s: s["y"] <= 180),
               roll_barrier(420, 340, 0, -1, lambda s: s["y"] >= 300),
               *[roll_barrier(x, y, dx, dy)
                 for x, y, dx, dy in ((80,120,-1,0), (720,120,1,0), (240,80,0,-1), (240,400,0,1))]],
        "A3": [defeated("claw", 0), defeated("eye", 0), defeated("eye", 5),
               Case(room(120, 100, enemy(145, 100)), [hit]+[{}]*12+[hit,hit],
                    lambda f: [s["enemies"][0]["hp"] for s in f] == [6]*14+[4]),
               Case(room(120, 100, enemy(145, 100, hp=1), enemy(600, 100)), [hit]+[{}]*2,
                    lambda f: all(matches(s, dict(enemies=[dict(hp=0, kind="eye"), dict(hp=8)]))
                                  and near(s["enemies"][0], 145, 100, 1) for s in f)),
               Case(room(190, 110, enemy(268, 110), enemy(150, 110), enemy(269, 110)), [hit]*15,
                    lambda f: [[e["hp"] for e in f[i]["enemies"]] for i in (0, 13, 14)]
                    == [[6, 6, 8], [6, 6, 8], [4, 4, 8]]),
               Case(room(390, 240, enemy(450, 240)), [hit], dict(enemies=[dict(hp=8)]))],
        "A4": [Case(room(150, 160), [dict(roll=True, dy=1)] + walk(-1,0,7),
                    lambda f: near(f[-1], 150, 160 + 380*8/30, 3)),
               Case(room(100, 110), [dict(roll=True)]*25,
                    lambda f: near(f[7], 100 + 380*8/30, 110, 3)
                    and [s["rolling"] for s in f] == [True]*8 + [False]*16 + [True]),
               Case(room(250, 110), [dict(dx=-1), dict(roll=True)] + [{}]*7,
                    lambda f: near(f[-1], 250 - (148 + 380*8)/30, 110, 3))],
        "A5": [Case(room(300, 320, bullets=[shot(306,320)]), [dict(roll=True)], dict(hp=22, shots=0)),
               Case(room(220, 300, bullets=[shot(214,300), shot(210,300), shot(202,300)]), [{}]*3,
                    lambda f: [s["hp"] for s in f] == [20,20,20] and f[-1]["shots"] == 0),
               Case(contact(), [{}]*33, lambda f: [s["hp"] for s in f] == [20]*32 + [18]),
               Case(room(750, 110, enemy(755, 110, "claw", 10)), [dict(roll=True)] + [{}]*8,
                    lambda f: all(s["hp"] == (22 if s["rolling"] else 20) for s in f))],
        "A6": [Case(contact(150), [{}]*30, lambda f: near(f[-1]["enemies"][0], 288, 360, 3)),
               Case(contact(49), [{}], dict(hp=22)),
               Case(room(510, 240, enemy(300, 240, "claw", 10)), [{}]*150, chase),
               Case(contact(46), [{}], dict(hp=20)), Case(contact(50), [{}], dict(hp=22))],
        "A7": [Case(aim(290), [{}]*71,
                    lambda f: all(s["warning"] == 0 for s in f[29:70]) and f[70]["warning"] == 1
                    and all(near(s["enemies"][0], 390, 100, 1) for s in f)),
               Case(eye, [{}]*5 + walk(0,1,15) + [{}]*45, dict(hp=22, shots=1)),
               Case(aim(390), [{}]*30, lambda f: all(matches(s, dict(warning=1, shots=0)) for s in f[:-1])
                    and matches(f[-1], dict(warning=0, shots=1))),
               Case(aim(390), [{}] + walk(-1, 0, 1) + [{}]*28,
                    lambda f: all(matches(s, dict(warning=1, shots=0)) for s in f[:-1])
                    and f[-1]["x"] < 100 and matches(f[-1], dict(warning=0, shots=1))),
               Case(aim(391), [{}]*30, dict(warning=0, shots=0)),
               Case(room(370, 240, enemy(460, 240)), [{}]*31,
                    lambda f: all(matches(s, dict(warning=0, shots=0)) for s in f)),
               Case(room(370, 70, enemy(470, 200)), [{}]*10 + walk(0, 1, 20),
                    lambda f: f[0]["warning"] == 1 and f[29]["shots"] == 0)],
        "A8": [Case(aim(6), [{}]*32, first_flight),
               Case(aim(16), [{}]*32, lambda f: first_flight(f, 2)),
               # With 3 units of vertical separation, contact starts 4 units before the hero.
               # The bullet reaches both contacts this tick: x=395 then 400, or 400 then 401.
               Case(room(399, 243, bullets=[shot(394, 240)]), [{}], dict(hp=20, shots=0)),
               Case(room(405, 178, bullets=[shot(395, 181)]), [{}], dict(hp=22, shots=0)),
               # The hero's disk begins at 756, before the right wall at 760.
               Case(room(760, 243, bullets=[shot(754, 240)]), [{}], dict(hp=20, shots=0)),
               Case(room(100, 100, bullets=[shot(395, 240), shot(755, 90), shot(180, 120, 118)]),
                    [{}, {}], lambda f: [s["shots"] for s in f] == [1, 0]),
               Case(room(119, 105, bullets=[shot(100, 100)]), [{}]*3,
                    lambda f: [s["hp"] for s in f] == [22,22,20] and f[-1]["shots"] == 0),
               Case(room(119, 106, bullets=[shot(100, 100)]), [{}]*4, dict(hp=22, shots=1)),
               Case(eye, [{}]*61, lambda f: f[56]["hp"] == 22 and matches(f[60], dict(hp=20, shots=0))),
               Case(eye, [{}]*5 + walk(0, 1, 40) + [{}]*16, dict(hp=22, shots=1))],
        "A9": [Case(cleared(1), [hit], dict(wave=2, shots=0)),
               Case(room(220, 130, enemy(250, 130, hp=2)), [hit], second),
               Case(room(220, 130, enemy(250, 130, hp=3)), [hit], dict(wave=1, door=False))],
        "A10": [Case(cleared(1), [hit] + [dict(hit=True, roll=True)]*36 + [hit], wake),
                Case(contact(wave=2, sleep=36), walk(-1,0,10), lambda f: f[-1]["x"] < 190),
                Case(contact(wave=2, sleep=36), [hit]*37,
                     lambda f: all(matches(s, dict(hp=22, enemies=[dict(hp=10)])) for s in f[:36])
                     and matches(f[36], dict(hp=20, enemies=[dict(hp=8)]))),
                Case(room(200, 100, enemy(320, 100), wave=2, sleep=1), [{}, {}],
                     lambda f: [s["warning"] for s in f] == [0, 1])],
        "A11": [Case(room(420+d, 60, enemy(420, 60, hp=2), wave=2), [hit], dict(door=True, status=end))
                for d, end in ((38, "won"), (39, "playing"))]
               + [victory(), Case(cleared(2), [hit], dict(shots=0, door=True)),
                  Case(room(480, 60, enemy(480, 60, hp=2), wave=2), [hit]+walk(-1,0,6),
                       lambda f: all(s["door"] and s["status"] == "playing" for s in f[:4])
                       and f[-1]["status"] == "won"),
                  Case(room(420, 60, enemy(420, 60), wave=2), [{}], dict(door=False, status="playing"))],
        "A12": [Case(room(420, 60, enemy(430, 60, hp=2), wave=2), [hit]+walk(1,0,2),
                     lambda f: all(s["status"] == "won" and near(s,420,60,1) for s in f)),
                Case(contact(hp=1), [{}], dict(hp=0, status="lost")),
                Case(contact(hp=2), [{}, dict(dx=1)], lambda f: all(matches(s, dict(hp=0, status="lost")) and near(s,220,360,1) for s in f)),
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
        "A8": ("e.Aim * (190f", "e.Aim * (140f") if cs else ("e.aim * (190.0", "e.aim * (140.0"),
        "A9": ("260,360", "290,360"),
        "A10": ("sleep > 0", "sleep > 1") if cs else ("sleeping > 0", "sleeping > 1"),
        "A11": ("<= 38", "< 38"),
        "A12": ("hp == 0) status", "hp < 0) status") if cs else ("if hp == 0:", "if hp < 0:"),
        "A1-diagonal": ("axis * (148f", "axis * ((axis.X * axis.Y != 0 ? 80f : 148f)") if cs
                       else ("axis * (148.0", "axis * ((80.0 if axis.x * axis.y != 0 else 148.0)"),
        "A2-roll": ("if (p.Y > 180", "if (rolling) { p = q; return; }\n        if (p.Y > 180") if cs
                   else ("    if p.y > 180", "    if rolling:\n        p = q\n        return\n    if p.y > 180"),
        "A2-roll-wall": ("p = q;", "p = rolling && p.X + delta.X < 40 ? p + delta : q;") if cs
                        else ("    p = q", "    p = p+delta if rolling and p.x+delta.x < 40 else q"),
        "A3-claw": ("enemies.Where(e => e.Hp > 0))\n        {\n            bool seen",
                    'enemies.Where(e => e.Hp > 0 || e.Kind == "claw"))\n        {\n            bool seen') if cs
                   else ("if e.hp <= 0: continue", 'if e.hp <= 0 and e.kind != "claw": continue'),
        "A3-eye": ("enemies.Where(e => e.Hp > 0))\n        {\n            bool seen",
                   'enemies.Where(e => e.Hp > 0 || e.Kind == "eye"))\n        {\n            bool seen') if cs
                  else ("if e.hp <= 0: continue", 'if e.hp <= 0 and e.kind != "eye": continue'),
        "A3-warning": ("e.Hp > 0 && e.Timer > 0", "e.Timer > 0") if cs
                      else ('e.hp > 0 and e.get("timer",0) > 0: count', 'e.get("timer",0) > 0: count'),
        "A2-pillar": ("q.X = p.X <= 400 ? 400 : 440", "q.X = p.X <= 400 ? 410 : 440") if cs
                     else ("q.x = 400 if", "q.x = 410 if"),
        "A2-stuck": ("p = q;", "if (p.X != 400 || p.Y < 180 || p.Y > 300) p = q;") if cs
                    else ("    p = q", "    if p.x != 400 or p.y < 180 or p.y > 300: p = q"),
        "A2-contact": ("p = q;", "if (!enemies.Any(e => V.Distance(e.At,q) < 3)) p = q;") if cs
                      else ("    p = q", "    if not enemies.any(func(e): return Vector2(e.x,e.y).distance_to(q) < 3): p = q"),
        "A3-all": ("foreach (var e in enemies)", "foreach (var e in enemies.Take(1))") if cs
                  else ("        for e in enemies:\n            var at", "        for e in enemies.slice(0,1):\n            var at"),
        "A3-release": ("strike--;", 'if (Press(input,"hit")) strike--;') if cs
                      else ("    strike -= 1", '    if input.get("hit",false): strike -= 1'),
        "A3-dead": ("enemies=enemies.Select", "enemies=enemies.Where(e => e.Hp > 0).Select") if cs
                   else ("        actors.append", "        if e.hp > 0: actors.append"),
        "A3-sight": ("<= 78 && Visible(e.At, p)", "<= 78") if cs else ("<= 78 and sees(at,p)", "<= 78"),
        "A3-reuse": ("strike = 14", "strike = 13"),
        "A4-duration": ("roll = 8", "roll = 7"),
        "A4-speed": ("380f", "320f") if cs else ("380.0", "320.0"),
        "A4-facing": ("direction = facing", "direction = V.UnitX" if cs else "direction = Vector2.RIGHT"),
        "A5-roll": ("{ Damage(); bullets", "{ rolling = false; Damage(); bullets") if cs
                   else ("            damage()", "            rolling = false\n            damage()"),
        "A5-shield": ("{ Damage(); bullets", "{ invincible = 0; Damage(); bullets") if cs
                     else ("            damage()", "            invincible = 0\n            damage()"),
        "A5-once": ("invincible > 0", "invincible > 0 && invincible < 32" if cs
                    else "invincible > 0 and invincible < 32"),
        "A6-reach": ("> 46", "> 54"),
        "A6-hit": ("<= 46", "<= 54"),
        "A7-still": ("e.Timer < 0) e.Timer++;", "e.Timer < 0) { e.Timer++; e.At.Y++; }") if cs
                    else ("            e.timer += 1", "            e.timer += 1\n            e.y += 1"),
        "A7-short": ("= -40", "= -39"),
        "A7-long": ("= -40", "= -400"),
        "A7-aim": ("e.Aim *", "Unit(p - e.At) *") if cs else ("e.aim *", "at.direction_to(p) *"),
        "A7-range": ("if (seen) bullets", "if (seen && V.Distance(e.At, p) <= 390) bullets") if cs
                    else ("if seen: shots", "if seen and at.distance_to(p) <= 390: shots"),
        "A7-timer": ("= 29", "= 28"),
        "A7-cancel": ("if (seen) bullets", "if (true) bullets") if cs else ("if seen: shots", "if true: shots"),
        "A8-first": ("bullets.Add((e.At, e.Aim", "bullets.Add((e.At + e.Aim * 6, e.Aim") if cs
                    else ('shots.append({"at":at,', 'shots.append({"at":at+e.aim*6,'),
        "A8-pillar": ("!Visible(at, next) || ", "") if cs else ("not sees(b.at, next) or ", ""),
        "A8-border": ("Inside(contact)", "Inside(next)") if cs
                     else ("contact == contact.clamp", "next == next.clamp"),
        "A8-person": ("Visible(at, contact)", "Visible(at, next)") if cs
                     else ("sees(b.at, contact)", "sees(b.at, next)"),
        "A8-cover": ("Visible(at, contact)", "true") if cs else ("sees(b.at, contact)", "true"),
        "A8-life": (">= 119", ">= 120"),
        "A8-wall": (" || !Inside(next)", "") if cs else (" or next != next.clamp(Vector2(40,40),Vector2(760,440))", ""),
        "A8-hit": ("<= 5", "< 5"),
        "A9-clear": ("bullets.Clear();", "if (wave == 2) bullets.Clear();") if cs
                    else ("        shots.clear()", "        if wave == 2: shots.clear()"),
        "A10-player": ("Move(rolling ?", "if (sleep == 0) Move(rolling ?") if cs
                      else ("    advance(direction", "    if sleeping == 0: advance(direction"),
        "A10-wake": ("= 36", "= 3600"),
        "A10-move": ("if (sleep > 0) sleep--;", "if (sleep > 0) { sleep--; enemies[0].At.X++; }") if cs
                    else ("if sleeping > 0: sleeping -= 1", "if sleeping > 0:\n        sleeping -= 1\n        enemies[0].x += 1"),
        "A11-walk": ("if (door &&", 'if (door && Press(input,"hit") &&') if cs
                    else ("elif door and", 'elif door and input.get("hit",false) and'),
        "A11-clear": ("bullets.Clear();", "if (wave == 1) bullets.Clear();") if cs
                     else ("        shots.clear()", "        if wave == 1: shots.clear()"),
        "A11-default": ('I(s, "x", 420)', 'I(s, "x", 390)') if cs else ('s.get("x",420)', 's.get("x",390)'),
        "A12-zero": ("Math.Max(0, hp - 2)", "hp - 2") if cs else ("max(0, hp - 2)", "hp - 2"),
        "A12-won": ('status != "playing"', 'status == "lost"'),
        "A12-stop": ('status != "playing"', 'status == "won"')
    }
