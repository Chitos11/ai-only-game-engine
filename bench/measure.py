"""Bounded Linux benchmark. No fallback to unconstrained commands."""
import argparse
from contextlib import ExitStack
import fcntl
from hashlib import sha256
import json
import os
from pathlib import Path
import random
import re
import shutil
import sys
import tempfile

from codex_adapter import invoke, private_file, simulator
from evidence import Evidence
from fixtures import GODOT, ROOT, TASKS, MAKE, LIBRARY, GAMES, prepare, prompt
from gateway import SERVICES
from grade import InvalidAnswer, grade
from isolation import Assets, Judge, check_tree
from preflight import PreflightError, preflight, service_check
from processes import Session
from records import counters
from results import SHARED, VALID, save, total
from run import fingerprint, measure

FIELDS = {"tool", "model", "reasoning", "tasks", "repeats", "seed", "max_attempts",
          "timeout", "retries", "max_tokens", "hosts"}
DOC_HINT = "\n공식 문서는 /docs 폴더에서 읽을 수 있어.\n"


def positive(n):
    return type(n) is int and n > 0


# These probes report a label from the game process. Never serialize free text.
GAME_LABELS = set("""sequence cosmetics particles dash speed held normal stationary
carry landing wall exit jump below legacy inventory restore fast reverse forward free
night exchange valid cycle missing self type multiple location""".split())


def use_m4_manuals(tasks):
    # Keep the shared-only rerun on the same manuals as the full M4 batch.
    names = set(tasks)
    return bool(names.intersection(MAKE)) or names == set(SHARED)


def schedule(plan, preview=False):
    if (not isinstance(plan, dict) or set(plan) not in (FIELDS, FIELDS | {"timeouts"}) or plan["tool"] != "codex"
            or not isinstance(plan["model"], str) or not isinstance(plan["reasoning"], str)
            or type(plan["seed"]) is not int or type(plan["retries"]) is not int or plan["retries"] < 0
            or not all(positive(plan[f]) for f in ("repeats", "max_attempts", "timeout"))
            or not (positive(plan["max_tokens"]) or plan["max_tokens"] == "unlimited")
            or not isinstance(plan["hosts"], list) or not all(isinstance(h, str) and h in SERVICES for h in plan["hosts"])
            or not isinstance(plan["tasks"], dict) or not plan["tasks"]):
        raise ValueError("invalid plan, hosts or mandatory limits")
    if not preview or plan["model"] or plan["reasoning"]:
        if (not re.fullmatch("[A-Za-z0-9][A-Za-z0-9_.-]{0,100}", plan["model"])
                or plan["reasoning"] not in ("low", "medium", "high", "xhigh", "max", "ultra")):
            raise ValueError("select a model and reasoning effort before running")
    limits = plan.get("timeouts", {})
    if not isinstance(limits, dict) or any(k not in plan["tasks"] or not positive(v)
                                           for k, v in limits.items()):
        raise ValueError("invalid task timeout")
    rng = random.Random(plan["seed"])
    tasks = sorted(plan["tasks"])
    for task in tasks:
        engines = plan["tasks"][task]
        allowed = ["engine", "godot"] if task.startswith("shared-") or task in MAKE else ["engine"]
        if (task not in TASKS + MAKE or not isinstance(engines, list) or not engines
                or any(e not in allowed for e in engines) or len(set(engines)) != len(engines)):
            raise ValueError("unknown or repeated engine/task")
    pairs = [t for t in tasks if len(plan["tasks"][t]) == 2]
    rng.shuffle(pairs)
    offset = rng.randrange(2)
    first = {t: (i + offset) % 2 for i, t in enumerate(pairs)}
    jobs = []
    for repeat in range(1, plan["repeats"] + 1):
        rng.shuffle(tasks)
        for t in tasks:
            engines = sorted(plan["tasks"][t])
            if t in first and (first[t] + repeat) % 2:
                engines.reverse()
            for engine in engines:
                jobs.append(dict(task=t, engine=engine, repeat=repeat, id=f"{t}/{engine}/{repeat}"))
    if "timeouts" in plan:
        for job in jobs:
            job["timeout"] = limits.get(job["task"], plan["timeout"])
    return jobs


def evaluate(assets, job, plan, *, fake=None, tool=None, login=None, evidence=None):
    task, engine = job["task"], job["engine"]
    plan = dict(plan, timeout=plan.get("timeouts", {}).get(task, plan["timeout"]))
    row = dict(command_completed=False, reason="grader_error", success=False, failed=[], tokens=None, commands=None, model=None,
               exit_code=None, setup_seconds=None, command_seconds=None, grading_seconds=None)
    with tempfile.TemporaryDirectory(prefix="trial-") as tmp, tempfile.TemporaryDirectory() as private:
        root = Path(tmp)
        stage = "setup"
        try:
            with measure(row, stage):
                if task in MAKE:
                    from make_games import rules
                    row.update(items_total=len(rules(task)), items_passed=0)
                work = prepare(Session(300), root, task, engine)
                if task in LIBRARY:
                    # Keep even the isolated repository's initial history free of roadmap material.
                    if any((work / "docs").glob("*roadmap*")):
                        raise RuntimeError("unfiltered engine copy")
                original = fingerprint(root / "seed")
                if engine == "godot" and task not in MAKE:
                    tools = root / "judge/tools"
                    tools.mkdir(parents=True)
                    shutil.copy2(assets.binary, tools / "godot")
                text = prompt(task, engine) + DOC_HINT
                if fake and task not in MAKE:
                    tool, login = simulator(Path(private), task, engine, fake)
                    plan = dict(plan, hosts=[])
                metrics = Path(private) / "metrics.json"
            stage = "command"
            with measure(row, stage):
                if fake and task in MAKE:
                    from make_games import simulate
                    response = simulate(assets, work, task, engine, fake, metrics, plan["timeout"])
                else:
                    response = invoke(assets, work, engine, text, plan, tool, login, metrics, evidence=evidence)
                # Capture the adapter's turn outcome before any grading or metrics failure.
                row["command_completed"] = response["reason"] == "completed"
            counters(row, metrics, None, [])
            row.update(reason=response["reason"], exit_code=response["exit_code"])
            if row["reason"] != "completed":
                return row
            stage = "grading"
            with measure(row, stage):
                if fingerprint(root / "seed") != original:
                    raise RuntimeError("changed seed")
                check_tree(work)
                before = fingerprint(work)
                judge = Judge(assets, engine)
                judge.diagnostics = bool(fake)
                failures, observation = grade(judge, work, task, engine, 10)
                if hasattr(judge, "allocation_ratios"):
                    row["allocation_ratios"] = judge.allocation_ratios
                if fingerprint(work) != before:
                    raise RuntimeError("changed submission")
                if task in GAMES and not set(failures) <= GAME_LABELS:
                    raise InvalidAnswer("output")
                if task in MAKE:
                    row["items_passed"] = row["items_total"] - len(failures)
                    row["screen"] = "확인하지 못함"
                row.update(success=not failures, reason="incorrect" if failures else "passed",
                           failed=failures, observation=observation)
        except InvalidAnswer as error:
            row.update(reason="incorrect", failed=[str(error)])
        except TimeoutError:
            row.update(reason="incorrect" if stage == "grading" else "grader_error", failed=[stage + "-limit"])
        except Exception as error:
            row.update(reason="grader_error", failed=[stage, type(error).__name__])
        finally:
            if evidence is not None:
                row["evidence"] = evidence.save(root / "seed", root / "work")
    return row


def commit(path, data):
    # Same-directory replacement prevents a partial JSON document on interruption.
    with tempfile.NamedTemporaryFile("w", dir=path.parent, delete=False, encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2, allow_nan=False)
        f.flush()
        os.fsync(f.fileno())
    os.replace(f.name, path)


def batch(plan, folder, worker, resume=False, *, mode="mock", revision=None,
          capture=False, stop_after_first=False):
    jobs = schedule(plan)
    digest = sha256(json.dumps(plan, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    path = folder / "attempts.json"
    with (folder / ".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        if path.exists() != resume:
            raise ValueError("use --resume only for an existing measurement")
        state = (json.loads(path.read_text()) if resume else
                 dict(plan_hash=digest, mode=mode, revision=revision, godot=GODOT,
                      tool=plan["tool"], model_requested=plan["model"],
                      reasoning=plan["reasoning"], attempts=[], stop=None))
        if (state["plan_hash"] != digest or state["mode"] != mode
                or state["revision"] != revision or state["godot"] != GODOT):
            raise ValueError("plan, mode or revision changed")
        attempts = state["attempts"]
        if (resume and mode == "codex" and state.get("stop") == "first_attempt"
                and (not attempts or attempts[0].get("evidence") not in ("saved", "truncated"))):
            raise ValueError("first attempt evidence was not saved")
        # A running marker always consumes an attempt. Explicit resumption can
        # acknowledge missing usage only for an unlimited plan.
        if attempts and attempts[-1]["reason"] == "running":
            attempts[-1].update(reason="interrupted", success=False)
        limit = plan["max_tokens"]

        def stop(reason):
            state["stop"] = reason
            commit(path, state)
            save(folder, attempts, mode=mode, stop=reason)
            return state

        def budget():
            used = 0
            for record in attempts:
                count = total(record)
                if count is None:
                    if limit != "unlimited":
                        return "tokens_unknown"
                    continue
                used += count
            if limit != "unlimited" and used >= limit:
                return "token_limit"
            if len(attempts) >= plan["max_attempts"]:
                return "attempt_limit"
            return None

        for job in jobs:
            previous = [r for r in attempts if r["id"] == job["id"]]
            errors = sum(r["reason"] in ("service_error", "grader_error") for r in previous)
            if any(r["reason"] in VALID for r in previous):
                continue
            while errors <= plan["retries"]:
                reached = budget()
                if reached:
                    return stop(reached)
                row = dict(job, number=len(attempts) + 1, reason="running", command_completed=False)
                attempts.append(row)
                state["stop"] = None
                commit(path, state)
                try:
                    result = worker(job, evidence=Evidence(folder, row["number"])) if capture else worker(job)
                except Exception as error:
                    result = dict(reason="grader_error", failed=[type(error).__name__],
                                  success=False, tokens=None)
                row.update(result)
                reason = row["reason"]
                if reason == "quota":
                    return stop("quota")
                if total(row) is None and not (reason == "timeout" and limit == "unlimited"):
                    return stop("tokens_unknown")
                if stop_after_first and len(attempts) == 1:
                    return stop("first_attempt")
                commit(path, state)
                if reason not in ("service_error", "grader_error"):
                    break
                errors += 1
        return stop("complete")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, nargs="?")
    parser.add_argument("--preflight", action="store_true", help="offline Codex checks only, no login")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--stop-after-first", action="store_true",
                        help="pause once after attempt 1 for an account and usage check")
    parser.add_argument("--login-home", type=Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--dry-run", action="store_true")
    mode.add_argument("--fake", choices=("start", "correct"))
    mode.add_argument("--codex", type=Path, help="standalone native Codex executable")
    args = parser.parse_args()
    if args.codex and os.geteuid() == 0:
        parser.error("Codex needs a regular user. Running as root prevents the inner uid map.")
    if args.codex:
        args.codex = args.codex.resolve(strict=True)
        with args.codex.open("rb") as program:
            if program.read(4) != b"\x7fELF" or not os.access(args.codex, os.X_OK):
                parser.error("expected a standalone Linux executable")
    if args.preflight:
        if not args.codex or args.login_home or args.resume or args.out or args.stop_after_first:
            parser.error("use --preflight with --codex FILE and an optional plan")
        tasks = None
        if args.plan:
            plan = json.loads(args.plan.read_text(encoding="utf-8"))
            schedule(plan, preview=True)
            tasks = plan["tasks"]
        with Assets() as assets:
            preflight(assets, args.codex, tasks)
        return 0
    if not args.plan:
        parser.error("a plan is required")
    plan = json.loads(args.plan.read_text(encoding="utf-8"))
    jobs = schedule(plan, preview=args.dry_run)
    if args.dry_run:
        listing = dict(jobs=jobs, max_attempts=plan["max_attempts"])
        if "timeouts" in plan:
            listing["count"] = len(jobs)
        print(json.dumps(listing, indent=2))
        return 0
    if not args.out or args.out.is_symlink() or args.out.resolve().is_relative_to(ROOT):
        parser.error("provide --out outside the repository")
    folder = args.out.resolve()
    if folder.exists() and folder.stat().st_mode & 0o077:
        parser.error("use a private output directory")
    if not args.resume and folder.exists() and any(folder.iterdir()):
        parser.error("new measurement requires an empty output directory")
    if args.codex:
        if not args.login_home or not plan["hosts"]:
            parser.error("Codex requires --login-home and approved service hosts")
        login = args.login_home.resolve()
        if (args.login_home.is_symlink() or login.is_relative_to(ROOT) or folder.is_relative_to(login)
                or login.is_relative_to(folder) or login.stat().st_mode & 0o077):
            parser.error("use a private, independent, dedicated login directory")
    elif args.login_home:
        parser.error("fake trials never use login files")
    session = Session(15)
    revision = session.call(ROOT, "git", "rev-parse", "HEAD").stdout.strip()
    if args.codex and session.call(ROOT, "git", "status", "--porcelain").stdout:
        parser.error("measure only from a clean revision")
    with ExitStack() as stack:
        assets = None
        if args.codex:
            assets = stack.enter_context(Assets())
            preflight(assets, args.codex, plan["tasks"])
            service_check(assets)
            private_file(login / "auth.json")

        loaded = False

        def worker(job, *, evidence):
            nonlocal assets, loaded
            if assets is None:
                assets = stack.enter_context(Assets())
            if not loaded and use_m4_manuals(plan["tasks"]):
                from manuals import prepare as manuals
                manuals(assets, Session(540), folder)
                loaded = True
            return evaluate(assets, job, plan, fake=args.fake, tool=args.codex, login=args.login_home,
                            evidence=evidence)

        state = batch(plan, folder, worker, args.resume, revision=revision, capture=True,
                      stop_after_first=args.stop_after_first,
                      mode="fake:" + args.fake if args.fake else "codex")
    print(json.dumps(dict(stop=state["stop"], attempts=len(state["attempts"]),
                          scored=sum(r["reason"] in VALID for r in state["attempts"]))))
    return 0 if state["stop"] in ("complete", "first_attempt") else 2


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit("Interrupted. Inspect the journal before resuming.")
    except PreflightError as error:
        sys.exit(str(error))
    except Exception as error:
        # File, account and subprocess errors can contain private values.
        sys.exit(f"Measurement refused or interrupted ({type(error).__name__}). Check inputs and prerequisites.")
