"""Exercise only the disposable CI emulator. Collect the app's JSON, never a device log dump."""
import json
import math
import os
import re
import subprocess
import time
import xml.etree.ElementTree as ET
from pathlib import Path

HERE = Path(__file__).resolve().parent
SERIAL = "emulator-5554"
PACKAGE = "dev.engine.probe"


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def check_timing(ready):
    if ready["gpu"]:
        require(1 <= ready["frames"] <= 600, "Unexpected measurement length")
        require(all(math.isfinite(ready[key]) for key in ("medianMs", "p95Ms", "cpuMs"))
                and 0 < ready["medianMs"] <= ready["p95Ms"] and ready["cpuMs"] >= 0,
                "Invalid frame timing")
    else:
        require(ready["frames"] == 0, "Frames without a device")


def check_failure_card(rows):
    failure, = [e for e in rows if e["event"] == "unavailable"]
    require(failure["forced"] and failure["error"].startswith("SDL GPU: ") and
            len(failure["error"]) > len("SDL GPU: "), "Expected a real SDL error")
    require(any(e["event"] == "card" and e["fits"] and e["visibleError"] == failure["error"] for e in rows),
            "The complete SDL diagnostic must be visible")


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
    check_timing(ready)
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
    if gpu:
        frames = [(e["tick"], e["rgb"]["pass"]) for e in events if e["event"] == "rgb"]
        require(frames == [(e["tick"], True) for e in cycle[2::3]], "Missing or invalid resume RGB")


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


def launch(*extras):
    result = adb("shell", "am", "start", "-W", "-n", PACKAGE+"/.ProbeActivity", *extras)
    if "Error:" in result:
        raise RuntimeError("Activity did not start")


def probe_focused(window):
    return any("mCurrentFocus=Window{" in line and f" {PACKAGE}/" in line
               for line in window.splitlines())


def fullscreen_tip(window):
    return re.search(r"(?m)^\s*mCurrentFocus=Window\{[0-9a-f]+ u0 ImmersiveModeConfirmation\}\s*$",
                     window) is not None


def dismiss_fullscreen_tip():
    # Only the first-use navigation tutorial on a fresh CI image. Never confirm
    # other system windows or change Android settings to suppress prompts.
    if not fullscreen_tip(adb("shell", "dumpsys", "window")):
        return
    adb("shell", "input", "keyevent", "KEYCODE_TAB")
    if fullscreen_tip(adb("shell", "dumpsys", "window")):
        adb("shell", "input", "keyevent", "KEYCODE_ENTER")
    time.sleep(2)
    if not fullscreen_tip(adb("shell", "dumpsys", "window")):
        return
    # Some images do not map the hardware keyboard to the tutorial button.
    path = "/data/local/tmp/engine-tip.xml"
    adb("shell", "uiautomator", "dump", path)
    ui = ET.fromstring(adb("shell", "cat", path))
    for node in ui.iter("node"):
        if node.get("class") != "android.widget.Button" or node.get("text", "").lower() not in ("ok", "got it"):
            continue
        left, top, right, bottom = map(int, re.findall(r"\d+", node.get("bounds", "")))
        if fullscreen_tip(adb("shell", "dumpsys", "window")):
            adb("shell", "input", "tap", (left + right)//2, (top + bottom)//2)
        return


def screen(index, card):
    require(probe_focused(adb("shell", "dumpsys", "window")), "Probe lost focus before capture")
    png = subprocess.check_output(["adb", "-s", SERIAL, "exec-out", "screencap", "-p"], timeout=45)
    require(probe_focused(adb("shell", "dumpsys", "window")), "Probe lost focus during capture")
    # Feed PNG bytes directly to the existing desktop decoder. No screenshot files or uploads.
    dll = HERE/"desktop/bin/Release/net10.0/GpuProbe.dll"
    check = subprocess.run(["dotnet", dll, "screen", str(card["top"]), str(card["bottom"])],
                           input=png, stdout=subprocess.PIPE, timeout=45)
    measurement = json.loads(check.stdout)
    print("screen", index, json.dumps(measurement, separators=(",", ":")), flush=True)
    require(check.returncode == 0 and measurement["Pass"], "No game image outside the card")


def wait_for_focus():
    deadline = time.monotonic() + 75
    previous = None
    tried_tip = False
    while time.monotonic() < deadline:
        window = adb("shell", "dumpsys", "window")
        if probe_focused(window):
            print("Probe has input focus", flush=True)
            return
        current = next((line for line in window.splitlines() if "mCurrentFocus=" in line), "")
        # Only report the kind of system window, never a window dump or user data.
        kind = next((name for name in ["Application Not Responding", "Application Error",
                     "NotificationShade", "Keyguard", "PopupWindow", "PermissionController",
                     "ImmersiveModeConfirmation", "SystemUI", "Launcher", "System Error",
                     "Splash Screen", "Dialog", "null"] if name.lower() in current.lower()), "other")
        if kind != previous:
            print("Waiting for input focus", kind, flush=True)
            previous = kind
        if not tried_tip and fullscreen_tip(window):
            tried_tip = True
            dismiss_fullscreen_tip()
        if kind in ("Application Error", "Application Not Responding") and PACKAGE in current:
            raise RuntimeError("Probe crashed or became unresponsive")
        time.sleep(2)
    ui = adb("shell", "uiautomator", "dump", "/dev/tty", "||", "true")
    ids = sorted(set(re.findall(r'resource-id="(?:android|com.android.systemui):id/([a-z0-9_]+)"', ui)))
    raise RuntimeError(f"Probe did not gain input focus, system controls {ids[:20]}")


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
        wait_for_focus()
        adb("shell", "input", "touchscreen", "tap", target["x"], target["y"])
        wait("androidTouch", 2, timeout=30)
        wait("touch", timeout=30)
        for i in range(1, 4):
            time.sleep(2)
            adb("shell", "input", "keyevent", "KEYCODE_HOME")
            wait("pause", i)
            time.sleep(2)
            launch()
            rows = wait("present", i)
            if next(e for e in rows if e["event"] == "ready")["gpu"]:
                wait_for_focus()
                time.sleep(1)
                bounds = [e for e in events() if e["event"] == "card"]
                require(bounds and bounds[-1]["bottom"] > bounds[-1]["top"], "No card bounds")
                screen(i, bounds[-1])
    time.sleep(2)
    require(pid and pid == adb("shell", "pidof", PACKAGE), "App exited or restarted")
    rows = events()
    for e in rows:
        print("probe", json.dumps(e, ensure_ascii=False, separators=(",", ":")), flush=True)
    check_session(rows, expected, first)


def forced_device_failure():
    adb("shell", "am", "force-stop", PACKAGE)
    adb("logcat", "-c")
    launch("--ez", PACKAGE+".failGpu", "true")
    wait("ready", timeout=240)
    wait_for_focus()
    rows = wait("card")
    check_failure_card(rows)
    print("Visible SDL failure", json.dumps(next(e for e in rows if e["event"] == "card"),
                                           ensure_ascii=False), flush=True)


if __name__ == "__main__":
    require(os.environ.get("GITHUB_ACTIONS") == "true" and adb("shell", "getprop", "ro.kernel.qemu") == "1",
            "Expected the CI emulator")
    # sys.boot_completed can precede the first launcher draw and package setup.
    adb("shell", "input", "keyevent", "KEYCODE_HOME")
    adb("shell", "am", "wait-for-broadcast-idle")
    time.sleep(15)
    require("Success" in adb("install", HERE/"obj/probe-android-x64.apk"), "Install failed")
    expected = {name: (HERE/f"obj/reference/data/{name}.ticks").read_text().splitlines()[-1]
                for name in ("relay", "wick")}
    session(True, expected)
    session(False, expected)
    forced_device_failure()
