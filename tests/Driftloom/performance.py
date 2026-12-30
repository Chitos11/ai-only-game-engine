"""Run standard perf, then an instrumented copy of the game for the read split.

Never patches installed libraries or the source project. The extra counters
are built inside a temporary project and do not ship with the game.
"""
import json
import sys
from pathlib import Path
import tempfile
import shutil
import subprocess

from ci import command


def population(path):
    sheet = json.loads(path.read_text(encoding="utf-8"))
    parts = sheet["entities"]
    for i in range(9*len(parts)):
        loc = dict(x=(12+i//26)*(1 if i%2==0 else -1),y=1.6,z=-51-i%26)
        parts.append(dict(id=f"warehouse-{i}",prefab="crate",components={
            "engine.collision3d":{"center":loc,"size":dict(x=.84,y=1.2,z=.8)}}))
    path.write_text(json.dumps(sheet),encoding="utf-8")


def perf(app, data):
    result = command(app,"perf","--scene",data/"list.json","--replay",data/"basic.json",
                     "--from","1400","--ticks","1580")
    print(json.dumps({k:result[k] for k in ("engineCommit","entities","hash","step","draw")}), flush=True)
    return result["hash"]


def instrument(game):
    def change(name,old,new):
        p = game / (name+".cs")
        source = p.read_text(encoding="utf-8")
        assert source.count(old)==1,old
        p.write_text(source.replace(old,new),encoding="utf-8")
    for name,member in [("Watch","Sees"),("Selection","Eligible")]:
        change(name, f"public bool {member}(Piece", f"""public bool {member}(Piece p)
    {{
        long t = Stamp();
        bool value = Timed{member}(p);
        ReadTime += Stamp()-t;
        return value;
    }}

    bool Timed{member}(Piece""")
    change("Travel","float Clearance(Vector3 direction)", """float Clearance(Vector3 direction)
    {
        long t = Stamp();
        float length = TimedClearance(direction);
        ReadTime += Stamp()-t;
        return length;
    }

    float TimedClearance(Vector3 direction)""")
    change("Watch","public bool NextPoint(Piece", """public bool NextPoint(Piece eye,Vector3 target,out Vector3 aim)
    {
        long t = Stamp();
        bool ok = TimedPath(eye,target,out aim);
        ReadTime += Stamp()-t;
        Paths++;
        return ok;
    }

    bool TimedPath(Piece""")
    change("View","view.Draw(shape,","Calls++; view.Draw(shape,")
    (game/"Program.cs").write_text(Path(__file__).with_name("ReadTime.txt").read_text(encoding="utf-8"),
                                   encoding="utf-8")


if __name__=="__main__":
    project = Path(sys.argv[1]).resolve()
    app = project/"bin"/"Release"/"net10.0"/"Driftloom.dll"
    with tempfile.TemporaryDirectory() as d:
        temp = Path(d)
        base = project/"data"
        dense = temp/"data"
        shutil.copytree(base,dense)
        population(dense/"dusk.json")
        expected = [perf(app, data) for data in (base,dense)]
        timed = temp/"Driftloom"
        shutil.copytree(project,timed,ignore=shutil.ignore_patterns("bin","obj"))
        instrument(timed)
        subprocess.run(["dotnet","build",timed,"-c","Release","-p:EngineHeadless=true"],check=True)
        for data, digest in zip((base,dense),expected):
            subprocess.run(["dotnet",timed/app.relative_to(project),data,digest],check=True)
