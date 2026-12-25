"""One-command x64 trial. Use the pinned official DXC release in a private temporary directory."""
import hashlib
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile

PROJECT = Path(__file__).resolve().parent
RELEASE = "https://github.com/microsoft/DirectXShaderCompiler/releases/download/v1.10.2611/"
TOOLS = {
    "Linux": ("linux_dxc_2026_11_25.x86_x64.tar.gz", "71ee050836a94a9086dd8dfae37c7aa82e7bec55743f4601c3c38d6fb648f005"),
    "Windows": ("dxc_2026_11_26.zip", "c3a3a2ae487b80907671eb2b141749a875fe316f50de228d1bf20eb96374f113"),
}


def prepare(root):
    if platform.machine().lower() not in ("x86_64", "amd64") or platform.system() not in TOOLS:
        raise RuntimeError("The trial downloader requires x64 Linux or Windows")
    filename, expected = TOOLS[platform.system()]
    archive = root / filename
    with urllib.request.urlopen(RELEASE + filename, timeout=90) as response, archive.open("xb") as output:
        shutil.copyfileobj(response, output)
    if hashlib.sha256(archive.read_bytes()).hexdigest() != expected:
        raise RuntimeError("DXC archive checksum mismatch")
    if os.name == "nt":
        with zipfile.ZipFile(archive) as bundle:
            names = {member.filename.replace("\\", "/"): member for member in bundle.infolist()}
            for file in ("dxc.exe", "dxcompiler.dll", "dxil.dll"):
                (root / file).write_bytes(bundle.read(names["bin/x64/" + file]))
    else:
        (root / "lib").mkdir()
        (root / "bin").mkdir()
        with tarfile.open(archive) as bundle:
            for file in ("bin/dxc", "lib/libdxcompiler.so", "lib/libdxil.so"):
                member = next(m for m in bundle if m.name.removeprefix("./") == file and m.isfile())
                (root / file).write_bytes(bundle.extractfile(member).read())
        (root / "bin/dxc").chmod(0o700)
    return root if os.name == "nt" else root / "bin"


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        directory = prepare(Path(folder))
        env = dict(os.environ, PATH=str(directory) + os.pathsep + os.environ["PATH"])
        args = sys.argv[1:]
        command = ([sys.executable, PROJECT / "check.py", *args[1:]] if args[:1] == ["check"] else
                   ["dotnet", "run", "--project", PROJECT, "-c", "Release", "--", *args])
        sys.exit(subprocess.call(command, env=env))
