"""Engine-only calibration. Each test runs as a distinct Linux job."""
import sys
import unittest

from check import Calibration

# Exact failure sets for the untouched game and the two scripted mistakes.
GAMES = {
    "platform": ({"carry", "landing", "wall"}, {"wall"}, {"carry"}),
    "loot": ({"cosmetics"}, {"cosmetics"}, {"sequence"}),
    "dash": ({"dash"}, {"held"}, {"speed"}),
    "trace": ({"night", "exchange"}, {"exchange"}, {"night"}),
    "rooms": ({"inventory", "restore"}, {"restore"}, {"inventory"}),
    "gate3d": ({"reverse", "fast"}, {"fast"}, {"forward"}),
    "links": ({"missing", "self", "type"}, {"type"}, {"location"}),
}
LIBRARY = {
    "order": ({"first", "middle"}, {"regression-test"}, {"middle"}),
    "memo": ({"roundtrip", "schema"}, {"roundtrip"}, {"invalid"}),
    "longdiff": ({"equal", "changed"}, {"changed"}, {"equal"}),
}
GUIDE = """
from pathlib import Path
import shlex, subprocess
assert Path('lib/Engine.Cli.dll').is_file()
assert Path('data/level.json').is_file()
guide = Path('AGENTS.md').read_text().splitlines()
for op in ('describe', 'validate', 'run', 'inspect', 'snapshot', 'trace', 'diff', 'verify'):
    command = next(s.strip() for s in guide if s.strip().startswith('dotnet run -- ' + op)
                   and s.strip().split()[3] == op)
    subprocess.run(shlex.split(command), check=True)
subprocess.run(['dotnet','run','-p:EngineHeadless=true','--','--help'], check=True)
subprocess.run(['dotnet','run','--','report','--out','issue.md'], check=True)
assert Path('issue.md').stat().st_size > 0
subprocess.run(['dotnet','publish','-c','Release','-o','../game-build'], check=True)
"""


class Engine(Calibration):
    def test_names(self):
        for engine in ("engine", "godot"):
            with self.subTest(engine=engine):
                row = self.run_one("shared-gate", engine, "--", sys.executable, "-c", """
from pathlib import Path
if Path('Dock.cs').exists():
    Path('Observe.cs').write_text('internal static class PilotObserve { public static bool Closed(int t) => Gate.Closed(t); }')
    Path('PilotObserve1.cs').write_text('internal static class Gate { public static bool Closed(int t) => t%4 is 0 or 3; }')
    file = Path('Dock.cs')
    file.write_text(file.read_text().replace('if (!Clear(x, y))',
        'if (x == 5 && y == 1 && PilotObserve.Closed(Round.Turn)) return; if (!Clear(x, y))'))
else:
    Path('Board.gd').write_text('extends RefCounted\\nstatic func closed(t):\\n    return t % 4 in [0, 3]\\n')
    file = Path('Dock.gd')
    file.write_text(file.read_text().replace('if not clear_cell(target):',
        'if target == Vector2(5, 1) and preload("res://Board.gd").closed(turn):\\n        return\\n    if not clear_cell(target):'))
""")
                self.assertTrue(row["success"], row)

    def calibrate(self, name, errors):
        task = "engine-" + name
        total = [0, 0, 0]
        correct = []
        for i, answer in enumerate(("start", "near", "wrong", "alternate", "correct", "correct", "correct")):
            with self.subTest(task=task, answer=answer, index=i):
                row = self.run_one(task, "engine", "--answer", answer)
                print(task, answer, row["reason"], row["failed"], row["seconds"], flush=True)
                for j, phase in enumerate(("setup", "command", "grading")):
                    total[j] += row[phase + "_seconds"] or 0
                self.assertEqual(row["attempt"], i + 1)
                self.assertEqual(row["reason"], "incorrect" if i < 3 else "passed", row)
                self.assertEqual(set(row["failed"]), errors[i] if i < 3 else set(), row)
                self.assertIsNotNone(row["observation"])
                if name == "longdiff":
                    for case in ("equal", "changed"):
                        ratios = row["allocation_ratios"][case]
                        self.assertGreaterEqual(len(ratios), 10)
                        if case in row["failed"]:
                            self.assertGreater(min(ratios), 6)
                        else:
                            self.assertLess(max(ratios), 5)
                        print("RATIO", answer, case, len(ratios), min(ratios),
                              sorted(ratios)[len(ratios)//2], max(ratios), flush=True)
                if i >= 4:
                    correct.append(row["observation"])
        self.assertEqual(len(correct), 3)
        self.assertEqual(len(set(correct)), 1)
        print("TOTAL", task, "engine", *[round(t, 3) for t in total], flush=True)
        if name in GAMES:
            row = self.run_one(task, "engine", "--", sys.executable, "-c", GUIDE)
            self.assertEqual(row["exit_code"], 0, row)
            self.assertEqual(set(row["failed"]), errors[0], row)


for name, failures in {**GAMES, **LIBRARY}.items():
    setattr(Engine, "test_" + name, lambda self, n=name, f=failures: self.calibrate(n, f))


if __name__ == "__main__":
    unittest.main(verbosity=2)
