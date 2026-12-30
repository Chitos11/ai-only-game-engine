"""Run the published save guide on a newly generated starter and replay its recordings."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

from check_platform import binary, build, cli
from window_signals import signals
from save_access import unreadable_save


@contextmanager
def exclusive(file):
    if os.name == "nt":
        import ctypes as c
        from ctypes import wintypes as w
        kernel = c.WinDLL("kernel32", use_last_error=True)
        open_file = kernel.CreateFileW
        open_file.argtypes = (w.LPCWSTR, w.DWORD, w.DWORD, w.LPVOID, w.DWORD, w.DWORD, w.HANDLE)
        open_file.restype = w.HANDLE
        handle = open_file(str(file), 0x80000000, 0, None, 3, 0, None)  # OPEN_EXISTING, no sharing
        if handle == w.HANDLE(-1).value:
            raise c.WinError(c.get_last_error())
        try:
            yield
        finally:
            kernel.CloseHandle(w.HANDLE(handle))
    else:
        import fcntl
        with file.open("rb") as handle:
            fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
            yield


def check(root):
    project = root / "Savings"
    guide = Path("docs/saves.md").read_text(encoding="utf-8")
    files = dict(re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", guide, re.M | re.S))
    assert set(files) == {"Program.cs", "data/level.json"}
    tool = Path("src/Engine.Tool/bin/Release/net10.0/engine.dll").resolve()
    cli(tool, "new", "--template", "starter", "--name", "Savings", "--out", project)
    (project / "Program.Windows.cs").unlink()
    for name, content in files.items():
        (project / name).write_text(content + "\n", encoding="utf-8")
    build(project, "-p:EngineHeadless=true")
    app = binary(project, "Savings", False)
    initial = json.dumps(dict(version=2, data=dict(points=777777, settled=253402300000000))).encode()
    unreadable_save(app, "COUNTER_HOME", "save.json", initial, 777777)
    save = root / "save.json"
    os.environ["COUNTER_HOME"] = str(root)

    live = root / "live.hash"
    hashes = {}

    def play(label, *steps, error=None):
        live.unlink(missing_ok=True)
        path = root / f"{label}.drive.json"
        path.write_text(json.dumps(dict(format=1, steps=steps)), encoding="utf-8")
        tape = root / f"{label}.json"
        p = subprocess.run(["dotnet", app, "play", "--drive", path, "--vsync", "false", "--record", tape],
                           capture_output=True, encoding="utf-8", timeout=120)
        if error:
            assert p.returncode == 3, (label, p.returncode, p.stderr)
            failure = json.loads(p.stderr)
            assert failure["phase"] == "play" and error in failure["error"] and failure["recordingSaved"], failure
        else:
            assert p.returncode == 0, (label, p.returncode, p.stderr)
        snap = cli(app, "snapshot", "--replay", tape)
        hashes[label] = snap["hash"]
        if error:
            assert failure["tick"] == snap["tick"], failure
            if (project / "Probe.cs").exists():
                assert live.read_text() == snap["hash"], label
        else:
            result = json.loads(p.stdout)
            assert result["hash"] == snap["hash"] and result["tick"] == snap["tick"], result
        print(label, snap["tick"], snap["hash"], flush=True)
        return json.loads(tape.read_bytes())["inputs"]

    play("first", dict(ticks=3, down=["D"], expect=dict(points=3)))
    doc = json.loads(save.read_bytes())
    assert doc["version"] == 2 and doc["data"]["points"] == 3
    doc["data"]["settled"] = 1
    save.write_text(json.dumps(doc), encoding="utf-8")
    rows = play("continued", dict(ticks=1, expect=dict(points=28803)),
                dict(focus=False, ticks=950), dict(focus=True, ticks=1, expect=dict(points=28898)))
    assert rows[0]["input"]["load"] == 3 and rows[0]["input"]["away"] > 28800
    assert rows[-1]["input"]["away"] == 95
    save.write_text('{"version":1,"data":{"points":42}}', encoding="utf-8")
    play("old", dict(ticks=1, expect=dict(points=42)))
    assert json.loads(save.read_bytes())["version"] == 2
    for label, content in [("broken", b"{oops"), ("future", b'{"version":9,"data":{}}')]:
        save.write_bytes(content)
        play(label, dict(ticks=1, expect=dict(points=0, rescued=True)))
        assert any(f.read_bytes() == content for f in root.glob("save.json.*.bak"))
    original = save.read_bytes()
    backups = set(root.glob("*.bak"))
    with exclusive(save):
        play("locked", dict(ticks=1), error="Cannot read")
    assert save.read_bytes() == original and set(root.glob("*.bak")) == backups

    # In a second build wrap the session to block writes after reading, restore access
    # at a precise tick and count closures. Keep the guide's game callbacks intact.
    source = files["Program.cs"]
    assert "controls, Start)" in source
    (project / "Program.cs").write_text(source.replace("controls, Start)", "controls, Probe.Wrap(Start))"),
                                        encoding="utf-8")
    (project / "Probe.cs").write_text(Path("tests/SaveDriver.cs").read_text(encoding="utf-8"), encoding="utf-8")
    build(project, "-p:EngineHeadless=true")
    mark = root / "closed.log"
    save.write_bytes(original)
    with exclusive(save):
        play("read-error", dict(ticks=1), error="Cannot read")
    assert not mark.exists() and hashes["read-error"] == hashes["locked"]
    save.unlink()
    block = root / "block-writes"
    block.touch()
    rows = play("blocked", dict(ticks=2, expect=dict(warning=True)), error="Cannot save")
    assert rows[-1]["input"]["warning"] is True and mark.read_text() == "x"
    mark.unlink()
    save.rmdir()
    play("exit-error", dict(ticks=2, expect=dict(warning=True)), error="Cannot save")
    assert mark.read_text() == "x" and hashes["exit-error"] == hashes["blocked"]
    mark.unlink()
    save.rmdir()
    rows = play("retry", dict(ticks=2, expect=dict(warning=True)), dict(ticks=8, expect=dict(warning=True)),
                dict(ticks=2, expect=dict(warning=False)))
    assert [q["input"]["warning"] for q in rows if q["input"].get("warning") is not None] == [True, False]
    block.unlink()
    assert save.is_file() and mark.read_text() == "x"
    old = save.read_bytes()
    play("before-step", dict(ticks=0, expect=dict(points=-1)), error="expected")
    assert mark.read_text() == "x" and save.read_bytes() == old
    # Tick one has its own autosave. A failed expectation must still skip Closed.
    play("mismatch", dict(ticks=1, expect=dict(points=-1)), error="expected")
    assert mark.read_text() == "x"
    play("escape", dict(ticks=2), dict(ticks=1, down=["Escape"]))
    assert mark.read_text() == "xx"
    signals(app, root, save)
    assert mark.read_text() == ("xxx" if os.name == "nt" else "xxxx")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        check(Path(temp))
