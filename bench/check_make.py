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
        from fixtures import MAKE
        for name, count in (("make-trial", 6), ("m4-full", 102)):
            p = plan(name)
            self.assertEqual((p["model"], p["reasoning"]), ("", ""))
            jobs = schedule(p, preview=True)
            self.assertEqual(count, len({j["id"] for j in jobs}))
            self.assertEqual(jobs, schedule(p, preview=True))
            self.assertEqual(len(p["tasks"]), 3 if count == 6 else 23)
            self.assertGreaterEqual(p["max_attempts"], count)
            for job in jobs:
                self.assertEqual(job["timeout"], 3600 if job["task"] in MAKE else 1800)
            for bad in (None, {"other": 1}, {"make-loft": True}, {"make-idle": 0}):
                with self.assertRaises(ValueError):
                    schedule(dict(p, timeouts=bad), preview=True)
        self.assertEqual(len(TASKS), 20)
        self.assertEqual(plan("full")["tasks"], {t: p["tasks"][t] for t in TASKS})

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
                                 ["Bridge.cs", "Game.cs"] if engine == "engine" else ["Bridge.gd", "Game.gd"])
                judge = Judge(self.assets, engine)
                checks = rules(task)
                for label in ["blank", "primary", "alternate", *checks]:
                    with self.subTest(task=task, engine=engine, answer=label):
                        folder = submission(work, root / label)
                        if label in checks:
                            files = mutation(task, engine, label)
                        elif label == "blank":
                            files = {}
                        else:
                            files = reference(task, engine, label)
                        for name, data in files.items():
                            (folder / name).write_text(data)
                        command = compile_game(judge, seed, folder, engine)
                        wanted = list(checks) if label == "blank" else [label] if label in checks else []
                        repeat = 1 if wanted else 10
                        for _ in range(repeat):
                            failed, counts = play(judge, seed, folder, task, engine, command, 10)
                            self.assertEqual(failed, wanted)
                            self.assertEqual(counts["passed"], len(checks)-len(wanted))
                        shutil.rmtree(folder)
                        print(task, engine, label, repeat, "ok", flush=True)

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
