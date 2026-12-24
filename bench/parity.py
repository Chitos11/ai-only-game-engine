"""Compare public states for the same deterministic input on both engines."""
import os
from pathlib import Path
import random
import sys
import tempfile
from unittest.mock import patch

from fixtures import HERE, RIDGE, godot, prepare, prompt
from grade import observe, submission
from processes import Session
from scenarios import CASES, distance, fixed, probe


def random_routes(task):
    rng = random.Random(20261224)
    choices = "RRLUD..QEB" if task not in RIDGE else "RRRRLUEQ.BP"
    result = []
    while len(result) < 128:
        # Include long runs as well as direction changes and simultaneous keys.
        n = rng.randint(4, 38)
        prefix = "R" * rng.randrange(0, 27 if task in RIDGE else 8)
        moves = prefix + "".join(rng.choices(choices, k=n))
        if task == "shared-save" and rng.randrange(2):
            cut = rng.randint(0, len(moves))
            moves = moves[:cut] + "SN" + moves[cut:]
        if moves not in result:
            result.append(moves)
    return result


def compare(task, cache):
    board = task not in CASES
    extra = (["RRRRR", "RRRRRLR", "RRRRDRL", "RRRRD.", "Q", "E", "B"]
             if board else [route for _, route in fixed(task)])
    routes = random_routes(task)
    n = len(routes)
    routes.extend(extra)
    answers = ("start", "correct")
    samples = {}
    config = {}
    if "GODOT_ZIP" not in os.environ:
        if not (cache / "godot.zip").exists():
            godot(Session(120), cache)
        config["GODOT_ZIP"] = str(cache / "godot.zip")
    tool = cache / "generator/src/Engine.Tool/bin/Release/net10.0/engine.dll"
    if tool.exists():
        config["PILOT_ENGINE_TOOL"] = str(tool)

    for engine in ("engine", "godot"):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, config):
            folder = Path(tmp)
            setup = Session(300)
            work = prepare(setup, folder, task, engine)
            if engine == "godot":
                (folder / "judge").mkdir()
                godot(setup, folder / "judge")
            for answer in answers:
                if answer == "correct":
                    setup.call(work, sys.executable, "-I", HERE / "answers.py", task, engine, answer,
                               stdin=prompt(task, engine))
                copy = submission(work, folder / answer)
                state = observe(Session(), copy, engine, "Board" if board else probe(task), routes, 90)
                if len(state) != len(routes):
                    raise AssertionError("missing routes")
                samples[engine, answer] = state

    continuous = task in RIDGE
    tolerance = 0.001 if continuous else 0
    worst = 0
    for answer in answers:
        for i, (c, g) in enumerate(zip(samples["engine", answer], samples["godot", answer])):
            err = distance(g, c, continuous)
            if err > tolerance:
                raise AssertionError((task, answer, routes[i], c, g, err))
            worst = max(worst, err)
    # Count routes where the target rule observably changed the final state.
    changes = [distance(a, b, continuous) > tolerance
               for a, b in zip(samples["engine", "start"], samples["engine", "correct"])]
    return dict(random=n, random_changes=sum(changes[:n]), fixed=len(extra),
                fixed_changes=sum(changes[n:]), max_error=worst)
