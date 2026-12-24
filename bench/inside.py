"""Small launcher mounted on the private side. No host names or credentials."""
import os
import select
import socket
import socketserver
import subprocess
import sys
import threading


class Tunnel(socketserver.BaseRequestHandler):
    def handle(self):
        with socket.socket(socket.AF_UNIX) as peer:
            peer.connect("/run/relay.sock")
            while True:
                readable, _, _ = select.select([self.request, peer], [], [], 100)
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
    for key in ("HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy"):
        os.environ[key] = "http://127.0.0.1:" + str(proxy.server_address[1])

print("isolated-command", flush=True)
# Only JSONL on stdout leaves the tool. Stderr may contain account details.
error = subprocess.DEVNULL if "CODEX_HOME" in os.environ else subprocess.STDOUT
sys.exit(subprocess.call(sys.argv[1:], stderr=error))
