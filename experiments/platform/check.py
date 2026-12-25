"""Exercise the experiment on the native OS. Compare actual PNGs across the two CI runners."""
from itertools import combinations
import json
import os
from pathlib import Path
import platform
import struct
import subprocess
import sys
import tempfile
import zlib

PROJECT = Path(__file__).resolve().parent
WINDOWS = os.name == "nt"
WIDTH, HEIGHT = 320, 192


def require(condition, detail):
    if not condition:
        raise RuntimeError(detail)


def pixels(path):
    # The experiment writes unfiltered, non-interlaced 8-bit RGBA.
    data = path.read_bytes()
    require(data[:8] == b"\x89PNG\r\n\x1a\n", "PNG signature")
    pos, payload = 8, bytearray()
    while pos < len(data):
        size, kind = struct.unpack_from(">I4s", data, pos)
        chunk = data[pos+8:pos+8+size]
        require(zlib.crc32(kind + chunk) == struct.unpack_from(">I", data, pos+8+size)[0], "PNG CRC")
        if kind == b"IHDR":
            require(struct.unpack(">IIBBBBB", chunk) == (WIDTH, HEIGHT, 8, 6, 0, 0, 0), "PNG format")
        if kind == b"IDAT":
            payload.extend(chunk)
        pos += size + 12
    raw, stride = zlib.decompress(payload), 1 + WIDTH * 4
    require(len(raw) == stride * HEIGHT and not any(raw[::stride]), "PNG rows")
    return b"".join(raw[i+1:i+stride] for i in range(0, len(raw), stride))


def difference(a, b):
    left, right = pixels(a), pixels(b)
    delta = [abs(x-y) for x, y in zip(left, right, strict=True)]
    changed = [i//4 for i in range(0, len(delta), 4) if any(delta[i:i+4])]
    xs = [p % WIDTH for p in changed]
    ys = [p // WIDTH for p in changed]
    result = dict(pair=[a.stem, b.stem], maximum=max(delta), different=len(changed),
                  ratio=len(changed)/(WIDTH*HEIGHT), first=[xs[0], ys[0]] if xs else None,
                  bounds=[min(xs), min(ys), max(xs), max(ys)] if xs else None,
                  overTwo=sum(max(delta[i:i+4]) > 2 for i in range(0, len(delta), 4)))
    print("PIXELS", json.dumps(result), flush=True)
    return result


def matches(diff):
    # Permit roundoff and rare triangle edge differences between rasterizers.
    return diff["overTwo"] <= WIDTH * HEIGHT * 0.001


def compare(folder):
    files = sorted(folder.glob("*-traces/platform-*.png"))
    require({"platform-linux-vulkan", "platform-windows-warp"} <= {p.stem for p in files}, "Missing baseline")
    for a, b in combinations(files, 2):
        require(matches(difference(a, b)), "Driver comparison failed")


def check_time(row):
    require(row["resolution"] == "1920x1080" and row["sprites"] == 10000, "Wrong measurement scene")
    require(row["waitMs"] >= 0 and row["otherMs"] > 0, "Missing frame breakdown")
    require(abs(row["waitMs"] + row["otherMs"] - row["meanMs"]) < 1e-6, "Inconsistent timing")


def check_windows_comparison(binary, call):
    trial = call("measure", "--backend", "d3d11", "--driver", "hardware", "--seconds", "1",
                 "--resolution", "1920x1080")
    if trial.get("skipped"):
        require(trial["reason"], "No reason for skipping hardware")
    else:
        require(not trial["software"], "Hardware silently fell back to WARP")
        check_time(trial)
    with tempfile.TemporaryDirectory() as temp:
        path = Path(temp) / "comparison.json"
        run = subprocess.run(["dotnet", binary, "compare", "--driver", "warp", "--out", path],
                             timeout=180, capture_output=True, encoding="utf-8")
        require(run.returncode == 0 and "VSync" in run.stdout and "D3D" in run.stdout, "Missing table")
        data = json.loads(path.read_text(encoding="utf-8"))
        require(data["elapsedSeconds"] < 180 and data["cpu"], "No hardware data or too slow")
        print("COMPARISON", json.dumps(data), flush=True)
        rows = data["results"]
        for driver in ("warp", "direct3d12"):
            for mode in ("on", "off"):
                group = [r for r in rows if r["driver"] == driver and r["vsync"] == mode]
                require(len(group) >= 2, "Missing repeated trial")
                for r in group:
                    check_time(r)
                    require(r["device"] and r["driverVersion"] and "refreshHz" in r, "Missing metadata")
                    if driver == "direct3d12":
                        require(r["shader"] == "DXBC", "Expected system D3DCompiler")
        # Software adapters on the runner can share a name but have distinct LUIDs.
        direct = [r for r in rows if r["driver"] in ("warp", "direct3d12")]
        require(all(r["luid"] for r in direct), "Missing DXGI identity")
        reference = next(r for r in direct if r["driver"] == "warp")
        for result in data["comparisons"]:
            group = [r for r in rows if r["driver"] in ("warp", result["driver"])]
            same = len(group) == 8 and all(
                not r["ambiguous"] and r["luid"] == reference["luid"] and
                r["device"].casefold() == reference["device"].casefold() for r in group)
            require(result["valid"] == same and (same or result["reason"]), "Wrong adapter verdict")
        measured = {r["driver"] for r in rows}
        require(data["valid"] == all(c["valid"] for c in data["comparisons"] if c["driver"] in measured),
                "Wrong overall adapter verdict")
        order = [(r["driver"], r["vsync"]) for r in rows]
        require(order[:len(rows)//2] != order[len(rows)//2:], "Identical run order")
        require(run.stderr.strip(), "Missing progress")


def check(out):
    out.mkdir(parents=True, exist_ok=True)
    subprocess.run(["dotnet", "build", PROJECT, "-c", "Release", "-v:q"], check=True)
    tfm = "net10.0-windows" if WINDOWS else "net10.0"
    binary = PROJECT / "bin/Release" / tfm / "PlatformExperiment.dll"

    def call(*args, expected=0):
        run = subprocess.run(["dotnet", binary, *args], capture_output=True, timeout=100)
        require(len(run.stdout.splitlines()) == 1, (args[0], run.returncode, "expected one JSON line"))
        record = json.loads(run.stdout)
        print("PLATFORM", json.dumps(record), flush=True)
        require(run.returncode == expected and record["ok"] == (expected == 0), args[0])
        return record

    comparison = call("verify-comparison")
    require(comparison["same"] and not comparison["differentName"] and
            not comparison["differentId"] and not comparison["ambiguous"], "Adapter validation")
    probe = call("probe")
    require(all(k in probe for k in ("os", "sdl", "gpu", "audio", "gamepads")), "Incomplete probe")
    for driver in ("vulkan", "direct3d12"):
        result = call("compile", "--driver", driver)
        require(result["vertexBytes"] and result["fragmentBytes"], "Empty shader")
        bad = call("compile", "--driver", driver, "--variant", "syntax", expected=2)
        require("Sprite.hlsl" in bad["error"] and bad["line"] > 0, "Lost shader location")
    state = call("verify")
    require(state["tick"] == 535 and state["status"] == "won" and state["sameHash"], "RELAY diverged")
    require(state["pad"] and state["audio"] and state["samples"] >= 32, "Input/audio mismatch")
    for driver in (["warp", "direct3d12", "vulkan"] if WINDOWS else ["vulkan"]):
        backend = "d3d11" if driver == "warp" else "sdl"
        if WINDOWS and backend == "sdl" and not any(g["driver"] == driver and g["available"] for g in probe["gpu"]):
            require(any(g["driver"] == driver and g["reason"] for g in probe["gpu"]), f"Missing {driver} reason")
            print(f"{driver} unavailable on this runner. See probe.")
            continue
        args = ["--backend", backend, "--driver", driver]
        base = out / f"platform-{platform.system().lower()}-{driver}.png"
        call("capture", *args, "--out", base)
        with tempfile.TemporaryDirectory() as temp:
            for variant in ("repeat", "order", "blend", "shader"):
                dest = Path(temp) / (variant + ".png")
                call("capture", *args, "--out", dest, "--variant", variant)
                diff = difference(base, dest)
                if variant == "repeat":
                    require(diff["maximum"] == 0, "Non-repeatable capture")
                else:
                    require(not matches(diff), "Missed " + variant)
        bad = call("capture", *args, "--variant", "syntax", "--out", base, expected=2)
        require("Sprite.hlsl" in bad["error"] and bad["line"] > 0, "Shader error missing location")
        for mode in ("off", "on"):
            timing = call("measure", *args, "--sprites", "10000", "--seconds", "10", "--vsync", mode)
            check_time(timing)
            require(timing["vsync"] == mode and timing["frames"] > 0 and timing["drawCalls"] > 0, "No frames")
            require(0 < timing["medianMs"] <= timing["p95Ms"] <= timing["p99Ms"], "Frame times")
            require(timing["memoryBytes"] > 0 and timing["device"], "Missing device or memory")

    if WINDOWS:
        check_windows_comparison(binary, call)


if __name__ == "__main__":
    if sys.argv[1] == "compare":
        compare(Path(sys.argv[2]))
    else:
        check(Path(sys.argv[1]))
