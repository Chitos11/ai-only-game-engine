"""One Linux worker owns one attempt, including any background processes."""
import ctypes
import os
from pathlib import Path
import signal
import subprocess
import time


class Session:
    def __init__(self, timeout=None, log=None):
        self.log = log
        self.deadline = None if timeout is None else time.monotonic() + timeout
        # Adopt orphans even if a child has called setsid() and left the group.
        libc = ctypes.CDLL(None, use_errno=True)
        if libc.prctl(36, 1, 0, 0, 0) != 0:  # PR_SET_CHILD_SUBREAPER
            raise OSError(ctypes.get_errno(), "cannot supervise descendants")

    @staticmethod
    def children():
        try:
            return set(map(int, Path("/proc/thread-self/children").read_text().split()))
        except FileNotFoundError:  # Some Linux hosts omit CONFIG_PROC_CHILDREN.
            ours = set()
            for path in Path("/proc").glob("[0-9]*/stat"):
                try:
                    fields = path.read_bytes().rsplit(b") ", 1)[1].split()
                    if int(fields[1]) == os.getpid():
                        ours.add(int(path.parent.name))
                except (FileNotFoundError, PermissionError, ProcessLookupError):
                    pass
            return ours

    def call(self, cwd, *argv, stdin="", check=True, env=None, limit=None):
        before = self.children()
        if self.deadline is None and limit is None:
            raise ValueError("missing phase limit")
        remaining = self.deadline - time.monotonic() if limit is None else limit
        if remaining <= 0:
            raise TimeoutError
        proc = subprocess.Popen(argv, cwd=cwd, start_new_session=True, env=env,
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
        try:
            output, _ = proc.communicate(stdin, timeout=remaining)
            if self.log is not None:
                self.log.append(output)
        except subprocess.TimeoutExpired as exc:
            if self.log is not None:
                self.log.append((exc.output or b"").decode(errors="replace"))
            raise TimeoutError from exc
        finally:
            if proc.poll() is None:
                try:
                    os.killpg(proc.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                proc.wait()
            proc.stdout.close()
            proc.stdin.close()
            # A child can outlive a normally exiting parent, or close stdout.
            while children := self.children() - before:
                for pid in children:
                    try:
                        os.kill(pid, signal.SIGKILL)
                        os.waitpid(pid, 0)
                    except (ChildProcessError, ProcessLookupError):
                        pass
        result = subprocess.CompletedProcess(argv, proc.returncode, output)
        if check:
            result.check_returncode()
        return result
