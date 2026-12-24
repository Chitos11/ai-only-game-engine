"""Optional private evidence and counters from an external command wrapper."""
import argparse
import difflib
import json
import os
from pathlib import Path
import re
import tempfile

from grade import submission


def variable(name):
    if not re.fullmatch(r"[a-zA-Z_][a-zA-Z_0-9]*", name):
        raise argparse.ArgumentTypeError("expected an environment variable name")
    return name


def directory(value):
    path = Path(value).resolve()
    if path.exists() and not path.is_dir():
        raise argparse.ArgumentTypeError("--keep requires a directory")
    return path


def stamp(path):
    if path is None:
        return None
    try:
        stat = path.stat()
        return stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns
    except OSError:
        return None


def counters(row, path, previous, secrets):
    if path is None:
        return
    current = stamp(path)
    if current is None or current == previous:
        return
    try:
        if not path.is_file() or current[1] > 65536:
            raise ValueError
        data = json.loads(path.read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            raise ValueError
        model = data.get("model")
        if model is not None and (not isinstance(model, str) or not model.strip()
                                  or any(s in model for s in secrets)):
            raise ValueError

        def count(value):
            if value is not None and (type(value) is not int or value < 0):
                raise ValueError
            return value

        tokens = data.get("tokens")
        if tokens is not None:
            if not isinstance(tokens, dict):
                raise ValueError
            tokens = {k: count(tokens.get(k)) for k in ("input", "output", "cache")}
        row.update(commands=count(data.get("commands")), tokens=tokens,
                   interventions=count(data.get("interventions")), model=model)
    except (ValueError, OSError, RecursionError):
        row.update(commands=None, tokens=None, interventions=None, model=None, metrics_error=True)


def differences(seed, project):
    def files(root):
        return {f.relative_to(root) for f in root.rglob("*") if f.is_file() and ".git" not in f.parts}

    before, after = files(seed), files(project)
    for path in sorted(before | after):
        left = (seed / path).read_bytes() if path in before else b""
        right = (project / path).read_bytes() if path in after else b""
        if left == right and path in before & after:
            continue
        yield f"diff a/{path} b/{path}\n"
        if b"\0" in left or b"\0" in right:
            yield "Binary files differ\n"
            continue
        yield from difflib.unified_diff(left.decode(errors="replace").splitlines(keepends=True),
                                        right.decode(errors="replace").splitlines(keepends=True),
                                        "a/" + str(path) if path in before else "/dev/null",
                                        "b/" + str(path) if path in after else "/dev/null")


def retain(parent, task, engine, work, logs, secrets):
    parent.mkdir(parents=True, exist_ok=True)
    dest = Path(tempfile.mkdtemp(prefix=f"{task}-{engine}-", dir=parent))
    project = dest / "project"
    if work.is_dir() and not any(p.is_symlink() for p in work.rglob("*")):
        submission(work, project)
    else:
        project.mkdir()
    logs["changes.diff"] = differences(work.parent / "seed", project)
    for name, parts in logs.items():
        data = "".join(parts)
        for secret in secrets:
            data = data.replace(secret, "[redacted]")
        (dest / name).write_text(data, encoding="utf-8")
