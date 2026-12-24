"""Official CLI integration checks with disposable credentials and a loopback-only service."""
from pathlib import Path
import subprocess
import sys
import unittest

from fixtures import HERE


class Native(unittest.TestCase):
    def test_bundled_sandbox(self):
        self.assertTrue((TOOL.parent / "codex-resources/bwrap").is_file())

    def test_preflight(self):
        check = subprocess.run([sys.executable, HERE / "measure.py", "--codex", TOOL, "--preflight"],
                               capture_output=True, text=True, timeout=840)
        self.assertEqual(check.returncode, 0, check.stderr[-400:])
        for case in ("game", "repository", "godot"):
            self.assertIn("preflight " + case + " ok", check.stdout)

    def test_local_service(self):
        from isolation import Assets
        from mock_service import exercise
        with Assets() as assets:
            row = exercise(assets, TOOL)
        self.assertEqual(row["reason"], "completed")
        self.assertEqual(row["commands"], 1)
        self.assertEqual(row["tokens"], {"input": 40, "cache": 4, "output": 6})


if __name__ == "__main__":
    TOOL = Path(sys.argv.pop(1)).resolve(strict=True)
    unittest.main(verbosity=2)
