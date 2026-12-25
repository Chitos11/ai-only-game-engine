"""Compare generated games on both platforms and break only the sound rule in a throwaway SUNPOST."""
import json
from pathlib import Path
import struct
import subprocess
import sys

from check_input import invoke


SAMPLES = {"relay": ("pickup", "hit", 6, 0), "sunpost": ("letter", "fall", 8, 2), "skyway": ("core", "fall", 3, 0)}


def query(app, replay, name, count):
    raw = invoke(app, "sound", "--replay", app.parent / "data" / (replay + ".json"))
    row = json.loads(raw)
    if b"\r" in raw or not raw.endswith(b"\n") or row["counts"] != {name: count} or row["total"] != count:
        raise ValueError(f"Bad sound summary for {name}/{replay}")
    if len(row["sounds"]) != count or any(c["name"] != name or c["tick"] < 1 for c in row["sounds"]):
        raise ValueError(f"Bad sound events for {name}/{replay}")
    print(f"{name}/{replay} sound: {[e['tick'] for e in row['sounds']]}", flush=True)
    return raw


def wav_checks(app):
    # Only change the generated build's copy. Reuse the shipped PCM format and a single sample frame.
    wav = app.parent / "data/pickup.wav"
    original = wav.read_bytes()
    fmt, frame = original[20:36], original[44:48]

    def chunk(name, payload):
        return name + struct.pack("<I", len(payload)) + payload + bytes(len(payload) % 2)

    def riff(chunks):
        return chunk(b"RIFF", b"WAVE" + chunks)

    header = chunk(b"fmt ", fmt)
    data = chunk(b"data", frame)
    invalid = [riff(data), riff(header), riff(header + chunk(b"data", b"")),
               riff(header + data)[:-1], riff(header + data[:-2]),
               riff(chunk(b"fmt ", b"\x03\x00" + fmt[2:]) + data)]
    results = []
    try:
        for bad in invalid:
            wav.write_bytes(bad)
            error = invoke(app, "validate", code=2)
            if not json.loads(error)["error"].startswith("$.sounds.letter:"):
                raise ValueError("Missing WAV error location")
            results.append(error.rstrip(b"\r\n"))
        wav.write_bytes(riff(header + chunk(b"JUNK", b"abc") + data))
        results.append(invoke(app, "validate").rstrip(b"\r\n"))
    finally:
        wav.write_bytes(original)
    print("SUNPOST sound: six invalid WAVs rejected, odd padded chunk accepted", flush=True)
    return results


def record(apps, out):
    data = []
    for key in ("starter", *SAMPLES):
        app = apps[key]
        data.append(invoke(app, "validate").rstrip(b"\r\n"))
        if key == "starter":
            invoke(app, "sound", code=2)
            continue
        name, loss, total, lost = SAMPLES[key]
        data.extend([query(app, "win", name, total), query(app, loss, name, lost)])
        if key == "sunpost":
            data.extend(wav_checks(app))
        wav = app.parent / "data/pickup.wav"
        hidden = wav.with_suffix(".hidden")
        wav.rename(hidden)
        try:
            error = invoke(app, "validate", code=2)
            if not json.loads(error)["error"].startswith(f"$.sounds.{name}:"):
                raise ValueError(f"{key} did not locate its missing WAV")
            data.append(error.rstrip(b"\r\n"))
        finally:
            hidden.rename(wav)
    (out / "sound-results.jsonl").write_bytes(b"".join(line if line.endswith(b"\n") else line + b"\n" for line in data))


def regressions(work, tfm, run):
    project = work / "sound-sunpost"
    run(work / "after-sdk/engine.dll", "new", "--name", "TestGame", "--template", "sunpost", "--out", project)
    rule = project / "CourierSounds.cs"
    source = rule.read_text(encoding="utf-8")
    guard = "if (game.Taken > before)"
    if source.count(guard) != 1:
        raise ValueError("Expected one SUNPOST pickup rule")
    replay = project / "data/win.json"
    checks = project / "data/checks.json"
    unchanged = work / "state-and-frame.json"
    rows = json.loads(checks.read_bytes())
    for row in rows:
        row.pop("sound", None)
    if not any("expect" in row for row in rows) or not any("frame" in row for row in rows):
        raise ValueError("Need both state and frame checks")
    unchanged.write_text(json.dumps(rows), encoding="utf-8")
    app = project / "bin/Release" / tfm / "TestGame.dll"
    for condition, actual in [("if (game.Taken < before)", 0), ("", 410)]:
        rule.write_text(source.replace(guard, condition), encoding="utf-8")
        run("build", project, "-c", "Release")
        args = [app, "verify", "--replay", replay, "--checks"]
        invoke(*args, unchanged)
        p = subprocess.run(["dotnet", *args, checks], capture_output=True, timeout=90)
        if p.returncode != 1 or p.stderr:
            raise ValueError(f"Expected a sound mismatch, got {p.returncode}")
        error = json.loads(p.stdout)
        if (error["path"], error["tick"], error["expected"], error["actual"], error.get("lastTick")) != (
                "sound[0].count", 410, 8, actual, actual or None):
            raise ValueError(f"Incorrect sound mismatch for count {actual}")
        print(f"SUNPOST sound: state and frame passed, verify caught count {actual} instead of 8", flush=True)


def compare(root):
    files = [(root / f"{system}-traces/sound-results.jsonl").read_bytes() for system in ("windows", "linux")]
    if files[0] != files[1] or len(files[0].splitlines()) != 20:
        raise ValueError("Sound responses or validation results differ")
    print(f"sound-results matched ({len(files[0])} bytes)")


if __name__ == "__main__":
    query(Path(sys.argv[1]), "win", "letter", 8)
