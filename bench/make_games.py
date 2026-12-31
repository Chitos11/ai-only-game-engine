"""Headless adapter for the three construction briefs. Expected values stay on the host."""
from dataclasses import dataclass
import json
import math
import os
from pathlib import Path
import shutil

from fixtures import HERE, build_tool, godot
from grade import InvalidAnswer, UncertainResult, build_game

BASE = HERE / "make"
SOURCE = {"engine": "Game.cs", "godot": "Game.gd"}


def blank(session, directory, seed, engine):
    if engine == "engine":
        tool = os.getenv("PILOT_ENGINE_TOOL") or build_tool(session, directory)
        project = directory / "example"
        session.call(directory, "dotnet", tool, "new", "--template", "starter", "--modules", "action2d",
                     "--name", "Game", "--out", project)
        shutil.copytree(project, seed)
        # Retain the generator's dispatch, window (including Windows), assets and docs.
        for name in ("Demo.cs", "DemoFrame.cs", "data/win.json", "data/checks.json"):
            (seed / name).unlink()
        (seed / "data/level.json").write_text(json.dumps(dict(format=1, resources={}, entities=[])))
        (seed / "data/cases.json").write_text(json.dumps([
            dict(name="empty", inputs=[dict(ticks=1, input={})], observe=[0, 1])]))
        guide = seed / "AGENTS.md"
        # This starter has neither a recorded game nor registered state to inspect or trace.
        disabled = ("inspect", "snapshot", "trace", "diff")
        lines = (line for line in guide.read_text().splitlines(keepends=True)
                 if not any(line.strip().startswith("dotnet run -- " + name + " ") for name in disabled))
        guide.write_text("".join(lines).replace('"replay":"data/win.json"', '"inputs":[{"ticks":1,"input":{}}]')
                         .replace("--replay data/win.json --ticks", "--ticks")
                         .replace("--replay data/win.json", "--ticks 30"))
        reporting = seed / "REPORTING.md"
        reporting.write_text(reporting.read_text()
                             .replace("report --replay data/win.json --checks data/checks.json", "report")
                             .replace(" In RELAY, use `--replay data/hit.json --checks data/checks.json --entity player`.", ""))
        bindings = seed / "data/input.json"
        controls = json.loads(bindings.read_text())
        controls["buttons"].update(left=["Left", "Pad.Left"], up=["Up", "Pad.Up"], down=["Down", "Pad.Down"],
                                   space=["Space", "Pad.A"], shift=["Shift", "Pad.B"], control=["Control"],
                                   **{key.lower(): [key] for key in "1234CDELWS"})
        bindings.write_text(json.dumps(controls, indent=2))
        program = seed / "Program.cs"
        source = program.read_text()
        for old, new in (
            ('["right", "restart", "close"]', json.dumps(list(controls["buttons"]))),
            ('state => new Input(state.Down("right"))', 'Input.Read'),
            ('if (game.Finished || game.Tick == 0 && !input.Right) return;', 'if (game.Finished) return;'),
            ('Main(string[] args) => new GameCli', 'Main(string[] args) => Bridge.Trial(args) ? 0 : new GameCli'),
        ):
            if source.count(old) != 1:
                raise ValueError("starter changed")
            source = source.replace(old, new)
        program.write_text(source)
    shutil.copytree(BASE / engine, seed, dirs_exist_ok=True)


def suite(task):
    from importlib import import_module
    from fixtures import MAKE
    if task not in MAKE:
        raise ValueError("unknown game")
    return import_module(task.replace("-", "_"))


def rules(task):
    return suite(task).probes()


def reference(task, engine, variant="primary"):
    name = SOURCE[engine]
    folder = BASE / task / engine
    return {name: (folder / name).read_text().replace("// MODEL" if engine == "engine" else "# MODEL",
                                                      (folder / (variant + Path(name).suffix)).read_text())}


def mutation(task, engine, item):
    """Replace one rule in the primary solution, never the probe or its expected value."""
    files = reference(task, engine)
    name = SOURCE[engine]
    old, new = suite(task).faults(engine)[item]
    if files[name].count(old) != 1 or old == new:
        raise ValueError((task, engine, item, old))
    files[name] = files[name].replace(old, new)
    return files


def simulate(assets, work, task, engine, answer, metrics, timeout):
    # An offline writer goes through the same submission boundary without any account.
    from isolation import isolated
    if answer not in ("start", "correct"):
        raise ValueError("unknown fake")
    files = reference(task, engine) if answer == "correct" else {}
    script = ("import json, pathlib, sys\n"
              "for name, content in json.load(sys.stdin).items(): pathlib.Path(name).write_text(content)")
    p = isolated(assets, work, engine, ["python3", "-I", "-c", script], stdin=json.dumps(files), timeout=timeout)
    p.check_returncode()
    metrics.write_text(json.dumps(dict(model="fixture", commands=1, tokens=dict(input=10, cache=2, output=3))))
    return dict(reason="completed", exit_code=0)


def matches(value, expected):
    if isinstance(expected, dict):
        return isinstance(value, dict) and all(k in value and matches(value[k], v) for k, v in expected.items())
    if isinstance(expected, list):
        return (isinstance(value, list) and len(value) == len(expected)
                and all(matches(v, e) for v, e in zip(value, expected)))
    if type(expected) is bool:
        return value is expected
    return type(value) is not bool and value == expected


def number(x):
    return type(x) in (int, float) and math.isfinite(x)


@dataclass
class Case:
    start: dict
    steps: list
    check: object
    restarts: tuple = ()  # Recreate before these zero-based steps, retaining only the save path.
    integration: bool = False

    def passes(self, frames):
        try:
            if callable(self.check):
                return bool(self.check(frames))
            return matches(frames[-1], self.check)
        except (KeyError, TypeError, ValueError, ArithmeticError, IndexError):
            return False


def protected(seed, copy, engine):
    for path in seed.rglob("*"):
        if engine == "engine" and path.relative_to(seed).parts[0] == "data":
            continue  # Engine inputs, fonts, scenes and image declarations are editable.
        if path.is_file() and path.relative_to(seed).as_posix() != SOURCE[engine]:
            other = copy / path.relative_to(seed)
            if not other.is_file() or other.read_bytes() != path.read_bytes():
                raise InvalidAnswer("bridge")


def compile_game(session, seed, copy, engine):
    protected(seed, copy, engine)
    if engine == "engine":
        return ["dotnet", build_game(session, copy), "--trial"]
    binary = (session.assets.binary if hasattr(session, "assets")
              else godot(session, copy.parent / "judge"))
    return [binary, "--headless", "--disable-render-loop", "--fixed-fps", "30", "--path", ".", "--", "--trial"]


def read_frame(line):
    def fields(pairs):
        result = {}
        for key, value in pairs:
            name = key[:1].lower() + key[1:]
            if name in result:
                raise InvalidAnswer("duplicate-field")
            result[name] = value
        return result
    return json.loads(line, object_pairs_hook=fields)


def play(session, seed, copy, task, engine, command, limit):
    checks = rules(task)
    requests = [dict(start=c.start, steps=c.steps, restarts=c.restarts) for group in checks.values() for c in group]
    (copy / "requests.json").write_text(json.dumps(requests, allow_nan=False))
    protected(seed, copy, engine)
    out = session.call(copy, *command, check=False, limit=limit)
    protected(seed, copy, engine)
    if out.returncode or "SCRIPT ERROR:" in out.stdout:
        raise UncertainResult("execution")
    try:
        frames = [read_frame(line[7:]) for line in out.stdout.splitlines() if line.startswith("@frame ")]
        def finite(value):
            if isinstance(value, list):
                return all(finite(v) for v in value)
            if isinstance(value, dict):
                return all(finite(v) for v in value.values())
            return type(value) is not float or math.isfinite(value)
        if not finite(frames):
            raise InvalidAnswer("non-finite")
    except (ValueError, RecursionError) as exc:
        raise InvalidAnswer("frame") from exc
    if len(frames) != sum(len(r["steps"]) for r in requests) or not all(isinstance(f, dict) for f in frames):
        raise UncertainResult("frame-count")
    offset, failed, integration = 0, [], []
    for name, group in checks.items():
        ok = True
        for probe in group:
            end = offset + len(probe.steps)
            if not probe.passes(frames[offset:end]):
                if probe.integration:
                    integration.append(name)
                else:
                    ok = False
            offset = end
        if not ok:
            failed.append(name)
    # A full playthrough also depends on movement, attack, etc. Score its
    # failure only when none of the independent probes identified the cause.
    if not failed:
        failed = list(dict.fromkeys(integration))
    # Never put free-form game output into the journal.
    return failed, dict(items=len(checks), passed=len(checks) - len(failed))


def assess(session, seed, copy, task, engine, limit):
    command = compile_game(session, seed, copy, engine)
    return play(session, seed, copy, task, engine, command, limit)
