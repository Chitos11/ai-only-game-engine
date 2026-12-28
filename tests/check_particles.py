"""Compile the particle guide and exercise the real CLI, headless GPU and live editor."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from check_platform import binary, build, cli, require, WINDOWS


def sparks(tool, project, probe=False):
    cli(tool, "new", "--template", "starter", "--name", "Sparks", "--out", project)
    (project / "Program.Windows.cs").unlink()
    doc = Path("docs/particles.md").read_text(encoding="utf-8")
    blocks = re.findall(r"^### `([\w./]+)`\n```(?:csharp|json)\n(.*?)\n```", doc, re.M | re.S)
    files = {"Program.cs", "data/input.json", "data/level.json", "data/particles.json"}
    require({p for p, _ in blocks} == files, "Incomplete particle guide")
    for path, body in blocks:
        (project / path).write_bytes((body + "\n").encode("utf-8"))
    if probe:
        source = project / "Program.cs"
        text = source.read_text(encoding="utf-8")
        hook = next(s.split(" = ")[1].removesuffix(",") for s in text.splitlines() if "Window = " in s)
        source.write_text(text.replace(hook, f"ParticleProbe.Connect({hook})"), encoding="utf-8")
        shutil.copyfile("tests/ParticleProbe.cs", project / "ParticleProbe.cs")
        build(project, "-p:EngineHeadless=true", "-p:AssemblyName=GpuProbe", "-p:StartupObject=ParticleProbe")
        return binary(project, "GpuProbe", False)
    build(project, "-p:EngineHeadless=true")
    return binary(project, "Sparks", False)


def record_particles(target):
    with tempfile.TemporaryDirectory() as temp:
        sdk = Path(temp) / "sdk"
        subprocess.run(["dotnet", "publish", "src/Engine.Tool", "-c", "Release", "-o", sdk], check=True)
        return exercise_particles(sdk / "engine.dll", Path(temp) / "sparks", target)


def check_rules(project):
    # Compile a game library consumer without the CLI, even as a transitive reference.
    rules = project.parent / "ParticleRules"
    rules.mkdir()
    for name in ("Engine.Core.dll", "Engine.Rendering.dll"):
        shutil.copyfile(project / "lib" / name, rules / name)
    (rules / "Rules.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <Reference Include="Engine.Core"><HintPath>Engine.Core.dll</HintPath></Reference>
    <Reference Include="Engine.Rendering"><HintPath>Engine.Rendering.dll</HintPath></Reference>
  </ItemGroup>
</Project>
""", encoding="utf-8")
    (rules / "Program.cs").write_text("""using System;
using Engine.Core;
using Engine.Rendering;

var original = new Rules();
var torch = new ParticleEmitter("torch", 0, default, -90, 57);
if (!original.Events.TryAddContinuous(torch, retainTicks: 24)) throw new Exception();
var copy = new Rules();
copy.RestoreSnapshot(original.SaveSnapshot());
if (copy.Events[0] != original.Events[0] || original.StateHash() != copy.StateHash() ||
    typeof(ParticleCatalog).Assembly != typeof(ParticleEmitter).Assembly) throw new Exception();
if (!copy.Events.TryAddBurst(new("hit", 101), retainTicks: 3) || copy.Events.Count != 2)
    throw new Exception("Lost the saved torch");
copy.Events.Stop(0, 101);
if (copy.Events.TryAddBurst(new("hit", 103), retainTicks: 1)) throw new Exception("Lost a saved tail");
if (!copy.Events.TryAddBurst(new("hit", 104), retainTicks: 1) || copy.Events[0].Name != "torch")
    throw new Exception("Wrong retention window");
Console.WriteLine(GameJson.Write(new { ok = true }));

sealed class Rules : Simulation<int>
{
    public Rules() : base(60)
    {
        Components.RegisterResource<ParticleList>("demo.list");
        World.AddResource(new ParticleList(2));
    }
    public ParticleList Events => World.GetResource<ParticleList>();
    protected override void Update(int input) { }
}
""", encoding="utf-8")
    build(rules)
    cli(binary(rules, "Rules", False))
    print("Sparks: game rules saved and restored particles without Engine.Cli")


def exercise_particles(tool, project, target):
    app = sparks(tool, project)
    check_rules(project)
    data = project / "data"
    root = ["--data", data]
    require(cli(app, "validate", *root)["particles"] == 3, "Missing validation")
    require("particle" in cli(app, "describe")["assets"]["kinds"], "Missing particle kind")
    assets = cli(app, "assets", *root, "--kind", "particle", "--name", "torch")
    require(assets["assets"][0]["useCount"] == 1 and assets["uses"][0]["entity"] == "runner", assets)
    burst = cli(app, "particles", *root, "--name", "hit")
    require(burst["durationTicks"] == 21 and burst["peak"] == 24 and burst["bounds"]["right"] > 90, burst)
    flame = cli(app, "particles", *root, "--name", "torch")
    require(flame.get("durationTicks") is None and flame["peak"] == 30, flame)
    page = cli(app, "frame", *root, "--ticks", "14", "--name", "hit", "--limit", "3", "--from", "3")
    require(page["matched"] == 24 and page["remaining"] == 18 and len(page["commands"]) == 3, page)
    cli(app, "frame", *root, "--ticks", "14", "--groups", "true")

    hits = project / "two-hits.json"
    hits.write_text('[{"ticks":10,"input":{}},{"ticks":1,"input":{"hit":true}},{"ticks":14,"input":{}}]',
                    encoding="utf-8")
    for tick, count in ((10, 24), (11, 48), (24, 48), (25, 24)):
        both = cli(app, "frame", *root, "--replay", hits, "--ticks", str(tick), "--name", "hit")
        require(both["matched"] == count, (tick, count, both["matched"]))

    replay = project / "round.json"
    inputs = [{"ticks": 10, "input": {}}, {"ticks": 2, "input": {"pause": True}},
              {"ticks": 2, "input": {}}, {"ticks": 1, "input": {"stop": True}},
              {"ticks": 7, "input": {}}, {"ticks": 1, "input": {"hit": True}}, {"ticks": 19, "input": {}}]
    replay.write_text(json.dumps(inputs), encoding="utf-8")
    result = cli(app, "trace", *root, "--replay", replay, "--out", target)
    frames = []
    for tick in (3, 4, 10, 11, 12, 15, 23, 37, 42):
        frame = cli(app, "frame", *root, "--ticks", str(tick), "--replay", replay, "--detail", "true", "--limit", "200")
        require(frame["hashChecked"] and frame["remaining"] == 0, frame["total"])
        frames.append(frame)
    require(frames[2]["commands"] == frames[3]["commands"] == frames[4]["commands"], "Pause changed frame")
    require(any(c.get("name") == "torch" for c in frames[5]["commands"]), "Missing stopped tail")
    require(all(c.get("name") != "torch" for c in frames[-1]["commands"]), "Torch did not stop")
    target.with_name("particle-frames.jsonl").write_bytes(
        b"".join(json.dumps(f, sort_keys=True).encode() + b"\n" for f in frames))

    scene = data / "level.json"
    original = scene.read_text(encoding="utf-8")
    scene.write_text(original.replace('"torch"', '"torhc"'), encoding="utf-8")
    bad = cli(app, "validate", *root, codes=(2,))
    require(any(e.get("kind") == "particle" and "torch" in e["allowed"] and "flame" in e["path"]
                for e in bad["errors"]), bad)
    edited = json.loads(original)
    runner = edited["entities"][0]["components"]["demo.runner"]
    runner["torch"] = {"name": "torhc", "seed": 57}
    runner["hits"] = {"capacity": 21, "items": [{"name": "hti", "seed": 3}]}
    scene.write_text(json.dumps(edited), encoding="utf-8")
    nested = cli(app, "validate", *root, codes=(2,))
    require(nested["errorCount"] == 2 and
            any(e["path"].endswith(".torch.name") and "torch" in e["allowed"] for e in nested["errors"]) and
            any(e["path"].endswith(".hits.items[0].name") and "hit" in e["allowed"] for e in nested["errors"]), nested)
    runner["torch"]["name"] = "torch"
    runner["hits"]["items"][0]["name"] = "hit"
    scene.write_text(json.dumps(edited), encoding="utf-8")
    cli(app, "validate", *root)
    for effect in ("torch", "hit"):
        used = cli(app, "assets", *root, "--kind", "particle", "--name", effect)
        require(used["assets"][0]["useCount"] == 2 and len(used["uses"]) == 2, used)
    scene.write_text(original, encoding="utf-8")
    art = data / "particles.json"
    art.write_text('{"format":1,"effects":{"bad":{"life":0,"count":0,"region":"none/spark"}}}', encoding="utf-8")
    bad = cli(app, "validate", *root, codes=(2,))
    require(bad["errorCount"] == 3 and all("bad" in e["path"] for e in bad["errors"]), bad)

    # A stop must take a writable variable. Check both common mistakes in generated client code.
    source = project / "Invalid.cs"
    source.write_text("""using Engine.Core;
using Engine.Rendering;
class Invalid {
    public ParticleEmitter Value { get; set; }
    void Stop(Entity entity) {
        Value.Stop(1);
        entity.Get<ParticleEmitter>().Stop(1);
    }
}
""", encoding="utf-8")
    failed = subprocess.run(["dotnet", "build", project, "-c", "Release", "--no-restore", "-p:EngineHeadless=true"],
                            capture_output=True, encoding="utf-8", errors="replace", timeout=90)
    errors = re.findall(r"Invalid\.cs\((\d+),\d+\).*?\b(?:CS0206|CS1510)\b", failed.stdout)
    require(failed.returncode != 0 and set(errors) == {"6", "7"}, failed.stdout[-1000:])
    print("Sparks: overlapping hits, nested assets, diagnostics, read-only calls, stop, pause and nine detailed frames passed")
    return result


def window_particles(tool, project):
    from check_render import ENV, decode
    app = sparks(tool, project, probe=True)
    data = project / "data"
    stress = project / "stress.json"
    stress.write_text(json.dumps({"format": 1, "effects": {"load": {
        "count": 100, "interval": 1, "life": 20, "shape": "circle", "radius": 12,
        "angle": [0, 360], "speed": [0, 2], "spin": [-5, 5], "rotation": [0, 360],
        "startSize": [1, 3], "endSize": 6, "endColor": "#ff800000"}}}), encoding="utf-8")
    env = ENV if WINDOWS else dict(ENV, SDL_VIDEO_DRIVER="offscreen")
    # Software Vulkan renders more than 200 complete frames here including readback.
    rendered = subprocess.run(["dotnet", app, "check-pixels", data / "level.json", stress],
                              env=env, check=True, stdout=subprocess.PIPE, timeout=360)
    stats = json.loads(rendered.stdout)
    require(stats["ok"] and stats["passes"] == 40 and stats["ms"] > 0, stats)
    print("Sparks: 43 replay frames, four restored runs and 2000-piece GPU render including readback", stats)
    args = ["--data", data, "--scene", data / "level.json"]
    tape = project / "live.json"
    before = cli(app, "snapshot", *args, "--ticks", "14")
    live = cli(app, "play", *args, "--watch", "true", "--record", tape,
               env=dict(os.environ, PARTICLE_EDIT=str(data / "particles.json")))
    saved = cli(app, "snapshot", *args, "--replay", tape)
    require(live["tick"] == 14 and live["hash"] == before["hash"] == saved["hash"], live)
    inputs = json.loads(tape.read_bytes())["inputs"]
    require(sum(row["ticks"] for row in inputs) == 14 and
            all(not any(row["input"].values()) for row in inputs), inputs)
    capture, = app.parent.glob("particles-*.rgba")
    size = capture.stem.removeprefix("particles-")
    width, height = map(int, size.split("x"))
    png = project / "watch.png"
    cli(app, "render", *args, "--replay", tape, "--size", size, "--out", png, env=ENV)
    require(decode(png, width, height) == capture.read_bytes(), "SDL edit and render pixels differ")
    print("Sparks: live edit, rejection, recovery, recording, hash and SDL/render matched", live["hash"])
