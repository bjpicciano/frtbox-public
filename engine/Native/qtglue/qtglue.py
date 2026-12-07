#!/usr/bin/env python3
"""Fetches the Qt glue's dependencies, generates its bindings and builds it.

    python engine/Native/qtglue/qtglue.py deps      # toolchain, CMake, Ninja, Qt 6, Qt-ADS into the shared cache (all pinned and verified)
    python engine/Native/qtglue/qtglue.py generate  # InteropGen: every def's managed bindings, Qt native thunks for tools.def
    python engine/Native/qtglue/qtglue.py build     # generate, then build and install toolframework2 + Qt runtime
    python engine/Native/qtglue/qtglue.py test      # build, then run Frtbox.QtGlue.ToolsTest

Dependencies land in <deps> (FRTBOX_DEPS, or %LOCALAPPDATA%\\frtbox\\deps, $XDG_CACHE_HOME/frtbox/deps,
~/.cache/frtbox/deps), shared by every checkout. Pins live in deps.json next to this script.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tarfile
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
ENGINE = REPO / "engine"
PINS = json.loads((HERE / "deps.json").read_text(encoding="utf-8"))
MAX_JOBS = 8

IS_WINDOWS = sys.platform == "win32"

# No MSBuild node or build server may outlive a dotnet command.
os.environ["MSBUILDDISABLENODEREUSE"] = "1"
os.environ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0"


def deps_root() -> Path:
    env = os.environ.get("FRTBOX_DEPS")
    if env:
        return Path(env)
    if IS_WINDOWS:
        return Path(os.environ["LOCALAPPDATA"]) / "frtbox" / "deps"
    cache = os.environ.get("XDG_CACHE_HOME") or str(Path.home() / ".cache")
    return Path(cache) / "frtbox" / "deps"


def run(cmd: list, timeout: float = 3600, **kw) -> None:
    """Runs a command; past the timeout it is killed with all of its children and the run fails."""
    print("+ " + " ".join(str(c) for c in cmd), flush=True)
    if not IS_WINDOWS:
        kw["start_new_session"] = True
    proc = subprocess.Popen([str(c) for c in cmd], **kw)
    try:
        code = proc.wait(timeout=timeout)
    except BaseException:
        kill_tree(proc)
        raise
    if code != 0:
        raise SystemExit(f"{Path(str(cmd[0])).name} failed with exit code {code}")


def kill_tree(proc: subprocess.Popen) -> None:
    if proc.poll() is not None:
        return
    if IS_WINDOWS:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
    else:
        import signal
        os.killpg(proc.pid, signal.SIGKILL)
    proc.wait()


def remove_tree(path: Path) -> None:
    """rmtree that also removes read-only files (git marks its objects read-only on Windows)."""
    def make_writable(func, p, _exc):
        os.chmod(p, 0o700)
        func(p)
    if path.exists():
        shutil.rmtree(path, onexc=make_writable)


def cm(path: Path) -> str:
    """A path as CMake wants it on the command line: forward slashes, since it parses backslashes as escapes."""
    return Path(path).as_posix()


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download(url: str, dest: Path, sha256: str) -> None:
    if dest.exists() and sha256_file(dest) == sha256:
        return
    dest.parent.mkdir(parents=True, exist_ok=True)
    # curl rather than urllib: it uses the system certificate store on Windows, which Python's ssl module does not.
    run(["curl", "-fL", "--retry", "3", "-sS", "-o", dest, url])
    actual = sha256_file(dest)
    if actual != sha256:
        dest.unlink()
        raise SystemExit(f"SHA-256 mismatch for {url}: got {actual}, pinned {sha256}")


def extract_single_root(archive: Path, target: Path) -> None:
    """Extracts an archive that holds one top-level folder so that folder becomes <target>."""
    staging = target.with_name(target.name + ".partial")
    shutil.rmtree(staging, ignore_errors=True)
    staging.mkdir(parents=True)
    if archive.suffix == ".zip":
        with zipfile.ZipFile(archive) as z:
            z.extractall(staging)
    else:
        with tarfile.open(archive) as t:
            t.extractall(staging, filter="data")
    entries = list(staging.iterdir())
    inner = entries[0] if len(entries) == 1 and entries[0].is_dir() else staging
    if inner is staging:
        staging.rename(target)
    else:
        inner.rename(target)
        shutil.rmtree(staging, ignore_errors=True)


def host() -> str:
    return "windows" if IS_WINDOWS else "linux"


def default_abi() -> str:
    return "llvm-mingw" if IS_WINDOWS else "gcc"


def find_msvc() -> Path | None:
    """The newest Visual Studio with the C++ toolset, or None. Only used with --abi msvc."""
    vswhere = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    if not vswhere.exists():
        return None
    out = subprocess.run([str(vswhere), "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath"], capture_output=True, text=True, timeout=60).stdout.strip()
    return Path(out) if out else None


def fetch_archive_tool(name: str, pin: dict) -> Path:
    target = deps_root() / "tools" / f"{name}-{pin['version']}"
    if target.exists():
        return target
    plat = pin[host()]
    archive = deps_root() / "tools" / Path(plat["url"]).name
    download(plat["url"], archive, plat["sha256"])
    # Staged and renamed into place, so an interrupted extract is never taken for a finished one.
    extract_single_root(archive, target)
    if name == "ninja" and not IS_WINDOWS:
        (target / "ninja").chmod(0o755)
    archive.unlink()
    return target


def cmake_exe() -> Path:
    root = fetch_archive_tool("cmake", PINS["cmake"])
    return root / "bin" / ("cmake.exe" if IS_WINDOWS else "cmake")


def ninja_exe() -> Path:
    root = fetch_archive_tool("ninja", PINS["ninja"])
    return root / ("ninja.exe" if IS_WINDOWS else "ninja")


def llvm_mingw() -> Path:
    pin = PINS["toolchains"]["llvm-mingw"]
    root = deps_root() / "toolchains"
    target = root / pin["name"]
    if not target.exists():
        archive = root / (pin["name"] + ".zip")
        download(pin["url"], archive, pin["sha256"])
        extract_single_root(archive, target)
        archive.unlink()
    return target


def qt_dir(abi: str) -> Path:
    """<deps>/qt/<version>-<abi>: the pinned Qt archives, each checked against its SHA-256, unpacked
    into one prefix. Qt's CMake packages are relocatable, so nothing needs patching."""
    pin = PINS["qt"]
    target = deps_root() / "qt" / f"{pin['version']}-{abi}"
    if (target / ".done").exists():
        return target
    staging = target.with_name(target.name + ".partial")
    shutil.rmtree(staging, ignore_errors=True)
    staging.mkdir(parents=True)
    downloads = deps_root() / "qt" / ".downloads"
    for archive in pin["archives"][abi]:
        url = pin["repository"][abi] + archive["path"]
        file = downloads / Path(archive["path"]).name
        download(url, file, archive["sha256"])
        # CMake reads 7z, so no extra tool or Python package is needed.
        run([cmake_exe(), "-E", "tar", "xf", file], cwd=staging, timeout=1800)
        file.unlink()
    # What Qt's own installer writes, so Qt tools find their prefix.
    (staging / "bin" / "qt.conf").write_text("[Paths]\nPrefix=..\n", encoding="utf-8")
    shutil.rmtree(target, ignore_errors=True)
    staging.rename(target)
    (target / ".done").write_text("ok", encoding="utf-8")
    return target


def toolchain_args(abi: str) -> list[str]:
    if abi == "llvm-mingw":
        bin_dir = llvm_mingw() / "bin"
        return [
            f"-DCMAKE_C_COMPILER={cm(bin_dir / 'x86_64-w64-mingw32-clang.exe')}",
            f"-DCMAKE_CXX_COMPILER={cm(bin_dir / 'x86_64-w64-mingw32-clang++.exe')}",
            f"-DCMAKE_RC_COMPILER={cm(bin_dir / 'x86_64-w64-mingw32-windres.exe')}",
        ]
    return []


def build_env(abi: str) -> dict:
    env = dict(os.environ)
    paths = [str(ninja_exe().parent), str(cmake_exe().parent)]
    if abi == "llvm-mingw":
        paths.append(str(llvm_mingw() / "bin"))
    env["PATH"] = os.pathsep.join(paths + [env.get("PATH", "")])
    if abi == "msvc":
        vs = find_msvc()
        if vs is None:
            raise SystemExit("--abi msvc needs Visual Studio with the C++ x64 toolset")
        vcvars = vs / "VC" / "Auxiliary" / "Build" / "vcvars64.bat"
        out = subprocess.run(f'"{vcvars}" >nul && set', shell=True, capture_output=True, text=True, check=True, timeout=300).stdout
        for line in out.splitlines():
            if "=" in line:
                k, v = line.split("=", 1)
                env[k] = v
        env["PATH"] = os.pathsep.join(paths + [env["PATH"]])
    return env


def qtads_dir(abi: str) -> Path:
    """Builds Qt-ADS at its pinned commit against our Qt and installs it to <deps>/qtads/<version>-<commit>-qt<qt version>-<abi>."""
    pin = PINS["qtads"]
    prefix = deps_root() / "qtads" / f"{pin['version']}-{pin['commit'][:10]}-qt{PINS['qt']['version']}-{abi}"
    if (prefix / ".done").exists():
        return prefix
    qt = qt_dir(abi)
    work = deps_root() / "qtads" / f".work-{pin['version']}-{abi}"
    remove_tree(work)
    src = work / "src"
    src.mkdir(parents=True)
    # A checkout of the pinned commit: the commit id is the checksum of everything fetched.
    run(["git", "init", "-q", src], timeout=60)
    run(["git", "-C", src, "fetch", "-q", "--depth", "1", pin["repository"], pin["commit"]], timeout=900)
    run(["git", "-C", src, "checkout", "-q", "FETCH_HEAD"], timeout=300)
    head = subprocess.run(["git", "-C", str(src), "rev-parse", "HEAD"], capture_output=True, text=True, check=True, timeout=60).stdout.strip()
    if head != pin["commit"]:
        raise SystemExit(f"Qt-ADS checkout is at {head}, deps.json pins {pin['commit']}")
    env = build_env(abi)
    run([cmake_exe(), "-S", src, "-B", work / "build", "-G", "Ninja",
         "-DCMAKE_BUILD_TYPE=Release", f"-DCMAKE_PREFIX_PATH={cm(qt)}", f"-DCMAKE_INSTALL_PREFIX={cm(prefix)}",
         "-DBUILD_EXAMPLES=OFF", "-DBUILD_STATIC=OFF", "-DQT_VERSION_MAJOR=6", f"-DADS_VERSION={pin['version']}",
         *toolchain_args(abi)], env=env)
    run([cmake_exe(), "--build", work / "build", "--parallel", str(MAX_JOBS)], env=env)
    run([cmake_exe(), "--install", work / "build"], env=env)
    shutil.copy2(src / "LICENSE", prefix / "LICENSE")
    (prefix / ".done").write_text("ok", encoding="utf-8")
    remove_tree(work)
    return prefix


def cmd_deps(args) -> None:
    abi = args.abi
    cmake_exe()
    ninja_exe()
    if abi == "llvm-mingw":
        llvm_mingw()
    print(f"Qt:     {qt_dir(abi)}")
    print(f"Qt-ADS: {qtads_dir(abi)}")


# The editor tests compare this with the checkout, so a glue built from older sources isn't tested.
INPUTS_STAMP = "toolframework2.inputs"


def glue_inputs_hash() -> str:
    """The glue's sources, the definitions it is generated from and the generator, which decides the interop hash
    both sides must agree on: each file's path from the repo root and the SHA-256 of its bytes (line endings as
    LF), a line of each, in ordinal path order, hashed."""
    files = [f for f in HERE.rglob("*") if f.is_file() and ".build" not in f.relative_to(HERE).parts
             and "__pycache__" not in f.parts and f.name != "README.md"]
    defs = ENGINE / "Definitions"
    files.append(defs / "tools.def")
    for folder in ("tools", "tier3", "common", "resources"):
        files += [f for f in (defs / folder).rglob("*.def") if f.is_file()]
    generator = ENGINE / "Tools" / "InteropGen"
    files += [f for f in generator.rglob("*.cs") if f.is_file() and not {"bin", "obj"} & set(f.relative_to(generator).parts)]
    entries = sorted((f.relative_to(REPO).as_posix(), f) for f in files)

    def file_hash(f: Path) -> str:
        return hashlib.sha256(f.read_bytes().replace(b"\r\n", b"\n")).hexdigest()

    text = "".join(f"{rel}\n{file_hash(f)}\n" for rel, f in entries)
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def build_dir(abi: str, asan: bool = False) -> Path:
    return ENGINE / "Native" / "qtglue" / ".build" / ( abi + ( "-asan" if asan else "" ) )


def cmd_generate(args) -> None:
    out = build_dir(args.abi, args.asan) / "generated"
    cli = ["dotnet", "run", "--project", ENGINE / "Tools" / "Frtbox.InteropGen.Cli", "-c", "Release", "--"]
    # Every def's managed bindings too: the engine assemblies the tests build need them.
    run(cli + ["managed", ENGINE], timeout=600)
    run(cli + ["qt", ENGINE / "Definitions" / "tools.def", HERE / "bindings.json", out], timeout=600)


def install_dir(args) -> Path:
    if args.install_dir:
        return Path(args.install_dir).resolve()
    return REPO / "game" / "bin" / ( ("win64" if IS_WINDOWS else "linuxsteamrt64") + ("-asan" if args.asan else "") )


def cmd_build(args) -> None:
    cmd_generate(args)
    abi = args.abi
    env = build_env(abi)
    bdir = build_dir(abi, args.asan)
    run([cmake_exe(), "-S", HERE, "-B", bdir, "-G", "Ninja", f"-DCMAKE_BUILD_TYPE={args.config}",
         f"-DCMAKE_PREFIX_PATH={cm(qt_dir(abi))};{cm(qtads_dir(abi))}", f"-DCMAKE_INSTALL_PREFIX={cm(install_dir(args))}",
         f"-DQTGLUE_GENERATED_DIR={cm(bdir / 'generated')}", f"-DQTGLUE_ABI={abi}", f"-DQTGLUE_ASAN={'ON' if args.asan else 'OFF'}",
         *toolchain_args(abi)], env=env)
    run([cmake_exe(), "--build", bdir, "--parallel", str(MAX_JOBS)], env=env)
    run([cmake_exe(), "--install", bdir], env=env)
    if abi == "llvm-mingw":
        for dll in ("libc++.dll", "libunwind.dll"):
            shutil.copy2(llvm_mingw() / "x86_64-w64-mingw32" / "bin" / dll, install_dir(args) / dll)
        if args.asan:
            shutil.copy2(llvm_mingw() / "bin" / "libclang_rt.asan_dynamic-x86_64.dll", install_dir(args))
    (install_dir(args) / INPUTS_STAMP).write_text(glue_inputs_hash(), encoding="utf-8")


def cmd_test(args) -> None:
    cmd_build(args)
    env = dict(os.environ)
    env["FRTBOX_QTGLUE_DIR"] = str(install_dir(args))
    if args.asan:
        env["ASAN_OPTIONS"] = env.get("ASAN_OPTIONS", "halt_on_error=1:print_summary=1:windows_hook_rtl_allocators=true")
    # Offscreen: no windows on the desktop, no focus taken, no dialogs.
    cmd = ["dotnet", "test", ENGINE / "Tests" / "Frtbox.QtGlue.ToolsTest", "-c", "Release", "--blame-hang-timeout", "3m", "--logger", "console;verbosity=detailed"]
    run(cmd, env=env, timeout=1200)


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("command", choices=["deps", "generate", "build", "test"])
    p.add_argument("--abi", choices=["llvm-mingw", "msvc", "gcc"], default=None, help="Windows: llvm-mingw (default) or msvc; Linux: gcc")
    p.add_argument("--config", default="Release", choices=["Release", "RelWithDebInfo", "Debug"])
    p.add_argument("--install-dir", default=None, help="where toolframework2 and the Qt runtime go (default game/bin/<platform>, -asan appended with --asan)")
    p.add_argument("--asan", action="store_true", help="test configuration: build toolframework2 with AddressSanitizer (llvm-mingw or gcc)")
    args = p.parse_args()
    args.abi = args.abi or default_abi()
    {"deps": cmd_deps, "generate": cmd_generate, "build": cmd_build, "test": cmd_test}[args.command](args)


if __name__ == "__main__":
    main()
