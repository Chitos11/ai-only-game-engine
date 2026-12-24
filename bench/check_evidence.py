"""Offline, synthetic attempt records. No login or network service is used."""
import json
from pathlib import Path
import secrets
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from check_measure import sample, success
from measure import batch, evaluate


def transcript(command, output, answer):
    item = dict(type="command_execution", id="a", command=command)
    events = [
        dict(type="turn.started"),
        dict(type="item.started", item=item),
        dict(type="item.completed", item=dict(item, exit_code=2, aggregated_output=output)),
        dict(type="item.completed", item=dict(type="agent_message", text="intermediate")),
        dict(type="item.completed", item=dict(type="agent_message", text=answer)),
        dict(type="turn.completed", usage=dict(input_tokens=7, cached_input_tokens=3, output_tokens=1)),
    ]
    return "\n".join(json.dumps(e) for e in events)


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.login = self.root / "login"
        self.login.mkdir(mode=0o700)
        self.out = self.root / "results"
        self.out.mkdir(mode=0o700)
        self.file = self.out / "attempt-0001.json"

    def run_job(self, *, source=None, field=None, wrong=False, capture=True, huge=False):
        from evidence import Evidence
        first, rotated = secrets.token_hex(24), secrets.token_hex(24)
        auth = self.login / "auth.json"
        auth.write_text(json.dumps({"tokens": [None, {"one": first}]}))
        auth.chmod(0o600)
        job = dict(task="shared-sight", engine="engine")
        calls = []

        def prepare(session, folder, task, engine):
            for name in ("seed", "work"):
                parent = folder / name
                parent.mkdir()
                (parent / "before.txt").write_text("initial\n")
                (parent / "gone.cs").write_text("old\n")
            return folder / "work"

        def fake(assets, work, engine, argv, **kwargs):
            calls.append(True)
            relay = kwargs["gateway"].with_suffix(".key").read_text()
            (kwargs["auth"] / "auth.json").write_text(json.dumps({"new": rotated}))
            fields = dict(diff="change", command="dotnet test", output="output", last_answer="complete")
            if field:
                value = {"login": first, "rotated": rotated, "relay": relay}[source]
                fields[field] += value
            if huge:
                fields["diff"] += "한" * 800000
                fields["command"] += "가" * 5000
                fields["output"] += "\n출력" * 5000
                fields["last_answer"] += "답" * 800000
            (work / "before.txt").write_text(fields["diff"] + "\n")
            (work / "gone.cs").unlink()
            (work / "added.cs").write_text("new\n")
            (work / "image").write_bytes(b"\xff\0binary")
            for folder in (".git", "bin", "obj", ".godot", "TestResults"):
                (work / folder).mkdir()
                (work / folder / "generated.txt").write_text("ignore-build")
            raw = transcript(fields["command"], fields["output"] + "TAIL", fields["last_answer"])
            return subprocess.CompletedProcess([], 0, stdout=raw)

        result = (["failure"] if wrong else [], None)
        with patch("measure.prepare", prepare), patch("codex_adapter.isolated", fake), \
                patch("measure.grade", return_value=result):
            row = evaluate(None, job, sample(), tool=self.root / "offline", login=self.login,
                           evidence=Evidence(self.out, 1) if capture else None)
        self.assertEqual(len(calls), 1)
        self.assertEqual(row["reason"], "incorrect" if wrong else "passed")
        self.assertEqual(row["tokens"], {"input": 7, "cache": 3, "output": 1})
        return row

    def test_saved_records_do_not_change_verdict(self):
        for wrong in (False, True):
            control = self.run_job(wrong=wrong, capture=False)
            row = self.run_job(wrong=wrong)
            for key in ("success", "reason", "failed", "commands", "tokens"):
                self.assertEqual(row[key], control[key])
            self.assertEqual(row["evidence"], "saved")
            self.assertEqual(self.file.stat().st_mode & 0o777, 0o600)
            data = json.loads(self.file.read_bytes())
            self.assertFalse(data["truncated"])
            self.assertEqual(data["last_answer"], "complete")
            self.assertEqual(len(data["commands"]), 1)
            item = data["commands"][0]
            self.assertEqual((item["command"], item["exit_code"], item["output_tail"]),
                             ("dotnet test", 2, "outputTAIL"))
            for text in ("-initial", "+change", "gone.cs", "-old", "added.cs", "+new"):
                self.assertIn(text, data["diff"])
            for text in ("ignore-build", "image", "binary"):
                self.assertNotIn(text, data["diff"])
            self.file.unlink()

    def test_withhold_entire_attempt(self):
        for field in ("diff", "command", "output", "last_answer"):
            for source in ("login", "rotated", "relay"):
                with self.subTest(field=field, source=source):
                    row = self.run_job(source=source, field=field)
                    self.assertEqual(row["evidence"], "withheld")
                    self.assertFalse(any(self.out.iterdir()))

    def test_check_before_truncating(self):
        row = self.run_job(source="login", field="output", huge=True)
        self.assertEqual(row["evidence"], "withheld")
        self.assertFalse(any(self.out.iterdir()))

    def test_escaped_login_and_invalid_login(self):
        from evidence import Evidence
        auth = self.login / "auth.json"
        work, seed = self.root / "work", self.root / "seed"
        work.mkdir()
        seed.mkdir()
        value = secrets.token_hex(12) + '"\n한'
        duplicate = '{"field":' + json.dumps(value) + ',"field":"other"}'
        for raw in (duplicate, "{"):
            with self.subTest(valid=raw == duplicate):
                out = self.out / ("valid" if raw == duplicate else "invalid")
                out.mkdir(mode=0o700)
                auth.write_text(raw)
                evidence = Evidence(out, 1)
                evidence.protect(auth)
                evidence.output = transcript("check", "ok", "done")
                (work / "changed.json").write_text(json.dumps({"copy": value}))
                self.assertEqual(evidence.save(seed, work), "withheld")
                self.assertFalse(any(out.iterdir()))

    def test_multiple_commands_and_private_destination(self):
        from evidence import Evidence
        auth = self.login / "auth.json"
        auth.write_text(json.dumps({"token": secrets.token_hex(16)}))
        work, seed = self.root / "work", self.root / "seed"
        work.mkdir()
        seed.mkdir()
        (work / "link").symlink_to(auth)
        stream = "\n".join(json.dumps(dict(type="item.completed", item=dict(
            type="command_execution", id=str(i), command="run", exit_code=0,
            aggregated_output="x" * 5000 + "END"))) for i in range(540))
        for mode, expected in ((0o755, "unavailable"), (0o700, "truncated")):
            self.out.chmod(mode)
            evidence = Evidence(self.out, 1)
            evidence.protect(auth)
            evidence.output = stream
            self.assertEqual(evidence.save(seed, work), expected)
        self.assertLessEqual(self.file.stat().st_size, 2097152)
        data = json.loads(self.file.read_bytes())
        self.assertEqual(data["diff"], "")
        self.assertTrue(data["truncated"] and 0 < len(data["commands"]) < 540)
        self.assertTrue(all(c["output_tail"].endswith("END") for c in data["commands"]))

    def test_utf8_limits(self):
        row = self.run_job(huge=True)
        self.assertEqual(row["evidence"], "truncated")
        self.assertLessEqual(self.file.stat().st_size, 2 * 1024 * 1024)
        data = json.loads(self.file.read_bytes())
        self.assertTrue(data["truncated"] and data["last_answer"] and data["diff"])
        item = data["commands"][0]
        self.assertLessEqual(len(json.dumps(item, ensure_ascii=False, separators=(",", ":")).encode()), 4096)
        self.assertTrue(item["truncated"] and item["output_tail"].endswith("TAIL"))
        self.assertTrue(item["command"].startswith("dotnet test"))

    def test_existing_file_is_not_replaced(self):
        self.file.write_text("previous")
        row = self.run_job()
        self.assertEqual(row["evidence"], "unavailable")
        self.assertEqual(self.file.read_text(), "previous")

    def test_stop_and_resume(self):
        plan = sample()
        seen = []

        def run(job, *, evidence):
            seen.append((job["id"], evidence.number))
            return success()

        initial = batch(plan, self.out, run, capture=True, stop_after_first=True)
        self.assertEqual((initial["stop"], len(seen)), ("first_attempt", 1))
        final = batch(plan, self.out, run, capture=True, resume=True)
        self.assertEqual(final["stop"], "complete")
        self.assertEqual(len({key for key, _ in seen}), 8)
        self.assertEqual([i for _, i in seen], list(range(1, 9)))


if __name__ == "__main__":
    unittest.main(verbosity=2)
