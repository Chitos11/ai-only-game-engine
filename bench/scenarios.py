"""Fixed routes with final-state oracles, independent of the submitted game."""
from copy import copy
import math
import shutil

from fixtures import RIDGE

GO = "R" * 24
CASES = {
    "shared-gate": {
        "open": ["RRRRR", ".RRRRR", "RRRRR..", "RRRRR..L", "RRRRRRRRR", "RRRRRRRLLL"],
        "closed": ["..RRRRR", "...RRRRR", "RRRRURD", "RRRRRRL"],
    },
    "shared-sight": {
        "detect": ["RRRRRR.", "RRRRRR..", "RRRRRR..LR", "RRRRRR.LR"],
        "memory": ["RRRRRR.L", "RRRRRR.L."],
        "return": ["RRRRRR.L..", "RRRRRR.L...", "RRRRRR.L....."],
        "wall": ["RRRRR...", "RRRRRU.."],
    },
    "shared-crate": {
        "chain": ["RDR", "RRRRDL", "RRRRDLD", "RDRLR", "RRD"],
        "edge": ["RRRRDLLL", "RRRRDLLLLR"],
        "wall": ["RDRR", "RDRRR", "RDRRUL"],
    },
    "shared-save": {
        "key": ["RRU", "RRDU", "RRUSN", "RRUSLLN", "RRUSNRR", "RRSNRULR"],
        "spend": ["RRUSNRRRRR", "RRURRRRRSN", "RRURRRRRSNLLLLLRRRRR",
                  "RRURRRRRSNSN", "RRURRRRRSNDRR"],
        "legacy": ["O", "OLR", "ORU", "OSNRURRRRR"],
        "slot": ["SN", "RDRSN", "RRRRDLSNR", "RRRRRRRRRSNL"],
    },
    "shared-shield": {
        "pause": ["RRRRPP", "RRRR" + "P" * 21],
        "resume": ["RRRRPP.", "RRRR" + "P" * 20 + "RR", "RRRRPP" + "R" * 14],
        "active": ["RRRR.", "RRRR" + "." * 18, GO, "RRRRLR", "RRRRU.."],
    },
    "shared-stage": {
        "first": ["RRRR", GO[:-1], "R" * 18, "RRRRPP."],
        "transition": [GO, GO + "R", GO + "RRRR"],
        "second": [GO + "R" * 6, GO + "R" * 20, GO + "R" * 26, GO + "R" * 26 + "LUP"],
    },
}

# Coordinates for the two crates are ordered along the same row. A push is
# possible only if the entire resulting interval is in the free part [0,4].
def harbor(task, moves):
    state = dict(x=0, y=1, a=2, b=3, ex=4, ey=3, dx=1, tick=0, score=0,
                 key=0, won=False, lost=False, wait=0)
    saved = None
    for move in moves:
        if move == "O":
            state.update(x=1, y=1, score=1, ex=5, tick=1)
            continue
        if move == "S":
            saved = copy(state)
            continue
        if move == "N":
            state = copy(saved)
            continue
        s = state
        if s["won"] or s["lost"]:
            continue
        s["tick"] += 1
        dx = (move in "RE") - (move in "LQB")
        dy = (move == "D") - (move == "U")
        x, y = s["x"] + dx, s["y"] + dy
        blocked = not (0 <= x < 10 and 0 <= y < 4) or (x, y) == (5, 2)
        if task == "shared-gate" and (x, y) == (5, 1) and s["tick"] % 4 in (0, 3):
            blocked = True
        if y == 2 and x in (s["a"], s["b"]):
            if not dx or not (0 <= s["a"] + dx and s["b"] + dx < 5):
                blocked = True
            else:
                s["a"] += dx
                s["b"] += dx
        if not blocked:
            s.update(x=x, y=y)
        x, y = s["x"], s["y"]
        if (x, y) != (s["ex"], s["ey"]):
            sight = task == "shared-sight" and x == s["ex"] and y < s["ey"] and x != 5
            if sight:
                s["ey"] -= 1
                s["wait"] = 2
            elif s["ey"] < 3:
                if s["wait"]:
                    s["wait"] -= 1
                else:
                    s["ey"] += 1
            else:
                if s["ex"] in (4, 8):
                    s["dx"] = 1 if s["ex"] == 4 else -1
                s["ex"] += s["dx"]
        if (x, y) == (s["ex"], s["ey"]):
            s["lost"] = True
            continue
        if (x, y) == (1, 1) and s["score"] % 5 == 0:
            s["score"] += 1
        if task == "shared-save":
            if (x, y, s["key"]) == (2, 0, 0):
                s["key"] = 1
            if (x, y, s["key"]) == (7, 0, 1):
                s["key"] = 2
                s["score"] += 5
        s["won"] = (x, y) == (9, 1)
    return [state[k] for k in ("x", "y", "ex", "ey", "a", "b", "score", "key", "won", "lost")]


def ridge(task, moves):
    # Analytic jump height in quarter-pixels after n integration steps.
    x, jump, enemy, elapsed = 0, 0, 20, 0
    stage, score, shield = 1, 0, 0
    used = won = lost = False
    for move in moves:
        if move == "P" or won or lost:
            continue
        elapsed += 1
        shield = max(0, shield - 1)
        x = min(36, max(0, x + 1.25 * ((move in "RE") - (move in "LQB"))))
        if jump or move in "UEQ":
            jump = (jump + 1) % 15
        y = 40 - jump * (15 - jump) / 8
        goal = 30 if stage == 1 else 32.5
        enemy = goal - 10 + 1.25 * (4 - abs(4 - elapsed % 8))
        if not used and math.hypot(x - (goal - 25), y - 40) <= 0.5:
            used, shield = True, 18
            score += 1
        lost = not shield and math.hypot(x - enemy, y - 40) <= 0.5
        if not jump and x >= goal:
            if stage == 1 and task == "shared-stage":
                stage, x, enemy, elapsed, shield, used = 2, 0, 22.5, 0, 0, False
            else:
                won = True
    return [x, 40 - jump * (15 - jump) / 8, enemy, score, shield, stage, not jump, won, lost]


def fixed(task):
    common = ([".", "LL", "E", "Q", "B", "U" + "." * 14, "E" + "R" * 17, "EE.PPL"]
              if task in RIDGE else [".", "LL", "E", "Q", "B", "RLR", "RRDU", "DDRRRRRRR"])
    if task == "shared-save":
        # RRDU lands on the key after a blocked move. It is a key case above.
        common = ["RRDL" if path == "RRDU" else path for path in common]
    return [(label, moves) for label, paths in {"base": common, **CASES[task]}.items() for moves in paths]


def distance(actual, expected, continuous):
    if not isinstance(actual, list) or len(actual) != len(expected):
        return math.inf
    error = 0
    for i, (a, b) in enumerate(zip(actual, expected)):
        if type(b) is bool:
            if a is not b:
                return math.inf
        elif type(a) not in (int, float) or not math.isfinite(a):
            return math.inf
        elif continuous and i < 3:
            error = max(error, abs(a - b))
        elif a != b:
            return math.inf
    return error


def probe(task):
    if task in RIDGE:
        return "Ridge"
    if task == "shared-save":
        return "Voyage"
    return "Harbor"


def challenge(session, folder, engine, task, play_limit):
    from grade import InvalidAnswer, observe, signature
    if task == "shared-save":
        legacy = "data/legacy.json" if engine == "engine" else "legacy.cfg"
        shutil.copyfile(folder.parent / "seed" / legacy, folder / legacy)
    cases = fixed(task)
    observed = observe(session, folder, engine, probe(task), [m for _, m in cases], play_limit)
    if not isinstance(observed, list) or len(observed) != len(cases):
        raise InvalidAnswer("frames")
    continuous = task in RIDGE
    oracle = ridge if continuous else harbor
    errors = {label for (label, moves), frame in zip(cases, observed)
              if distance(frame, oracle(task, moves), continuous) > (0.001 if continuous else 0)}
    return sorted(errors), signature(observed)
