"""Compare public game behavior. Never invoke a submission's build scripts or checker."""
import hashlib
import json
from pathlib import Path
import shutil
from xml.etree import ElementTree

from fixtures import CLOCK, HERE, TESTS, godot, replace

PROBES = HERE / "probes"


class InvalidAnswer(Exception):
    """The submitted game cannot be built or observed."""


def signature(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True).encode()).hexdigest()


def overlay(source, target, extensions):
    # Start with trusted inputs. Ignore caches, generated checks, build rules and binaries.
    for path in source.rglob("*"):
        rel = path.relative_to(source)
        if set(rel.parts) & {"bin", "obj", ".git", ".godot", "bench"}:
            continue
        if path.is_symlink():
            raise InvalidAnswer("link")
        if path.is_file() and path.suffix in extensions:
            dest = target / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, dest)


def observe(session, copy, engine, probe, routes):
    if engine == "godot":
        binary = godot(session, copy.parent)
        shutil.copyfile(PROBES / "Board.gd", copy / "Board.gd")
        result = session.call(copy, binary, "--headless", "--path", ".", "--script",
                              "res://Board.gd", "--", *routes, check=False)
        if "SCRIPT ERROR:" in result.stdout or "ERROR:" in result.stdout:
            raise InvalidAnswer("script")
    else:
        shutil.copyfile(PROBES / f"{probe}.cs", copy / "Observe.cs")
        replace(copy / "Game.csproj", "<PropertyGroup>", "<PropertyGroup><OutputType>Exe</OutputType>")
        build = session.call(copy, "dotnet", "build", "Game.csproj", "-c", "Release",
                             "--disable-build-servers", check=False)
        if build.returncode:
            if "error CS" in build.stdout:
                raise InvalidAnswer("build")
            build.check_returncode()
        result = session.call(copy, "dotnet", "bin/Release/net10.0/Game.dll", *routes, check=False)
    if result.returncode:
        raise InvalidAnswer("run")
    try:
        return json.loads(result.stdout.strip().splitlines()[-1])
    except (ValueError, IndexError) as exc:
        raise InvalidAnswer("output") from exc


def board(session, copy, engine, task):
    score = 4 if task == "shared-feature" else 1
    cases = [
        ("start", "", [0, 0, False]),
        ("edge", "LL.R", [1, 0, False]),
        ("battery", "RR", [2, 1, False]),
        ("hold-cell", "RR..", [2, 1, False]),
        ("return-cell", "RRLR", [2, 1, False]),
        ("return-cell", "RRRLRL", [2, 1, False]),
        ("pad", "RRRRR", [5, score, False]),
        ("hold-pad", "RRRRR..", [5, score, False]),
        ("return-pad", "RRRRRLR", [5, score, False]),
        ("backtrack", "RRRRRRRLL", [5, score, False]),
        ("finish", "RRRRRRRR", [8, score, True]),
        ("finish", "LR.RRRRRRRLL", [8, score, True]),
    ]
    frames = observe(session, copy, engine, "Board", [moves for _, moves, _ in cases])
    if not isinstance(frames, list) or len(frames) != len(cases):
        raise InvalidAnswer("frames")
    # Exact integer and Boolean equality, including types (False != numeric 0 here).
    errors = {name for (name, _, want), got in zip(cases, frames)
              if json.dumps(want) != json.dumps(got)}
    return sorted(errors), signature(frames)


def delivery(session, copy):
    result = observe(session, copy, "engine", "Save", [])
    route = [-1, 1, 1, 1, 0, -1] + [1] * 6

    def play(moves):
        x = tick = distance = 0
        for step in moves:
            if x == 8:
                break
            new = min(8, max(0, x + step))
            distance += abs(new - x)
            x = new
            tick += 1
        return [x, tick, x == 8, distance]

    cuts = [route[:n] for n in range(len(route) + 1)]
    frames = [play(part) for part in cuts + [route + [-1]]]
    errors = []
    if [f[:3] for f in result["frames"]] != [f[:3] for f in frames]:
        errors.append("replay")
    if [f[3] for f in result["frames"]] != [f[3] for f in frames]:
        errors.append("distance")
    if result["restored"] != [play(part) for part in cuts for _ in range(2)]:
        errors.append("restore")
    if result["continued"] != [play(part + [-1, 0, 1, 1]) for part in cuts for _ in range(2)]:
        errors.append("continue")
    return sorted(errors), signature(result)


def suite(session, copy, label):
    # The TRX comes from a fresh directory and the original project. Never parse
    # a submitted log or rely on the submission's printed success count.
    results = copy.parent / label
    results.mkdir()
    run = session.call(copy, "dotnet", "test", TESTS, "-c", "Release", "--disable-build-servers",
                       "--logger", "trx;LogFileName=checks.trx", "--results-directory", results,
                       check=False)
    trx = results / "checks.trx"
    if not trx.exists():
        if "error CS" in run.stdout:
            raise InvalidAnswer("build")
        raise RuntimeError("missing test results")
    tests = ElementTree.parse(trx).findall(".//{*}UnitTestResult")
    outcomes = {test.attrib["testName"]: test.attrib["outcome"] for test in tests}
    if not tests or len(outcomes) != len(tests):
        raise RuntimeError("empty or ambiguous results")
    if any(value not in {"Passed", "Failed"} for value in outcomes.values()):
        raise InvalidAnswer("skipped-test")
    failed = {k for k, v in outcomes.items() if v == "Failed"}
    if bool(run.returncode) != bool(failed):
        raise RuntimeError("test host error")
    return set(outcomes), failed


def detects_fault(session, seed, work, copy, original):
    submitted = work / TESTS
    changes = [p for p in submitted.rglob("*.cs") if not {"obj", "bin"} & set(p.parts)
               and (not (seed / TESTS / p.relative_to(submitted)).is_file()
                    or p.read_bytes() != (seed / TESTS / p.relative_to(submitted)).read_bytes())]
    if not changes:
        return False
    overlay(submitted, copy / TESTS, {".cs"})
    green, failures = suite(session, copy, "fixed")
    if failures or not original < green:
        return False
    # Execute the same tests on the original faulty source, not a guessed inverse patch.
    broken = shutil.copytree(seed, copy.parent / "broken")
    overlay(submitted, broken / TESTS, {".cs"})
    red, failures = suite(session, broken, "faulty")
    return red == green and bool(failures) and failures <= green - original


def regression(session, seed, work, copy):
    overlay(work / "src", copy / "src", {".cs"})
    probe = copy / TESTS / "PilotClock.cs"
    shutil.copyfile(PROBES / "Clock.cs", probe)
    tests, failures = suite(session, copy, "trusted")
    probe.unlink()
    checks = {f"Pilot.Clock.{name}" for name in ("slow", "fast", "boundaries")}
    original = tests - checks
    if not checks <= tests or not original:
        raise RuntimeError("incomplete original suite")
    errors = [name.rsplit(".", 1)[1] for name in failures & checks]
    if failures & original:
        errors.append("existing-tests")
    if not errors and not detects_fault(session, seed, work, copy, original):
        errors.append("regression-test")
    return sorted(errors), signature([sorted(tests), sorted(errors)])


def grade(session, work, task, engine):
    seed = work.parent / "seed"
    copy = shutil.copytree(seed, work.parent / "grading")
    if task == "engine-regression":
        return regression(session, seed, work, copy)
    overlay(work, copy, {".gd", ".tscn", ".godot"} if engine == "godot" else {".cs"})
    if task == "engine-save":
        return delivery(session, copy)
    return board(session, copy, engine, task)
