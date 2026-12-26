"""Exercise the real DesktopCheck binary. Never use a frame time as a CI threshold."""
import getpass
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import tempfile


def run(*args, answers=None):
    before = set(Path().glob("desktop-check-*.json"))
    result = subprocess.run(["dotnet", "run", "--project", "tests/DesktopCheck", "-c", "Release",
                             "--no-build", "--", *args],
                            input=answers, encoding="utf-8", errors="replace", capture_output=True, timeout=180)
    if result.returncode:
        raise RuntimeError(result.stdout[-800:] + result.stderr[-800:])
    [path] = set(Path().glob("desktop-check-*.json")) - before
    try:
        raw = path.read_text(encoding="utf-8")
        assert path.name in result.stdout and "요약" in result.stdout
        data = json.loads(raw)
        for value in (getpass.getuser(), socket.gethostname(), str(Path.cwd()), "sample-secret", "SN12345678"):
            assert value.lower() not in raw.lower()
        assert not re.search(r"[A-Za-z]:[\\/]|\\\\|/(?:home|tmp|Users|var)/", raw)
        assert re.fullmatch("[0-9a-f]{40}", data["engineCommit"])
        assert data["os"] and data["cpu"] and data["gpu"] and data["resolution"]
        assert "driverVersion" in data and "refreshHz" in data
        assert type(data["software"]) is bool
        return data
    finally:
        path.unlink()


def measure():
    data = run("measure", "--quick")
    assert data["completed"] and data["quick"] and not data["reference"]
    if re.search("llvmpipe|lavapipe|Microsoft Basic Render", data["gpu"], re.I):
        assert data["software"]
    cover = data["coverageProbe"]
    assert not cover["valid"] and re.search("focus|covered|occluded", cover["reason"], re.I)
    sdl = [trial for trial in data["trials"] if trial["renderer"] == "sdl"]
    games = {"Relay", "Sunpost", "Skyway"}
    scenes = games | {"single", "alternating", "alpha", "gradient"}
    assert len(sdl) == 28
    assert {(t["scene"], t["requestedVsync"], t["round"]) for t in sdl} == {
        (name, sync, repeat) for name in scenes for sync in (True, False) for repeat in (1, 2)}
    legacy = [trial for trial in data["trials"] if trial["renderer"] == "winForms"]
    if os.name == "nt":
        assert len(legacy) == 12 and {t["scene"] for t in legacy} == games
        assert all(t["vsync"] is None and t["vsyncReason"] for t in legacy)
    else:
        assert not legacy and data["legacyReason"]
    for t in data["trials"]:
        assert t["pass"] is None and t["memoryPass"] is None
        assert t["valid"] or t["reason"]
        assert t["gpuMs"] is None and t["gpuReason"]
        assert t["startBytes"] > 0 and t["endBytes"] > 0
        assert t["frames"] > 0
        for metric in ("intervalMs", "cpuMs", "drawCalls"):
            if t[metric] is None:
                assert t[metric.removesuffix("Ms") + "Reason"]
                continue
            stats = t[metric]
            assert 0 <= stats["median"] <= stats["p95"] <= stats["p99"] <= stats["max"]
        if t["vsync"] and data["refreshHz"]:
            assert 0 <= t["missed"] <= t["frames"] and t["missRatio"] == t["missed"] / t["frames"]
        if t["scene"] in ("single", "alternating"):
            assert t["drawCalls"]["median"] == (1 if t["scene"] == "single" else 10000)
    print(f'DesktopCheck measured {len(sdl)} SDL and {len(legacy)} legacy trials, covered window rejected')


def controls():
    partial = run("controls", "--answers-only", answers="y\nn\n소리가 늦음\ns\nq\n")
    assert partial["answersOnly"] and not partial["completed"]
    assert [a["answer"] for a in partial["answers"]] == ["y", "n", "s"]
    assert partial["answers"][1]["note"] == "소리가 늦음"
    sensitive = f"n\n{socket.gethostname()} {getpass.getuser()} {Path.cwd()} C:\\sample-secret SN12345678\n"
    eof = run("controls", "--answers-only", answers=sensitive)
    assert len(eof["answers"]) == 1 and not eof["completed"]
    full = run("controls", "--answers-only", answers="s\n" * 60)
    assert full["completed"] and len(full["answers"]) >= 14
    assert {a["game"] for a in full["answers"]} == {"Relay", "Sunpost", "Skyway"}
    print("DesktopCheck y/n/note/s, privacy, interrupted answers and summary passed")


if __name__ == "__main__":
    subprocess.run(["dotnet", "build", "tests/DesktopCheck", "-c", "Release"], check=True)
    local = Path(os.environ["LOCALAPPDATA"]) if os.name == "nt" else Path(
        os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
    save = local / "AIOnlyGameEngine/Sunpost/journey-v2.json"
    original = save.read_bytes() if save.exists() else None
    with tempfile.NamedTemporaryFile(dir=".", prefix="desktop-check-", suffix=".json", delete=False) as existing:
        existing.write(b"preserve")
    sentinel = Path(existing.name)
    try:
        measure()
        controls()
        assert sentinel.read_bytes() == b"preserve"
        assert (save.read_bytes() if save.exists() else None) == original
    finally:
        sentinel.unlink()
