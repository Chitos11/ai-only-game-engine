"""Exercise only the disposable CI emulator. Collect the app's JSON, never a device log dump."""
import json
import os
import re
import subprocess
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
SERIAL = "emulator-5554"
PACKAGE = "dev.engine.probe"


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def check_session(events, expected, first):
    def one(name):
        found = [e for e in events if e["event"] == name]
        require(len(found) == 1, f"Expected exactly one {name}")
        return found[0]

    require(all(e["event"] != "error" for e in events), "App reported failure")
    start = one("start")
    require(start["copied"] == first and start["bytes"] > 0 and start["memory"] > 0
            and start["startMs"] >= 0, "Unexpected extraction or startup")
    hashes = [(e["game"], e["tick"], e["value"]) for e in events if e["event"] == "hash"]
    require(hashes == [("relay", 535, expected["relay"]), ("wick", 1273, expected["wick"])],
            "Desktop and Android replays differ")
    ready = one("ready")
    gpu = ready["gpu"]
    require(isinstance(one("audio")["open"], bool), "Audio probe missing")
    images = [e for e in events if e["event"] == "image"]
    if gpu:
        require(ready["frames"] > 0 and [e["game"] for e in images] == ["relay", "wick"]
                and all(e["pass"] for e in images), "Image comparison failed")
    else:
        require(one("unavailable")["error"] and not images, "Missing Vulkan failure reason")
    if not first:
        return
    require([e["kind"] for e in events if e["event"] == "androidTouch"] == ["Down", "Up"],
            "Android did not receive the complete tap")
    touch = [e for e in events if e["event"] == "touch"]
    require(touch and touch[-1]["finger"], "No SDL finger input")
    print("SDL synthesized mouse and UI activation", touch[-1]["mouse"], touch[-1]["pressed"])
    cycle = [e for e in events if e["event"] in ("pause", "resume", "present")]
    require([e["event"] for e in cycle] == ["pause", "resume", "present"]*3, "Missing return")
    for i in range(0, 9, 3):
        same = {(e["tick"], e["hash"], e["gpu"]) for e in cycle[i:i+3]}
        require(len(same) == 1 and cycle[i]["gpu"] == gpu, "State lost or advanced in background")
    require(len({e["hash"] for e in cycle}) > 1, "Simulation did not advance in foreground")


def adb(*args):
    return subprocess.check_output(["adb", "-s", SERIAL, *map(str,args)], text=True, timeout=90).strip()


def events():
    output = adb("logcat", "-d", "-v", "raw", "-s", "EngineProbe:I", "*:S")
    rows = [json.loads(line) for line in output.splitlines() if line.startswith("{")]
    for row in rows:
        if row["event"] == "error":
            raise RuntimeError(row)
    return rows


def wait(name, count=1, timeout=120):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        rows = events()
        if sum(e["event"] == name for e in rows) >= count:
            return rows
        if not adb("shell", "pidof", PACKAGE, "||", "true"):
            # Keep just exception and missing library names. Never print the device log.
            trace = adb("logcat", "-d", "-v", "raw", "-s", "AndroidRuntime:E", "monodroid:E", "SDL:E", "*:S")
            errors = set(re.findall(r"\b(?:[\w.]+(?:Exception|Error)|lib[\w.-]+\.so)\b", trace))
            raise RuntimeError(f"App exited before {name}, {sorted(errors)}, events {rows}")
        time.sleep(1)
    raise RuntimeError(f"Missing {name} {count}, events {events()}")


def launch():
    result = adb("shell", "am", "start", "-W", "-n", PACKAGE+"/.ProbeActivity")
    if "Error:" in result:
        raise RuntimeError("Activity did not start")


def session(first, expected):
    adb("shell", "am", "force-stop", PACKAGE)
    adb("logcat", "-c")
    launch()
    rows = wait("ready", timeout=240)
    device, = [row for row in rows if row["event"] == "device"]
    require(device["width"] > 0 and device["height"] > 0, "Invalid fullscreen dimensions")
    pid = adb("shell", "pidof", PACKAGE)
    if first:
        target, = [e for e in wait("target") if e["event"] == "target"]
        require(target["x"] > 0 and target["y"] > 0, "Invalid Android window centre")
        # Coordinates for adb come from the Android view, which can differ from SDL's buffer.
        time.sleep(2)
        adb("shell", "input", "keyevent", "KEYCODE_WAKEUP")
        adb("shell", "wm", "dismiss-keyguard")
        window = adb("shell", "dumpsys", "window", "windows")
        print("Probe has focus", any("mCurrentFocus=" in line and PACKAGE in line
                                      for line in window.splitlines()), flush=True)
        adb("shell", "input", "touchscreen", "tap", target["x"], target["y"])
        wait("androidTouch", 2, timeout=30)
        wait("touch", timeout=30)
        for i in range(1, 4):
            time.sleep(2)
            adb("shell", "input", "keyevent", "KEYCODE_HOME")
            wait("pause", i)
            time.sleep(2)
            launch()
            wait("present", i)
    time.sleep(2)
    require(pid and pid == adb("shell", "pidof", PACKAGE), "App exited or restarted")
    rows = events()
    for e in rows:
        print("probe", json.dumps(e, ensure_ascii=False, separators=(",", ":")), flush=True)
    check_session(rows, expected, first)


if __name__ == "__main__":
    require(os.environ.get("GITHUB_ACTIONS") == "true" and adb("shell", "getprop", "ro.kernel.qemu") == "1",
            "Expected the CI emulator")
    require("Success" in adb("install", HERE/"obj/probe-android-x64.apk"), "Install failed")
    expected = {name: (HERE/f"obj/reference/data/{name}.ticks").read_text().splitlines()[-1]
                for name in ("relay", "wick")}
    session(True, expected)
    session(False, expected)
