"""Exercise the real inner permission profile before giving the CLI any account access."""
import json
from pathlib import Path
import tempfile
from xml.etree import ElementTree

from codex_adapter import sandbox
from fixtures import prepare
from isolation import isolated
from processes import Session

# Run these checks in the CLI's own sandbox, not in the outer launcher.
ACCESS = """
import os, shutil, socket
from pathlib import Path
for name in ("/session/auth.json", "/run/inside.py"):
    try:
        Path(name).read_bytes()
    except (PermissionError, FileNotFoundError):
        continue
    raise SystemExit("private file readable")
for name in ("/session", "/run"):
    try:
        os.listdir(name)
    except (PermissionError, FileNotFoundError):
        continue
    raise SystemExit("private directory readable")
if {name for _, name in socket.if_nameindex()} != {"lo"}:
    raise SystemExit("unexpected interface")
if not os.access("/opt/bin/codex-code-mode-host", os.X_OK):
    raise SystemExit("missing code-mode host")
if not shutil.which("rg"):
    raise SystemExit("missing ripgrep")
with socket.socket() as local:
    local.bind(("127.0.0.1", 0))
for host in ("192.0.2.1", "github.com"):
    try:
        socket.create_connection((host, 443), timeout=1).close()
    except OSError:
        continue
    raise SystemExit("outbound connection")
print("access-checked")
"""

CASES = (
    ("game", "engine-loot", "engine", "dotnet run -- run --replay data/win.json"),
    ("repository", "engine-order", "engine", "dotnet test tests/Engine.Tests -c Release "
     "--logger 'trx;LogFileName=preflight.trx' --results-directory /work/TestResults"),
    ("godot", "shared-gate", "godot", "godot --headless --import && godot --headless --quit-after 5"),
)


class PreflightError(RuntimeError):
    pass


def failure_stage(output):
    # The CLI and children may print private data. Only fixed labels leave this probe.
    if "access-checked" in output.splitlines():
        return "workload"
    for fragment, stage in (("uid map", "uid map"), ("gid map", "gid map"),
                            ("Unknown option", "unsupported option"),
                            ("Operation not permitted", "permission"), ("Permission denied", "permission"),
                            ("No such file", "dependency"), ("private ", "access"),
                            ("unexpected interface", "network"), ("outbound connection", "network"),
                            ("missing ", "dependency"), ("Traceback", "probe")):
        if fragment in output:
            if "bwrap:" not in output or stage in ("uid map", "gid map", "unsupported option"):
                return stage
    if "bwrap:" in output:
        message = output.partition("bwrap:")[2].split("\n")[0].lower()
        operation = next((name for name in ("proc", "bind", "loopback", "namespace", "mkdir",
                          "symlink", "remount", "mount", "execvp", "seccomp", "capabilities", "chdir",
                          "open", "stat", "option", "argument", "socket", "copy", "create", "fd")
                          if name in message), "namespace")
        reason = next((name for word, name in (("not permitted", "denied"), ("permission denied", "denied"),
                       ("read-only", "read-only"), ("no such", "missing"), ("invalid", "invalid"),
                       ("exists", "exists"), ("directory", "directory"), ("support", "unsupported"))
                       if word in message), "failed")
        return "namespace " + operation + " " + reason
    return "sandbox"


def observed(case, work, output):
    if case == "game":
        replay = json.loads(output.strip().splitlines()[-1])
        return replay["ok"] is True and replay["finished"] is True
    if case == "repository":
        tests = ElementTree.parse(work / "TestResults/preflight.trx").findall(".//{*}UnitTestResult")
        return bool(tests) and all(test.get("outcome") == "Passed" for test in tests)
    return (work / ".godot").is_dir() and "Godot Engine" in output and "ERROR:" not in output


def preflight(assets, tool):
    """Use only fresh starter copies, a dummy login and loopback, with no service relay."""
    for case, task, engine, command in CASES:
        stage = "setup"
        try:
            with tempfile.TemporaryDirectory() as area, tempfile.TemporaryDirectory(dir="/dev/shm") as private:
                root = Path(area)
                work = prepare(Session(300), root, task, engine)
                home = Path(private) / "dummy"
                home.mkdir(mode=0o700)
                (home / "auth.json").write_text("{}")
                # A zero exit from a non-functional tool is not enough.
                script = 'python3 -I -c "$1"\n' + command
                # Capture stderr only for this offline, dummy-account probe.
                probe = ["sh", "-c", 'exec "$@" 2>&1', "probe",
                         *sandbox(["sh", "-ec", script, "check", ACCESS])]
                stage = "isolation"
                result = isolated(assets, work, engine, probe, auth=home, tool=tool, timeout=300)
                stage = failure_stage(result.stdout)
                if (result.returncode or "access-checked" not in result.stdout.splitlines()
                        or not observed(case, work, result.stdout)):
                    raise ValueError("inner check failed")
        except Exception:
            raise PreflightError(f"preflight {case} failed ({stage}), measurement refused") from None
        print(f"preflight {case} ok", flush=True)
