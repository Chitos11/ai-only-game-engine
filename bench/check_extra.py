"""M0-2 acceptance tests. Each group runs in a separate Linux CI job."""
import json
import os
import subprocess
import sys
import unittest
from unittest.mock import patch

import check

NEW = ("gate", "sight", "crate", "shield", "save", "stage")
ENGINES = ("engine", "godot")
# A wrong solution must fail a named behavior, never compilation or the harness.
FAILURES = {
    "gate":   ({"closed"}, {"closed"}, {"open", "closed"}),
    "sight":  ({"detect", "memory", "return"}, {"memory", "return"}, {"wall", "return"}),
    "crate":  ({"wall", "edge"}, {"edge"}, {"chain", "wall", "edge"}),
    "shield": ({"pause", "resume"}, {"resume"}, {"active"}),
    "save":   ({"key", "spend", "legacy"}, {"spend"}, {"legacy"}),
    "stage":  ({"transition", "second"}, {"second"}, {"transition", "second"}),
}
GUIDE = """
from pathlib import Path
import shlex, subprocess
guide = Path('AGENTS.md').read_text().splitlines()
assert len(list(Path().glob('*.cs'))) >= 4
for op in ('validate', 'run', 'inspect', 'trace', 'diff', 'verify'):
    cmd = next(s.strip() for s in guide if s.strip().startswith('dotnet run -- ' + op + ' '))
    subprocess.run(shlex.split(cmd), check=True)
"""


class Extra(check.Calibration):
    def calibrate(self, name):
        task = "shared-" + name
        for engine in ENGINES:
            timing = [0, 0, 0]
            stable = []
            for i, answer in enumerate(("start", "near", "wrong", "alternate", "correct", "correct", "correct")):
                with self.subTest(task=task, engine=engine, answer=answer, index=i):
                    folder = self.out.parent / (task + "-" + engine)
                    evidence = ("--keep", str(folder)) if answer == "alternate" else ()
                    row = self.run_one(task, engine, "--answer", answer, *evidence)
                    if answer == "alternate":
                        helper = "Policy.cs" if engine == "engine" else "policy.gd"
                        self.assertTrue(next(folder.iterdir()).joinpath("project", helper).is_file())
                    for j, phase in enumerate(("setup", "command", "grading")):
                        timing[j] += row[phase + "_seconds"]
                    print(task, engine, answer, row["reason"], row["failed"], flush=True)
                    self.assertEqual(row["attempt"], i + 1)
                    self.assertEqual(row["reason"], "incorrect" if i < 3 else "passed", row)
                    self.assertEqual(set(row["failed"]), FAILURES[name][i] if i < 3 else set())
                    self.assertIsNotNone(row["observation"])
                    if i >= 4:
                        stable.append(row["observation"])
            self.assertEqual(len(stable), 3)
            self.assertEqual(len(set(stable)), 1)
            print("TOTAL", task, engine, *[round(t, 3) for t in timing], flush=True)
        row = self.run_one(task, "engine", "--", sys.executable, "-c", GUIDE)
        self.assertEqual(row["exit_code"], 0, row)
        self.assertEqual(set(row["failed"]), FAILURES[name][0])
        self.compare(name)

    def compare(self, name):
        from parity import compare
        result = compare("shared-" + name, self.cache)
        self.assertGreaterEqual(result["random"], 100)
        self.assertGreater(result["fixed_changes"], 0)
        self.assertLessEqual(result["max_error"], 0.001 if name in ("stage", "shield") else 0)
        print("PARITY", name, result, flush=True)

    def test_board(self):
        for name in ("feature", "bug"):
            with self.subTest(name=name):
                self.compare(name)

    def test_tool(self):
        for action in ("remove", "replace"):
            with self.subTest(action=action):
                row = self.run_one("shared-feature", "godot", "--", sys.executable, "-c", """
import shutil, sys
from pathlib import Path
exe = Path(shutil.which('godot'))
if sys.argv[1] == 'remove':
    shutil.rmtree(exe.parent)
else:
    exe.write_bytes(b'broken')
""", action)
                self.assertEqual(row["reason"], "incorrect", row)
                self.assertEqual(set(row["failed"]), check.FEATURE)

    def test_records(self):
        parent = self.out.parent
        keep, metrics = parent / "artifacts", parent / "record.json"
        keep.mkdir()
        (keep / "prior").write_text("untouched")
        data = dict(commands=4, tokens=dict(input=55, output=8, cache=5), interventions=0, model="fixture")
        flags = ["--keep", str(keep), "--metrics", str(metrics), "--pass-env", "FAKE_CREDENTIAL",
                 "--pass-env", "UNSET_42", "--", sys.executable, "-c"]
        with patch.dict(os.environ, FAKE_CREDENTIAL="private-dummy-key", NOT_PASSED="sensitive"):
            result = self.run_one("shared-feature", "engine", *flags, """
import os, sys
from pathlib import Path
assert os.getenv('FAKE_CREDENTIAL') == 'private-dummy-key'
assert 'NOT_PASSED' not in os.environ and 'UNSET_42' not in os.environ
assert 'record.json' not in sys.stdin.read() and not Path('record.json').exists()
print('sample command', os.getenv('FAKE_CREDENTIAL'))
Path('addition.txt').write_text('changed')
Path('obj').mkdir(exist_ok=True)
Path('obj/cache.dat').touch()
Path(sys.argv[1]).write_text(sys.argv[2])
""", str(metrics), json.dumps(data))
            self.assertEqual(result["reason"], "incorrect", result)
            for k, v in data.items():
                self.assertEqual(result[k], v)
            runs = [p for p in keep.iterdir() if p.is_dir()]
            self.assertEqual(len(runs), 1)
            first = runs[0]
            self.assertTrue((first / "project/addition.txt").exists())
            self.assertFalse((first / "project/obj").exists())
            self.assertIn("addition.txt", (first / "changes.diff").read_text())
            self.assertIn("sample command", (first / "command.log").read_text())
            self.assertNotIn("private-dummy-key", (first / "command.log").read_text())
            self.assertTrue((first / "grading.log").stat().st_size)
            stale = self.run_one("shared-feature", "engine", *flags, "pass")
            self.assertIsNone(stale["tokens"])
            self.assertIsNone(stale["model"])
            self.assertNotEqual(result["attempt"], stale["attempt"])
            self.assertEqual(len([p for p in keep.iterdir() if p.is_dir()]), 2)
            self.assertEqual((keep / "prior").read_text(), "untouched")
            self.assertNotIn("private-dummy-key", self.out.read_text())
            self.assertNotIn("sample command", self.out.read_text())
            self.assertNotIn(str(parent), self.out.read_text())

    def test_missing_and_malformed(self):
        f = self.out.parent / "metrics.json"
        for raw in (None, "{}", "{", '{"tokens": {"input": -1}}', '{"commands":true}', '{"model":1}'):
            with self.subTest(raw=raw):
                code = "pass" if raw is None else f"from pathlib import Path;Path({str(f)!r}).write_text({raw!r})"
                row = self.run_one("shared-bug", "engine", "--metrics", str(f), "--", sys.executable, "-c", code)
                self.assertEqual(row["reason"], "incorrect")
                self.assertEqual(bool(row.get("metrics_error")), raw not in (None, "{}"))
                for field in ("tokens", "model", "interventions", "commands"):
                    self.assertIsNone(row[field])

    def test_partial(self):
        keep = self.out.parent / "attempts"
        metrics = self.out.parent / "partial.json"
        row = self.run_one("shared-gate", "engine", "--keep", str(keep), "--metrics", str(metrics),
                           "--", sys.executable, "-c", """
from pathlib import Path
import sys
Path("partial.txt").write_text("unfinished")
Path(sys.argv[1]).write_text('{"tokens":{"output":7}}')
print("before error")
sys.exit(7)
""", str(metrics))
        self.assertEqual(row["reason"], "command_failed")
        self.assertEqual(row["tokens"], {"input": None, "output": 7, "cache": None})
        self.assertIsNone(row["grading_seconds"])
        folder = next(keep.iterdir())
        self.assertEqual((folder / "project/partial.txt").read_text(), "unfinished")
        self.assertIn("before error", (folder / "command.log").read_text())
        self.assertEqual((folder / "grading.log").read_text(), "")

    def test_invalid_flags(self):
        for argv in (["--pass-env", "bad=name"], ["--keep", str(self.out.parent / "file")]):
            (self.out.parent / "file").write_text("prior")
            cmd = [sys.executable, str(check.HERE / "run.py"), "shared-bug", "engine",
                   "--results", str(self.out), "--answer", "correct", *argv]
            self.assertEqual(subprocess.run(cmd, capture_output=True).returncode, 2)
            self.assertEqual((self.out.parent / "file").read_text(), "prior")


for task in NEW:
    setattr(Extra, "test_" + task, lambda self, name=task: self.calibrate(name))


if __name__ == "__main__":
    unittest.main(verbosity=2)
