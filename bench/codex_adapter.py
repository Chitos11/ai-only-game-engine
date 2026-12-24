"""Codex exec JSONL adapter. Never write the raw event stream to disk."""
from contextlib import ExitStack, contextmanager
import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import stat
import tempfile

from fixtures import HERE
from gateway import Gateway
from isolation import isolated

QUOTA = re.compile(r"usage[_ ]limit|insufficient_quota|account quota|out of credits|"
                   r"weekly limit|plan limit|no remaining credits", re.I)


def number(value):
    return value if type(value) is int and value >= 0 else None


def parse(output, status, requested):
    """Only persist counts and a corroborated model name, never arbitrary strings."""
    commands = set()
    usage = []
    model = None
    started = quota = error = malformed = False
    for line in output.splitlines():
        if not line.strip():
            continue
        try:
            event = json.loads(line)
            kind = event["type"]
            if not isinstance(kind, str):
                raise ValueError
            if kind in ("thread.started", "turn.started", "turn.completed") and event.get("model") == requested:
                model = requested
            if kind == "turn.started":
                started = True
            if kind in ("item.started", "item.completed"):
                item = event["item"]
                if item["type"] == "command_execution":
                    if not isinstance(item["id"], str):
                        raise ValueError
                    commands.add(item["id"])
            if kind == "turn.completed":
                counts = event.get("usage", {})
                if not isinstance(counts, dict):
                    raise ValueError
                usage.append(counts)
            if kind in ("error", "turn.failed"):
                error = True
                quota |= bool(QUOTA.search(line))
        except (KeyError, TypeError, ValueError, RecursionError):
            malformed = True

    def tokens(key):
        values = [number(u.get(key)) for u in usage]
        if not usage or malformed or None in values:
            return None
        return sum(values)

    reason = "completed"
    if status or malformed or error or not usage:
        reason = "quota" if quota else "service_error"
    return dict(reason=reason, model=model, commands=len(commands) if (started or commands) and not malformed else None,
                tokens=dict(input=tokens("input_tokens"), output=tokens("output_tokens"),
                            cache=tokens("cached_input_tokens")))


def settings():
    # The inner profile needs loopback for VSTest. Only the outer namespace
    # has a relay, and the CLI's child processes must not inherit its credentials.
    options = [
        'forced_login_method="chatgpt"', 'cli_auth_credentials_store="file"',
        'approval_policy="never"', 'allow_login_shell=false',
        'check_for_update_on_startup=false', 'analytics.enabled=false', 'features.memories=false',
        'features.plugins=false', 'features.standalone_web_search=false',
        'features.apps=false', 'features.multi_agent=false', 'features.hooks=false',
        'shell_environment_policy.exclude=["*PROXY*"]',
        'default_permissions="trial"',
        'permissions.trial.filesystem={":root"="read","/work"="write","/tmp"="write",'
        '"/home/test"="write","/session"="deny","/run"="deny"}',
        'permissions.trial.network.enabled=true',
    ]
    return [arg for setting in options for arg in ("-c", setting)]


def sandbox(command):
    return ["/opt/bin/codex", "sandbox", *settings(), "--permission-profile", "trial", "--", *command]


def argv(plan):
    return ["/opt/bin/codex", "exec", "--json", "--ephemeral", "--skip-git-repo-check",
            "--ignore-user-config", "--ignore-rules", "--model", plan["model"],
            "--web-search", "disabled", "--effort", plan["reasoning"], *settings(), "-"]


def private_file(path):
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_uid != os.getuid()
            or info.st_mode & 0o077 or not 0 < info.st_size <= 1024 * 1024):
        raise ValueError("expected a private, single-owner login file")
    return info.st_ino, info.st_mtime_ns, info.st_ctime_ns, info.st_size


@contextmanager
def account(login, scratch, evidence=None):
    """One dedicated file-backed login, serialized even across independent plans."""
    if login.is_symlink() or not login.is_dir():
        raise ValueError("invalid login directory")
    origin = login / "auth.json"
    lock = os.open(login, os.O_DIRECTORY | os.O_RDONLY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        original = private_file(origin)
        home = scratch / "session"
        home.mkdir(mode=0o700)
        staged = home / "auth.json"
        shutil.copy2(origin, staged)
        before = private_file(staged)
        try:
            yield home
        finally:
            if private_file(origin) != original:
                raise RuntimeError("concurrent account change")
            if private_file(staged) != before:
                if evidence is not None:
                    evidence.protect(staged)
                # Codex may rotate its file. Never overwrite a concurrently changed login.
                with tempfile.TemporaryDirectory(dir=login) as swap:
                    updated = Path(swap) / "auth.json"
                    shutil.copy2(staged, updated)
                    private_file(updated)
                    if private_file(origin) != original:
                        raise RuntimeError("concurrent account change")
                    os.replace(updated, origin)
    finally:
        os.close(lock)


def invoke(assets, work, engine, prompt, plan, tool, login, metrics, evidence=None):
    with ExitStack() as stack:
        area = Path(stack.enter_context(tempfile.TemporaryDirectory(dir="/dev/shm")))
        home = stack.enter_context(account(login, area, evidence))
        gateway = None
        if plan["hosts"]:
            gateway = stack.enter_context(Gateway(area, {host: (host, 443) for host in plan["hosts"]},
                                                  evidence=evidence))
        capture = None
        if evidence is not None:
            evidence.protect(home / "auth.json", gateway)
            capture = []
        try:
            proc = isolated(assets, work, engine, argv(plan), stdin=prompt, timeout=plan["timeout"],
                            auth=home, tool=tool, gateway=gateway, capture=capture)
            output = proc.stdout
            data = parse(proc.stdout, proc.returncode, plan["model"])
            data["exit_code"] = proc.returncode
        except TimeoutError:
            # Session keeps the bytes read before the timed-out process was reaped.
            output = capture[0].partition("\n")[2] if capture else ""
            data = dict(reason="timeout", exit_code=None, model=None, commands=None, tokens=None)
    if evidence is not None:
        evidence.output = output
    metrics.write_text(json.dumps({k: data[k] for k in ("model", "commands", "tokens")}))
    return data


def simulator(folder, task, engine, answer):
    """Package the existing calibration command as the fake executable only."""
    if answer not in ("start", "correct"):
        raise ValueError("unsupported calibration")
    login = folder / "mock-login"
    login.mkdir(mode=0o700)
    token = login / "auth.json"
    token.write_text(json.dumps({"fixture": "fake-account-DO-NOT-COPY"}))
    token.chmod(0o600)
    files = {f: (HERE / f).read_text() for f in ("answers.py", "library.py", "solutions.py", "games.py")}
    tool = folder / "simulated"
    tool.write_text("""#!/usr/bin/python3 -I
import io, json, os, runpy, sys, tempfile
from pathlib import Path
assert sys.argv[1] == "exec" and "--json" in sys.argv
model = sys.argv[sys.argv.index("--model") + 1]
assert "/docs" in (prompt := sys.stdin.read())
sys.stdin = io.StringIO(prompt)
print(json.dumps(dict(type="thread.started",model=model)))
print(json.dumps(dict(type="turn.started")))
item = dict(type="command_execution", id="one", command="python3 answers.py")
print(json.dumps(dict(type="item.started", item=item)))
""" + f"files = {files!r}\nsys.argv = ['script',{task!r},{engine!r},{answer!r}]\n" + """
with tempfile.TemporaryDirectory() as scripts:
    for name, source in files.items():
        (Path(scripts) / name).write_text(source)
    try:
        runpy.run_path(str(Path(scripts)/'answers.py'),run_name='__main__')
    except SystemExit as exc:
        if exc.code: raise
print(json.dumps(dict(type="item.completed",item=dict(item,exit_code=0,aggregated_output=""))))
print(json.dumps(dict(type="item.completed",item=dict(type="agent_message",text="Fixture finished."))))
print(json.dumps(dict(type="turn.completed",usage=dict(input_tokens=10,cached_input_tokens=2,output_tokens=3))))
""")
    tool.chmod(0o700)
    return tool, login
