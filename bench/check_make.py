"""M4-8a calibration. No agent, service, credentials or desktop required."""
import csv
import json
import shutil
from unittest.mock import patch
from pathlib import Path
import tempfile
import unittest

from fixtures import HERE, TASKS, prompt, prepare
from grade import submission
from isolation import Assets, Judge
from processes import Session
from measure import schedule
from results import aggregate


def plan(name):
    return json.loads((HERE / (name + ".json")).read_text())


class Contracts(unittest.TestCase):
    def test_plans(self):
        from fixtures import LIBRARY, MAKE
        for name, count in (("make-trial", 6), ("m4-full", 102)):
            p = plan(name)
            self.assertEqual((p["model"], p["reasoning"]), ("", ""))
            jobs = schedule(p, preview=True)
            self.assertEqual(count, len({j["id"] for j in jobs}))
            self.assertEqual(jobs, schedule(p, preview=True))
            self.assertEqual(len(p["tasks"]), 3 if count == 6 else 23)
            self.assertGreaterEqual(p["max_attempts"], count)
            extended = set(MAKE) | (set(LIBRARY) if name == "m4-full" else set())
            for job in jobs:
                self.assertEqual(job["timeout"], 3600 if job["task"] in extended else 1800, job["id"])
            for bad in (None, {"other": 1}, {"make-loft": True}, {"make-idle": 0}):
                with self.assertRaises(ValueError):
                    schedule(dict(p, timeouts=bad), preview=True)
        self.assertEqual(len(TASKS), 20)
        self.assertEqual(plan("full")["tasks"], {t: p["tasks"][t] for t in TASKS})

    def test_shared_plan(self):
        full, shared = plan("m4-full"), plan("shared")
        tasks = {t: ["engine", "godot"] for t in TASKS if t.startswith("shared-")}
        self.assertEqual(len(tasks), 8)
        self.assertEqual(shared["tasks"], tasks)
        self.assertEqual((shared["model"], shared["reasoning"]), ("", ""))
        self.assertEqual(shared["seed"], full["seed"])
        self.assertEqual(shared["repeats"], 3)
        jobs = schedule(shared, preview=True)
        self.assertEqual(len({job["id"] for job in jobs}), 16 * shared["repeats"])
        self.assertEqual(shared["max_attempts"], 2 * len(jobs))
        for task in tasks:
            self.assertEqual(shared.get("timeouts", {}).get(task, shared["timeout"]),
                             full["timeouts"].get(task, full["timeout"]))

    def test_shared_manuals(self):
        from measure import use_m4_manuals
        shared = [t for t in TASKS if t.startswith("shared-")]
        self.assertTrue(use_m4_manuals(shared))
        for name in ("trial", "full", "make-trial", "m4-full"):
            self.assertEqual(use_m4_manuals(plan(name)["tasks"]), name in ("make-trial", "m4-full"))

    def test_grading_limits(self):
        from grade import build_game, suite
        from unittest.mock import Mock
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp) / "game"
            output = project / "bin/pilot"
            output.mkdir(parents=True)
            (output / "Game.runtimeconfig.json").write_text("{}")
            session = Mock(diagnostics=False)
            session.call.return_value.returncode = 0
            build_game(session, project)
            self.assertEqual(session.call.call_args.kwargs["limit"], 120)

            def write_trx(cwd, *args, **kwargs):
                folder = args[args.index("--results-directory") + 1]
                (folder / "checks.trx").write_text(
                    '<TestRun><UnitTestResult testName="example" outcome="Passed"/></TestRun>')
                return session.call.return_value

            session.call.side_effect = write_trx
            for label in ("trusted", "fixed", "faulty"):
                with self.subTest(label=label):
                    self.assertEqual(suite(session, project, label), ({"example"}, set()))
                    self.assertEqual(session.call.call_args.kwargs["limit"], 900)

    def test_creation_usage(self):
        from results import creation, table
        with (HERE / "results/M4-8b/attempts.csv").open() as stream:
            rows = [dict(r, repeat=1, commands=int(r["commands"]),
                         tokens={k: int(r[k]) for k in ("input", "cache", "output")},
                         command_seconds=float(r["command_seconds"])) for r in csv.DictReader(stream)]
        report = aggregate(rows)
        report.update(mode="codex", stop="complete", known_tokens=2964840, unknown_usage=0)
        summary = list(table(report))
        for line in ("|make-arena|3.93|1.60|1.69|2.30|2.14|",
                     "|make-idle|2.68|1.16|1.08|2.00|1.49|",
                     "|make-loft|2.58|0.97|1.30|2.43|1.80|",
                     "|합계|3.11|1.24|1.35|2.21|1.80|"):
            self.assertIn(line, summary)
        text = "\n".join(summary)
        for phrase in ("주 지표", "결제 비용", "모델의 능력", "실제로 처리한 모델"):
            self.assertIn(phrase, text)

        left, right = rows[:2]
        pair = [dict(left, commands=None, tokens=dict(left["tokens"], output=0)), right]
        pair.extend([dict(left, repeat=2, reason="incorrect"), dict(right, repeat=2)])
        stats = creation(pair)["make-arena"]
        self.assertEqual(stats["tokens"]["pairs"], 1)
        self.assertEqual(stats["output"]["pairs"], 0)
        self.assertEqual(stats["commands"]["pairs"], 0)
        self.assertEqual(stats["excluded"]["failed"], 1)
        self.assertEqual(stats["excluded"]["output_nonpositive"], 1)
        self.assertEqual(stats["excluded"]["commands_unknown"], 1)

    def test_completion(self):
        from results import completion, creation
        rows = [dict(task="make-idle", engine="engine", repeat=i, id=str(i), reason=r,
                     command_completed=r in ("passed", "incorrect", "grader_error"),
                     items_passed=n, items_total=10, tokens=dict(input=14, output=6), command_seconds=8)
                for i, (r, n) in enumerate([("passed", 10), ("incorrect", 5), ("timeout", 0),
                                             ("service_error", 0), ("grader_error", 0)])]
        stats = completion(rows)
        self.assertEqual((stats["started"], stats["completed"], stats["incorrect"], stats["denominator"],
                          stats["wrong_rate"]), (5, 3, 1, 2, .5))
        self.assertEqual(stats["excluded"], dict(timeout=1, service_error=1, grader_error=1))
        self.assertIsNone(completion(rows[2:])["wrong_rate"])
        self.assertIsNone(completion([dict(reason="passed", exit_code=0)])["wrong_rate"])
        self.assertEqual(completion(rows + [dict(rows[-1], reason="interrupted")])["retries"], 1)
        rows.append(dict(rows[0], engine="godot", id="g", tokens=dict(input=9, output=1), command_seconds=2))
        report = creation(rows)["make-idle"]
        self.assertEqual(report["engine"]["items"], .75)
        self.assertEqual(report["engine"]["passed"], 1)
        self.assertAlmostEqual(report["tokens"]["ratio"], 2)
        self.assertAlmostEqual(report["command_seconds"]["ratio"], 4)
        for key in ("verdict", "comparison", "ratios"):
            self.assertEqual(aggregate([])[key], aggregate(rows)[key])

    def test_command_outcome_survives_grading(self):
        from measure import evaluate
        job = dict(task="make-loft", engine="godot")
        with patch("make_games.simulate", return_value=dict(reason="completed", exit_code=0)), \
             patch("measure.grade", side_effect=RuntimeError):
            row = evaluate(None, job, plan("make-trial"), fake="correct")
        self.assertIs(row["command_completed"], True)
        self.assertEqual(row["reason"], "grader_error")
        with patch("make_games.simulate", return_value=dict(reason="service_error", exit_code=0)):
            row = evaluate(None, job, plan("make-trial"), fake="start")
        self.assertIs(row["command_completed"], False)
        self.assertEqual(row["reason"], "service_error")

    def test_m0(self):
        from results import completion, save
        base = HERE / "results/M0-3"
        with (base / "attempts.csv").open() as stream:
            rows = [dict(r, repeat=int(r["repeat"]), commands=int(r["commands"]),
                         tokens={k: int(r[k]) for k in ("input", "cache", "output")},
                         command_seconds=float(r["command_seconds"])) for r in csv.DictReader(stream)]
        self.assertIsNone(completion(rows)["wrong_rate"])
        with tempfile.TemporaryDirectory() as tmp:
            save(Path(tmp), rows, mode="codex")
            self.assertEqual(json.loads((base / "summary.json").read_text()),
                             json.loads((Path(tmp) / "summary.json").read_text()))
            self.assertIn("미확인", (Path(tmp) / "completion.md").read_text())

    def test_contracts(self):
        from fixtures import MAKE
        from make_games import rules, mutation
        table = (HERE / "make/FAIRNESS.md").read_text()
        for task in MAKE:
            text = prompt(task, "engine")
            self.assertEqual(text, prompt(task, "godot"))
            self.assertLessEqual(len(text), 4000)
            cases = rules(task)
            self.assertTrue(10 <= len(cases) <= 15)
            for item, probes in cases.items():
                self.assertIn("[" + item + "]", text)
                self.assertIn("[" + item + "]", table)
                self.assertGreaterEqual(len(probes), 2)
                for engine in ("engine", "godot"):
                    self.assertTrue(mutation(task, engine, item))


    def test_review_regressions(self):
        from make_games import rules, suite, mutation
        table = (HERE / "make/FAIRNESS.md").read_text()
        for task, required in {
            "make-arena": "A2-roll A2-roll-wall A2-stuck A3-claw A3-eye A3-warning "
                          "A3-release A3-dead A7-short A7-long A7-aim A8-pillar A8-life A5-roll A5-shield "
                          "A7-range A8-person A8-cover A8-border A9-clear A10-wake A11-walk",
            "make-loft": "L2-early L11-speed L11-thread L7-right L4-below L5-edge",
            "make-idle": "I10-file I11-again",
        }.items():
            for engine in ("engine", "godot"):
                with self.subTest(task=task, engine=engine):
                    faults = suite(task).faults(engine)
                    self.assertTrue(set(required.split()) <= set(faults))
                    for label in faults:
                        item = label.split("-")[0]
                        self.assertIn(item, rules(task))
                        row = next(r for r in table.splitlines() if r.startswith("|[" + item + "]|"))
                        self.assertIn(label, row.split("|")[-2].split())
                        self.assertTrue(mutation(task, engine, label))
        self.assertTrue(any(not c.start and len(c.steps) > 100 for c in rules("make-arena")["A11"]))
        self.assertTrue(any(c.restarts for c in rules("make-idle")["I10"]))

    def test_before_trial(self):
        from make_games import rules
        arena = rules("make-arena")
        self.assertTrue(any(c.steps[0].get("roll") for c in arena["A2"]))
        self.assertTrue(any(len(c.steps) >= 30 and any(i.get("hit") for i in c.steps) for c in arena["A3"]))
        distances = set()
        for case in rules("make-loft")["L2"]:
            jumps = [i for i, step in enumerate(case.steps) if step.get("jump")]
            distances.update(b - a for a, b in zip(jumps, jumps[1:]))
        self.assertTrue({1, 2, 3}.issubset(distances))
        line = next(s for s in prompt("make-arena", "engine").splitlines() if "[A10]" in s)
        self.assertIn("구르기는 안 돼", line)

    def test_after_trial(self):
        from make_games import rules
        arena = rules("make-arena")
        text = prompt("make-arena", "engine")
        self.assertIn("390을 벗어나도", text)
        self.assertIn("먼저 닿은 쪽", text)
        self.assertTrue(any(c.start["enemies"][0]["x"] - c.start["x"] == 390
                            and not c.steps[0] and c.steps[1].get("dx") == -1
                            and len(c.steps) == 30 for c in arena["A7"]))
        both = {(c.start["x"], c.start["y"]): c.check for c in arena["A8"] if len(c.steps) == 1}
        self.assertEqual(both[399, 243], dict(hp=20, shots=0))
        self.assertEqual(both[405, 178], dict(hp=22, shots=0))
        self.assertEqual(both[760, 243], dict(hp=20, shots=0))
        self.assertIn("벽이나 기둥", text)
        flight = next(c for c in arena["A8"] if c.start["enemies"][0]["x"] - c.start["x"] == 16)
        frames = [dict(shots=0, hp=22)] * 29 + [dict(shots=1, hp=22)] * 2 + [dict(shots=0, hp=20)]
        self.assertTrue(flight.passes(frames))
        frames[30] = dict(shots=0, hp=20)
        self.assertFalse(flight.passes(frames))
        self.assertIn(5.9, [c.start["x"] for c in rules("make-loft")["L5"]])

    def test_contact_and_hold_prompts(self):
        arena = prompt("make-arena", "engine")
        loft = prompt("make-loft", "engine")
        self.assertIn("면에서 멀어지거나 면을 따라", arena)
        self.assertIn("계속 누르면 처음 누른 박부터 25박째", arena)
        self.assertIn("어느 쪽에 서도 돼", loft)
        self.assertIn("땅과 겹치지 않을 때", loft)

    def test_arena_leaves_contact(self):
        from make_games import rules
        cases = {(c.start["x"], c.start["y"], c.steps[0]["dx"], c.steps[0]["dy"]): c
                 for c in rules("make-arena")["A2"] if len(c.steps) == 15}
        for x, y, dx, dy in ((400, 240, -1, 0), (400, 240, 0, -1), (440, 240, 1, 0),
                             (420, 180, 0, -1), (420, 300, 0, 1), (40, 130, 1, 0),
                             (760, 140, -1, 0), (300, 40, 0, 1), (300, 440, 0, -1)):
            with self.subTest(start=(x, y), direction=(dx, dy)):
                case = cases[x, y, dx, dy]
                self.assertEqual(case.steps, [dict(dx=dx, dy=dy)] * 15)
                frames = [dict(x=x + dx * 148 * i / 30, y=y + dy * 148 * i / 30) for i in range(1, 16)]
                self.assertTrue(case.passes(frames))
                self.assertFalse(case.passes([dict(x=x, y=y)] * 15))
                frames[-1]["x"] += 6
                self.assertTrue(case.passes(frames))
                frames[-1]["y"] += 1
                self.assertFalse(case.passes(frames))

    def test_frame_names(self):
        from make_games import read_frame
        from grade import InvalidAnswer
        self.assertEqual(read_frame('{"X":1,"Enemies":[{"Hp":2,"HP":3}]}'),
                         {"x": 1, "enemies": [{"hp": 2, "hP": 3}]})
        for row in ('{"x":1,"X":1}', '{"Enemies":[{"Hp":2,"hp":2}]}', '{"x":1,"x":1}'):
            with self.assertRaises(InvalidAnswer):
                read_frame(row)

    def test_starter(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = prepare(Session(180), Path(tmp), "make-arena", "engine")
            self.assertTrue((work / "Program.cs").is_file())
            self.assertIn("GameCli", (work / "Program.cs").read_text())
            self.assertNotIn("SDL3", (work / "Bridge.cs").read_text())
            self.assertFalse((work / "data/win.json").exists())
            self.assertTrue((work / "AGENTS.md").is_file())
            guide = (work / "AGENTS.md").read_text()
            self.assertIn("verify --cases data/cases.json --render out", guide)
            for command in ("inspect", "trace", "snapshot", "diff"):
                self.assertNotIn("dotnet run -- " + command, guide)
            self.assertNotIn("data/win.json", guide)
            reporting = (work / "REPORTING.md").read_text()
            for removed in ("data/win.json", "data/checks.json", "data/hit.json"):
                self.assertNotIn(removed, reporting)
            self.assertTrue((work / "data/fonts.json").is_file())


class Calibration(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        assets = Assets()
        cls.assets = assets.__enter__()
        cls.addClassCleanup(assets.__exit__, None, None, None)

    def calibrate(self, task):
        from make_games import compile_game, mutation, play, reference, rules
        for engine in ("engine", "godot"):
            with tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                seed = root / "seed"
                work = prepare(Session(180), root, task, engine)
                expected = sorted((HERE / "make" / (engine + ".txt")).read_text().splitlines())
                self.assertEqual(expected, sorted(str(p.relative_to(seed)) for p in seed.rglob("*") if p.is_file()))
                self.assertEqual(sorted(p.name for p in seed.glob("*.cs" if engine == "engine" else "*.gd")),
                                 ["Bridge.cs", "Game.cs", "Program.Windows.cs", "Program.cs"] if engine == "engine" else ["Bridge.gd", "Game.gd"])
                judge = Judge(self.assets, engine)
                checks = rules(task)
                from make_games import suite
                faults = suite(task).faults(engine)
                for label in ["blank", "primary", "alternate", *faults]:
                    with self.subTest(task=task, engine=engine, answer=label):
                        folder = submission(work, root / label)
                        if label in faults:
                            files = mutation(task, engine, label)
                        elif label == "blank":
                            files = {}
                        else:
                            files = reference(task, engine, label)
                        for name, data in files.items():
                            (folder / name).write_text(data)
                        command = compile_game(judge, seed, folder, engine)
                        wanted = list(checks) if label == "blank" else [label.split("-")[0]] if label in faults else []
                        # At speed 120 the A1 mutant also misses the new half-second A2 target by 14.
                        if task == "make-arena" and label == "A1":
                            wanted = ["A1", "A2"]
                        repeat = 1 if wanted else 10
                        for _ in range(repeat):
                            failed, counts = play(judge, seed, folder, task, engine, command, 10)
                            self.assertEqual(failed, wanted)
                            self.assertEqual(counts["passed"], len(checks)-len(wanted))
                        shutil.rmtree(folder)
                        print(task, engine, label, repeat, "ok", flush=True)

    def test_field_names(self):
        from grade import InvalidAnswer
        from make_games import SOURCE, assess, reference
        for engine in ("engine", "godot"):
            with tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                task = "make-arena"
                work = prepare(Session(180), root, task, engine)
                name = SOURCE[engine]
                source = reference(task, engine)[name]
                for duplicate in (False, True):
                    with self.subTest(engine=engine, duplicate=duplicate):
                        copy = submission(work, root / str(duplicate))
                        if engine == "engine":
                            code = source.replace("x=p.X, y=p.Y, hp, wave", "X=p.X, Y=p.Y, Hp=hp, Wave=wave")
                            code = code.replace("enemies=enemies.Select", "Enemies=enemies.Select")
                            # System.Text.Json rejects constructor parameters differing only by case.
                            # A dictionary puts both keys on the wire so the judge must detect them.
                            enemy = "new { kind=e.Kind, x=e.At.X, y=e.At.Y, hp=e.Hp }"
                            self.assertIn(enemy, code)
                            if duplicate:
                                code = code.replace(enemy, 'new Dictionary<string,object> { ["kind"]=e.Kind, '
                                                    '["x"]=e.At.X, ["y"]=e.At.Y, ["Hp"]=e.Hp, ["hp"]=e.Hp }')
                            else:
                                code = code.replace("hp=e.Hp", "Hp=e.Hp")
                        else:
                            code = source.replace('"x":p.x, "y":p.y, "hp":hp', '"X":p.x, "Y":p.y, "Hp":hp')
                            code = code.replace('"enemies":actors', '"Enemies":actors')
                            code = code.replace('"hp":e.hp', '"Hp":e.hp,"hp":e.hp' if duplicate else '"Hp":e.hp')
                        (copy / name).write_text(code)
                        args = Judge(self.assets, engine), root / "seed", copy, task, engine, 10
                        if duplicate:
                            with self.assertRaisesRegex(InvalidAnswer, "duplicate-field"):
                                assess(*args)
                        else:
                            self.assertEqual(assess(*args)[0], [])
                        shutil.rmtree(copy)

    def test_engine_commands(self):
        from make_games import compile_game, reference
        judge = Judge(self.assets, "engine")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            work = prepare(Session(180), root, "make-arena", "engine")
            for task in ("blank", "make-arena", "make-idle", "make-loft"):
                with self.subTest(task=task):
                    folder = submission(work, root / task)
                    if task != "blank":
                        for name, source in reference(task, "engine").items():
                            (folder / name).write_text(source)
                    cmd = compile_game(judge, root / "seed", folder, "engine")[:-1]

                    def cli(*args):
                        return judge.call(folder, *cmd, *args, limit=30).stdout

                    if task == "blank":
                        self.assertIn("play", cli("--help"))
                        cli("verify", "--cases", "data/cases.json")
                        cli("report", "--out", "issue.md")
                        self.assertTrue((folder / "issue.md").stat().st_size)
                    result = json.loads(cli("run", "--ticks", "30"))
                    self.assertEqual((result["tick"], result["tickRate"]), (30, 30))
                    state = result["state"]
                    if task == "blank":
                        self.assertEqual(state, {})
                    if task == "make-arena":
                        self.assertNotEqual(state["enemies"][0]["x"], 160)
                        self.assertEqual(state["shots"], 1)
                    if task == "make-idle":
                        self.assertEqual(state["coins"], 1)
                    if task == "make-loft":
                        self.assertAlmostEqual(state["ferry"], 8, places=3)
                    cli("render", "--ticks", "3", "--out", "frame.png")
                    image = (folder / "frame.png").read_bytes()
                    self.assertTrue(image.startswith(b"\x89PNG"))
                    if task == "blank":
                        blank = image
                    else:
                        self.assertNotEqual(image, blank)
                    shutil.rmtree(folder)

    def test_idle(self):
        self.calibrate("make-idle")

    def test_arena(self):
        self.calibrate("make-arena")

    def test_loft(self):
        self.calibrate("make-loft")

    def test_failures(self):
        from make_games import SOURCE
        import measure
        for engine in ("engine", "godot"):
            cs = engine == "engine"
            for defect in ("loop", "build", "exception", "bridge", "good"):
                with self.subTest(engine=engine, defect=defect):
                    job = dict(task="make-idle", engine=engine)
                    from make_games import simulate

                    def damaged(assets, work, task, language, answer, metrics, timeout):
                        self.assertEqual(timeout, 3600)
                        result = simulate(assets, work, task, language, answer, metrics, timeout)
                        source = work / SOURCE[language]
                        if defect == "bridge":
                            bridge = work / ("Bridge.cs" if cs else "Bridge.gd")
                            bridge.write_text(bridge.read_text() + "\\n")
                        elif defect == "build":
                            source.write_text("this cannot compile")
                        elif defect != "good":
                            before = "reward = 0;" if cs else "    reward = 0"
                            after = (("while (true) { }" if cs else "    while true: pass") if defect == "loop"
                                     else ("throw new Exception();" if cs else "    assert(false)"))
                            self.assertIn(before, source.read_text())
                            source.write_text(source.read_text().replace(before, after, 1))
                        return result

                    with patch("make_games.simulate", damaged), patch("measure.invoke", side_effect=AssertionError):
                        row = measure.evaluate(self.assets, job, plan("make-trial"), fake="correct")
                    self.assertTrue(row["command_completed"])
                    self.assertEqual(row["reason"], "passed" if defect == "good" else "incorrect", row)
                    if defect == "loop":
                        self.assertEqual(row["failed"], ["grading-limit"])

    def test_mock(self):
        from manuals import SOLUTION, prepare as documents
        from measure import batch, evaluate
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            documents(self.assets, Session(540), folder)
            manifest = json.loads((folder / "documents.json").read_text())
            for engine in ("engine", "godot"):
                index = manifest[engine]
                self.assertEqual(index["count"], len(index["files"]))
                self.assertGreater(index["bytes"], 0)
                self.assertEqual(len(index["sha256"]), 64)
            self.assertIn("manual/classes/class_node.rst", manifest["godot"]["files"])
            self.assertIn("Node.xml", manifest["godot"]["files"])
            docs = self.assets.root / "engine"
            for page in ("collision-2d", "collision-3d", "ui", "saves", "pathfinding", "drive", "START"):
                self.assertTrue((docs / (page + ".md")).is_file())
            for path in docs.rglob("*"):
                self.assertTrue(path.is_file())
                self.assertNotRegex(path.read_text(), SOLUTION)
            p = dict(plan("make-trial"), model="fixture", reasoning="medium")
            for answer in ("start", "correct"):
                def fake(job, *, evidence):
                    return evaluate(self.assets, job, p, fake=answer, evidence=evidence)

                with patch("measure.invoke", side_effect=AssertionError), patch("measure.simulator", side_effect=AssertionError):
                    state = batch(p, folder / answer, fake, mode="fake:" + answer, capture=True)
                self.assertEqual((state["stop"], len(state["attempts"])), ("complete", 6))
                for row in state["attempts"]:
                    self.assertTrue(row["command_completed"])
                    self.assertEqual(row["items_passed"], row["items_total"] if answer == "correct" else 0)
                    self.assertEqual(row["reason"], "passed" if answer == "correct" else "incorrect", row)
                counts = json.loads((folder / answer / "completion.json").read_text())
                self.assertEqual(counts["전체"]["wrong_rate"], float(answer == "start"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
