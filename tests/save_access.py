"""Exercise both games with a temporarily unreadable save in an isolated home."""
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile


def unreadable_save(app, variable, filename, original, expected):
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        home = root / "home"
        slot = home / filename
        aside = root / "original"
        drive = root / "one.json"
        drive.write_text('{"format":1,"steps":[{"ticks":1}]}', encoding="utf-8")

        def play(label, denied):
            tape = root / (label + ".json")
            result = subprocess.run(["dotnet", app, "play", "--drive", drive, "--record", tape, "--vsync", "false"],
                                    capture_output=True, encoding="utf-8", timeout=120,
                                    env=dict(os.environ, **{variable: str(home)}))
            assert result.returncode == (3 if denied else 0), (filename, label, result.returncode, result.stderr[:180])
            reply = json.loads(result.stderr if denied else result.stdout)
            replay = json.loads(subprocess.check_output(["dotnet", app, "snapshot", "--replay", tape], timeout=90))
            if denied:
                assert reply["phase"] == "play" and "Cannot read" in reply["error"], reply
                assert reply["recordingSaved"] and reply["tick"] == replay["tick"] == 0
                assert json.loads(tape.read_bytes())["inputs"] == []
            else:
                assert reply["tick"] == replay["tick"] == 1 and reply["hash"] == replay["hash"]
                loaded = json.loads(tape.read_bytes())["inputs"][0]["input"].get("load")
                assert loaded == (None if label == "fresh" else expected)
                assert list(home.iterdir()) == [slot] and slot.is_file()
            print(filename, label, replay["tick"], replay["hash"], flush=True)

        play("fresh", False)
        slot.write_bytes(original)
        slot.rename(aside)
        slot.mkdir()
        play("directory", True)
        assert aside.read_bytes() == original and list(home.iterdir()) == [slot] and not list(slot.iterdir())
        slot.rmdir()
        aside.rename(slot)
        play("after-directory", False)

        if sys.platform != "linux":
            return
        if os.geteuid() == 0:
            print("Skipping denied-folder test as root bypasses directory permissions", flush=True)
            return
        slot.write_bytes(original)
        mode = stat.S_IMODE(home.stat().st_mode)
        try:
            home.chmod(0)
            play("denied", True)
        finally:
            home.chmod(mode)
        assert list(home.iterdir()) == [slot] and slot.read_bytes() == original
        play("after-denied", False)
