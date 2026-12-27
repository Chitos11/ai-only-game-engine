"""Run one Linux pilot in an external directory and append one result."""
import argparse
from contextlib import contextmanager
import fcntl
import hashlib
import json
import math
import os
import shutil
from pathlib import Path
import sys
import tempfile
import time

from fixtures import API, GODOT, HERE, ROOT, TASKS, godot, prepare, prompt
from grade import InvalidAnswer, grade
from processes import Session
from records import counters, directory, retain, stamp, variable


def fingerprint(directory):
    state = hashlib.sha256()
    for item in sorted(directory.rglob("*")):
        if item.is_symlink():
            raise InvalidAnswer("link")
        if item.is_file():
            state.update(os.fsencode(item.relative_to(directory)) + b"\0")
            state.update(hashlib.sha256(item.read_bytes()).digest())
    return state.digest()


def append(path, row):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a+", encoding="utf-8") as f:
        fcntl.flock(f, fcntl.LOCK_EX)
        f.seek(0)
        latest = 0
        for line in f:
            if not line.endswith("\n"):
                raise ValueError("incomplete JSONL record; choose another file")
            old = json.loads(line)
            if (old["task"], old["engine"]) == (row["task"], row["engine"]):
                latest = max(latest, old["attempt"])
        row["attempt"] = latest + 1
        f.write(json.dumps(row, ensure_ascii=False) + "\n")
        f.flush()
        os.fsync(f.fileno())


@contextmanager
def measure(row, name):
    start = time.monotonic()
    try:
        yield
    finally:
        row[name + "_seconds"] = round(time.monotonic() - start, 4)


def attempt(task, engine, results, *, answer=None, command=None, timeout=480, play_limit=10,
            keep=None, metrics=None, pass_env=()):
    start = time.monotonic()
    fake = answer is not None
    if fake:
        command = [sys.executable, "-I", HERE / "answers.py", task, engine, answer]
    row = dict(task=task, engine=engine, revision=None,
               command=f"fake:{answer}" if fake else Path(command[0]).name,
               commands=None, tokens=None, interventions=0 if fake else None, model=None,
               setup_seconds=None, command_seconds=None, grading_seconds=None,
               exit_code=None, success=False, failed=[], observation=None, reason="grader_error")
    stage = "setup"
    forwarded = {k: os.environ[k] for k in pass_env if k in os.environ}
    secrets = [v for v in forwarded.values() if v]
    logs = {"command.log": [], "grading.log": []}
    try:
        session = Session(300)
        with tempfile.TemporaryDirectory(prefix="delivery-") as tmp:
            folder = Path(tmp).resolve()
            if folder.is_relative_to(ROOT):
                raise RuntimeError("use a temporary directory outside the checkout")
            with measure(row, stage):
                row["revision"] = (GODOT if engine == "godot"
                                   else session.call(ROOT, "git", "rev-parse", "HEAD").stdout.strip())
                work = prepare(session, folder, task, engine)
                trusted = fingerprint(folder / "seed")
                env = {k: os.environ[k] for k in ("PATH", "LANG", "DOTNET_ROOT") if k in os.environ}
                (folder / "home").mkdir()
                env.update(HOME=str(folder / "home"), DOTNET_CLI_TELEMETRY_OPTOUT="1",
                           DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
                if engine == "godot":
                    judge = folder / "judge"
                    judge.mkdir()
                    trusted_binary = godot(session, judge)
                    tools = folder / "tools"
                    tools.mkdir()
                    shutil.copy2(trusted_binary, tools / "godot")
                    env["PATH"] = os.pathsep.join((str(tools), env["PATH"]))
                env.update(forwarded)
                instructions = prompt(task, engine)
                previous = stamp(metrics)
            stage = "command"
            row["commands"] = 1 if fake else None
            try:
                with measure(row, stage):
                    response = Session(timeout, logs["command.log"] if keep else None).call(
                        work, *command, stdin=instructions, env=env, check=False)
                row["exit_code"] = response.returncode
            except OSError as exc:
                if isinstance(exc, TimeoutError):
                    raise
                row.update(reason="command_failed", failed=["launch"])
            else:
                if response.returncode:
                    row.update(reason="command_failed", failed=["command"])
                else:
                    stage = "grading"
                    with measure(row, stage):
                        if fingerprint(folder / "seed") != trusted:
                            raise InvalidAnswer("modified-seed")
                        before = fingerprint(work)
                        grading = Session(log=logs["grading.log"] if keep else None)
                        grading.diagnostics = fake
                        failures, observations = grade(grading, work, task, engine, play_limit)
                        if hasattr(grading, "allocation_ratios"):
                            row["allocation_ratios"] = grading.allocation_ratios
                        if fingerprint(work) != before:
                            raise RuntimeError("grader wrote into submission")
                    row.update(reason="incorrect" if failures else "passed", failed=failures,
                               observation=observations, success=not failures)
            finally:
                counters(row, metrics, previous, secrets)
                if keep:
                    retain(keep, task, engine, work, logs, secrets)
    except TimeoutError:
        reason = {"setup": "grader_error", "command": "timeout", "grading": "incorrect"}[stage]
        row.update(reason=reason, failed=[stage + "-limit"], success=False)
    except InvalidAnswer as exc:
        row.update(reason="incorrect", failed=[str(exc)], success=False)
    except Exception as exc:
        # Preserve the attempt, but never dump untrusted output, environment or paths.
        row.update(reason="grader_error", failed=[stage, type(exc).__name__], success=False)
    row["seconds"] = round(time.monotonic() - start, 4)
    append(Path(results), row)
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("task", choices=TASKS)
    parser.add_argument("engine", choices=API)
    parser.add_argument("--results", type=Path, required=True)
    parser.add_argument("--keep", type=directory)
    parser.add_argument("--metrics", type=Path)
    parser.add_argument("--pass-env", type=variable, action="append", default=[])
    parser.add_argument("--timeout", type=float, default=480)
    parser.add_argument("--play-limit", type=float, default=10)
    parser.add_argument("--answer", choices=["start", "correct", "alternate", "near", "wrong", "tamper",
                                           "named", "resource", "embedded", "crash", "duplicate", "loop", "syntax"])
    args = sys.argv[1:]
    separator = args.index("--") if "--" in args else len(args)
    options = parser.parse_args(args[:separator])
    cmd = args[separator + 1:]
    if bool(cmd) == bool(options.answer):
        parser.error("choose --answer or -- COMMAND [ARGS...]")
    if options.engine == "godot" and not options.task.startswith("shared-"):
        parser.error("only shared tasks support Godot")
    if any(not math.isfinite(t) or t <= 0 for t in (options.timeout, options.play_limit)):
        parser.error("time limits must be finite and positive")
    row = attempt(**vars(options), command=cmd)
    print(json.dumps(row, ensure_ascii=False))
    return 0 if row["success"] else 1


if __name__ == "__main__":
    sys.exit(main())
