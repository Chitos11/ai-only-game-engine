"""Exercise the real DesktopCheck binary. Never use a frame time as a CI threshold."""
import getpass
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import tempfile


target = "net10.0-windows" if os.name == "nt" else "net10.0"
app = Path("tests/DesktopCheck/bin/Release", target, "DesktopCheck.dll").resolve()


def run(*args, answers=None, cwd=Path("."), messages=()):
    before = set(cwd.glob("desktop-check-*.json"))
    command = ["run", "--project", "tests/DesktopCheck", "-c", "Release", "--no-build", "--"] if cwd == Path(".") else [app]
    result = subprocess.run(["dotnet", *command, *args], cwd=cwd,
                            input=answers, encoding="utf-8", errors="replace", capture_output=True, timeout=180)
    for line in result.stdout.splitlines():
        if line.startswith("Memory samples "):
            print(line, flush=True)
    if result.returncode:
        # A native failure can have a long stack. Keep the exception and the
        # innermost frames, without including machine-specific source paths.
        diagnostic = re.sub(r" in (?:[A-Za-z]:[\\/]|/).*?:line \d+", "", result.stderr)
        raise RuntimeError(f"exit {result.returncode}\n{result.stdout[-800:]}\n{diagnostic[:2400]}")
    [path] = set(cwd.glob("desktop-check-*.json")) - before
    try:
        raw = path.read_text(encoding="utf-8")
        assert path.name in result.stdout and "요약" in result.stdout
        for message in messages:
            assert message in result.stdout, message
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
    data = run("measure", "--quick", messages=("요청", "실제", "재측정", "미지원"))
    assert data["completed"] and data["quick"] and not data["reference"] and "scene3D" not in data
    assert data["gpuDebug"] == (os.getenv("ENGINE_GPU_DEBUG") == "1")
    assert data["drawable"] == "320x180"
    check = data["cycle64Check"]
    assert check["comparedPixels"] == 320 * 180
    assert 0 <= check["differentPixels"] <= check["comparedPixels"]
    assert (check["differentPixels"] == 0) == (check["maxDifference"] == 0)
    assert check["pass"] and 0 <= check["maxDifference"] <= 1, check
    print("DesktopCheck cycle64", check, flush=True)
    if re.search("llvmpipe|lavapipe|Microsoft Basic Render", data["gpu"], re.I):
        assert data["software"]
    cover = data["coverageProbe"]
    assert not cover["valid"] and re.search("focus|covered|occluded", cover["reason"], re.I)
    assert not cover["retried"]
    memory = data["memoryTrials"]
    assert len(memory) == 2 and {m["scene"] for m in memory} == {"Skyway", "alternating"}
    segments = data["trials"] + memory
    valid = sum(t["valid"] for t in segments)
    invalid = [t for t in segments if not t["valid"] and not t["unsupported"]]
    retried = sum(t["retried"] for t in segments)
    unsupported = sum(t["unsupported"] for t in segments)
    print(f"DesktopCheck valid={valid} invalid={len(invalid)} retried={retried} unsupported={unsupported} "
          f"memory={len(memory)} covered=1", flush=True)
    assert not invalid, [(t["scene"], t["reason"], t["retryReason"]) for t in invalid]
    assert valid + unsupported == len(segments)
    for t in segments:
        assert t["retried"] == bool(t["retryReason"])
        assert t["unsupported"] == (t["vsync"] is not None and t["vsync"] != t["requestedVsync"])
        if t["unsupported"]:
            assert not t["retried"] and t["passReason"] == "Requested present mode unavailable"
    for m in memory:
        assert not m["requestedVsync"] and m["memoryPass"] is None and m["passReason"]
        assert m["secondMs"] == 300 and m["durationMs"] == 3000
        assert m["initialSamples"] >= 3 and m["finalSamples"] >= 3
        assert m["initialBytes"] > 0 and m["finalBytes"] > 0 and m["frames"] > 0
    sdl = [trial for trial in data["trials"] if trial["renderer"] == "sdl"]
    games = {"Relay", "Sunpost", "Skyway"}
    scenes = games | {"single", "alternating", "cycle64", "alpha", "gradient"}
    assert len(sdl) == 32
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
        assert t["valid"] or t["unsupported"] and t["passReason"]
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
        if t["scene"] in ("single", "alternating", "cycle64"):
            assert t["drawCalls"]["median"] == (2500 if t["scene"] == "cycle64" else 1)
    print(f'DesktopCheck measured {len(sdl)} SDL and {len(legacy)} legacy trials, covered window rejected')


def scene3d():
    data = run("scene3d", "--quick", messages=("90초", "최소화", "무효"))
    assert data["completed"] and data["quick"] and not data["timedOut"] and not data["reference"]
    assert data["drawable"] == data["target"] == "320x180"
    check = data["scene3D"]
    assert check["pass"] is None and check["reason"]
    assert check["swatches"]["pass"] and check["swatches"]["comparedPixels"] == 2100
    assert check["shadow"]["pass"] and check["shadow"]["comparedPixels"] == 193 * 193
    load = check["load"]
    assert load["objects"] == 500 and load["triangles"] >= 500000 and load["models"] >= 10
    assert load["materials"] >= 8 and load["fiveMaps"] * 2 >= load["materials"]
    assert load["masked"] == load["mirrored"] == 50 and load["moving"] == 250
    assert load["textureSize"] == 1024 and load["casters"] == 501
    assert check["verifiedLoads"] >= 6  # three new load-scene devices per round, plus retries
    assert check["cpu"]["won"] and check["cpu"]["bodies"] == 6000
    for field in ("shortRayUs", "diagonalRayUs", "tickUs"):
        assert check["cpu"][field]["median"] >= 0
    for field in ("modelReadMs", "uploadMs", "firstDrawMs"):
        assert check[field] is not None and check[field] >= 0
    cover = data["coverageProbe"]
    assert not cover["valid"] and re.search("focus|covered|occluded", cover["reason"], re.I)
    assert len(data["trials"]) == 8
    for n in (1, 2):
        trials = {t["scene"]: t for t in data["trials"] if t["round"] == n}
        assert set(trials) == {"shadow", "plain", "paced", "Skyway"}
        for name, t in trials.items():
            assert t["requestedVsync"] == (name == "paced")
            assert t["valid"] or t["unsupported"], t
            assert t["frames"] >= 3 and t["startBytes"] and t["endBytes"] and t["drawCalls"]
            assert t["intervalMs"] and t["cpuMs"] and t["gpuMs"] is None and t["gpuReason"]
            assert t["pass"] is None
        assert trials["shadow"]["drawCalls"]["median"] - trials["plain"]["drawCalls"]["median"] == load["casters"]
        assert trials["paced"]["drawCalls"]["median"] == trials["shadow"]["drawCalls"]["median"]
    if all(t["valid"] for t in data["trials"]):
        assert len(check["shadowCostMs"]) == 2
    print("DesktopCheck scene3d", load, check["swatches"], check["shadow"], flush=True)


def controls():
    partial = run("controls", "--answers-only", answers="y\nn\n소리가 늦음\ns\nq\n")
    assert partial["answersOnly"] and not partial["completed"]
    assert partial["cycle64Check"] is None
    assert [a["answer"] for a in partial["answers"]] == ["y", "n", "s"]
    assert partial["answers"][1]["note"] == "소리가 늦음"
    retry = run("controls", "--answers-only", answers="n\nfullscreen\n창 전환 오류\nn\na/b\n\ns\nq\n",
                messages=("다시 입력",))
    assert [a["answer"] for a in retry["answers"]] == ["n", "n", "s"]
    assert [a["note"] for a in retry["answers"]] == ["창 전환 오류", None, None]
    sensitive = f"n\n{socket.gethostname()} {getpass.getuser()} {Path.cwd()} C:\\sample-secret SN12345678\n"
    eof = run("controls", "--answers-only", answers=sensitive)
    assert len(eof["answers"]) == 1 and not eof["completed"]
    full = run("controls", "--answers-only", answers="s\n" * 60)
    assert full["completed"] and len(full["answers"]) >= 14
    assert {a["game"] for a in full["answers"]} == {"Relay", "Sunpost", "Skyway"}
    print("DesktopCheck y/n/note/s, privacy, interrupted answers and summary passed")


def play_exits():
    # Exercise the real subprocess and save path without touching the built games.
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        project = root / "Stub.csproj"
        project.write_text("<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><OutputType>Exe</OutputType>"
                           "<TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>", encoding="utf-8")
        (root / "Program.cs").write_text(r'''
using System;
if (args is not ["play", "--vsync", "true"]) return 42;
Console.Error.WriteLine(new string('x', 100000) + " sample-secret");
if (AppContext.BaseDirectory.Contains("Relay"))
{
    Console.WriteLine("""{"error":"sample-secret","stackTrace":"C:\\sample-secret"}""");
    return 17;
}
if (AppContext.BaseDirectory.Contains("Sunpost") &&
    (Environment.GetEnvironmentVariable("ENGINE_SAVE_DIR") is not string dir ||
     !System.IO.Path.IsPathFullyQualified(dir) || !System.IO.Directory.Exists(dir)))
    return 43;
Console.WriteLine("""{"ok":true,"driver":"vulkan","vsync":true,"warnings":["Graphics device restored. Reloaded images and fonts.","Could not switch fullscreen mode. C:\\sample-secret"],"device":"SN12345678"}""");
return 0;
''', encoding="utf-8")
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-o", root / "out", "-v:q"], check=True)
        for game in ("Relay", "Sunpost", "Skyway"):
            dest = root / "samples" / game / "bin/Release" / target
            dest.mkdir(parents=True)
            for suffix in (".dll", ".runtimeconfig.json"):
                (dest / (game + suffix)).write_bytes((root / "out" / ("Stub" + suffix)).read_bytes())
        stopped = run("controls", cwd=root, answers="\nq\n", messages=("비정상 종료",))
        assert not stopped["completed"] and not stopped["answers"]
        assert stopped["plays"][0]["abnormal"] and stopped["plays"][0]["exitCode"] == 17
        data = run("controls", cwd=root, answers="\n" + "y\n" * 11 + "\n" + "s\n" * 4 + "\ns\ns\n")
        assert data["completed"] and len(data["answers"]) == 17
        assert [p["game"] for p in data["plays"]] == ["Relay", "Sunpost", "Skyway"]
        for p in data["plays"][1:]:
            assert p["exitCode"] == 0 and not p["abnormal"]
            assert p["driver"] == "vulkan" and p["vsync"] and "restored" in p["warnings"][0]
            assert p["warnings"][1] == "Could not switch fullscreen mode."
        print("DesktopCheck saved abnormal exit, continued checklist and kept safe play diagnostics")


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
        scene3d()
        controls()
        play_exits()
        assert sentinel.read_bytes() == b"preserve"
        assert (save.read_bytes() if save.exists() else None) == original
    finally:
        sentinel.unlink()
