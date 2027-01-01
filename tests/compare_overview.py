"""Fixed, local Linux workflow. Pass three checkout roots with Engine.Tool built in Release.

Example: python3 tests/compare_overview.py M0_ROOT M4_8C_ROOT . --check-shared
Only generated copies are edited. No agent, grading or network service is invoked.
"""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
from unittest.mock import patch


RULES = {
    "starter": ("Demo.cs", "Player.X++;", "Player.X += 0;"),
    "shared-gate": ("Dock.cs", "input.Right ? 1", "input.Right ? 0"),
    "shared-stage": ("Motion.cs", "input.Right ? 75", "input.Right ? 0"),
}
BINARY = "bin/Release/net10.0/Game.dll"
BUILD = ["dotnet", "build", "-c", "Release", "-v:q"]


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


class Generator:
    def __init__(self, root):
        self.tool = root / "src/Engine.Tool/bin/Release/net10.0/engine.dll"
        require(self.tool.is_file(), "Build Engine.Tool in Release first")
        spec = importlib.util.spec_from_file_location("fixtures", root / "bench/fixtures.py")
        self.fixtures = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.fixtures)

    @staticmethod
    def call(folder, *args):
        subprocess.run(args, cwd=folder, check=True, stdout=subprocess.DEVNULL)

    def create(self, folder, name):
        project = folder / "Game"
        if name == "starter":
            self.call(folder, "dotnet", self.tool, "new", "--name", "Game", "--out", project)
        else:
            with patch.dict(os.environ, PILOT_ENGINE_TOOL=str(self.tool)):
                self.fixtures.create_game(self, folder, project, name)
        self.call(project, *BUILD)
        return project


def legacy_shape(project, new):
    # A generated build has a different default scene path in each temporary directory.
    def query(command):
        return json.loads(subprocess.check_output(["dotnet", BINARY, command], cwd=project))
    description = query("describe")
    help_text = query("--help")
    for doc in (description, help_text):
        if new:
            doc["commands"].pop("overview")
            doc["commands"]["describe"].remove("--section")
    for key in ("cases", "workflow", "perf"):
        help_text[key] = type(help_text[key]).__name__
    for key in ("music", "export", "verify"):
        help_text["audio"][key] = type(help_text["audio"][key]).__name__
    help_text["defaultScene"] = Path(help_text["defaultScene"]).name
    return description, help_text


def exercise(project, name, mode):
    source, old, broken = RULES[name]
    path = project / source
    original = path.read_text(encoding="utf-8")
    require(original.count(old) == 1, f"{name}: rule changed")
    calls = []

    def invoke(args, code=0):
        result = subprocess.run(args, cwd=project, capture_output=True, encoding="utf-8", timeout=180)
        require(result.returncode == code, f"{name} {mode} {args}: {result.returncode} != {code}")
        calls.append(len(result.stdout) + len(result.stderr))
        return result.stdout

    def cli(*args, code=0):
        result = json.loads(invoke(["dotnet", BINARY, *args], code))
        require(result["ok"] == (code == 0), f"{name}: unexpected result")
        return result

    def change(text, code):
        path.write_text(text, encoding="utf-8")
        invoke([*BUILD, "--no-restore"])
        if mode == "M0-3":
            return cli("verify", "--replay", "data/win.json", "--checks", "data/checks.json", code=code)
        rows = cli("verify", "--cases", "data/cases.json", code=code)["results"]
        return next(row for row in rows if row["name"] == "win")

    # Explicit queries only. Guide reading, generation and the initial build are outside the timer.
    start = time.perf_counter()
    if mode in ("M0-3", "M4-8c"):
        invoke([sys.executable, "-c", "from pathlib import Path as P\n"
                "for pattern in ('*.cs','data/*.json'):\n"
                " for p in sorted(P().glob(pattern)): print(p.as_posix())"])
        cli("--help")
        schema = cli("describe")
        initial = cli("run", "--ticks", "0")
    else:
        initial = cli("overview")
        require(source in initial["sources"] and "data/win.json" in initial["replays"], name)
        require("data/checks.json" in initial["checks"] and "truncated" not in initial, name)
        schema = initial
    require(initial["tick"] == 0 and "state" in initial and "right" in schema["input"]["properties"], name)
    first = sum(calls)
    failed = change(original.replace(old, broken), 1)
    # Consult the check format once. Both legacy modes already have it from discovery.
    if mode == "overview":
        schema = cli("describe")
    elif mode == "full":
        schema = cli("describe", "--section", "checks")
    require("checks" in schema, name)
    passed = change(original, 0)
    seconds = time.perf_counter() - start
    require(not failed["ok"] and passed["ok"] and failed["path"] == "state.x", name)
    return dict(game=name, mode=mode, commands=len(calls), chars=sum(calls), first=first,
                seconds=round(seconds, 3), mismatch=[failed[k] for k in ("tick", "path", "expected", "actual")],
                passed=[passed[k] for k in ("tick", "checks", "finished")])


def check_shared(generator):
    for name in generator.fixtures.TASKS:
        if not name.startswith("shared-"):
            continue
        with tempfile.TemporaryDirectory() as temp:
            project = generator.create(Path(temp), name)

            def query(args):
                raw = subprocess.check_output(["dotnet", BINARY, *args], cwd=project, encoding="utf-8")
                require(json.loads(raw)["ok"], name)
                return raw

            raw = query(["overview"])
            info = json.loads(raw)
            require(len(raw) <= 3000 and "truncated" not in info and "--render" not in raw, name)
            require(info["check"] == ["verify", "--cases", "data/cases.json"], name)
            require(info["state"] == json.loads(query(["run", "--ticks", "0"]))["state"], name)
            for args in [info["check"], *info["details"]]:
                query(args)
            print(json.dumps(dict(shared=name, chars=len(raw), checked=True)), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("old", "current", "new"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--check-shared", action="store_true")
    args = parser.parse_args()
    old, current, new = [Generator(p.resolve()) for p in (args.old, args.current, args.new)]
    for name in RULES:
        reference = None
        for mode, generator in (("M0-3", old), ("M4-8c", current), ("overview", new), ("full", new)):
            with tempfile.TemporaryDirectory() as temp:
                project = generator.create(Path(temp), name)
                result = exercise(project, name, mode)
                if mode == "M4-8c":
                    legacy = legacy_shape(project, False)
                if mode == "full":
                    require(legacy == legacy_shape(project, True), f"{name}: public schema changed")
                verdict = result["mismatch"], result["passed"]
                if reference is None:
                    reference = verdict
                require(reference == verdict, f"{name}: verification changed")
                print(json.dumps(result), flush=True)
    if args.check_shared:
        check_shared(new)


if __name__ == "__main__":
    main()
