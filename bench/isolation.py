"""Linux-only, fail-closed environments for measurement and grading."""
from contextlib import AbstractContextManager
import json
import os
from pathlib import Path
import re
import shutil
import tempfile

from fixtures import HERE, ROOT, build_tool, godot
from processes import Session

DOCS = ("README.md", "AGENTS.md", "docs/hybrid.md", "docs/platforms.md",
        "docs/action2d.md", "docs/3d.md", "docs/REPORTING.md")
COMMANDS = """bash sh cat cmp cp cut date diff dirname echo env false find git grep head id
ls mkdir mktemp mv patch printf pwd python3 readlink realpath rm sed sort stat tail tee test touch
tr true uname uniq wc xargs bwrap basename chmod ln sleep awk tar gzip timeout which""".split()


def select_sdk(session, root):
    # setup-dotnet can coexist with newer SDKs on the same hosted runner.
    # Pin both the generator's ancestor and the private root, never the checkout.
    config = {"version": "10.0.100", "rollForward": "latestFeature", "allowPrerelease": False}
    (root / "global.json").write_text(json.dumps({"sdk": config}))
    version = session.call(root, "dotnet", "--version").stdout.strip().splitlines()
    if not version or not re.fullmatch(r"10\.0\.\d+", version[-1].strip()):
        raise RuntimeError("expected .NET 10")


def identity(root):
    # NuGet uses getpwuid for its lock directory even with HOME set.
    uid, gid = os.getuid(), os.getgid()
    (root / "passwd").write_text(f"test:x:{uid}:{gid}::/home/test:/bin/sh\n")
    (root / "group").write_text(f"test:x:{gid}:\n")
    (root / "hosts").write_text("127.0.0.1 localhost trial\n::1 localhost\n")


def prepare_driver(root):
    """Stage only Lavapipe and optional LLVM, never the rest of the supplied directory."""
    source = os.environ.get("PILOT_VULKAN_DIR")
    if source is None:
        return
    folder = Path(source)
    if not folder.is_absolute() or not folder.is_dir():
        raise ValueError("expected an absolute software driver directory")
    manifests = list(folder.glob("lvp_icd*.json"))
    library = folder / "libvulkan_lvp.so"
    llvm = [p for p in folder.iterdir() if re.fullmatch(r"libLLVM(?:-\d+)?\.so(?:\.\d+)*", p.name)]
    if len(manifests) != 1 or any(p.is_symlink() or not p.is_file() for p in [*manifests, library, *llvm]):
        raise ValueError("expected a Lavapipe manifest and regular libraries")
    version = json.loads(manifests[0].read_text())["ICD"]["api_version"]
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("invalid Vulkan API version")
    target = root / "lavapipe"
    target.mkdir()
    for lib in [library, *llvm]:
        shutil.copyfile(lib, target / lib.name)
    (target / "lvp_icd.json").write_text(json.dumps({
        "file_format_version": "1.0.0",
        "ICD": {"api_version": version, "library_path": "/opt/lavapipe/libvulkan_lvp.so"},
    }))


class Assets(AbstractContextManager):
    """Prepare only public docs, the stock tool and its exact offline dependencies."""
    def __enter__(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="prepared-")
        self.root = Path(self.tmp.name).resolve()
        self.previous = os.environ.get("PILOT_ENGINE_TOOL")
        try:
            if self.root.is_relative_to(ROOT):
                raise RuntimeError("use scratch space outside the checkout")
            prepare_driver(self.root)
            session = Session(540)
            self.sdk = Path(shutil.which("dotnet") or "").resolve().parent
            select_sdk(session, self.root)
            tool = build_tool(session, self.root)
            self.packages(session)
            os.environ["PILOT_ENGINE_TOOL"] = str(tool)
            self.binary = godot(session, self.root)
            self.documents(session)
            identity(self.root)
            (self.root / "NuGet.Config").write_text(
                "<configuration><packageSources><clear /></packageSources></configuration>")
            return self
        except BaseException:
            self.__exit__(None, None, None)
            raise

    def __exit__(self, *exc):
        if self.previous is None:
            os.environ.pop("PILOT_ENGINE_TOOL", None)
        else:
            os.environ["PILOT_ENGINE_TOOL"] = self.previous
        self.tmp.cleanup()

    def packages(self, session):
        source = self.root / "generator"
        session.call(source, "dotnet", "restore", "GameEngine.slnx", "-p:EnableWindowsTargeting=true")
        packages = self.root / "packages"
        packages.mkdir()
        for manifest in source.rglob("project.assets.json"):
            info = json.loads(manifest.read_text())
            for item in info["libraries"].values():
                if item["type"] != "package":
                    continue
                relative = Path(item["path"])
                if relative.is_absolute() or ".." in relative.parts:
                    raise RuntimeError("invalid restore path")
                dest = packages / relative
                if not dest.exists():
                    src = next(Path(p) / relative for p in info["packageFolders"] if (Path(p) / relative).is_dir())
                    shutil.copytree(src, dest)

    def documents(self, session):
        for engine in ("engine", "godot"):
            target = self.root / engine
            target.mkdir()
            if engine == "engine":
                for name in DOCS:
                    shutil.copyfile(ROOT / name, target / Path(name).name)
            else:
                source = self.root / "xml"
                source.mkdir()
                session.call(self.root, self.binary, "--headless", "--doctool", source,
                             env={"HOME": str(self.root), "LANG": "C.UTF-8"})
                for path in source.rglob("*.xml"):
                    if (target / path.name).exists():
                        raise RuntimeError("duplicate class page")
                    shutil.copyfile(path, target / path.name)
                if not (target / "Node.xml").is_file():
                    raise RuntimeError("Godot documentation unavailable")
            files = list(target.iterdir())
            print("DOCS", engine, len(files), sum(p.stat().st_size for p in files), flush=True)


def isolated(assets, work, engine, command, *, stdin="", timeout=60, gateway=None,
             tool=None, auth=None, grading=False, capture=None):
    bwrap = shutil.which("bwrap")
    if not bwrap or not work.is_dir() or work.is_symlink():
        raise RuntimeError("a private Linux sandbox is required")
    args = [bwrap, "--unshare-user", "--unshare-ipc", "--unshare-pid", "--unshare-net", "--unshare-uts",
            "--die-with-parent", "--new-session", "--cap-drop", "ALL", "--hostname", "trial",
            "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--dir", "/run", "--dir", "/home/test",
            "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64", "--symlink", "usr/bin", "/bin"]

    def mount(source, target=None, write=False):
        args.extend(["--bind" if write else "--ro-bind", str(source), str(target or source)])

    # No host root, home, /run, /etc, /usr/local, inherited agent sockets or repo mount.
    for path in ("/usr/lib", "/usr/lib64", "/usr/share/git-core", "/usr/share/fonts",
                 "/usr/share/fontconfig", "/usr/share/zoneinfo", "/etc/fonts", "/etc/ld.so.cache",
                 "/etc/ssl/certs/ca-certificates.crt", "/etc/protocols", "/etc/services"):
        if Path(path).exists():
            mount(path)
    # The outer sandbox always uses the system bwrap. Give the inner CLI the
    # helper from its own release instead of a different host CLI interface.
    bundled = tool.parent / "codex-resources/bwrap" if tool else None
    if bundled and not bundled.is_file() and tool.parent.name == "bin":
        bundled = tool.parent.parent / "codex-resources/bwrap"
    for name in COMMANDS + ["rg"]:
        if name == "bwrap" and bundled and bundled.is_file():
            mount(bundled, "/opt/bin/codex-resources/bwrap")
            continue
        path = Path("/usr/bin") / name
        if path.is_file():
            mount(path.resolve(), path)
    mount(HERE / "inside.py", "/run/inside.py")
    for name in ("passwd", "group", "hosts"):
        mount(assets.root / name, "/etc/" + name)
    mount(assets.root / engine, "/docs")
    mount(work, "/work", write=True)
    env = dict(HOME="/home/test", LANG="C.UTF-8", PATH="/opt/bin:/opt/sdk:/usr/bin:/bin",
               TMPDIR="/tmp", SHELL="/bin/sh", GIT_CONFIG_NOSYSTEM="1", PYTHONDONTWRITEBYTECODE="1")
    if engine == "engine":
        # Only the standalone starter needs offscreen Vulkan. No GPU device is exposed.
        if (work / "Bridge.cs").is_file():
            staged = assets.root / "lavapipe"
            if staged.is_dir():
                mount(staged, "/opt/lavapipe")
                env["VK_DRIVER_FILES"] = "/opt/lavapipe/lvp_icd.json"
                if any(staged.glob("libLLVM*")):
                    env["LD_LIBRARY_PATH"] = "/opt/lavapipe"
            else:
                for driver in sorted(Path("/usr/share/vulkan/icd.d").glob("lvp_icd*.json")):
                    mount(driver)
                    env["VK_DRIVER_FILES"] = str(driver)
                    break
            if "VK_DRIVER_FILES" in env:
                # Ubuntu 22.04's Vulkan loader predates VK_DRIVER_FILES.
                env["VK_ICD_FILENAMES"] = env["VK_DRIVER_FILES"]
            # Jammy supports the nested CLI sandbox but its glibc 2.35 cannot
            # load the stock SDL binaries. Keep this override in the starter.
            if "PILOT_GLIBC_DIR" in os.environ:
                runtime = Path(os.environ["PILOT_GLIBC_DIR"])
                for name in ("ld-linux-x86-64.so.2", "libc.so.6", "libm.so.6"):
                    lib = runtime / name
                    if not lib.is_absolute() or lib.is_symlink() or not lib.is_file():
                        raise ValueError("expected a matching x64 loader, libc and libm")
                    mount(lib, "/usr/lib/x86_64-linux-gnu/" + name)
        mount(assets.root / "global.json", "/global.json")
        for name in ("dotnet", "host", "sdk", "shared", "packs", "sdk-manifests", "templates"):
            if (assets.sdk / name).exists():
                mount(assets.sdk / name, "/opt/sdk/" + name)
        mount(assets.root / "packages", "/packages")
        mount(assets.root / "NuGet.Config", "/home/test/.nuget/NuGet/NuGet.Config")
        env.update(DOTNET_ROOT="/opt/sdk", NUGET_PACKAGES="/packages", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                   DOTNET_NOLOGO="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    else:
        mount(assets.binary, "/opt/bin/godot")
    if gateway:
        mount(gateway, "/run/relay.sock")
        # Pass only an explicitly configured bundle, never a directory or a host path in the environment.
        for name in ("CODEX_CA_CERTIFICATE", "SSL_CERT_FILE", "REQUESTS_CA_BUNDLE", "CURL_CA_BUNDLE"):
            if os.getenv(name):
                bundle = Path(os.environ[name]).resolve(strict=True)
                if not bundle.is_file():
                    raise ValueError("invalid certificate bundle")
                mount(bundle, "/run/service-ca.pem")
                env["CODEX_CA_CERTIFICATE"] = "/run/service-ca.pem"
                break
        mount(gateway.with_suffix(".key"), "/run/relay.key")
    if auth is not None:
        mount(auth, "/session", write=True)
        env["CODEX_HOME"] = "/session"
    if tool:
        mount(tool, "/opt/bin/codex")
        host = tool.with_name("codex-code-mode-host")
        if host.is_file():
            mount(host, "/opt/bin/codex-code-mode-host")
            # Accept both the extracted trio and the npm vendor layout.
            rg = tool.with_name("rg")
            if not rg.is_file() and tool.parent.name == "bin":
                rg = tool.parent.parent / "codex-path/rg"
            if rg.is_file():
                mount(rg, "/opt/bin/rg")
    if not auth:
        args.append("--disable-userns")
    if grading:
        # The agent has already exited. Only the judge needs its own trial's
        # trusted inputs and output directories, and it never gets a gateway.
        if gateway or auth:
            raise RuntimeError("invalid judge environment")
        mount(work, "/trial/" + work.name, write=True)
        seed_data = work.parent / "seed/data"
        if seed_data.is_dir():
            mount(seed_data, "/trial/seed/data")
        for suffix in ("scenes", "trusted", "fixed", "faulty"):
            extra = work.parent / (work.name + "-" + suffix)
            if extra.is_dir():
                mount(extra, "/trial/" + extra.name, write=suffix != "scenes")
    args.extend(["--chdir", "/work", "--", "/usr/bin/python3", "-I", "/run/inside.py", *command])
    response = Session(timeout, log=capture).call(work, *args, stdin=stdin, env=env, check=False)
    marker, _, response.stdout = response.stdout.partition("\n")
    if marker != "isolated-command":
        raise RuntimeError("sandbox setup failed")
    return response


class Judge:
    """Map only this attempt's grader paths into a new offline namespace."""
    def __init__(self, assets, engine):
        self.assets = assets
        self.engine = engine

    def call(self, cwd, *args, check=True, limit=None, **kwargs):
        command = [str(a).replace(str(cwd.parent) + "/", "/trial/") for a in args]
        if self.engine == "godot":
            command[0] = "/opt/bin/godot"
        result = isolated(self.assets, cwd, self.engine, command, timeout=limit, grading=True)
        for folder in [cwd, *cwd.parent.glob(cwd.name + "-*")]:
            check_tree(folder)
        if check:
            result.check_returncode()
        return result


def check_tree(directory):
    from grade import InvalidAnswer
    for p in directory.rglob("*"):
        if p.is_symlink() or not (p.is_file() or p.is_dir()):
            raise InvalidAnswer("link")
