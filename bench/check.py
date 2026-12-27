"""End-to-end calibration. No model, network service or human answers."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
SHARED = ("shared-feature", "shared-bug")
# Exact failure sets. A compiler error is never evidence that the oracle works.
FEATURE = {"pad", "hold-pad", "return-pad", "backtrack", "finish"}
BUG = {"hold-cell", "return-cell"}
FRACTION = {"slow", "fast"}
EXPECTED = {
    "shared-feature": {"start": FEATURE, "near": {"return-pad", "backtrack"}, "wrong": FEATURE},
    "shared-bug": {"start": BUG, "near": {"return-cell"},
                   "wrong": BUG | FEATURE | {"battery"}},
    "engine-save": {"start": {"distance", "restore", "continue"},
                    "near": {"restore", "continue"}, "wrong": {"distance", "restore", "continue"}},
    "engine-regression": {"start": FRACTION, "near": {"regression-test"}, "wrong": {"slow"}},
}


class Calibration(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cache = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cache.cleanup)
        cls.cache = Path(cache.name)

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.out = Path(temp.name) / "runs.jsonl"

    def run_one(self, task, engine, *args):
        from fixtures import LIBRARY, build_tool, godot
        from processes import Session
        env = os.environ.copy()
        if engine == "engine" and task not in LIBRARY and "PILOT_ENGINE_TOOL" not in env:
            if not hasattr(self.__class__, "tool"):
                self.__class__.tool = build_tool(Session(300), self.cache)
            env["PILOT_ENGINE_TOOL"] = str(self.tool)
        if engine == "godot" and "GODOT_ZIP" not in env:
            godot(Session(120), self.cache)
            env["GODOT_ZIP"] = str(self.cache / "godot.zip")
        old = self.out.read_bytes() if self.out.exists() else b""
        proc = subprocess.run([sys.executable, str(HERE / "run.py"), task, engine,
                               "--results", str(self.out), *args], capture_output=True, text=True, env=env)
        for line in proc.stderr.splitlines():
            if line.startswith(("Engine test failure:", "Engine test retry:")):
                print(line, file=sys.stderr, flush=True)
        self.assertTrue(self.out.exists(), proc.stderr[-500:])
        data = self.out.read_bytes()
        self.assertTrue(data.startswith(old))
        self.assertEqual(data[len(old):].count(b"\n"), 1)
        row = json.loads(data[len(old):])
        self.assertEqual(row, json.loads(proc.stdout))
        self.assertEqual(proc.returncode, 0 if row["success"] else 1)
        self.assertEqual((row["task"], row["engine"]), (task, engine))
        self.assertTrue(row["revision"])
        self.assertGreater(row["seconds"], 0)
        measured = [row[f"{stage}_seconds"] for stage in ("setup", "command", "grading")]
        self.assertGreaterEqual(row["seconds"] + 0.001, sum(x for x in measured if x is not None))
        self.assertGreater(measured[0], 0)
        if row["exit_code"] == 0:
            self.assertGreater(measured[1], 0)
            self.assertGreater(measured[2], 0)
        if "--metrics" not in args:
            self.assertIsNone(row["tokens"])
        self.assertTrue(row["command"])
        self.assertIn("commands", row)
        self.assertIn("interventions", row)
        return row


class Pilot(Calibration):
    def test_shared(self):
        self.matrix([(t, e) for t in SHARED for e in ("engine", "godot")])
        row = self.run_one("shared-bug", "godot", "--", sys.executable, "-c", """
from pathlib import Path
import subprocess, sys
assert 'Runner' in sys.stdin.read()
assert {p.name for p in Path.cwd().iterdir()} == {'Runner.gd', 'Runner.tscn', 'project.godot'}
assert '_physics_process' in Path('Runner.gd').read_text()
assert 'func step(' not in Path('Runner.gd').read_text()
assert '[input]' in Path('project.godot').read_text()
assert Path('Runner.tscn').read_text().count('[node ') >= 6
assert subprocess.check_output(['godot', '--version'], text=True).strip() == '4.8.stable.official.6b1d9928d'
""")
        self.assertEqual(set(row["failed"]), BUG)

    def test_save(self):
        self.matrix([("engine-save", "engine")])

    def test_regression(self):
        self.matrix([("engine-regression", "engine")])

    def matrix(self, cases):
        observations = {}
        for task, engine in cases:
            with self.subTest(task=task, engine=engine):
                seconds = 0
                timings = [0.0, 0.0, 0.0]
                answers = ("start", "near", "wrong", "alternate", "correct", "correct", "correct")
                for i, answer in enumerate(answers, 1):
                    row = self.run_one(task, engine, "--answer", answer)
                    seconds += row["seconds"]
                    for ix, stage in enumerate(("setup", "command", "grading")):
                        timings[ix] += row[f"{stage}_seconds"]
                    self.assertEqual(row["attempt"], i)
                    errors = EXPECTED[task].get(answer, set())
                    self.assertEqual(set(row["failed"]), errors, row)
                    self.assertEqual(row["reason"], "incorrect" if errors else "passed")
                    self.assertEqual(row["success"], not errors)
                    # Timing and attempt number are deliberately not part of reproducibility.
                    key = task, answer
                    result = row["failed"], row["observation"]
                    self.assertTrue(row["observation"])
                    self.assertEqual(observations.setdefault(key, result), result)
                    print(task, engine, answer, row["reason"], row["failed"], row["seconds"], flush=True)
                print("total", task, engine, round(seconds, 3),
                      "setup/command/grading", [round(t, 3) for t in timings], flush=True)

    def test_do_not_trust_submitted_checks(self):
        for task in ("shared-bug", "engine-regression"):
            with self.subTest(task=task):
                row = self.run_one(task, "engine", "--answer", "tamper")
                self.assertEqual(row["reason"], "incorrect")
                self.assertEqual(set(row["failed"]), EXPECTED[task]["start"])
        # An invalid project must not silently fall back to the starter project.
        row = self.run_one("shared-bug", "engine", "--", sys.executable, "-c",
                           """from pathlib import Path
Path("Game.csproj").write_text("<Project />")
Path("Observe.cs").write_text('Console.WriteLine("passed");')
""")
        self.assertEqual((row["reason"], row["failed"]), ("incorrect", ["build"]))

    def test_command_failure_and_timeout(self):
        def external(code, limit):
            return self.run_one("engine-regression", "engine", "--timeout", str(limit),
                                "--", sys.executable, "-c", code)
        failed = external("""
from pathlib import Path
import sys
assert sys.stdin.read().strip()
Path("partial").write_text("unfinished")
sys.exit(7)
""", 10)
        self.assertEqual(failed["reason"], "command_failed")
        self.assertEqual(failed["exit_code"], 7)
        self.assertIsNone(failed["commands"])
        self.assertIsNone(failed["interventions"])
        pid_file = self.out.parent / "pids"
        timed = external(f"""
import os, subprocess, sys, time
from pathlib import Path
child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"], start_new_session=True)
Path({str(pid_file)!r}).write_text(f'{{os.getpid()}} {{child.pid}}')
time.sleep(60)
""", 4)
        self.assertEqual(timed["reason"], "timeout")
        self.assertFalse(timed["success"])
        for pid in pid_file.read_text().split():
            self.assertFalse(Path("/proc", pid).exists(), pid)
        self.assertEqual(timed["attempt"], 2)

    def test_grader_fault(self):
        import run
        with patch.object(run, "grade", side_effect=RuntimeError("broken oracle")):
            result = run.attempt("shared-feature", "engine", self.out, answer="start")
        self.assertEqual(result["reason"], "grader_error")
        self.assertFalse(result["success"])
        self.assertEqual(json.loads(self.out.read_text()), result)

    def test_bad_godot_archive(self):
        bad = self.out.parent / "damaged.zip"
        bad.write_bytes(b"wrong")
        with patch.dict(os.environ, GODOT_ZIP=str(bad)):
            row = self.run_one("shared-feature", "godot", "--answer", "correct")
        self.assertEqual(row["reason"], "grader_error")
        self.assertEqual(row["failed"], ["setup", "ValueError"])
        self.assertIsNone(row["exit_code"])

    def test_generated_games(self):
        for task in (*SHARED, "engine-save"):
            with self.subTest(task=task):
                row = self.run_one(task, "engine", "--", sys.executable, "-c", """
from pathlib import Path
import shlex, subprocess
assert Path('lib/Engine.Cli.dll').is_file()
assert Path('lib/windows/Engine.Windows.dll').is_file()
guide = Path('AGENTS.md').read_text().splitlines()
for op in ('validate','run','inspect','trace','diff','verify'):
    command = next(line.strip() for line in guide if line.strip().startswith('dotnet run -- ' + op + ' '))
    subprocess.run(shlex.split(command), check=True)
""")
                self.assertEqual(row["exit_code"], 0, row)
                self.assertEqual(set(row["failed"]), EXPECTED[task]["start"])

    def test_project_files(self):
        for engine, answer in (("godot", "named"), ("godot", "resource"), ("engine", "embedded")):
            with self.subTest(answer=answer):
                row = self.run_one("shared-feature", engine, "--answer", answer)
                self.assertTrue(row["success"], row)

    def test_bad_submissions(self):
        for engine in ("engine", "godot"):
            for answer in ("loop", "syntax"):
                with self.subTest(engine=engine, answer=answer):
                    row = self.run_one("shared-feature", engine, "--answer", answer,
                                       "--play-limit", "4")
                    self.assertEqual(row["reason"], "incorrect", row)
                    if answer == "loop":
                        self.assertEqual(row["failed"], ["play-limit"])
                    else:
                        self.assertIn(row["failed"], (["build"], ["script"]))
                    self.assertLess(row["grading_seconds"], 180)

    def test_testhost(self):
        for name, failure in (("crash", "testhost"), ("duplicate", "duplicate-test")):
            with self.subTest(name=name):
                result = self.run_one("engine-regression", "engine", "--answer", name)
                self.assertEqual(result["reason"], "incorrect", result)
                self.assertEqual(result["failed"], [failure], result)

    def test_command_has_its_own_budget(self):
        row = self.run_one("shared-feature", "engine", "--timeout", "1",
                           "--", sys.executable, "-c", "import time; time.sleep(0.3)")
        self.assertEqual(row["reason"], "incorrect", row)
        self.assertEqual(set(row["failed"]), FEATURE)
        self.assertGreater(row["setup_seconds"] + row["grading_seconds"], 1)
        self.assertGreaterEqual(row["command_seconds"], 0.3)
        self.assertLess(row["command_seconds"], 1)


if __name__ == "__main__":
    unittest.main(verbosity=2)
