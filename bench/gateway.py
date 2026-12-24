"""A CONNECT allowlist outside the trial's network namespace. No request logging."""
import base64
import contextlib
import ipaddress
import os
import re
import secrets
import select
import socket
import socketserver
import ssl
import threading
import time
import urllib.parse

# A plan can narrow this set but cannot point the relay at an arbitrary server.
SERVICES = {"chatgpt.com", "auth.openai.com"}


CONNECT_TIMEOUT = 15
IDLE_TIMEOUT = 600
HOST = re.compile(r"[a-zA-Z0-9](?:[a-zA-Z0-9.-]{0,251}[a-zA-Z0-9])?")


class ProxyError(ValueError):
    """Only fixed configuration messages may leave the host."""


class ProxyRefused(OSError):
    pass


class Proxy:
    """Host-side HTTP CONNECT only. Never forward the upstream URL to the tool."""
    def __init__(self):
        raw = os.getenv("HTTPS_PROXY") or os.getenv("https_proxy")
        self.address = None
        self.proof = None
        self.private = set()
        if not raw:
            return
        try:
            self.configure(raw)
        except (ValueError, UnicodeError):
            # Do not propagate urllib's errors, even in tracebacks.
            raise ProxyError("unsupported proxy format (expected http:// with optional Basic login)") from None

    def configure(self, raw):
        url = urllib.parse.urlsplit(raw)
        if (url.scheme != "http" or not url.hostname or url.path not in ("", "/")
                or url.query or url.fragment or url.port == 0 or url.netloc.endswith(":")
                or re.search(r"[\x00-\x20\x7f\\?#]|%(?![a-fA-F0-9]{2})", raw)
                or url.netloc.count("@") > 1 or "%" in url.hostname):
            raise ValueError
        host = url.hostname
        if ":" in host:
            ipaddress.IPv6Address(host)
        elif not HOST.fullmatch(host):
            raise ValueError
        self.address = (host, url.port or 80)
        self.private.update((raw, url.netloc, url.netloc.split("@")[-1]))
        if url.username is not None:
            if not url.username or not url.password:
                raise ValueError
            user, password = (urllib.parse.unquote(v, errors="strict") for v in (url.username, url.password))
            if ":" in user or re.search(r"[\x00-\x1f\x7f]", user + password):
                raise ValueError
            pair = user + ":" + password
            self.proof = base64.b64encode(pair.encode()).decode("ascii")
            self.private.update((url.username, url.password, user, password, pair, self.proof))

    @contextlib.contextmanager
    def tunnel(self, target):
        with socket.create_connection(self.address or target, timeout=CONNECT_TIMEOUT) as stream:
            if self.address:
                host = target[0] + ":443"
                request = f"CONNECT {host} HTTP/1.1\r\nHost: {host}\r\n"
                if self.proof:
                    request += f"Proxy-Authorization: Basic {self.proof}\r\n"
                stream.sendall((request + "\r\n").encode("ascii"))
                reply = bytearray()
                deadline = time.monotonic() + CONNECT_TIMEOUT
                while not reply.endswith(b"\r\n\r\n"):
                    left = deadline - time.monotonic()
                    if left <= 0:
                        raise TimeoutError
                    stream.settimeout(left)
                    chunk = stream.recv(4096)
                    if not chunk or len(reply) + len(chunk) > 16384:
                        raise ProxyRefused
                    reply.extend(chunk)
                if not re.match(rb"HTTP/1\.[01] 200(?: [^\r\n]*)?\r\n", reply):
                    raise ProxyRefused
                stream.settimeout(CONNECT_TIMEOUT)
            yield stream


def relay(left, right):
    while True:
        ready, _, _ = select.select([left, right], [], [], IDLE_TIMEOUT)
        if not ready:
            return "idle"
        for source in ready:
            data = source.recv(65536)
            if not data:
                return
            (right if source is left else left).sendall(data)


def client_hello(sock, host):
    """Check the requested TLS name too, including on shared infrastructure.

    Let OpenSSL parse the ClientHello in memory. Forward only the original
    bytes. The client still negotiates and verifies TLS directly with the service.
    """
    names = []
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.sni_callback = lambda conn, name, context: names.append(name)
    incoming = ssl.MemoryBIO()
    reader = ctx.wrap_bio(incoming, ssl.MemoryBIO(), server_side=True)
    raw = bytearray()
    while not names and len(raw) < 65536:
        block = sock.recv(4096)
        if not block:
            break
        raw.extend(block)
        incoming.write(block)
        try:
            reader.do_handshake()
        except ssl.SSLWantReadError:
            continue
        except ssl.SSLError:
            break  # There is intentionally no server certificate on this parser.
    if names != [host]:
        raise OSError("unexpected service")
    return raw


class Request(socketserver.StreamRequestHandler):
    rbufsize = 0

    def count(self, name):
        with self.server.lock:
            counts = self.server.counts
            # Store denied names only as bounded private diagnostics. Never keep a URL.
            host = self.host
            if host not in SERVICES and host not in counts and len(counts) >= 32:
                host = "other"
            row = counts.setdefault(host, {})
            row[name] = row.get(name, 0) + 1

    def handle(self):
        self.host = "other"
        failure = "auth_failed"
        try:
            self.request.settimeout(10)
            fields = self.rfile.readline(1024).split()
            if len(fields) == 3:
                candidate = fields[1].split(b":")[0].decode("ascii", "replace")
                if HOST.fullmatch(candidate):
                    self.host = candidate
            routes = self.server.routes
            if (len(fields) != 3 or fields[0] != b"CONNECT" or fields[1] not in routes
                    or fields[2] not in (b"HTTP/1.0", b"HTTP/1.1")):
                self.count("host_denied")
                failure = None
                self.request.sendall(b"HTTP/1.1 403 Forbidden\r\n\r\n")
                return
            auth = []
            for _ in range(32):
                line = self.rfile.readline(4096)
                if line == b"\r\n":
                    break
                if not line.endswith(b"\r\n"):
                    raise ValueError
                field, _, value = line.partition(b":")
                if field.lower() == b"proxy-authorization":
                    auth.append(value.strip())
            else:
                raise ValueError
            if len(auth) != 1 or not secrets.compare_digest(auth[0], self.server.proof):
                self.count("auth_failed")
                failure = None
                self.request.sendall(b"HTTP/1.1 407 Proxy Authentication Required\r\n"
                                     b'Proxy-Authenticate: Basic realm="trial"\r\n\r\n')
                return
            host, target = routes[fields[1]]
            self.request.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            failure = "name_mismatch"
            hello = client_hello(self.request, host) if host in SERVICES else b""
            failure = "connect_failed"
            tunnel = (self.server.proxy.tunnel(target) if host in SERVICES
                      else socket.create_connection(target, timeout=CONNECT_TIMEOUT))
            with tunnel as upstream:
                upstream.sendall(hello)
                self.count("connected")
                failure = None
                if relay(self.request, upstream) == "idle":
                    self.count("idle")
        except ProxyRefused:
            self.count("proxy_refused")
        except socket.gaierror:
            self.count("dns_failed")
        except (OSError, ValueError):
            if failure:
                self.count(failure)


@contextlib.contextmanager
def Gateway(folder, routes, *, counts=None, evidence=None):
    # The only non-production mapping is a local fixture. Plans cannot supply it.
    for host, target in routes.items():
        if host == "fake.test" and target[0] == "127.0.0.1":
            continue
        if host not in SERVICES or target != (host, 443):
            raise ValueError("invalid gateway route")
    proxy = Proxy() if SERVICES.intersection(routes) else None
    if evidence is not None and proxy is not None:
        evidence.protect_values(proxy.private)
        counts = evidence.network
    address = folder / "relay.sock"
    # Only the launcher gets the short-lived password. Never pass it as an
    # argument or persist it in the login file, journal or project.
    key = address.with_suffix(".key")
    password = secrets.token_hex(32)
    with contextlib.ExitStack() as cleanup:
        with key.open("x") as f:
            cleanup.callback(key.unlink, missing_ok=True)
            key.chmod(0o600)
            f.write(password)
        server = cleanup.enter_context(socketserver.ThreadingUnixStreamServer(str(address), Request))
        server.proxy = proxy
        server.counts = {}
        server.lock = threading.Lock()
        server.proof = b"Basic " + base64.b64encode(("trial:" + password).encode())
        server.daemon_threads = True
        server.routes = {f"{k}:443".encode(): (k, v) for k, v in routes.items()}
        thread = threading.Thread(target=server.serve_forever, args=(.05,), daemon=True)
        thread.start()
        try:
            yield address
        finally:
            server.shutdown()
            thread.join()
            if counts is not None:
                # Hand off a stable snapshot, never a live worker's nested dictionary.
                with server.lock:
                    counts.update((host, row.copy()) for host, row in server.counts.items())
            address.unlink(missing_ok=True)
