"""Run with two published engine.dll files, old then new. No agent or model."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile


# The older CLI cannot list signatures. Run a local reflection probe in that game's own project.
PROBE = """
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
internal static class DescribeCollision
{
    [ModuleInitializer]
    internal static void Print()
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public |
            BindingFlags.Static | BindingFlags.Instance;
        var members = typeof(Engine.TwoD.CollisionSpace2D).GetMembers(flags)
            .Where(m => m is ConstructorInfo or PropertyInfo or FieldInfo or MethodInfo { IsSpecialName: false })
            .Select(m => new {
                signature = m.ToString(),
                parameters = (m as MethodBase)?.GetParameters().Select(p => new {
                    p.Name, value = p.HasDefaultValue ? p.DefaultValue : null
                })
            }).OrderBy(m => m.signature, StringComparer.Ordinal);
        Console.WriteLine(JsonSerializer.Serialize(members));
        Environment.Exit(0);
    }
}
"""


def exercise(tool, project, combined, repetitions):
    subprocess.run(["dotnet", tool, "new", "--name", "Game", "--template", "starter", "--out", project],
                   check=True, stdout=subprocess.DEVNULL)
    game = project / "Demo.cs"
    source = game.read_text()
    if source.count("Player.X++;") != 1:
        raise RuntimeError("Starter rule changed")
    game.write_text(source.replace("Player.X++;", "Player.X += 2;"))
    calls = []

    def run(*args):
        command = ["dotnet", "run", "--", *args]
        result = subprocess.run(command, cwd=project, check=True, capture_output=True, encoding="utf-8")
        calls.append(dict(command=" ".join(command), chars=len(result.stdout) + len(result.stderr)))
        return json.loads(result.stdout.splitlines()[-1])

    flags = ["verify", "--cases", "data/cases.json", "--case", "step"]
    images = []
    for i in range(1, repetitions + 1):
        check = run(*flags, *(["--render", "out"] if combined else []))
        row, = check["results"]
        if row["tick"] != 1 or row["observations"][-1]["state"]["x"] != 2:
            raise RuntimeError("Unexpected final position")
        if combined:
            path = Path(row["image"])
            if not path.samefile(project / "out" / str(i) / "step.png"):
                raise RuntimeError("Unexpected output folder")
        else:
            target = "out/step.png" if i == 1 else f"out/step{i}.png"
            path = Path(run("render", "--ticks", "1", "--replay", "data/win.json", "--out", target)["image"])
        images.append(path)
    if combined:
        methods = run("api", "CollisionSpace2D", "--limit", "500")
        if methods["remaining"]:
            raise RuntimeError("Truncated API")
    else:
        (project / "Probe.cs").write_text(PROBE)
        methods = run()
    if "RegisterTiles" not in str(methods):
        raise RuntimeError("Missing collision API")
    print(json.dumps(dict(version=project.name, checks=repetitions, commands=len(calls),
                          chars=sum(c["chars"] for c in calls), calls=calls)))
    return [path.read_bytes() for path in images]


def main():
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("old", type=Path)
    args.add_argument("new", type=Path)
    pair = args.parse_args()
    for repetitions in (1, 3):
        with tempfile.TemporaryDirectory() as directory:
            before = exercise(pair.old.resolve(), Path(directory) / "old", False, repetitions)
            after = exercise(pair.new.resolve(), Path(directory) / "new", True, repetitions)
            if not all(image.startswith(b"\x89PNG") for image in before) or after != before:
                raise RuntimeError("Images differ")


if __name__ == "__main__":
    main()
