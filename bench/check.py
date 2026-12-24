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


class Pilot(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.out = Path(temp.name) / "runs.jsonl"

    def run_one(self, task, engine, *args):
        old = self.out.read_bytes() if self.out.exists() else b""
        proc = subprocess.run([sys.executable, str(HERE / "run.py"), task, engine,
                               "--results", str(self.out), *args], capture_output=True, text=True)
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
        self.assertIsNone(row["tokens"])
        self.assertTrue(row["command"])
        self.assertIn("commands", row)
        self.assertIn("interventions", row)
        return row

    def test_shared(self):
        from fixtures import godot
        from processes import Session
        godot(Session(120), self.out.parent)
        archive = os.environ.get("GODOT_ZIP", str(self.out.parent / "godot.zip"))
        with patch.dict(os.environ, GODOT_ZIP=archive):
            self.matrix([(t, e) for t in SHARED for e in ("engine", "godot")])
            row = self.run_one("shared-bug", "godot", "--", sys.executable, "-c", """
from pathlib import Path
import subprocess, sys
assert 'Runner' in sys.stdin.read()
assert {p.name for p in Path.cwd().iterdir()} == {'Runner.gd', 'Runner.tscn', 'project.godot'}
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
                answers = ("start", "near", "wrong", "alternate", "correct", "correct", "correct")
                for i, answer in enumerate(answers, 1):
                    row = self.run_one(task, engine, "--answer", answer)
                    seconds += row["seconds"]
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
                print("total", task, engine, round(seconds, 3), flush=True)

    def test_do_not_trust_submitted_checks(self):
        for task in ("shared-bug", "engine-regression"):
            with self.subTest(task=task):
                row = self.run_one(task, "engine", "--answer", "tamper")
                self.assertEqual(row["reason"], "incorrect")
                self.assertEqual(set(row["failed"]), EXPECTED[task]["start"])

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


if __name__ == "__main__":
    unittest.main(verbosity=2)
