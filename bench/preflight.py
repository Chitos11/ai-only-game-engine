"""Exercise the real inner permission profile before giving the CLI any account access."""
import json
from pathlib import Path
import tempfile
import time
from xml.etree import ElementTree

from codex_adapter import sandbox
from fixtures import MAKE, prepare
from isolation import isolated
from processes import Session

# Run these checks in the CLI's own sandbox, not in the outer launcher.
ACCESS = """
import os, shutil, socket, subprocess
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
if not shutil.which("mktemp"):
    raise SystemExit("missing mktemp")
for args in (["mktemp"], ["mktemp", "-d"]):
    result = subprocess.run(args, capture_output=True, text=True, timeout=5)
    dest = Path(result.stdout.strip())
    directory = "-d" in args
    if (result.returncode or dest.parent != Path("/tmp") or dest.is_symlink()
            or not (dest.is_dir() if directory else dest.is_file())):
        raise SystemExit("missing mktemp output")
    if directory:
        dest.rmdir()
    else:
        dest.unlink()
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
    ("render", "make-arena", "engine", "dotnet run -- render --ticks 3 --out frame.png"),
    ("godot", "shared-gate", "godot", "godot --headless --import && godot --headless --quit-after 5"),
)


class PreflightError(RuntimeError):
    pass


def failure_stage(output):
    # The CLI and children may print private data. Only fixed labels leave this probe.
    if "access-checked" in output.splitlines():
        return "workload"
    message = output.lower()
    for fragment, stage in (("uid map", "uid map"), ("gid map", "gid map"),
                            ("no permissions to create", "namespace creation denied"),
                            ("nesting depth", "namespace nesting limit"),
                            ("creating new namespace", "namespace creation"),
                            ("failed to make / slave", "mount propagation"),
                            ("unknown option", "unsupported option"), ("mount proc", "proc denied"),
                            ("bind mount: no such file", "bind missing"), ("bind mount", "bind mount"),
                            ("setting up", "sandbox setup"), ("newroot", "sandbox root"),
                            ("loopback:", "local interface"), ("read-only", "read-only mount"),
                            ("bwrap: operation not permitted", "namespace denied"),
                            ("not permitted", "permission"), ("permission denied", "permission"),
                            ("no such file", "dependency"), ("private ", "access"),
                            ("unexpected interface", "network"), ("outbound connection", "network"),
                            ("missing ", "dependency"), ("traceback", "probe"), ("bwrap:", "namespace")):
        if fragment in message:
            return stage
    return "sandbox"


def observed(case, work, output):
    if case == "game":
        replay = json.loads(output.strip().splitlines()[-1])
        return replay["ok"] is True and replay["finished"] is True
    if case == "render":
        frame = work / "frame.png"
        return (frame.is_file() and frame.read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
                and json.loads(output.strip().splitlines()[-1])["ok"] is True)
    if case == "repository":
        tests = ElementTree.parse(work / "TestResults/preflight.trx").findall(".//{*}UnitTestResult")
        return bool(tests) and all(test.get("outcome") == "Passed" for test in tests)
    return (work / ".godot").is_dir() and "Godot Engine" in output and "ERROR:" not in output


def preflight(assets, tool, tasks=None):
    """Use only fresh starter copies, a dummy login and loopback, with no service relay."""
    for case, task, engine, command in CASES:
        if case == "repository" and tasks and set(tasks).issubset(MAKE):
            continue
        started = time.monotonic()
        stage = "setup"
        try:
            with tempfile.TemporaryDirectory() as area, tempfile.TemporaryDirectory(dir="/dev/shm") as private:
                root = Path(area)
                work = prepare(Session(300), root, task, engine)
                home = Path(private) / "dummy"
                home.mkdir(mode=0o700)
                (home / "auth.json").write_text("{}")
                # Capture stderr only for this offline, dummy-account probe.
                script = 'python3 -I -c "$1"\n' + command
                probe = ["sh", "-c", 'exec "$@" 2>&1', "probe",
                         *sandbox(["sh", "-ec", script, "check", ACCESS])]
                stage = "isolation"
                # This offline copy includes a cold build and the whole repository test suite.
                # Pilot jobs keep the deadlines in their measurement plan.
                timeout = 900 if case == "repository" else 300
                result = isolated(assets, work, engine, probe, auth=home, tool=tool, timeout=timeout)
                stage = failure_stage(result.stdout)
                if (result.returncode or "access-checked" not in result.stdout.splitlines()
                        or not observed(case, work, result.stdout)):
                    raise ValueError("inner check failed")
        except Exception as error:
            if isinstance(error, TimeoutError):
                stage = "timeout"
            elapsed = time.monotonic() - started
            raise PreflightError(f"preflight {case} failed ({stage}) after {elapsed:.3f}s, measurement refused") from None
        print(f"preflight {case} ok in {time.monotonic() - started:.3f}s", flush=True)


# The launcher has generated a loopback-only proxy. CONNECT to it using the
# ephemeral relay key; no service request, account file or real CLI is needed.
TLS_CHECK = """
import base64, http.client, os, ssl, sys, urllib.parse
proxy = urllib.parse.urlsplit(os.environ['HTTPS_PROXY'])
assert proxy.hostname == '127.0.0.1' and proxy.username == 'trial'
proof = base64.b64encode((proxy.username + ':' + proxy.password).encode()).decode()
ctx = ssl.create_default_context()
if os.getenv('CODEX_CA_CERTIFICATE'):
    ctx.load_verify_locations(os.environ['CODEX_CA_CERTIFICATE'])
for host in sys.argv[1:]:
    client = http.client.HTTPSConnection(proxy.hostname, proxy.port, timeout=35, context=ctx)
    client.set_tunnel(host, 443, headers={'Proxy-Authorization': 'Basic ' + proof})
    try:
        client.connect()
        print(host, 'ok', flush=True)
    except ssl.SSLCertVerificationError:
        print(host, 'certificate', flush=True)
    except OSError:
        print(host, 'connection', flush=True)
    finally:
        client.close()
"""


def service_check(assets):
    """Check both approved destinations before opening a login or attempt journal."""
    from gateway import Gateway, ProxyError, SERVICES

    counts = {}
    try:
        with tempfile.TemporaryDirectory() as work, tempfile.TemporaryDirectory(dir="/dev/shm") as area:
            with Gateway(Path(area), {h: (h, 443) for h in SERVICES}, counts=counts) as link:
                result = isolated(assets, Path(work), "godot",
                                  ["python3", "-I", "-c", TLS_CHECK, *sorted(SERVICES)],
                                  gateway=link, timeout=90)
    except ProxyError as error:
        raise PreflightError(str(error)) from None
    except Exception:
        raise PreflightError("service preflight failed (sandbox or certificate bundle)") from None

    # Never report arbitrary stderr, headers, proxy names or rejected hostnames.
    lines = result.stdout.splitlines()
    failures = []
    for host in sorted(SERVICES):
        stats = counts.get(host, {})
        if f"{host} ok" in lines and stats.get("connected"):
            continue
        reason = "certificate" if f"{host} certificate" in lines else "connection"
        for label in ("proxy_refused", "dns_failed", "connect_failed", "name_mismatch", "auth_failed"):
            if stats.get(label):
                reason = label
                break
        failures.append(f"{host} {reason}")
    if failures or result.returncode:
        raise PreflightError("service preflight failed " + ", ".join(failures))
    print("preflight service TLS ok", flush=True)
