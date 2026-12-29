"""Compare only deterministic fields of CPU measurements from generated games."""
import json
import math
from check_input import invoke


def record(apps, out):
    profiles = {}
    for name in ("starter", "relay", "sunpost", "skyway"):
        app = apps[name]
        args = ["--scene", app.parent / "data/level.json", "--replay", app.parent / "data/win.json"]
        row = json.loads(invoke(app, "perf", *args))
        final = json.loads(invoke(app, "run", *args))
        snapshot = json.loads(invoke(app, "snapshot", *args))
        if not (row["tick"] == final["tick"] == snapshot["tick"] and row["hash"] == snapshot["hash"]
                and row["optimized"] and row["finished"] == final["finished"]):
            raise ValueError(f"{name} changed during perf")
        fields = {"count", "meanUs", "medianUs", "p95Us", "maxUs", "allocatedBytes"}
        counts = {}
        for key in ("step", "snapshot", "draw"):
            metric = row[key]
            count = row["tick"] if key == "step" else (row["tick"] + 9) // 10
            if (metric.keys() != fields or metric["count"] != count
                    or not all(math.isfinite(x) and x >= 0 for x in metric.values())
                    or metric["meanUs"] > metric["maxUs"] + 1e-8
                    or not metric["medianUs"] <= metric["p95Us"] <= metric["maxUs"]):
                raise ValueError(f"{name}: invalid {key} statistics")
            counts[key] = count
        profiles[name] = [sorted(row), counts, row["hash"], row["entities"]]
        print(f"perf {name} matched run and snapshot, counts {counts}")
    (out / "perf.jsonl").write_bytes((json.dumps(profiles, sort_keys=True) + "\n").encode())


def regressions(work, tfm, run):
    project = work / "perf-allocation"
    run(work / "after-sdk/engine.dll", "new", "--name", "TestGame", "--template", "sunpost", "--out", project)
    game = project / "CourierGame.cs"
    source = game.read_text(encoding="utf-8")
    marker = "AddSystem(Move);"
    if source.count(marker) != 1:
        raise ValueError("Expected one SUNPOST movement system")
    game.write_text(source.replace(marker, "AddSystem(_ => GC.KeepAlive(new byte[1024 * 1024]));\n        " + marker),
                    encoding="utf-8")
    run("build", project, "-c", "Release")
    app = project / "bin/Release" / tfm / "TestGame.dll"
    result = json.loads(invoke(app, "perf", "--ticks", "5"))
    if result["step"]["allocatedBytes"] < 1024 * 1024:
        raise ValueError("SUNPOST failed to measure the added 1 MiB per step")
    print("perf SUNPOST detected 1 MiB per step")


def compare(root):
    a, b = [(root / f"{system}-traces/perf.jsonl").read_bytes() for system in ("windows", "linux")]
    if a != b:
        raise ValueError("perf fields, counts, hashes or entity counts differ between systems")
    print("perf matched for four templates")
