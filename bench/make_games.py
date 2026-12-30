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
        seed.mkdir()
        shutil.copytree(project / "lib", seed / "lib")
        for name in ("Directory.Build.props", "Game.csproj", "ENGINE-LICENSE.txt", "THIRD-PARTY-NOTICES.txt",
                     "ACTION2D-NOTICES.txt", "LICENSE-NVorbis.txt", "LICENSE-SDL.txt", "LICENSE-SDL3-CS.txt",
                     "LICENSE-SDL_ttf.txt"):
            shutil.copyfile(project / name, seed / name)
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

    def passes(self, frames):
        try:
            if callable(self.check):
                return bool(self.check(frames))
            return matches(frames[-1], self.check)
        except (KeyError, TypeError, ValueError, ArithmeticError, IndexError):
            return False


def protected(seed, copy, engine):
    for path in seed.rglob("*"):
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


def play(session, seed, copy, task, engine, command, limit):
    checks = rules(task)
    requests = [dict(start=c.start, steps=c.steps) for group in checks.values() for c in group]
    (copy / "requests.json").write_text(json.dumps(requests, allow_nan=False))
    protected(seed, copy, engine)
    out = session.call(copy, *command, check=False, limit=limit)
    protected(seed, copy, engine)
    if out.returncode or "SCRIPT ERROR:" in out.stdout:
        raise UncertainResult("execution")
    try:
        frames = [json.loads(line[7:]) for line in out.stdout.splitlines() if line.startswith("@frame ")]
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
    offset, failed = 0, []
    for name, group in checks.items():
        ok = True
        for probe in group:
            end = offset + len(probe.steps)
            if not probe.passes(frames[offset:end]):
                ok = False
            offset = end
        if not ok:
            failed.append(name)
    # Never put free-form game output into the journal.
    return failed, dict(items=len(checks), passed=len(checks) - len(failed))


def assess(session, seed, copy, task, engine, limit):
    command = compile_game(session, seed, copy, engine)
    return play(session, seed, copy, task, engine, command, limit)
