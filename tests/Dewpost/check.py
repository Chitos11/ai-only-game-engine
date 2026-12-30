"""CLI, data and SDL integration tests. All saves and recordings are temporary."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from save_access import unreadable_save


def write(path, value):
    path.write_text(json.dumps(value) + "\n", encoding="utf-8")
    return path


def check_names(data, route):
    stations = {t["id"]: t["label"] for t in route["trays"]}
    for language in ("ko", "en"):
        strings = json.loads((data / "languages" / (language + ".json")).read_bytes())["strings"]
        names = set()
        for coat in route["coats"]:
            title = strings[coat["label"]]
            assert strings[stations[coat["tray"]]] in title, (language, coat["id"], title)
            assert title not in names, (language, title)
            names.add(title)


def check_limits(data, temp, run):
    # The beacon's sixteenth price is 8,137,061,629,162,337. The seventeenth
    # exceeds the coin cap even though the nominal level limit is still 100.
    scene = json.loads((data / "level.json").read_bytes())
    route = scene["resources"]["dew.route"]
    route["trays"][11]["cost"] = 10**15
    last = (11 * 100 + 16) * 100  # 99 stamps, plus the initial voyage
    route["goals"][2]["target"] = last
    route["coats"][23]["level"] = 16
    path = temp / "level.json"
    run("validate", "--scene", write(path, scene))
    for item, field, maximum, location in [
            (route["goals"][2], "target", last, "goals[2].target"),
            (route["coats"][23], "level", 16, "coats[23].level")]:
        item[field] = maximum + 1
        error = run("validate", "--scene", write(path, scene), fails=True)
        message = json.dumps(error)
        assert "level.json" in message and location in message, message[:600]
        item[field] = maximum
    print("Affordable order and coating boundaries passed", flush=True)


def check_notices(run, replay):
    for elapsed, ko, en in [([65], "1분 5초", "1m 5s"), ([1], "1초", "1s"),
                             ([3600], "1시간 0분", "1h 0m"), ([28800], "8시간 0분", "8h 0m"),
                             ([28800, 28800, 65], "16시간 1분", "16h 1m")]:
        for full in (True, False):
            orders = [dict(away=seconds, ticket=i) for i, seconds in enumerate(elapsed)]
            orders[0]["load"] = dict(full=full, levels=[0]*12, owned=[False]*24)
            path = replay("duration", *orders)
            for lang, expected in [("ko", ko), ("en", en)]:
                field = "notice" if elapsed == [1] else "line1"
                ui = run("ui", "--name", field, "--language", lang, "--replay", path)
                text = ui["elements"][0]
                assert text["visible"] and expected in text["text"], (lang, expected, text["text"])
    failed = replay("warn", dict(saveFailed=True, away=65))
    for lang, phrase in [("ko", "저장"), ("en", "save")]:
        ui = run("ui", "--replay", failed, "--language", lang, "--name", "notice")
        assert ui["elements"][0]["visible"] and phrase in ui["elements"][0]["text"]
    print("Duration formatting and save warnings passed", flush=True)


def blocked_window(root, temp, binary, run):
    blocked = temp / "locked"
    blocked.mkdir()
    # A copy of the window entry point obstructs the slot after the first
    # successful live step. Keep the save code and the replay player intact.
    project = temp / "block-writes" / "Dewpost"
    shutil.copytree(root, project, ignore=shutil.ignore_patterns("bin", "obj"))
    main = project / "Program.cs"
    source = main.read_text(encoding="utf-8")
    before = "return desk.Session(play);"
    assert source.count(before) == 1
    main.write_text(source.replace(before, """var session = desk.Session(play);
            return session with { Step = (state, input) =>
            {
                session.Step(state, input);
                if (game.Tick == 1)
                    Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("DEWPOST_HOME")!, "post.json"));
            } };"""), encoding="utf-8")
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-p:EngineHeadless=true"], check=True)
    binary = project / binary.relative_to(root)
    steps = [dict(resize=dict(width=720, height=900), ticks=1)]
    # Reset forces a save regardless of how quickly the renderer advances.
    for x, y, page in [(612, 242, 3), (300, 710, 7), (360, 540, 8), (360, 540, 0)]:
        steps.append(dict(pointer=dict(x=x, y=y, button="down"), ticks=1))
        steps.append(dict(pointer=dict(x=x, y=y, button="up"), ticks=1, expect=dict(page=page)))
    steps.append(dict(ticks=2, expect=dict(page=0, saveFailed=True)))
    script = write(temp / "locked-drive.json", dict(format=1, steps=steps))
    tape = temp / "locked-record.json"
    result = subprocess.run(["dotnet", binary, "play", "--drive", script, "--vsync", "false",
                             "--record", tape], cwd=root, text=True, capture_output=True,
                            env=dict(os.environ, DEWPOST_HOME=str(blocked)), encoding="utf-8", timeout=120)
    assert result.returncode == 1 and "post.json" in result.stderr and "Unhandled" not in result.stderr, (
        result.returncode, result.stderr[:240])
    assert (blocked / "post.json").is_dir()
    state = json.loads(result.stdout)
    assert state["state"]["saveFailed"] and state["tick"] == 11
    assert run("snapshot", "--replay", tape)["hash"] == state["hash"]
    print("Blocked window remained playable, recorded warning and returned exit code 1", flush=True)


def check(root, temp, seed, *, windows=True):
    data = root / "data"
    binary = root / "bin/Release/net10.0/Dewpost.dll"
    home = temp / "save"
    home.mkdir()
    here = Path(__file__).resolve().parent

    def run(*args, fails=False):
        process = subprocess.run(["dotnet", binary, *args], cwd=root, text=True,
                                 encoding="utf-8", capture_output=True, timeout=360,
                                 env=dict(os.environ, DEWPOST_HOME=str(home)))
        if (process.returncode == 0) == fails:
            raise AssertionError((args, process.returncode, process.stdout[:640], process.stderr[:640]))
        return json.loads(process.stderr if fails else process.stdout)

    def replay(name, *inputs):
        return write(temp / (name + ".json"), [
            {"ticks": 1, "input": dict(press=x) if isinstance(x, str) else x}
            for x in inputs])

    scene = json.loads((data / "level.json").read_bytes())
    check_names(data, scene["resources"]["dew.route"])
    run("validate")
    assert run("verify", "--cases", data / "cases.json")["failed"] == 0
    print("Progression, audio and offline verify cases passed", flush=True)
    for duration in (-1, 0, 1, 28799, 28800, 2880000):
        order = dict(away=duration, ticket=3)
        state = run("run", "--replay", replay("elapsed", order, order))["state"]
        assert state["coins"] == state["gift"] == min(max(0, duration), 28800)
    for kind, field, value, error in [
            ("trays", "id", "funnel", "trays[1].id"),
            ("coats", "tray", "ghost", "coats[1].tray"),
            ("coats", "cost", -1, "coats[1].cost"),
            ("trays", "cost", 0, "trays[1].cost"),
            ("coats", "level", 101, "coats[1].level"),
            ("goals", "target", 99999999999, "goals[1].target"),
            ("trays", "label", "no-such-entry", "trays[1].label")]:
        mutated = json.loads((data / "level.json").read_bytes())
        mutated["resources"]["dew.route"][kind][1][field] = value
        failure = run("validate", "--scene", write(temp / "level.json", mutated), fails=True)
        message = json.dumps(failure)
        assert "level.json" in message and error in message, message[:600]
        if field == "label":
            assert "languages/" in message and "no-such-entry" in message
    print("Seven invalid data reports passed", flush=True)
    check_limits(data, temp, run)
    check_notices(run, replay)

    limit = 9_000_000_000_000_000
    def stock(size, count):
        return dict(load=dict(coins=limit, voyage=limit, lifetime=limit,
                              full=True, stamps=98, levels=[80]*size, owned=[True]*count))
    late = stock(12, 24)
    sale = replay("sale", late, "max")
    plans = replay("plans", late, "plans")
    profiles = [
        ("early", replay("ten", "ten"), "trays/buy-11/buy"),
        ("sealed", replay("sealed", "plans"), "coats/coat-23/coat"),
        ("sale", sale, "trays/buy-11/buy"),
        ("plans", plans, "coats/coat-23/coat"),
        ("depart", replay("depart", late, "map", "sail"), None),
        ("gift", replay("gift", dict(away=90000)), None),
        ("brief", replay("brief", "settings", dict(away=1)), None),
        ("warning", replay("warning", dict(away=65, saveFailed=True)), None),
        ("settings", replay("settings", late, "settings"), None),
        ("results", data / "finish.json", None),
    ]
    for size in ("1280x720", "720x1280"):
        for name, path, target in profiles:
            args = ["--size", size, "--replay", path]
            if target:
                args += ["--reveal", target]
            overflow = run("ui", *args, "--language", "all", "--overflow", "true")
            assert overflow["matched"] == 0, (name, size, overflow["elements"][:2])
            if size == ("1280x720" if name in ("early", "plans", "settings", "results") else "720x1280"):
                img = temp / (name + ".png")
                render = run("render", *args, "--language", "ko" if name in
                             ("early", "plans", "gift", "settings", "brief") else "en", "--out", img)
                assert img.stat().st_size > 1000 and not any(render.get(key) for key in
                    ("warnings", "truncatedLines", "missingCodePoints", "skippedText", "missingFonts"))
        print("UI passed", size, flush=True)

    route = scene["resources"]["dew.route"]
    while len(route["trays"]) < 200:
        key = "extra-" + str(len(route["trays"]))
        route["trays"].append(dict(route["trays"][0], id=key))
    while len(route["coats"]) < 200:
        i = len(route["coats"])
        route["coats"].append(dict(route["coats"][0], id="more-" + str(i), tray=route["trays"][i]["id"]))
    custom = write(temp / "large.json", scene)
    expanded = stock(200, 200)
    for name, args, initial, nt, nc in [("normal", [], late, 12, 24),
                                        ("large", ["--scene", custom], expanded, 200, 200)]:
        for tab, lst, row, count in [("stations", "trays", "buy", nt), ("plans", "coats", "coat", nc)]:
            path = replay("test", initial, tab)
            target = f"{lst}/{row}-{count-1}/{row}"
            ui = run("ui", *args, "--replay", path, "--reveal", target, "--name", target)
            assert ui["elements"][0]["visible"] and next(
                x["total"] for x in ui["lists"] if x["name"] == lst) == count
            perf = run("perf", *args, "--replay", path, "--from", "101", "--ticks", "1100")
            assert perf["step"]["count"] == 1000 and perf["draw"]["count"] == 100
            costs = {key: perf[key] for key in ("step", "draw")}
            print("perf", name, tab, json.dumps(costs), flush=True)

    if not windows:
        return
    original = json.loads(seed.read_bytes())
    progress = original["data"]["progress"]
    progress["coins"] = progress["lifetime"] = progress["voyage"] = 777777
    unreadable_save(binary, "DEWPOST_HOME", "post.json", json.dumps(original).encode(), progress)
    blocked_window(root, temp, binary, run)
    save = home / "post.json"

    def drive(script, name, hashes=None):
        tape = temp / (name + ".json")
        result = run("play", "--drive", script, "--vsync", "false", "--record", tape)
        assert run("snapshot", "--replay", tape)["hash"] == result["hash"]
        if hashes is not None:
            hashes.add(result["hash"])
        print(name, result["tick"], result["hash"], flush=True)
        return result["state"], json.loads(tape.read_bytes())["inputs"]

    # A minute of simulated absence straddles multiple focus changes. Never
    # convert a partial step separately or let it advance the game clock.
    for ticks in (9, 10, 599, 600, 99998):
        script = write(temp / "pause.json", dict(format=1, steps=[
            dict(ticks=1), dict(focus=False, ticks=7, tick=1),
            dict(minimized=True, ticks=ticks-9, tick=1),
            dict(focus=True, ticks=2, tick=1), dict(minimized=False, ticks=0, tick=1),
            dict(ticks=1, tick=2, expect=dict(page=5 if ticks >= 600 else 0,
                                             gift=ticks//10, seconds=ticks//10))]))
        records = []
        hashes = set()
        for i in range(3 if ticks == 600 else 1):
            save.unlink(missing_ok=True)
            _, tape = drive(script, f"pause-{ticks}-{i}", hashes)
            records.append(tape)
            assert [row["input"]["away"] for row in tape if row["input"].get("away")] == (
                [ticks//10] if ticks >= 10 else [])
        assert len(hashes) == 1 and all(t == records[0] for t in records)
    for style in ("keyboard", "pad", "mouse"):
        shutil.copyfile(seed, save)
        state, _ = drive(here / (style + ".json"), style)
        assert state["orders"] == 10 and state["improvements"] == state["stamps"] == 1
        assert state["english"] and state["full"] and state["volume"] == 4

    # The next session loads exactly the preceding progress. Backdate only its
    # settlement timestamp to leave more than eight hours between real launches.
    for index in range(3):
        doc = json.loads(save.read_bytes())
        previous = doc["data"]["progress"]
        doc["data"]["savedAt"] = 1
        write(save, doc)
        state, tape = drive(here / "resume.json", "resume" + str(index))
        assert tape[0]["input"]["load"] == previous and tape[0]["input"]["away"] > 28800
        assert state["coins"] == previous["coins"] + 57605 + 12 + (previous["carry"] + 8) // 10
        assert state["volume"] == 4 and state["stamps"] == 1
        assert state["page"] == 0 and state["seconds"] == 6 and state["gift"] == 12
        assert tape[-1]["input"]["away"] == 6
    print("Verified three window restarts and three control methods", flush=True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as directory:
        check(Path(sys.argv[1]).resolve(), Path(directory), Path(sys.argv[2]).resolve())
