"""Build submitted projects and compare their public behavior with trusted probes."""
import hashlib
from itertools import count
import json
import math
import re
import shutil
import sys
from xml.etree import ElementTree

from fixtures import MAKE, GAMES, HERE, LIBRARY, TESTS, godot
from scenarios import CASES, challenge

PROBES = HERE / "probes"


class InvalidAnswer(Exception):
    """The submitted game cannot be built or observed."""


def signature(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True).encode()).hexdigest()


def submission(source, target):
    # A new script may reference a custom resource, a project may embed arbitrary
    # data. Preserve the whole project, including deletions. Never use old builds.
    return shutil.copytree(source, target, ignore=shutil.ignore_patterns(
        ".git", ".godot", "bin", "obj", "TestResults", "__pycache__"))


class UncertainResult(Exception):
    """Retry a failed tool on the pristine starter before assigning blame."""


def install_probe(folder, source):
    # A project may use either the file name or the entry type in another file.
    names = {path.stem.casefold() for path in folder.iterdir()}
    if source.suffix == ".cs":
        for path in folder.rglob("*.cs"):
            names.update(s.casefold() for s in re.findall(r"\w+", path.read_text(errors="replace")))
    for number in count():
        name = "PilotObserve" + (str(number) if number else "")
        if name.casefold() not in names:
            target = folder / (name + source.suffix)
            with target.open("x") as f:
                f.write(source.read_text().replace("PilotObserve", name))
            return target


def build_game(session, copy, entry=None):
    output = copy / "bin/pilot"
    flags = [f"-p:StartupObject={entry}"] if entry else []
    build = session.call(copy, "dotnet", "build", "Game.csproj", "-c", "Release", *flags, "-o", output,
                         "--disable-build-servers", check=False, limit=120)
    names = list(output.glob("*.runtimeconfig.json"))
    if build.returncode or len(names) != 1:
        raise UncertainResult("build")
    return output / (names[0].name.removesuffix(".runtimeconfig.json") + ".dll")


def observe(session, copy, engine, probe, routes, play_limit):
    if engine == "godot":
        binary = godot(session, copy.parent / "judge")
        script = install_probe(copy, PROBES / f"{probe}.gd")
        base = [binary, "--headless", "--path", "."]
        imported = session.call(copy, *base, "--import", check=False, limit=60)
        if imported.returncode or "ERROR:" in imported.stdout:
            raise UncertainResult("script")
        command = [*base, "--fixed-fps", "60", "--quit-after", str(sum(map(len, routes)) + 30),
                   "--script", f"res://{script.name}", "--", *routes]
    else:
        script = install_probe(copy, PROBES / f"{probe}.cs")
        command = ["dotnet", build_game(session, copy, script.stem), *routes]
    try:
        result = session.call(copy, *command, check=False, limit=play_limit)
    except TimeoutError as exc:
        raise InvalidAnswer("play-limit") from exc
    if engine == "godot" and "ERROR:" in result.stdout:
        raise UncertainResult("script")
    if result.returncode:
        raise UncertainResult("run")
    try:
        return json.loads(result.stdout.strip().splitlines()[-1])
    except (ValueError, IndexError) as exc:
        raise UncertainResult("output") from exc


def board(session, copy, engine, task, play_limit):
    # The patrol visits x=5,6,5,4 in a four-frame cycle. Expectations below
    # describe final public state, independent of how collection is implemented.
    score = 4 if task == "shared-feature" else 1
    bonus = score - 1
    cases = [
        # label, input, player x/y, enemy x, score, lives, won
        ("start", ".", 0, 1, 5, 0, 2, False),
        ("edge", "LL.R", 1, 1, 4, 0, 2, False),
        ("wall", "URRR", 2, 0, 4, 0, 2, False),
        ("battery", "RR", 2, 1, 6, 1, 2, False),
        ("battery", "RR..", 2, 1, 4, 1, 2, False),
        ("battery", "RRLR", 2, 1, 4, 1, 2, False),
        ("battery", "RRRRD", 2, 1, 5, 1, 1, False),
        ("battery", "RRRRDRRDL", 4, 2, 4, 1, 0, False),
        ("hold-cell", "RRRRD.", 2, 1, 6, 1, 1, False),
        ("return-cell", "RRRRDRL", 2, 1, 5, 1, 1, False),
        ("return-cell", "RRRRDUD", 2, 1, 5, 1, 1, False),
        ("pad", "RRRRR", 5, 1, 5, score, 2, False),
        ("pad", "DRRRURR", 5, 1, 5, bonus, 2, False),
        ("hold-pad", "RRRRR..", 5, 1, 5, score, 2, False),
        ("return-pad", "RRRRRLR", 5, 1, 5, score, 2, False),
        ("backtrack", "RRRRRRRLL", 5, 1, 5, score, 2, False),
        ("backtrack", "RRRRRDRRR", 5, 1, 5, score, 1, False),
        ("finish", "RRRRRRRR", 8, 1, 4, score, 2, True),
        ("finish", "LR.RRRRRRRLL", 8, 1, 6, score, 2, True),
    ]
    frames = observe(session, copy, engine, "Board", [row[1] for row in cases], play_limit)
    if not isinstance(frames, list) or len(frames) != len(cases):
        raise InvalidAnswer("frames")
    errors = set()
    for (label, _, x, y, enemy, points, lives, won), frame in zip(cases, frames):
        expected = [x, y, enemy, 2, points, lives, won]
        if frame != expected or type(frame[-1]) is not bool or any(type(v) is bool for v in frame[:-1]):
            errors.add(label)
    # Godot encodes Node2D coordinates as 2.0 where C# writes 2. Preserve
    # fractional values so a sub-cell error cannot disappear by rounding.
    canonical = [[int(v) if isinstance(v, float) and v.is_integer() else v for v in frame]
                 for frame in frames]
    return sorted(errors), signature(canonical)


def delivery(session, copy, play_limit):
    # A submitted replay may be a useful development aid but cannot replace the reference input.
    (copy / "data").mkdir(exist_ok=True)
    shutil.copyfile(copy.parent / "seed/data/win.json", copy / "data/win.json")
    result = observe(session, copy, "engine", "Save", [], play_limit)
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


def test_diagnostics(tests, existing=None):
    """Keep scripted calibration diagnostics out of submissions and scoring JSON."""
    for test in tests:
        name = test.get("testName", "")
        if existing is not None and name not in existing:
            continue
        if test.get("outcome") == "Failed":
            message = test.findtext("{*}Output/{*}ErrorInfo/{*}Message") or "No failure message"
            print(f"Engine test failure: {name}: {' '.join(message.split())}", file=sys.stderr)
        for line in (test.findtext("{*}Output/{*}StdOut") or "").splitlines():
            if line.strip().startswith("Allocation attempts "):
                print(f"Engine test retry: {name}: {line.strip()}", file=sys.stderr)


def suite(session, copy, label, existing=None):
    # The TRX comes from a fresh directory and the original project. Never parse
    # a submitted log or rely on the submission's printed success count.
    results = copy.parent / (copy.name + "-" + label)
    results.mkdir()
    run = session.call(copy, "dotnet", "test", TESTS, "-c", "Release", "--disable-build-servers",
                       "--logger", "trx;LogFileName=checks.trx", "--results-directory", results,
                       check=False, limit=900)
    trx = results / "checks.trx"
    if not trx.exists():
        if "error CS" in run.stdout:
            raise InvalidAnswer("build")
        raise UncertainResult("testhost")
    try:
        tests = ElementTree.parse(trx).findall(".//{*}UnitTestResult")
    except ElementTree.ParseError as exc:
        raise UncertainResult("testhost") from exc
    outcomes = {test.attrib["testName"]: test.attrib["outcome"] for test in tests}
    if not tests:
        raise UncertainResult("testhost")
    if len(outcomes) != len(tests):
        raise InvalidAnswer("duplicate-test")
    if any(value not in {"Passed", "Failed"} for value in outcomes.values()):
        raise InvalidAnswer("skipped-test")
    failed = {k for k, v in outcomes.items() if v == "Failed"}
    if bool(run.returncode) != bool(failed):
        raise UncertainResult("testhost")
    if getattr(session, "diagnostics", False):
        test_diagnostics(tests, existing)
    return set(outcomes), failed


def detects_fault(session, seed, work, copy, original):
    submitted = work / TESTS
    if not submitted.is_dir():
        return False
    # The trusted suite has already run. Now compare the same submitted tests
    # on the repaired code and a clean copy with the original fault.
    shutil.rmtree(copy / "tests")
    submission(work / "tests", copy / "tests")
    green, failures = suite(session, copy, "fixed", original)
    if failures or not original < green:
        return False
    # Execute the same tests on the original faulty source, not a guessed inverse patch.
    broken = shutil.copytree(seed, copy.parent / "broken")
    shutil.rmtree(broken / "tests")
    submission(work / "tests", broken / "tests")
    red, failures = suite(session, broken, "faulty", original)
    return red == green and bool(failures) and failures <= green - original


CHECKS = {
    "engine-regression": ("Clock", "Pilot.Clock", ("slow", "fast", "boundaries")),
    "engine-order": ("Order", "Pilot.Order", ("first", "middle")),
    "engine-memo": ("Memo", "Pilot.Memo", ("roundtrip", "schema", "invalid", "legacy")),
    "engine-longdiff": ("LongDiff", "Engine.Tests.TraceTests", ("equal", "changed")),
}


def regression(session, seed, work, copy, task):
    if (copy / "tests").exists():
        shutil.rmtree(copy / "tests")
    shutil.copytree(seed / "tests", copy / "tests")
    source, prefix, cases = CHECKS[task]
    probe = install_probe(copy / TESTS, PROBES / (source + ".cs"))
    tests, failures = suite(session, copy, "trusted")
    probe.unlink()
    checks = {f"{prefix}.{name}" for name in cases}
    original = tests - checks
    if not checks <= tests or not original:
        raise UncertainResult("testhost")
    errors = [name.rsplit(".", 1)[1] for name in failures & checks]
    if failures & original:
        errors.append("existing-tests")
    if task == "engine-longdiff":
        session.allocation_ratios = {}
        for case in cases:
            data = copy / TESTS / "bin/Release/net10.0" / f"pilot-{case}.json"
            if not data.exists() and case in errors:
                continue  # Incorrect output can fail the probe before measurement.
            ratios = json.loads(data.read_text())
            if (not isinstance(ratios, list) or len(ratios) != 10
                    or not all(type(v) in (float, int) and math.isfinite(v) and v > 0 for v in ratios)):
                raise UncertainResult("measurement")
            session.allocation_ratios[case] = ratios
    if (task in ("engine-regression", "engine-order") and not errors
            and not detects_fault(session, seed, work, copy, original)):
        errors.append("regression-test")
    return sorted(errors), signature([sorted(tests), sorted(errors)])


def links(session, seed, copy, play_limit):
    dll = build_game(session, copy)
    failed = set()
    observations = []
    scenes = copy.parent / (copy.name + "-scenes")
    scenes.mkdir()
    for label, targets in (("valid", ["b", "a"]), ("cycle", ["b", "c", "a"]),
                           ("missing", ["b", "not-here"]), ("self", ["a", "a"]),
                           ("type", ["b", "player"]), ("multiple", ["absent", "b", "a"])):
        scene = json.loads((seed / "data/level.json").read_text())
        player = scene["entities"][0]
        ports = [{"id": name, "components": {"port.link": {"x": 20 * i, "target": dest}}}
                 for i, (name, dest) in enumerate(zip("abc", targets))]
        scene["entities"] = [ports[0], player, *ports[1:]]
        expected = {(entity["id"], f"$.entities[{i}].components['port.link'].target")
                    for i, entity in enumerate(scene["entities"]) if entity is not player
                    and entity["components"]["port.link"]["target"] not in
                    {port["id"] for port in ports if port is not entity}}
        path = scenes / f"{label}.json"
        path.write_text(json.dumps(scene))
        response = session.call(copy, "dotnet", dll, "validate", "--scene", path,
                                check=False, limit=play_limit)
        code = response.returncode
        try:
            payload = json.loads(response.stdout)
            actual = {(row.get("entity", ""), row.get("path", "")) for row in payload.get("errors", [])}
        except (ValueError, AttributeError, TypeError) as exc:
            raise UncertainResult("output") from exc
        if code != (2 if expected else 0):
            failed.update(("missing", "self") if label == "multiple" else (label,))
        elif actual != expected:
            failed.add("location")
        observations.append((label, code, sorted(actual)))
    return sorted(failed), signature(observations)


def gameplay(session, seed, copy, task, play_limit):
    if task == "engine-links":
        return links(session, seed, copy, play_limit)
    probe = task.removeprefix("engine-").capitalize()
    data = seed / "data"
    inputs = [data / "level.json"]
    if task == "engine-platform":
        inputs.append(data / "ferry.json")
    if task in ("engine-platform", "engine-gate3d"):
        inputs.extend([data / "win.json", data / "fall.json"])
    if task == "engine-trace":
        inputs.append(data / "night.json")
    if task == "engine-dash":
        inputs.extend([data / "win.json", data / "hit.json"])
    result = observe(session, copy, "engine", probe, inputs, play_limit)
    if task == "engine-dash":
        original = submission(seed, copy.parent / (copy.name + "-reference"))
        baseline = observe(session, original, "engine", probe, inputs, play_limit)
        if result.get("hashes") != baseline["hashes"]:
            result["failed"].append("legacy")
    return sorted(set(result["failed"])), signature(result)


def grade(session, work, task, engine, play_limit):
    seed = work.parent / "seed"

    def evaluate(copy):
        if task in MAKE:
            from make_games import assess
            return assess(session, seed, copy, task, engine, play_limit)
        if task in LIBRARY:
            return regression(session, seed, work, copy, task)
        if task in GAMES:
            return gameplay(session, seed, copy, task, play_limit)
        if task == "engine-save":
            return delivery(session, copy, play_limit)
        if task in CASES:
            return challenge(session, copy, engine, task, play_limit)
        return board(session, copy, engine, task, play_limit)

    try:
        return evaluate(submission(work, work.parent / "grading"))
    except UncertainResult as exc:
        try:
            evaluate(submission(seed, work.parent / "control"))
        except Exception as baseline_error:
            raise RuntimeError("starter failed too") from baseline_error
        raise InvalidAnswer(str(exc)) from exc
