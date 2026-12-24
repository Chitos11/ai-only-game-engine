"""A CONNECT allowlist outside the trial's network namespace. No request logging."""
import base64
import contextlib
import secrets
import select
import socket
import socketserver
import ssl
import threading

# A plan can narrow this set but cannot point the relay at an arbitrary server.
SERVICES = {"chatgpt.com", "auth.openai.com"}


def relay(left, right):
    while True:
        ready, _, _ = select.select([left, right], [], [], 90)
        if not ready:
            return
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

    def handle(self):
        with contextlib.suppress(OSError, ValueError):
            self.request.settimeout(10)
            fields = self.rfile.readline(1024).split()
            routes = self.server.routes
            if (len(fields) != 3 or fields[0] != b"CONNECT" or fields[1] not in routes
                    or fields[2] not in (b"HTTP/1.0", b"HTTP/1.1")):
                self.request.sendall(b"HTTP/1.1 403 Forbidden\r\n\r\n")
                return
            auth = []
            for _ in range(32):
                line = self.rfile.readline(4096)
                if line == b"\r\n":
                    break
                if not line.endswith(b"\r\n"):
                    return
                field, _, value = line.partition(b":")
                if field.lower() == b"proxy-authorization":
                    auth.append(value.strip())
            else:
                return
            if len(auth) != 1 or not secrets.compare_digest(auth[0], self.server.proof):
                self.request.sendall(b"HTTP/1.1 407 Proxy Authentication Required\r\n"
                                     b'Proxy-Authenticate: Basic realm="trial"\r\n\r\n')
                return
            host, target = routes[fields[1]]
            self.request.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            hello = client_hello(self.request, host) if host in SERVICES else b""
            with socket.create_connection(target, timeout=15) as upstream:
                upstream.sendall(hello)
                relay(self.request, upstream)


@contextlib.contextmanager
def Gateway(folder, routes):
    # The only non-production mapping is a local fixture. Plans cannot supply it.
    for host, target in routes.items():
        if host == "fake.test" and target[0] == "127.0.0.1":
            continue
        if host not in SERVICES or target != (host, 443):
            raise ValueError("invalid gateway route")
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
            address.unlink(missing_ok=True)
