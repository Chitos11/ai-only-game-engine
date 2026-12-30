"""Run Ctrl+C in an isolated Windows console. POSIX signals go only to the test player."""
import ctypes
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import time


def interrupt(app, root, sig, ready=None):
    path = root / f"signal-{sig}.json"
    if ready is not None:
        previous = ready.stat().st_mtime_ns
    player = subprocess.Popen(["dotnet", app, "play", "--renderer", "sdl", "--record", path],
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE, encoding="utf-8")
    try:
        if ready is None:
            # Allow startup, font loading and the first present on software adapters.
            time.sleep(3)
        else:
            # The counter writes a new file at tick one. Wait for the live session.
            deadline = time.monotonic() + 25
            while ready.stat().st_mtime_ns == previous and player.poll() is None:
                assert time.monotonic() < deadline, "No first save"
                time.sleep(0.1)
        assert player.poll() is None and not path.exists()
        if os.name == "nt":
            kernel = ctypes.windll.kernel32
            ids = (ctypes.c_uint32 * 8)()
            count = kernel.GetConsoleProcessList(ids, len(ids))
            assert count == 2 and set(ids[:count]) == {os.getpid(), player.pid}, f"Unexpected console size {count}"
            # Ignore Ctrl+C only in this driver, after the game has inherited normal handling.
            if not kernel.SetConsoleCtrlHandler(None, True) or not kernel.GenerateConsoleCtrlEvent(0, 0):
                raise ctypes.WinError()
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
        if ready is not None:
            snap = json.loads(subprocess.check_output(["dotnet", app, "snapshot", "--replay", path]))
            assert closed["hash"] == snap["hash"]
    finally:
        if player.poll() is None:
            player.kill()
            player.wait()


def signals(app, root, ready=None):
    if os.name == "nt":
        args = [sys.executable, "-X", "utf8", __file__, app, root]
        if ready is not None:
            args.append(ready)
        driver = subprocess.run(args,
                                creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=60,
                                capture_output=True, encoding="utf-8", errors="replace")
        if driver.returncode:
            raise RuntimeError(f"Ctrl+C probe exited {driver.returncode}\n{driver.stderr[-1800:]}")
    else:
        for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGKILL):
            interrupt(app, root, sig, ready)
    print("Windows Ctrl+C passed" if os.name == "nt" else "SIGINT, SIGTERM and SIGKILL passed")


if __name__ == "__main__":
    # CI process groups can pass down the Windows "ignore Ctrl+C" flag.
    if not ctypes.windll.kernel32.SetConsoleCtrlHandler(None, False):
        raise ctypes.WinError()
    interrupt(sys.argv[1], Path(sys.argv[2]), signal.SIGINT, Path(sys.argv[3]) if len(sys.argv) > 3 else None)
