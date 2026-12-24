"""Offline Responses fixture for the pinned Codex CLI. No model, account or API key."""
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import os
from pathlib import Path
import subprocess
import sys
import threading

MODEL = "gpt-6.3-astra"
# One shell command, followed by an independent edit through the patch tool.
COMMAND = ("test ! -r /session/auth.json && test ! -r /run/relay.key && "
           "! env | cut -d= -f1 | grep -i proxy && "
           "rg -q fixture control.txt && printf 'command-ok\\n'")
EDIT = "*** Begin Patch\n*** Update File: sample.txt\n@@\n-original\n+modified\n*** End Patch\n"


class Responses(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        if self.path.split("?")[0] != "/v1/models":
            return self.send_error(404)
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.end_headers()
        self.wfile.write(b'{"models":[]}')

    def event(self, kind, **data):
        body = json.dumps({"type": kind, **data})
        self.wfile.write(f"event: {kind}\ndata: {body}\n\n".encode())

    def do_POST(self):
        if self.path != "/v1/responses" or "Authorization" in self.headers or self.server.calls >= 2:
            return self.send_error(400)
        request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if request["model"] != MODEL or not request["stream"]:
            return self.send_error(400)
        self.server.calls += 1
        response = f"resp_{self.server.calls}"
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Connection", "close")
        self.end_headers()
        self.event("response.created", response={"id": response, "status": "in_progress"})
        if self.server.calls == 1:
            self.event("response.output_item.done", item=dict(
                type="function_call", name="exec_command", call_id="command", id="fc_1",
                arguments=json.dumps({"cmd": COMMAND})))
            self.event("response.output_item.done", item=dict(
                type="custom_tool_call", name="apply_patch", call_id="edit", id="ct_1", input=EDIT))
        else:
            self.event("response.output_item.done", item=dict(
                type="message", id="answer", role="assistant", content=[dict(type="output_text", text="done")]))
        self.event("response.completed", response=dict(
            id=response, status="completed", usage=dict(input_tokens=20, output_tokens=3, total_tokens=23,
                input_tokens_details={"cached_tokens": 2}, output_tokens_details={"reasoning_tokens": 0})))


def local_turn():
    # Called only inside the private namespace with an empty route table.
    if os.environ.get("CODEX_HOME") != "/session" or sys.argv[1:3] != ["/opt/bin/codex", "exec"]:
        raise RuntimeError("fixture requires an isolated CLI")
    with HTTPServer(("127.0.0.1", 0), Responses) as server:
        server.calls = 0
        threading.Thread(target=server.serve_forever, daemon=True).start()
        url = f"http://127.0.0.1:{server.server_port}/v1"
        provider = ('model_providers.fixture={name="Fixture",base_url="' + url + '",wire_api="responses",'
                    'requires_openai_auth=false,request_max_retries=0,stream_max_retries=0,supports_websockets=false}')
        args = [*sys.argv[1:-1], "-c", 'model_provider="fixture"', "-c", provider, "-"]
        result = subprocess.run(args, input="Check the fixture workspace.", text=True,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=60)
        server.shutdown()
        if result.returncode or server.calls != 2:
            raise RuntimeError("incomplete offline turn")
        sys.stdout.write(result.stdout)


def exercise(assets, tool, *, evidence=None):
    """Send no requests outside the namespace, even if the CLI ignores the provider setting."""
    import shutil
    import tempfile
    from codex_adapter import argv, parse
    from gateway import Gateway
    from isolation import isolated

    with tempfile.TemporaryDirectory() as area, tempfile.TemporaryDirectory(dir="/dev/shm") as private:
        root = Path(area)
        work = root / "work"
        work.mkdir()
        (work / "sample.txt").write_text("original\n")
        (work / "control.txt").write_text("fixture\n")
        if evidence is not None:
            shutil.copytree(work, root / "seed")
        home = Path(private) / "session"
        home.mkdir(mode=0o700)
        (home / "auth.json").write_text("{}")
        args = argv({"model": MODEL, "reasoning": "medium"})
        program = Path(__file__).read_text() + "\nlocal_turn()\n"
        with Gateway(Path(private), {}) as gateway:
            if evidence is not None:
                evidence.protect(home / "auth.json", gateway)
            result = isolated(assets, work, "engine", ["python3", "-I", "-c", program, *args],
                              tool=tool, auth=home, gateway=gateway, timeout=90)
        if result.returncode:
            raise RuntimeError("offline CLI turn failed")
        if (work / "sample.txt").read_text() != "modified\n":
            raise RuntimeError("offline CLI edit failed")
        events = [json.loads(line) for line in result.stdout.splitlines() if line.strip()]
        completed = [e["item"] for e in events if e["type"] == "item.completed"]
        if not any(i["type"] == "command_execution" and i.get("exit_code") == 0
                   and i.get("aggregated_output", "").strip() == "command-ok" for i in completed):
            raise RuntimeError("offline CLI shell check failed")
        if not any(i["type"] == "file_change" and i.get("status") == "completed" for i in completed):
            raise RuntimeError("offline CLI patch event missing")
        if evidence is not None:
            evidence.output = result.stdout
            if evidence.save(root / "seed", work) != "saved":
                raise RuntimeError("offline CLI diagnostics unavailable")
        return parse(result.stdout, result.returncode, MODEL)
