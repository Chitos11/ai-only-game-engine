"""Run Ctrl+C in an isolated Windows console. POSIX signals go only to the test player."""
import ctypes
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import time


def interrupt(app, root, sig):
    path = root / f"signal-{sig}.json"
    player = subprocess.Popen(["dotnet", app, "play", "--renderer", "sdl", "--record", path],
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")
    try:
        # Let startup, font loading and the first present finish on software adapters.
        time.sleep(3)
        assert player.poll() is None and not path.exists()
        if os.name == "nt":
            kernel = ctypes.windll.kernel32
            ids = (ctypes.c_uint32 * 8)()
            count = kernel.GetConsoleProcessList(ids, len(ids))
            assert count == 2 and set(ids[:count]) == {os.getpid(), player.pid}, "Expected an isolated console"
            assert kernel.GenerateConsoleCtrlEvent(0, 0)
        else:
            player.send_signal(sig)
        out, err = player.communicate(timeout=30)
        if os.name != "nt" and sig == signal.SIGKILL:
            assert player.returncode == -sig and not path.exists()
            return
        assert player.returncode == 0, (player.returncode, out, err)
        closed = json.loads(out)
        replay = json.loads(subprocess.check_output(["dotnet", app, "run", "--replay", path]))
        assert closed["state"] == replay["state"] and closed["tick"] == replay["tick"]
    finally:
        if player.poll() is None:
            player.kill()
            player.wait()


def signals(app, root):
    if os.name == "nt":
        subprocess.run([sys.executable, __file__, app, root], creationflags=subprocess.CREATE_NEW_CONSOLE,
                       check=True, timeout=60)
    else:
        for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGKILL):
            interrupt(app, root, sig)
    print("Windows Ctrl+C passed" if os.name == "nt" else "SIGINT, SIGTERM and SIGKILL passed")


if __name__ == "__main__":
    signal.signal(signal.SIGINT, lambda *_: None)
    interrupt(sys.argv[1], Path(sys.argv[2]), signal.SIGINT)
