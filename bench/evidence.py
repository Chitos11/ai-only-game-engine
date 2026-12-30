"""Keep only bounded, checked attempt diagnostics outside the checkout."""
import base64
import difflib
import json
import os
from pathlib import Path
import stat
import tempfile

from fixtures import ROOT

ATTEMPT_LIMIT = 2 * 1024 * 1024
COMMAND_LIMIT = 4096
MIN_LOGIN_CHARS = 16
IGNORE = {".git", ".godot", ".import", ".mono", ".vs", ".cache", "__pycache__", "artifacts",
          "bin", "build", "dist", "obj", "out", "TestResults"}
BINARY = {".dll", ".exe", ".pdb", ".so", ".dylib", ".pyc", ".a", ".o", ".zip", ".pck"}


class Withheld(Exception):
    pass


def encode(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def cost(text):
    return len(encode(text)) - 2  # Exclude quotes already counted in the empty object.


def fit(text, budget, *, tail=False):
    """Fit whole characters, including their JSON escapes, in a UTF-8 byte budget."""
    def part(n):
        return text[len(text) - n:] if tail else text[:n]

    low, high = 0, min(len(text), budget)
    if cost(part(high)) <= budget:
        return part(high)
    while low < high:
        mid = (low + high + 1) // 2
        if cost(part(mid)) <= budget:
            low = mid
        else:
            high = mid - 1
    return part(low)


def command_record(item):
    code = item.get("exit_code")
    command = item.get("command") or ""
    output = item.get("aggregated_output") or ""
    record = dict(command="", exit_code=code if type(code) is int and -(2**31) <= code < 2**32 else None,
                  output_chars=len(output), output_tail="", truncated=False)
    room = COMMAND_LIMIT - len(encode(record))
    # Preserve the command if possible, with room for the end of a long output.
    limit = room if cost(command) <= room else room - min(cost(output), room // 2)
    record["command"] = fit(command, limit)
    record["output_tail"] = fit(output, room - cost(record["command"]), tail=True)
    record["truncated"] = record["command"] != command or record["output_tail"] != output
    return record


def files(root):
    """Neither follow links nor invoke tools from an untrusted submission."""
    result = {}
    for folder, dirs, names in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in IGNORE)
        for name in names:
            path = Path(folder) / name
            if path.suffix.lower() not in BINARY and stat.S_ISREG(path.lstat().st_mode):
                result[path.relative_to(root)] = path
    return result


def changes(seed, work, check):
    before, after = files(seed), files(work)
    for path in sorted(before.keys() | after.keys()):
        left = before[path].read_bytes() if path in before else b""
        right = after[path].read_bytes() if path in after else b""
        if (left == right and path in before and path in after) or b"\0" in left or b"\0" in right:
            continue
        try:
            old, new = left.decode(), right.decode()
        except UnicodeDecodeError:
            continue
        check(str(path), old, new)
        yield f"diff a/{path} b/{path}\n"
        for line in difflib.unified_diff(old.splitlines(True), new.splitlines(True),
                                         "a/" + str(path) if path in before else "/dev/null",
                                         "b/" + str(path) if path in after else "/dev/null"):
            yield line if line.endswith("\n") else line + "\n"


def events(output):
    for line in output.splitlines():
        try:
            event = json.loads(line)
        except ValueError:  # A timeout can interrupt a JSONL line.
            continue
        if isinstance(event, dict):
            yield event


class Evidence:
    def __init__(self, folder, number):
        self.folder = folder
        self.number = number
        self.values = set()
        self.network = {}
        self.invalid = False
        self.output = None

    def protect_values(self, values):
        for value in values:
            self.values.update((value, json.dumps(value)[1:-1],
                                json.dumps(value, ensure_ascii=False)[1:-1]))

    def protect(self, auth, gateway=None):
        """Inspect only validated, staged login versions while the account lock is held."""
        try:
            # Keep values of duplicate keys, including inside nested lists and objects.
            stack = [json.loads(auth.read_bytes(), object_pairs_hook=lambda pairs: [v for _, v in pairs])]
            while stack:
                value = stack.pop()
                if isinstance(value, list):
                    stack.extend(value)
                elif isinstance(value, str) and len(value) >= MIN_LOGIN_CHARS:
                    # Filter short account metadata before escaping, never the relay password.
                    # A submitted file can itself contain JSON with escaped values.
                    self.protect_values((value,))
            if gateway:
                password = gateway.with_suffix(".key").read_text()
                if not password:
                    raise ValueError
                self.values.update((password, base64.b64encode(("trial:" + password).encode()).decode()))
        except Exception:
            self.invalid = True

    def check(self, *texts):
        if any(secret in text for text in texts for secret in self.values):
            raise Withheld

    def render(self, seed, work):
        commands = {}
        answer = ""
        errors = []
        for event in events(self.output):
            if event.get("type") in ("error", "turn.failed"):
                # Scan every complete event before bounding the combined private text.
                encoded = encode(event).decode()
                self.check(encoded)
                stack = [event]
                while stack:
                    value = stack.pop()
                    if isinstance(value, dict):
                        stack.extend(value.values())
                    elif isinstance(value, list):
                        stack.extend(value)
                    elif isinstance(value, str):
                        self.check(value)
                errors.append(encoded)
            if event.get("type") not in ("item.started", "item.updated", "item.completed"):
                continue
            item = event.get("item")
            if not isinstance(item, dict):
                continue
            if item.get("type") == "command_execution":
                self.check(item.get("command") or "", item.get("aggregated_output") or "")
                commands.setdefault(item["id"], {}).update(item)
            elif item.get("type") == "agent_message" and isinstance(item.get("text"), str):
                answer = item["text"]
                self.check(answer)

        # Keep scanning even after the cap. Never publish a partial record if a
        # later file or the discarded prefix of a command contains a secret.
        lines = []
        length = 0
        for line in changes(seed, work, self.check):
            if length < ATTEMPT_LIMIT:
                lines.append(line[:ATTEMPT_LIMIT - length])
            length += len(line)
        diff = "".join(lines)
        error_text = "\n".join(errors)
        result = dict(commands=[], diff="", last_answer="", truncated=False,
                      errors=fit(error_text, COMMAND_LIMIT - 2, tail=False), network=self.network)
        space = ATTEMPT_LIMIT - len(encode(result))
        records = [command_record(c) for c in commands.values()]
        sizes = dict(commands=len(encode(records)) - 2, diff=cost(diff), last_answer=cost(answer))
        # Share space, redistributing unused space from the smaller fields.
        for remaining, name in zip((3, 2, 1), sorted(sizes, key=sizes.get)):
            sizes[name] = min(sizes[name], space // remaining)
            space -= sizes[name]
        for record in records:
            size = len(encode(record)) + bool(result["commands"])
            if size > sizes["commands"]:
                break
            sizes["commands"] -= size
            result["commands"].append(record)
        result["diff"] = fit(diff, sizes["diff"])
        result["last_answer"] = fit(answer, sizes["last_answer"])
        result["truncated"] = (result["errors"] != error_text or len(result["commands"]) != len(records)
                               or any(r["truncated"] for r in records)
                               or len(result["diff"]) < length or result["last_answer"] != answer)
        data = encode(result)
        self.check(data.decode())
        if len(data) > ATTEMPT_LIMIT:
            raise ValueError
        return data, "truncated" if result["truncated"] else "saved"

    def save(self, seed, work):
        """Do not let a failed diagnostic write affect the score or replace an earlier record."""
        try:
            if self.output is None or not seed.is_dir() or not work.is_dir() or work.is_symlink():
                return "unavailable"
            if self.invalid or not self.values:
                return "withheld"
            info = self.folder.lstat()
            if (not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid()
                    or info.st_mode & 0o077 or self.folder.resolve().is_relative_to(ROOT)):
                return "unavailable"
            data, status = self.render(seed, work)
            with tempfile.NamedTemporaryFile(dir=self.folder) as f:
                f.write(data)
                f.flush()
                os.fsync(f.fileno())
                os.link(f.name, self.folder / f"attempt-{self.number:04d}.json")
            return status
        except Withheld:
            return "withheld"
        except Exception:
            return "unavailable"
        finally:
            self.values.clear()
            self.output = None
