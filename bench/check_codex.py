"""Official CLI integration checks with disposable credentials and a loopback-only service."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from fixtures import HERE


class Native(unittest.TestCase):
    def test_bundled_sandbox(self):
        self.assertTrue((TOOL.parent / "codex-resources/bwrap").is_file())

    def test_preflight(self):
        check = subprocess.run([sys.executable, HERE / "measure.py", "--codex", TOOL, "--preflight"],
                               capture_output=True, text=True, timeout=840)
        self.assertEqual(check.returncode, 0, check.stderr[-400:])
        for case in ("game", "repository", "godot", "render"):
            self.assertIn("preflight " + case + " ok", check.stdout)

    def test_temporary_files(self):
        from codex_adapter import sandbox
        from isolation import Assets, isolated
        with Assets() as assets, tempfile.TemporaryDirectory() as folder, \
                tempfile.TemporaryDirectory(dir="/dev/shm") as private:
            home = Path(private)
            (home / "auth.json").write_text("{}")
            for engine in ("engine", "godot"):
                with self.subTest(engine=engine):
                    probe = sandbox(["sh", "-ec", """
                        file=$(mktemp)
                        directory=$(mktemp -d)
                        test -f "$file" && test -d "$directory"
                        echo sample > "$file"
                        mv "$file" "$directory/probe"
                        test "$(cat "$directory/probe")" = sample
                    """])
                    result = isolated(assets, Path(folder), engine, probe, auth=home, tool=TOOL)
                    self.assertEqual(result.returncode, 0)

    def test_local_service(self):
        from evidence import Evidence
        from isolation import Assets
        from mock_service import exercise
        with Assets() as assets, tempfile.TemporaryDirectory() as folder:
            row = exercise(assets, TOOL, evidence=Evidence(Path(folder), 1))
            record = json.loads((Path(folder) / "attempt-0001.json").read_bytes())
        self.assertIn("-original", record["diff"])
        self.assertIn("+modified", record["diff"])
        self.assertEqual(record["last_answer"], "done")
        self.assertEqual(len(record["commands"]), 1)
        command = record["commands"][0]
        self.assertTrue(command["command"])
        self.assertEqual(command["exit_code"], 0)
        self.assertEqual(command["output_tail"].strip(), "command-ok")
        self.assertEqual(row["reason"], "completed")
        self.assertEqual(row["commands"], 1)
        self.assertEqual(row["tokens"], {"input": 40, "cache": 4, "output": 6})


if __name__ == "__main__":
    TOOL = Path(sys.argv.pop(1)).resolve(strict=True)
    unittest.main(verbosity=2)
