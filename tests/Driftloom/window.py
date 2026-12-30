"""Real SDL sessions, each with an isolated save and a separate replay process."""
from pathlib import Path
import json
import os
import subprocess
import sys
import tempfile

from ci import command


def drive(app, home, steps, expected=None):
    env = dict(os.environ, DRIFTLOOM_HOME=str(home))
    with tempfile.TemporaryDirectory() as tmp:
        script = Path(tmp) / "drive.json"
        record = Path(tmp) / "tape.json"
        script.write_text(json.dumps(dict(format=1, steps=steps)), encoding="utf-8")
        args = ["play", "--drive", script, "--record", record, "--vsync", "false"]
        result = command(app, *args, env=env)
        out = command(app, "snapshot", "--replay", record, env=dict(env, DRIFTLOOM_HOME=tmp))
        assert result["hash"] == out["hash"] and result["tick"] == out["tick"], (result, out)
        if expected is not None:
            assert command(app,"run","--replay",record)["state"]["stage"] == expected
        print(record.name, result["tick"], result["hash"], flush=True)
        return json.loads(record.read_text(encoding="utf-8"))


def safety(app):
    begin = [dict(down=["Enter"],ticks=2,expect=dict(stage=1))]
    for original in [b"{", b'{"version":9,"data":{}}']:
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "save.json"
            path.write_bytes(original)
            drive(app, d, begin)
            assert path.read_bytes() == original or any(p.read_bytes() == original for p in Path(d).glob("*.bak"))
    with tempfile.TemporaryDirectory() as d:
        path = Path(d) / "save.json"
        path.mkdir()
        (path / "keep").write_bytes(b"other")
        drive(app, d, [dict(**begin[0], tick=2), dict(ticks=1,expect=dict(warning=True))])
        assert (path / "keep").read_bytes() == b"other"


def windows(app, plans):
    with tempfile.TemporaryDirectory() as d:
        for plan in plans:
            steps = json.loads(Path(__file__).with_name(plan+".json").read_text(encoding="utf-8"))["steps"]
            drive(app, d, steps, {"port":3,"dusk":4}.get(plan,2))
            p = json.loads((Path(d)/"save.json").read_text(encoding="utf-8"))["data"]
            assert p["stage"] == {"port":3,"dusk":1}.get(plan,2) and p["volume"] == 3, p


def focus(app):
    with tempfile.TemporaryDirectory() as d:
        drive(app,d,[
            dict(down=["Enter"],ticks=1),dict(up=["Enter"],down=["W"],ticks=1),
            dict(focus=False,ticks=30,tick=2),dict(focus=True,ticks=5,tick=7,expect=dict(z=-0.16000001))])


if __name__ == "__main__":
    app = Path(sys.argv[1]).resolve()
    if sys.argv[2:]:
        windows(app,sys.argv[2:])
    else:
        safety(app)
        focus(app)
        windows(app,["keyboard","port","dusk"])
        windows(app,["mouse"])
        windows(app,["pad"])
