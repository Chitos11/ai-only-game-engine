"""Private launcher. Relay credentials exist only for this attempt."""
import contextlib
import os
from pathlib import Path
import select
import socket
import socketserver
import subprocess
import sys
import threading


class Tunnel(socketserver.BaseRequestHandler):
    def handle(self):
        # A dropped or rejected connection must not put a traceback into JSONL.
        with contextlib.suppress(OSError), socket.socket(socket.AF_UNIX) as peer:
            peer.connect("/run/relay.sock")
            while True:
                readable, _, _ = select.select([self.request, peer], [], [], 600)
                if not readable:
                    return
                for source in readable:
                    data = source.recv(65536)
                    if not data:
                        return
                    (peer if source is self.request else self.request).sendall(data)


if os.path.exists("/run/relay.sock"):
    proxy = socketserver.ThreadingTCPServer(("127.0.0.1", 0), Tunnel)
    proxy.daemon_threads = True
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    password = Path("/run/relay.key").read_text()
    for key in ("HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy"):
        os.environ[key] = f"http://trial:{password}@127.0.0.1:{proxy.server_address[1]}"
    os.environ["NO_PROXY"] = os.environ["no_proxy"] = "127.0.0.1,localhost"

print("isolated-command", flush=True)
# Only JSONL on stdout leaves the tool. Stderr may contain account details.
error = subprocess.DEVNULL if "CODEX_HOME" in os.environ else subprocess.STDOUT
sys.exit(subprocess.call(sys.argv[1:], stderr=error))
