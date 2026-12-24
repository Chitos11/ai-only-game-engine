"""Loopback-only CONNECT fixtures. Never use a real account or external service."""
import base64
import contextlib
import http.server
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from check_measure import sample
from evidence import Evidence, encode
from gateway import Gateway, SERVICES
from isolation import identity, isolated
from preflight import PreflightError

USER, PASSWORD = "fixture-user", "tiny:key"
BASIC = base64.b64encode(f"{USER}:{PASSWORD}".encode()).decode()
ROUTES = {host: (host, 443) for host in SERVICES}


class Endpoint(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_CONNECT(self):
        s = self.server
        proof = self.headers.get("Proxy-Authorization")
        s.seen.append((self.path, proof == "Basic " + BASIC if s.auth else proof is None))
        if s.mode == "silent":
            time.sleep(1)
            return
        if s.mode == "malformed":
            self.connection.sendall(b"junk 200 OK\r\n\r\n")
            return
        if s.mode == "refuse" or not s.seen[-1][1]:
            self.send_error(407 if s.auth else 403, PASSWORD)
            return
        self.send_response_only(200)
        self.end_headers()
        with contextlib.suppress(OSError), s.ctx.wrap_socket(self.connection, server_side=True) as conn:
            conn.settimeout(3)
            if conn.recv(1):
                s.content = True


class ProxyTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        area = tempfile.TemporaryDirectory()
        cls.addClassCleanup(area.cleanup)
        root = Path(area.name)
        cls.ca = root / "test.pem"
        key = root / "test.key"
        # Ephemeral, trusted only inside the mock fixture.
        subprocess.run(["openssl", "req", "-newkey", "rsa:2048", "-nodes", "-x509", "-days", "1",
                        "-subj", "/CN=fixture", "-addext", "subjectAltName=" +
                        ",".join("DNS:" + h for h in sorted(SERVICES)),
                        "-keyout", key, "-out", cls.ca], check=True, capture_output=True)
        cls.ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        cls.ctx.load_cert_chain(cls.ca, key)

    def setUp(self):
        area = tempfile.TemporaryDirectory()
        self.addCleanup(area.cleanup)
        self.root = root = Path(area.name)
        identity(root)
        for name in ("work", "godot", "seed", "out"):
            (root / name).mkdir(mode=0o700)
        self.assets = SimpleNamespace(root=root, binary=Path(sys.executable).resolve())
        self.auth = root / "fixture.json"
        self.auth.write_text(json.dumps({"value": "fixture-account-reference"}))

    @contextlib.contextmanager
    def proxy(self, mode="ok", auth=False, trusted=True, lower=False):
        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Endpoint) as server:
            server.mode, server.auth, server.ctx = mode, auth, self.ctx
            server.seen, server.content = [], False
            thread = threading.Thread(target=server.serve_forever, args=(.02,), daemon=True)
            thread.start()
            user = USER + ":tiny%3Akey@" if auth else ""
            url = f"http://{user}127.0.0.1:{server.server_port}"
            env = {"HTTPS_PROXY": "", "https_proxy": "", "CODEX_CA_CERTIFICATE": "",
                   "REQUESTS_CA_BUNDLE": "", "CURL_CA_BUNDLE": "",
                   "SSL_CERT_FILE": str(self.ca) if trusted else ""}
            env["https_proxy" if lower else "HTTPS_PROXY"] = url
            native = socket.create_connection
            seen = []

            def loopback_only(address, *args, **kwargs):
                seen.append(address)
                if address != server.server_address:
                    raise OSError("unexpected direct connection")
                return native(address, *args, **kwargs)

            try:
                with patch.dict(os.environ, env), patch("gateway.socket.create_connection", loopback_only):
                    yield server
            finally:
                server.shutdown()
                thread.join(2)
                self.assertTrue(all(target == server.server_address for target in seen))

    def test_direct_only_without_proxy_and_idle_timeout(self):
        from gateway import Proxy, relay
        target = ("chatgpt.com", 443)
        left, right = socket.socketpair()
        with left, right, patch.dict(os.environ, HTTPS_PROXY="", https_proxy=""), \
                patch("gateway.socket.create_connection", return_value=left) as connect:
            with Proxy().tunnel(target) as upstream, patch("gateway.select.select", return_value=([], [], [])) as wait:
                self.assertEqual(relay(upstream, right), "idle")
                self.assertEqual(wait.call_args.args[-1], 600)
            self.assertEqual(connect.call_args.args[0], target)

    def test_verified_connect(self):
        from preflight import service_check
        for auth in (False, True):
            with self.subTest(auth=auth), self.proxy(auth=auth, lower=auth) as server:
                service_check(self.assets)
                self.assertCountEqual(server.seen, [(h + ":443", True) for h in SERVICES])
                self.assertFalse(server.content)

    def test_rejected_no_fallback(self):
        from preflight import service_check
        for mode, trusted, label in (("refuse", True, "proxy_refused"), ("silent", True, "connect_failed"),
                                     ("malformed", True, "proxy_refused"), ("ok", False, "certificate")):
            with self.subTest(mode=mode), self.proxy(mode, True, trusted) as server, \
                    patch("gateway.CONNECT_TIMEOUT", .35):
                with self.assertRaises(PreflightError) as caught:
                    service_check(self.assets)
                self.assertTrue(server.seen)
                self.assertIn(label, str(caught.exception))
                self.assertFalse(any(v in str(caught.exception) for v in (USER, PASSWORD, BASIC, "127.0.0.1")))

    def test_invalid_proxy_configuration(self):
        from preflight import service_check
        for url in ("socks5://fixture-user:tiny@localhost", "http://fixture-user:tiny@bad:port",
                    "http://proxy/path", "http://user@proxy", "http://a:bad%xx@proxy"):
            with self.subTest(), patch.dict(os.environ, HTTPS_PROXY=url), patch("preflight.isolated") as run:
                with self.assertRaisesRegex(PreflightError, "proxy") as caught:
                    service_check(self.assets)
                run.assert_not_called()
                self.assertNotIn(url, str(caught.exception))

    def test_isolation_and_forbidden_host(self):
        with self.proxy(auth=True) as server:
            stats = {}
            with Gateway(self.root, ROUTES, counts=stats) as link:
                code = """
import os, socket, urllib.parse
p=urllib.parse.urlsplit(os.environ['HTTPS_PROXY'])
assert p.username=='trial' and p.hostname=='127.0.0.1'
assert os.statvfs(os.environ['CODEX_CA_CERTIFICATE']).f_flag & os.ST_RDONLY
# Emit only hashes of the synthetic environment's fields, never the relay key.
import hashlib
for value in os.environ.values():
    print(hashlib.sha256(value.encode()).hexdigest())
for host, expected in [('else.invalid',b'403'),('chatgpt.com',b'407')]:
    with socket.create_connection((p.hostname,p.port),timeout=2) as c:
        c.sendall(('CONNECT '+host+':443 HTTP/1.1\\r\\n\\r\\n').encode())
        assert c.recv(1024).split()[1]==expected
"""
                p = isolated(self.assets, self.root / "work", "godot", ["python3", "-I", "-c", code], gateway=link)
                self.assertEqual(p.returncode, 0)
                import hashlib
                hashes = p.stdout.splitlines()
                for value in (USER, PASSWORD, BASIC, "tiny%3Akey", str(self.ca), os.environ["HTTPS_PROXY"]):
                    self.assertNotIn(hashlib.sha256(value.encode()).hexdigest(), hashes)
            self.assertEqual(server.seen, [])
            self.assertEqual(stats["else.invalid"], {"host_denied": 1})
            self.assertEqual(stats["chatgpt.com"], {"auth_failed": 1})

    def test_private_errors(self):
        with self.proxy(auth=True):
            for n, secret in enumerate(("", USER, PASSWORD, "tiny%3Akey", BASIC,
                                        os.environ["HTTPS_PROXY"], "fixture-account-reference"), 1):
                with self.subTest(n=n):
                    e = Evidence(self.root / "out", n)
                    with Gateway(self.root, ROUTES, evidence=e) as link:
                        e.protect(self.auth, link)
                        e.output = "\n".join(map(json.dumps, (
                            dict(type="error", message="timeout"),
                            dict(type="turn.failed", error=dict(message="refused" + "한" * 5000 + secret)))))
                    status = e.save(self.root / "seed", self.root / "work")
                    path = self.root / "out" / f"attempt-{n:04d}.json"
                    if secret:
                        self.assertEqual(status, "withheld")
                        self.assertFalse(path.exists())
                    else:
                        self.assertEqual(status, "truncated")
                        data = json.loads(path.read_bytes())
                        self.assertLessEqual(len(encode(data["errors"])), 4096)
                        self.assertIn("timeout", data["errors"])
                        self.assertIn("turn.failed", data["errors"])
                        self.assertIn("refused", data["errors"])

    def test_check_before_account_and_journal(self):
        import measure
        plan = self.root / "plan.json"
        plan.write_text(json.dumps(sample()))
        out = self.root / "results"
        for resume in (False, True):
            args = ["measure.py", str(plan), "--out", str(out), "--codex", sys.executable,
                    "--login-home", str(self.root / "seed")]
            if resume:
                out.mkdir(mode=0o700)
                (out / "attempts.json").write_text("untouched")
                args += ["--resume"]
            with patch.object(sys, "argv", args), patch("measure.Assets"), patch("measure.preflight"), \
                    patch("measure.Session") as session, patch("os.geteuid", return_value=1000), \
                    patch("measure.private_file") as login, patch("measure.batch") as batch, \
                    patch("measure.service_check", side_effect=PreflightError("certificate")) as check:
                session.return_value.call.return_value.stdout = ""
                with self.assertRaises(PreflightError):
                    measure.main()
                check.assert_called_once()
                login.assert_not_called()
                batch.assert_not_called()
                if resume:
                    self.assertEqual((out / "attempts.json").read_text(), "untouched")
                else:
                    self.assertFalse(out.exists())


if __name__ == "__main__":
    unittest.main(verbosity=2)
