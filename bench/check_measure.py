"""M0-3a contracts. Only generated data and fake tool responses, including in CI."""
import copy
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

import check
import check_extra
import check_engine
from fixtures import HERE, LIBRARY, ROOT, TASKS

SECRET = "fake-account-DO-NOT-COPY"


def sample():
    plan = json.loads((HERE / "trial.json").read_text())
    plan.update(model="example", reasoning="medium")
    return plan


def success(reason="passed", count=3):
    return dict(reason=reason, success=reason == "passed", commands=1, command_seconds=2,
                tokens={"input": count, "output": 1, "cache": 1} if count is not None else None)


def pair(task, repeat, engine=5, godot=10):
    return [dict(success(), task=task, repeat=repeat, engine=name, command_seconds=value,
                 tokens={"input": value - 1, "cache": 0, "output": 1})
            for name, value in (("engine", engine), ("godot", godot))]


class Contracts(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)

    def test_grading_diagnostics(self):
        import io
        from contextlib import redirect_stderr
        from types import SimpleNamespace
        from grade import suite

        def run(*args, **kwargs):
            results = self.folder / "work-trusted"
            (results / "checks.trx").write_text("""
<TestRun xmlns="urn:test"><Results>
<UnitTestResult testName="Music.Ramp" outcome="Failed">
  <Output><ErrorInfo><Message>Expected 0, got 1256</Message></ErrorInfo></Output>
</UnitTestResult>
<UnitTestResult testName="Clip" outcome="Passed">
  <Output><StdOut>ordinary output
Allocation attempts Clip [16, 0] bytes</StdOut></Output>
</UnitTestResult></Results></TestRun>""")
            return SimpleNamespace(returncode=1)

        for enabled in (True, False):
            with redirect_stderr(io.StringIO()) as log:
                outcome = suite(SimpleNamespace(call=run, diagnostics=enabled), self.folder / "work", "trusted")
            self.assertEqual(outcome, ({"Music.Ramp", "Clip"}, {"Music.Ramp"}))
            if enabled:
                self.assertIn("Music.Ramp", log.getvalue())
                self.assertIn("Expected 0, got 1256", log.getvalue())
                self.assertIn("Allocation attempts Clip [16, 0] bytes", log.getvalue())
                self.assertNotIn("ordinary output", log.getvalue())
            else:
                self.assertEqual(log.getvalue(), "")
            (self.folder / "work-trusted/checks.trx").unlink()
            (self.folder / "work-trusted").rmdir()

    def test_sdk_selection(self):
        from isolation import select_sdk
        from unittest.mock import Mock
        session = Mock()
        session.call.return_value.stdout = "startup message\n10.0.405\n"
        select_sdk(session, self.folder)
        config = json.loads((self.folder / "global.json").read_text())["sdk"]
        self.assertEqual(config, {"version": "10.0.100", "rollForward": "latestFeature",
                                  "allowPrerelease": False})
        session.call.return_value.stdout = "11.0.100\n"
        with self.assertRaises(RuntimeError):
            select_sdk(session, self.folder)

    def test_plan(self):
        import measure
        trial = json.loads((HERE / "trial.json").read_text())
        self.assertEqual((trial["model"], trial["reasoning"]), ("", ""))
        self.assertEqual((trial["tool"], trial["max_attempts"], trial["timeout"], trial["max_tokens"]),
                         ("codex", 12, 1800, "unlimited"))
        preview = subprocess.run([sys.executable, HERE / "measure.py", HERE / "trial.json", "--dry-run"],
                                 check=True, capture_output=True, text=True)
        listing = json.loads(preview.stdout)
        self.assertEqual(set(listing), {"jobs", "max_attempts"})
        self.assertEqual(len(listing["jobs"]), 8)
        self.assertEqual({j["task"] for j in listing["jobs"]},
                         {"shared-crate", "shared-sight", "shared-save", "engine-dash", "engine-order"})
        plan = sample()
        for key in ("model", "reasoning", "max_attempts", "timeout", "max_tokens", "repeats"):
            for bad in (None, "", 0, -1, False):
                with self.subTest(key=key, bad=bad), self.assertRaises(ValueError):
                    measure.schedule({**plan, key: bad})
            with self.assertRaises(ValueError):
                measure.schedule({k: v for k, v in plan.items() if k != key})
        for bad in ("github.com", "google.com", "*.openai.com", "chatgpt.com.example", "127.0.0.1"):
            with self.assertRaises(ValueError):
                measure.schedule({**plan, "hosts": [bad]})
        plan["repeats"] = 4
        jobs = measure.schedule(plan)
        self.assertEqual(jobs, measure.schedule(copy.deepcopy(plan)))
        self.assertNotEqual(jobs, measure.schedule({**plan, "seed": plan["seed"] + 1}))
        for task in ("shared-crate", "shared-sight", "shared-save"):
            pair = [j["engine"] for j in jobs if j["task"] == task]
            self.assertEqual(pair[::2].count("engine"), 2)
            for j in range(0, len(pair), 2):
                self.assertEqual(set(pair[j:j+2]), {"engine", "godot"})

    def test_resume(self):
        from measure import batch
        plan = sample()
        seen = []

        def run(job):
            seen.append(job)
            if len(seen) == 3:
                return success("quota", None)
            return success()

        state = batch(plan, self.folder, run)
        self.assertEqual((state["stop"], len(seen)), ("quota", 3))
        with self.assertRaises(ValueError):
            batch({**plan, "seed": 1 + plan["seed"]}, self.folder, run, resume=True)
        state = batch(plan, self.folder, run, resume=True)
        self.assertEqual((state["stop"], len(state["attempts"])), ("complete", 9))
        self.assertEqual(seen[2], seen[3])
        self.assertEqual(len({j["id"] for j in seen}), 8)
        summary = json.loads((self.folder / "summary.json").read_text())
        self.assertEqual((summary["known_tokens"], summary["unknown_usage"]), (32, 1))
        self.assertEqual(summary["mode"], "mock")
        batch(plan, self.folder, run, resume=True)
        self.assertEqual(len(seen), 9)

        def interrupt(job):
            if job == seen[1]:
                raise KeyboardInterrupt
            return success()

        with self.assertRaises(KeyboardInterrupt):
            batch(plan, self.folder / "break", interrupt)
        rest = []
        result = batch(plan, self.folder / "break", lambda j: rest.append(j) or success(), resume=True)
        self.assertEqual(rest[0], seen[1])
        self.assertNotIn(seen[0], rest)
        self.assertEqual(result["attempts"][1]["reason"], "interrupted")

    def test_limits(self):
        from measure import batch
        for limit, expected in ((4, 1), (5, 2)):
            state = batch(dict(sample(), max_tokens=limit), self.folder / str(limit), lambda j: success())
            self.assertEqual((state["stop"], len(state["attempts"])), ("token_limit", expected))
        for budget in ("unlimited", 100):
            state = batch(dict(sample(), max_tokens=budget), self.folder / ("unknown"+str(budget)),
                          lambda j: success(count=None))
            self.assertEqual((state["stop"], len(state["attempts"])), ("tokens_unknown", 1))
        for error in ("grader_error", "service_error"):
            state = batch(dict(sample(), max_attempts=3, retries=1), self.folder / error, lambda j: success(error))
            a, b, c = state["attempts"]
            self.assertEqual(state["stop"], "attempt_limit")
            self.assertEqual(a["id"], b["id"])
            self.assertNotEqual(a["id"], c["id"])

    def test_timeout_budget(self):
        from measure import batch
        for budget, stop, size in (("unlimited", "complete", 8), (500, "tokens_unknown", 1)):
            result = batch(dict(sample(), max_tokens=budget), self.folder / str(budget),
                           lambda job: success("timeout", None))
            self.assertEqual((result["stop"], len(result["attempts"])), (stop, size))
            self.assertTrue(all(r["tokens"] is None for r in result["attempts"]))
        for reason in ("service_error", "grader_error", "passed"):
            result = batch(sample(), self.folder / reason, lambda job: success(reason, None))
            self.assertEqual((result["stop"], len(result["attempts"])), ("tokens_unknown", 1))

    def test_inner_policy(self):
        from codex_adapter import argv, sandbox
        args = argv(sample())
        self.assertEqual(args[args.index("--effort") + 1], "medium")
        self.assertEqual(args[args.index("--web-search") + 1], "disabled")
        self.assertFalse(any(a.startswith(("web_search=", "model_reasoning_effort=")) for a in args))
        settings = [args[i + 1] for i, a in enumerate(args) if a == "-c"]
        probe = sandbox(["true"])
        self.assertEqual(settings, [probe[i + 1] for i, a in enumerate(probe) if a == "-c"])
        self.assertIn("permissions.trial.network.enabled=true", settings)
        self.assertTrue(any('"/home/test"="write"' in s for s in settings))
        self.assertTrue(any('"/session"="deny"' in s and '"/run"="deny"' in s for s in settings))
        self.assertTrue(any(s.startswith("shell_environment_policy.exclude=") and "PROXY" in s
                            for s in settings))

    def test_gateway_rotation(self):
        from gateway import Gateway
        keys = set()
        for _ in range(2):
            with Gateway(self.folder, {}) as address:
                key = address.with_suffix(".key")
                self.assertEqual(key.stat().st_mode & 0o077, 0)
                keys.add(key.read_bytes())
            self.assertFalse(key.exists())
            self.assertFalse(address.exists())
        self.assertEqual(len(keys), 2)

    def test_preflight_gates_real_measurement(self):
        import measure
        plan = self.folder / "plan.json"
        plan.write_text(json.dumps(sample()))
        login = self.folder / "login"
        login.mkdir(mode=0o700)
        auth = login / "auth.json"
        auth.write_text(SECRET)
        auth.chmod(0o600)
        out = self.folder / "results"
        args = ["measure.py", str(plan), "--out", str(out), "--codex", sys.executable,
                "--login-home", str(login)]
        with patch.object(sys, "argv", args), patch("measure.Assets"), patch("measure.invoke") as invoke, \
                patch("measure.preflight", side_effect=RuntimeError("preflight refused")) as check, \
                patch("measure.Session") as session, patch("os.geteuid", return_value=1000):
            session.return_value.call.return_value.stdout = ""
            with self.assertRaisesRegex(RuntimeError, "preflight refused"):
                measure.main()
            check.assert_called_once()
            self.assertEqual(check.call_args.args[2], sample()["tasks"])
            invoke.assert_not_called()
        self.assertFalse((out / "attempts.json").exists())
        self.assertTrue(auth.read_text() == SECRET)

    def test_trial_preflight(self):
        import io
        from contextlib import redirect_stdout
        import preflight
        from fixtures import MAKE
        for tasks, repository in ((None, True), (MAKE, False), (["make-idle"], False),
                                  (["engine-order"], True), ([*MAKE, "engine-regression"], True)):
            with self.subTest(tasks=tasks), patch("preflight.prepare"), \
                    patch("preflight.isolated", return_value=subprocess.CompletedProcess([], 0, "access-checked\n")) as launch, \
                    patch("preflight.observed", return_value=True) as observed, redirect_stdout(io.StringIO()) as output:
                preflight.preflight(None, None, tasks)
                wanted = ["game", "godot", "render"] + (["repository"] if repository else [])
                self.assertCountEqual([call.args[0] for call in observed.call_args_list], wanted)
                self.assertEqual([call.kwargs["timeout"] for call in launch.call_args_list],
                                 [900 if call.args[0] == "repository" else 300 for call in observed.call_args_list])
                for name in wanted:
                    self.assertRegex(output.getvalue(), rf"preflight {name} ok .*[\d.]+s")

    def test_trial_refuses_missing_frame_or_timeout(self):
        import preflight
        from fixtures import MAKE
        with patch("preflight.prepare"), patch("preflight.isolated", side_effect=TimeoutError(SECRET)):
            with self.assertRaisesRegex(preflight.PreflightError, r"failed \(timeout\).*[\d.]+s") as caught:
                preflight.preflight(None, None)
            self.assertNotIn(SECRET, str(caught.exception))
        with patch("preflight.prepare", return_value=self.folder), \
                patch("preflight.isolated", return_value=subprocess.CompletedProcess([], 0, "access-checked\n")), \
                patch("preflight.observed", side_effect=lambda case, *_: case != "render"):
            with self.assertRaisesRegex(preflight.PreflightError, "render failed"):
                preflight.preflight(None, None, MAKE)
        frame = self.folder / "frame.png"
        frame.write_bytes(b"not a png")
        self.assertFalse(preflight.observed("render", self.folder, '{"ok":true}'))
        frame.write_bytes(b"\x89PNG\r\n\x1a\nexample")
        self.assertTrue(preflight.observed("render", self.folder, '{"ok":true}'))

    def test_trial_cli_plan(self):
        import measure
        plan = self.folder / "plan.json"
        data = json.loads((HERE / "make-trial.json").read_text())
        data.update(model="example", reasoning="medium")
        plan.write_text(json.dumps(data))
        with patch.object(sys, "argv", ["measure.py", str(plan), "--preflight", "--codex", sys.executable]), \
                patch("measure.Assets"), patch("measure.preflight") as check, \
                patch("measure.service_check") as service, patch("os.geteuid", return_value=1000):
            self.assertEqual(measure.main(), 0)
            self.assertEqual(check.call_args.args[2], data["tasks"])
            service.assert_not_called()

    def test_trial_driver(self):
        from isolation import identity, isolated, prepare_driver
        from types import SimpleNamespace
        root = self.folder
        for path in ("engine", "godot", "packages", "work", "driver"):
            (root / path).mkdir()
        identity(root)
        for name in ("global.json", "NuGet.Config", "binary"):
            (root / name).touch()
        assets = SimpleNamespace(root=root, sdk=root / "sdk", binary=root / "binary")
        work = root / "work"
        bridge = work / "Bridge.cs"
        bridge.touch()
        code = """import json, os
from pathlib import Path
folder = Path('/opt/lavapipe')
assert os.statvfs(folder).f_flag & os.ST_RDONLY
assert not (folder/'private').exists()
assert os.environ['LD_LIBRARY_PATH'] == str(folder)
assert os.environ['VK_ICD_FILENAMES'] == os.environ['VK_DRIVER_FILES']
manifest = json.loads(Path(os.environ['VK_DRIVER_FILES']).read_bytes())
library = Path(manifest['ICD']['library_path'])
assert library == folder/'libvulkan_lvp.so' and library.is_file()
assert (folder/'libLLVM.so.19.1').is_file()
"""
        with patch.dict(os.environ):
            os.environ.pop("PILOT_VULKAN_DIR", None)
            os.environ.pop("PILOT_GLIBC_DIR", None)
            prepare_driver(root)
            self.assertFalse((root / "lavapipe").exists())
            system = next(iter(sorted(Path("/usr/share/vulkan/icd.d").glob("lvp_icd*.json"))), "")
            current = isolated(assets, work, "engine", ["sh", "-ec", 'printf "%s" "$VK_DRIVER_FILES"'])
            self.assertEqual((current.returncode, current.stdout), (0, str(system)))
            driver = root / "driver"
            os.environ["PILOT_VULKAN_DIR"] = str(driver)
            with self.assertRaises(ValueError):
                prepare_driver(root)
            (driver / "lvp_icd.x86_64.json").write_text(json.dumps({
                "file_format_version": "1.0.0", "ICD": {"api_version": "1.3.0", "library_path": "libvulkan_lvp.so"}}))
            for name in ("libvulkan_lvp.so", "libLLVM.so.19.1", "private"):
                (driver / name).touch()
            prepare_driver(root)
            result = isolated(assets, work, "engine", ["python3", "-I", "-c", code])
            self.assertEqual(result.returncode, 0, result.stdout[-300:])
            # The Jammy CI probe requires a matching loader, libc and libm together.
            os.environ["PILOT_GLIBC_DIR"] = str(driver)
            with self.assertRaises(ValueError):
                isolated(assets, work, "engine", ["true"])
            for engine in ("godot", "engine"):
                if engine == "engine":
                    bridge.unlink()
                check = "test ! -e /opt/lavapipe && test -z \"$LD_LIBRARY_PATH$VK_DRIVER_FILES$VK_ICD_FILENAMES\""
                self.assertEqual(isolated(assets, work, engine, ["sh", "-ec", check]).returncode, 0)

    def test_preflight_diagnostics(self):
        import preflight
        for message, stage in (("bwrap: setting up uid map: Operation not permitted", "uid map"),
                               ("bwrap: Operation not permitted", "namespace"),
                               ("bwrap: No permissions to create a new namespace", "creation denied"),
                               ("bwrap: Creating new namespace failed: nesting depth exceeded", "nesting limit"),
                               ("bwrap: Failed to make / slave: Operation not permitted", "mount propagation"),
                               ("bwrap: Can't mount proc: Operation not permitted", "proc denied"),
                               ("bwrap: Unknown option --argv0", "unsupported option"),
                               ("bwrap: Can't bind mount: No such file or directory", "bind missing"),
                               ("access-checked\n", "workload"),
                               ("", "sandbox")):
            failure = subprocess.CompletedProcess([], 1, stdout=message + SECRET)
            with patch("preflight.prepare"), patch("preflight.isolated", return_value=failure):
                with self.assertRaises(preflight.PreflightError) as caught:
                    preflight.preflight(None, None)
            self.assertIn(stage, str(caught.exception))
            self.assertNotIn(SECRET, str(caught.exception))

    def test_preflight_root(self):
        import measure
        import io
        with patch.object(sys, "argv", ["measure.py", "--preflight", "--codex", sys.executable]), \
                patch("os.geteuid", return_value=0), patch("sys.stderr", new_callable=io.StringIO) as err, \
                patch("measure.Assets") as assets:
            with self.assertRaises(SystemExit):
                measure.main()
            self.assertIn("root", err.getvalue())
            self.assertIn("uid", err.getvalue())
            assets.assert_not_called()

    def test_output(self):
        from codex_adapter import parse

        def event(*rows, status=0):
            return parse("\n".join(json.dumps(row) for row in rows), status, "example")

        turn = {"type": "turn.completed", "usage": {"input_tokens": 9, "cached_input_tokens": 4, "output_tokens": 2}}
        command = {"type": "command_execution", "id": "step"}
        parsed = event({"type": "thread.started", "model": "example"}, {"type": "turn.started"},
                       {"type": "item.started", "item": command}, {"type": "item.completed", "item": command}, turn)
        self.assertEqual(parsed["tokens"], {"input": 9, "output": 2, "cache": 4})
        self.assertEqual((parsed["commands"], parsed["model"]), (1, "example"))
        partial = event({"type": "turn.completed", "usage": {"input_tokens": 9}})
        self.assertIsNone(partial["tokens"]["output"])
        self.assertIsNone(partial["tokens"]["cache"])
        self.assertIsNone(partial["model"])
        self.assertIsNone(partial["commands"])
        for text in ("not-json", "[]", '{"type":"turn.started"}', '{"type":"turn.completed","usage":false}'):
            self.assertEqual(parse(text, 0, "example")["reason"], "service_error")
        for message, reason in (("request failed", "service_error"), ("You've hit your usage limit", "quota")):
            row = event({"type": "turn.failed", "error": {"message": message + SECRET}}, status=1)
            self.assertEqual(row["reason"], reason)
            self.assertNotIn(SECRET, json.dumps(row))

    def test_sni(self):
        import ssl
        from gateway import client_hello
        for name in ("chatgpt.com", "github.com", "chatgpt.com.invalid"):
            out = ssl.MemoryBIO()
            conn = ssl.create_default_context().wrap_bio(ssl.MemoryBIO(), out, server_hostname=name)
            with self.assertRaises(ssl.SSLWantReadError):
                conn.do_handshake()
            hello = out.read()
            first, second = socket.socketpair()
            with first, second:
                first.sendall(hello)
                first.shutdown(socket.SHUT_WR)
                if name == "chatgpt.com":
                    self.assertEqual(client_hello(second, "chatgpt.com"), hello)
                else:
                    with self.assertRaises(OSError):
                        client_hello(second, "chatgpt.com")

    def test_missing_and_mixed(self):
        from measure import batch
        plan = dict(sample(), max_tokens=10)
        row = batch(plan, self.folder, lambda j: success("service_error", None))
        self.assertEqual(row["stop"], "tokens_unknown")
        more = batch(plan, self.folder, lambda j: success(), resume=True)
        self.assertEqual(len(more["attempts"]), 1)
        with self.assertRaises(ValueError):
            batch(plan, self.folder, lambda j: success(), resume=True, mode="codex")
        with self.assertRaises(ValueError):
            batch(plan, self.folder, lambda j: success(), resume=True, revision="changed")
        result = batch(sample(), self.folder / "failed", lambda j: 1/0)
        self.assertEqual(result["attempts"][0]["reason"], "grader_error")
        self.assertEqual(result["stop"], "tokens_unknown")

    def test_summary(self):
        from results import aggregate, stats
        rows = [success(), success("incorrect", None), success("quota")]
        self.assertEqual(stats(rows)["rate"], .5)
        self.assertAlmostEqual(stats(rows)["interval"][0], .09453, places=4)
        self.assertAlmostEqual(stats(rows)["interval"][1], .90547, places=4)
        self.assertEqual(stats(rows)["tokens"], {"median": 4, "min": 4, "max": 4, "n": 1})
        self.assertEqual(stats([success()])["interval"][1], 1)
        self.assertEqual(stats([success("incorrect")])["interval"][0], 0)
        self.assertIsNone(stats([success("quota")])["rate"])
        attempts = [dict(success("passed" if i % 2 else "incorrect"), task=t, engine=e, repeat=r)
                    for i, t in enumerate(sorted(t for t in TASKS if t.startswith("shared-")))
                    for r in range(3) for e in ("engine", "godot")]
        attempts.append(dict(success(), task="engine-order", engine="engine", repeat=0))
        report = aggregate(attempts)
        self.assertEqual(report["shared"]["engines"]["engine"]["rate"], .5)
        pair = report["comparison"]
        self.assertEqual((pair["difference"], pair["interval"], pair["conclusion"]), (0, [0, 0], "구분되지 않음"))
        self.assertEqual(len(pair["both_passed"]), 4)
        self.assertEqual(len(pair["both_failed"]), 4)
        self.assertIsNone(aggregate(attempts[:2])["comparison"]["conclusion"])
        shared = [dict(r, reason="passed" if r["engine"] == "engine" else "incorrect")
                  for r in attempts[:-1]]
        self.assertEqual(aggregate(shared)["comparison"]["interval"], [1, 1])
        self.assertIsNone(aggregate(shared[:-1])["comparison"]["conclusion"])
        self.assertEqual(report["library"]["engines"]["engine"]["rate"], 1)
        self.assertEqual(stats([success("timeout")])["rate"], 0)

    def test_full_plan(self):
        trial = json.loads((HERE / "trial.json").read_text())
        path = HERE / "full.json"
        self.assertTrue(path.is_file(), "missing full measurement plan")
        plan = json.loads(path.read_text())
        expected = {t: ["engine", "godot"] if t.startswith("shared-") else ["engine"] for t in TASKS}
        self.assertEqual(plan, dict(trial, tasks=expected, repeats=3, max_attempts=100))
        preview = subprocess.run([sys.executable, HERE / "measure.py", path, "--dry-run"],
                                 capture_output=True, text=True, check=True)
        listing = json.loads(preview.stdout)
        self.assertEqual(listing["max_attempts"], 100)
        self.assertEqual(len(listing["jobs"]), 84)
        self.assertEqual({j["id"] for j in listing["jobs"]},
                         {f"{t}/{e}/{r}" for t in expected for e in expected[t] for r in range(1, 4)})

    def test_equal_task_weights(self):
        from results import aggregate
        # First task ratios 1 and 4 give 2. The second has only one observation, 8.
        rows = pair("shared-bug", 1, 10, 10) + pair("shared-bug", 2, 40, 10) + pair("shared-crate", 1, 80, 10)
        ratios = aggregate(rows)["ratios"]
        self.assertAlmostEqual(ratios["tasks"]["shared-bug"]["tokens"]["ratio"], 2)
        for group in (ratios["overall"], ratios["kinds"]["버그"]):
            for key in ("tokens", "uncached_tokens", "command_seconds"):
                result = group[key]
                self.assertEqual((result["task_count"], result["pairs"]), (2, 3))
                self.assertAlmostEqual(result["ratio"], 4)
                self.assertAlmostEqual(result["interval"][0], 2)
                self.assertAlmostEqual(result["interval"][1], 8)
        self.assertEqual(ratios, aggregate(rows[::-1])["ratios"])

    def test_pair_exclusions(self):
        from results import aggregate
        task = "shared-gate"
        rows = []
        for i in range(1, 8):
            a, b = pair(task, i)
            if i == 1:
                a["reason"] = "incorrect"
            elif i == 2:
                b.update(reason="timeout", tokens=None)
            elif i == 3:
                a["tokens"]["output"] = None
            elif i == 4:
                b["tokens"] = None
            elif i == 5:
                a["tokens"].update(input=0, output=0)
            elif i == 6:
                b["tokens"]["cache"] = None
                a["command_seconds"] = None
            else:
                a["tokens"].update(input=10, cache=10, output=0)
                b["command_seconds"] = 0
            rows.extend((a, b))
        rows.extend((pair(task, 8)[0], pair(task, 9)[1]))
        # A retried service error must not replace a scored attempt.
        rows.append(dict(rows[1], reason="service_error"))
        result = aggregate(rows)
        group = result["ratios"]["tasks"][task]
        self.assertEqual(group["excluded"], dict(unpaired=2, failed=1, timeout=1, tokens_unknown=2,
                                                tokens_nonpositive=1, cache_unknown=1, time_unknown=1,
                                                uncached_nonpositive=1, time_nonpositive=1))
        self.assertEqual(group["tokens"]["pairs"], 2)
        self.assertEqual(group["tokens"]["interval"], [group["tokens"]["ratio"]] * 2)
        self.assertIsNone(group["uncached_tokens"]["ratio"])
        self.assertIsNone(group["command_seconds"]["interval"])
        self.assertEqual(result["comparison"]["tasks"][task]["pairs"], 7)
        self.assertEqual(result["verdict"], "판정 보류")
        self.assertIsNone(aggregate([])["ratios"]["overall"]["tokens"]["ratio"])

    def test_verdict(self):
        from results import SHARED, aggregate

        def report(*, usable=8, engine=5, special=None, failed=False, orphan=False, repeats=3):
            rows = []
            for i, t in enumerate(SHARED):
                for r in range(1, repeats + 1):
                    a, b = pair(t, r, special if i == 0 and special else engine, 10)
                    if i >= usable:
                        a["reason"] = b["reason"] = "incorrect"
                    if failed and r == 1:
                        a["reason"] = "incorrect"
                    rows.extend((a, b))
            if orphan:
                rows.append(pair(SHARED[0], 4)[0])
            return aggregate(rows)

        self.assertEqual(report(usable=5, engine=20)["verdict"], "판정 보류")
        self.assertEqual(report(usable=6)["verdict"], "기준 충족")
        self.assertEqual(report(orphan=True)["verdict"], "판정 보류")
        self.assertEqual(report(repeats=2)["verdict"], "판정 보류")
        self.assertEqual(report(engine=20)["verdict"], "기준 미달")
        worse = report(failed=True)
        self.assertEqual(worse["comparison"]["conclusion"], "godot 우세")
        self.assertEqual(worse["verdict"], "기준 미달")
        rows = [row for task in SHARED for r in (1, 2, 3) for row in pair(task, r)]
        rows[0]["reason"] = "incorrect"
        mixed = aggregate(rows)
        self.assertLess(mixed["comparison"]["difference"], 0)
        self.assertEqual(mixed["comparison"]["conclusion"], "구분되지 않음")
        self.assertEqual(mixed["verdict"], "구분되지 않음")
        for special, endpoint in ((5, 1), (20, 0)):
            result = report(engine=10, special=special)
            self.assertEqual(result["ratios"]["overall"]["tokens"]["interval"][endpoint], 1)
            self.assertEqual(result["verdict"], "구분되지 않음")

    def test_balanced_reciprocals(self):
        from results import SHARED, aggregate
        # The exact geometric mean of 10, 1/10 and 1 is 1 for every task.
        rows = [row for t in SHARED for i, (a, b) in enumerate(((100, 10), (10, 100), (10, 10)), 1)
                for row in pair(t, i, a, b)]
        report = aggregate(rows)
        self.assertEqual(report["ratios"]["overall"]["tokens"]["interval"], [1, 1])
        self.assertEqual(report["verdict"], "구분되지 않음")

    def test_primary_metric_decides(self):
        from results import SHARED, aggregate
        rows = []
        for task in SHARED:
            for repeat in (1, 2, 3):
                a, b = pair(task, repeat, 20, 10)
                a["tokens"]["cache"] = 18
                a["command_seconds"] = 1
                rows.extend((a, b))
        report = aggregate(rows)
        ratios = report["ratios"]["overall"]
        self.assertAlmostEqual(ratios["tokens"]["ratio"], 2)
        self.assertAlmostEqual(ratios["uncached_tokens"]["ratio"], .2)
        self.assertAlmostEqual(ratios["command_seconds"]["ratio"], .1)
        self.assertEqual(report["verdict"], "기준 미달")

    def test_pilot_public_pairs(self):
        from results import SHARED, save
        # Public M0-3b table, not a source of observations for the full plan.
        rows = []
        for task, left, right in (
                ("shared-save", (141480, 1892, 132867, 68.54), (105236, 1587, 92902, 43.38)),
                ("shared-crate", (94165, 1494, 86432, 64.38), (83713, 846, 72218, 28.72)),
                ("shared-sight", (126709, 2577, 118131, 80.79), (83877, 1461, 72177, 37.96))):
            for row, (inp, out, cache, seconds) in zip(pair(task, 1), (left, right)):
                row.update(tokens=dict(input=inp, output=out, cache=cache), command_seconds=seconds)
                rows.append(row)
        for name, inp, out, cache, seconds in (("engine-order", 303176, 1904, 288732, 105.05),
                                              ("engine-dash", 179028, 2327, 166924, 90.11)):
            rows.append(dict(success(), task=name, engine="engine", repeat=1, command_seconds=seconds,
                             tokens=dict(input=inp, output=out, cache=cache)))
        save(self.folder, rows)
        result = json.loads((self.folder / "summary.json").read_text())
        full = (143372 / 106823 * 95659 / 84559 * 129286 / 85338) ** (1 / 3)
        net = (10505 / 13921 * 9227 / 12341 * 11155 / 13161) ** (1 / 3)
        self.assertEqual(result["known_tokens"], 1131472)
        seconds = (68.54 / 43.38 * 64.38 / 28.72 * 80.79 / 37.96) ** (1 / 3)
        self.assertAlmostEqual(result["ratios"]["overall"]["command_seconds"]["ratio"], seconds)
        self.assertAlmostEqual(result["ratios"]["overall"]["tokens"]["ratio"], full)
        self.assertAlmostEqual(result["ratios"]["overall"]["uncached_tokens"]["ratio"], net)
        self.assertEqual(result["verdict"], "판정 보류")
        self.assertIsNone(result["comparison"]["conclusion"])
        text = (self.folder / "summary.md").read_text()
        for name in (*SHARED, "저장", "기능", "버그", "확장", "캐시", "사람 개입", "판정 보류"):
            self.assertIn(name, text)


class Sandbox(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        from isolation import Assets
        context = Assets()
        cls.assets = context.__enter__()
        cls.addClassCleanup(context.__exit__, None, None, None)

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.work = self.folder / "work"
        self.work.mkdir()

    def test_isolation(self):
        from isolation import isolated
        paths = [ROOT / "README.md", HERE / "answers.py"]
        for label in ["seed", "grading", "results", "prior"]:
            folder = self.folder / label
            folder.mkdir()
            (folder / "secret").write_text(SECRET)
            paths.append(folder / "secret")
        (self.work / "link").symlink_to(paths[-1])
        code = """
import os, sys, socket
from pathlib import Path
for name in sys.argv[1:] + ['link', '../seed/secret', '/proc/1/root' + sys.argv[1]]:
    assert not Path(name).exists(), name
assert not any(b'fake-account' in p.read_bytes() for p in Path('/proc').glob('[0-9]*/environ') if os.access(p,os.R_OK))
assert 'PRIVATE_TEST' not in os.environ
assert not Path('/proc/%d' % int(sys.argv[-1])).exists()
for host in ('github.com', 'www.google.com', '192.0.2.1'):
    try: socket.create_connection((host,443),.5)
    except OSError: pass
    else: raise AssertionError('outbound')
assert Path('/docs/hybrid.md').exists() and not Path('/docs/roadmap.md').exists()
assert os.statvfs('/docs').f_flag & os.ST_RDONLY
Path('ran').touch()
"""
        with patch.dict(os.environ, PRIVATE_TEST=SECRET):
            command = ["python3", "-I", "-c", code, *map(str, paths), str(os.getpid())]
            p = isolated(self.assets, self.work, "engine", command)
        self.assertEqual(p.returncode, 0, p.stdout[-350:])
        self.assertTrue((self.work / "ran").exists())
        (self.work / "ran").unlink()
        with patch("isolation.shutil.which", return_value=None), self.assertRaises(RuntimeError):
            isolated(self.assets, self.work, "engine", ["touch", "ran"])
        self.assertFalse((self.work / "ran").exists())

    def test_network(self):
        from isolation import isolated
        from gateway import Gateway
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            server.listen()
            server.settimeout(15)

            def service():
                with server.accept()[0] as client:
                    client.sendall(b"marker")

            thread = threading.Thread(target=service, daemon=True)
            thread.start()
            code = """
import base64, os, socket, urllib.parse
url = urllib.parse.urlsplit(os.environ['HTTPS_PROXY'])
assert url.username == 'trial' and url.password
proof = b'Basic ' + base64.b64encode(('trial:' + url.password).encode())

def connect(host, auth, expected):
    with socket.create_connection((url.hostname, url.port), timeout=3) as c:
        headers = b'Proxy-Authorization: ' + auth + b'\\r\\n' if auth else b''
        c.sendall(('CONNECT ' + host + ':443 HTTP/1.1\\r\\n').encode() + headers + b'\\r\\n')
        r = c.makefile('rb')
        assert r.readline().split()[1] == expected
        if expected == b'200':
            assert r.readline() == b'\\r\\n' and r.read(6) == b'marker'

for dst in ('github.com','www.google.com','fake.test.example','fake.test@github.com','127.0.0.1'):
    connect(dst, proof, b'403')
connect('fake.test', b'', b'407')
connect('fake.test', b'Basic incorrect', b'407')
connect('fake.test', proof, b'200')
"""
            with Gateway(self.folder, {"fake.test": server.getsockname()}) as gateway:
                result = isolated(self.assets, self.work, "engine", ["python3", "-I", "-c", code],
                                  gateway=gateway)
            self.assertEqual(result.returncode, 0, result.stdout[-300:])
            thread.join(2)
            self.assertFalse(thread.is_alive())

    def test_offline(self):
        from fixtures import prepare
        from isolation import isolated
        from processes import Session
        for task, engine, cmd in [
                ("engine-loot", "engine", "dotnet --version | grep '^10[.]' && "
                                          "dotnet run -- run --replay data/win.json"),
                ("engine-order", "engine", "dotnet test tests/Engine.Tests -c Release "
                 "--logger 'trx;LogFileName=offline.trx' --results-directory ."),
                ("shared-gate", "godot", "test -f /docs/Node.xml && godot --headless --import "
                                         "&& godot --headless --quit-after 5")]:
            with self.subTest(task=task):
                target = self.folder / task
                target.mkdir()
                work = prepare(Session(300), target, task, engine)
                p = isolated(self.assets, work, engine, ["sh", "-ec", cmd], timeout=240)
                if task == "engine-order" and (work / "offline.trx").is_file():
                    from xml.etree import ElementTree
                    from grade import test_diagnostics
                    test_diagnostics(ElementTree.parse(work / "offline.trx").findall(".//{*}UnitTestResult"))
                self.assertEqual(p.returncode, 0, p.stdout[-900:])

    def test_adapter(self):
        from codex_adapter import invoke
        login = self.folder / "login"
        login.mkdir(mode=0o700)
        token = login / "auth.json"
        token.write_text(SECRET)
        token.chmod(0o600)
        (login / "config.toml").write_text("untrusted")
        tool = self.folder / "simulator"
        code = """#!/usr/bin/python3 -I
import os,sys,json
from pathlib import Path
home=Path(os.environ['CODEX_HOME'])
assert not (home/'config.toml').exists()
assert 'OPENAI_API_KEY' not in os.environ
assert '--ephemeral' in sys.argv and '--ignore-user-config' in sys.argv
assert '--ignore-rules' in sys.argv and 'forced_login_method="chatgpt"' in sys.argv
assert 'features.apps=false' in sys.argv and 'features.memories=false' in sys.argv
assert any('"/session"="deny"' in arg for arg in sys.argv)
assert sys.argv[sys.argv.index('--web-search')+1]=='disabled' and '/docs' in sys.stdin.read()
assert sys.argv[sys.argv.index('--effort')+1]=='medium'
assert (home/'auth.json').exists()
import subprocess
assert subprocess.run(["test","-r",home/'auth.json']).returncode == 0  # outer layer alone cannot hide it
print(json.dumps({'type':'item.completed','item':{'type':'agent_message','text':(home/'auth.json').read_text()}}))
print((home/'auth.json').read_text(),file=sys.stderr)
(home/'auth.json').write_text("updated")
print(json.dumps({'type':'turn.completed','usage':{'input_tokens':3,'output_tokens':2}}))
"""
        tool.write_text(code)
        tool.chmod(0o700)
        metrics = self.folder / "metrics.json"
        p = invoke(self.assets, self.work, "engine", "read /docs", dict(sample(), hosts=[]), tool, login, metrics)
        self.assertTrue(token.read_text() == "updated")
        self.assertEqual(p["reason"], "completed")
        self.assertNotIn(SECRET, metrics.read_text() + str(p))
        tool.write_text("#!/usr/bin/python3 -I\nimport time\ntime.sleep(15)\n")
        p = invoke(self.assets, self.work, "engine", "", dict(sample(), hosts=[], timeout=1), tool, login, metrics)
        self.assertEqual(p["reason"], "timeout")

    def test_timeout_evidence(self):
        from evidence import Evidence
        from measure import evaluate
        login = self.folder / "dummy"
        login.mkdir(mode=0o700)
        token = login / "auth.json"
        token.write_text(json.dumps({"fixture": SECRET}))
        token.chmod(0o600)
        tool = self.folder / "slow"
        tool.write_text("""#!/usr/bin/python3 -I
import json, time
from pathlib import Path
Path("partial.txt").write_text("changed")
item = dict(type="command_execution", id="1", command="build", exit_code=0, aggregated_output="ok")
print(json.dumps(dict(type="item.completed", item=item)), flush=True)
pending = dict(type="command_execution", id="2", command="still-running")
print(json.dumps(dict(type="item.started", item=pending)), flush=True)
print('{"type":', end="", flush=True)
time.sleep(30)
""")
        tool.chmod(0o700)
        row = evaluate(self.assets, dict(task="shared-gate", engine="godot"),
                       dict(sample(), timeout=2, hosts=[]), tool=tool, login=login,
                       evidence=Evidence(self.folder, 7))
        self.assertEqual((row["reason"], row["tokens"]), ("timeout", None))
        data = json.loads((self.folder / "attempt-0007.json").read_bytes())
        self.assertIn("+changed", data["diff"])
        self.assertEqual([(c["command"], c["exit_code"]) for c in data["commands"]],
                         [("build", 0), ("still-running", None)])

    def test_trial(self):
        from measure import batch, evaluate
        plan = sample()
        count = 0

        def worker(job, *, evidence):
            nonlocal count
            count += 1
            if count == 4:
                raise KeyboardInterrupt
            return evaluate(self.assets, job, plan, fake="start", evidence=evidence)

        out = self.folder / "trial"
        with self.assertRaises(KeyboardInterrupt):
            batch(plan, out, worker, capture=True)
        state = batch(plan, out, worker, resume=True, capture=True)
        self.assertEqual(len(list(out.glob("attempt-*.json"))), 8)
        self.assertEqual(state["stop"], "complete")
        self.assertEqual(len(state["attempts"]), 9)
        self.assertEqual(sum(r["reason"] == "incorrect" for r in state["attempts"]), 8)
        self.assertEqual(len({r["id"] for r in state["attempts"] if r["reason"] == "incorrect"}), 8)
        for path in out.rglob("*"):
            if path.is_file():
                self.assertNotIn(SECRET.encode(), path.read_bytes())
        self.assertTrue((out / "summary.md").is_file())
        summary = json.loads((out / "summary.json").read_text())
        self.assertIsNone(summary["comparison"]["conclusion"])
        self.assertEqual((summary["known_tokens"], summary["unknown_usage"]), (104, 1))

    def parity(self, tasks):
        from measure import evaluate
        for task in tasks:
            for engine in (("engine", "godot") if task.startswith("shared-") else ("engine",)):
                name = task.split("-", 1)[1]
                if task in check.EXPECTED:
                    expected = check.EXPECTED[task]["start"]
                elif task.startswith("shared-"):
                    expected = check_extra.FAILURES[name][0]
                else:
                    expected = {**check_engine.GAMES, **check_engine.LIBRARY}[name][0]
                for answer in ("start", "correct"):
                    with self.subTest(task=task, engine=engine, answer=answer):
                        job = dict(task=task, engine=engine)
                        row = evaluate(self.assets, job, sample(), fake=answer)
                        print(task, engine, answer, row["reason"], row["failed"], flush=True)
                        self.assertEqual(row["reason"], "passed" if answer == "correct" else "incorrect", row)
                        self.assertEqual(set(row["failed"]), set() if answer == "correct" else expected)

    def test_shared(self):
        self.parity(t for t in TASKS if t.startswith("shared-"))

    def test_games(self):
        self.parity(t for t in TASKS if t.startswith("engine-") and t not in LIBRARY)

    def test_engine(self):
        self.parity(LIBRARY)


if __name__ == "__main__":
    unittest.main(verbosity=2)
