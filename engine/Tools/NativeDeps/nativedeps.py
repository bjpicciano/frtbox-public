#!/usr/bin/env python3
"""The native libraries the engine loads (ufbx, meshoptimizer, frtbox_assetlib, Box3D, Box2D, Slang, frtbox_spirvopt over SPIRV-Tools, Lavapipe, SDL3), fetched or built into the shared
dependency cache from their public sources and pinned in deps.json. One helper for all of them: download, check the
SHA-256, unpack or build, write a marker; a folder without its marker is never taken for a finished one.

The cache root is FRTBOX_DEPS, else %LOCALAPPDATA%\\frtbox\\deps on Windows and ~/.cache/frtbox/deps elsewhere. Building
the Linux libraries on Linux with the system compilers, and unpacking Slang's Linux release, have not been run.
"""

import argparse
import glob
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
PINS = json.loads((HERE / "deps.json").read_text(encoding="utf-8"))
TOOLCHAINS = PINS["toolchains"]
QT_PINS = json.loads((REPO / "engine" / "Native" / "qtglue" / "deps.json").read_text(encoding="utf-8"))
IS_WINDOWS = sys.platform == "win32"
HOST = "windows" if IS_WINDOWS else "linux"
TARGET = HOST
DOWNLOAD_TIMEOUT = 900
BUILD_TIMEOUT = 1800
MARKER = ".frtbox-dep.json"


def deps_root() -> Path:
    env = os.environ.get("FRTBOX_DEPS")
    if env:
        return Path(env)
    if IS_WINDOWS:
        return Path(os.environ["LOCALAPPDATA"]) / "frtbox" / "deps"
    return Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "frtbox" / "deps"


def run(cmd, timeout=BUILD_TIMEOUT, **kw):
    print("+ " + " ".join(str(c) for c in cmd), file=sys.stderr, flush=True)
    if not IS_WINDOWS:
        kw["start_new_session"] = True
    proc = subprocess.Popen([str(c) for c in cmd], **kw)
    try:
        code = proc.wait(timeout=timeout)
    except BaseException:
        if proc.poll() is None:
            if IS_WINDOWS:
                subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
            else:
                import signal
                os.killpg(proc.pid, signal.SIGKILL)
        raise
    if code != 0:
        raise SystemExit(f"{Path(str(cmd[0])).name} failed with exit code {code}")


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def download(url: str, expected: str, name: str = None) -> Path:
    path = deps_root() / "downloads" / (name or url.rsplit("/", 1)[1])
    if path.exists() and sha256(path) == expected:
        return path
    path.parent.mkdir(parents=True, exist_ok=True)
    partial = path.with_name(path.name + ".partial")
    # curl rather than urllib: it uses the system certificate store on Windows, which Python's ssl module does not
    run(["curl", "-fL", "--retry", "3", "-sS", "--max-time", str(DOWNLOAD_TIMEOUT), "-o", partial, url], timeout=DOWNLOAD_TIMEOUT + 60)
    actual = sha256(partial)
    if actual != expected:
        partial.unlink()
        raise SystemExit(f"SHA-256 mismatch for {url}: got {actual}, pinned {expected}")
    os.replace(partial, path)
    return path


def unpack(archive: Path, target: Path, keep=None):
    staging = target.with_name(target.name + ".unpack")
    shutil.rmtree(staging, ignore_errors=True)
    staging.mkdir(parents=True)
    name = archive.name.lower()
    if name.endswith((".zip", ".nupkg")):
        with zipfile.ZipFile(archive) as z:
            for member in z.namelist():
                if not (staging / member).resolve().is_relative_to(staging.resolve()):
                    raise SystemExit(f"{archive.name}: member outside the archive's folder: {member}")
            z.extractall(staging)
    elif name.endswith((".tar.gz", ".tgz", ".tar.xz", ".tar")):
        with tarfile.open(archive) as t:
            t.extractall(staging, filter="data")
    else:
        # 7z: CMake reads it, so no other tool or package is needed
        run([cmake_exe(), "-E", "tar", "xf", archive, *(keep or [])], cwd=staging)
    entries = list(staging.iterdir())
    root = entries[0] if len(entries) == 1 and entries[0].is_dir() and keep is None else staging
    target.mkdir(parents=True, exist_ok=True)
    for item in root.iterdir():
        shutil.move(str(item), str(target / item.name))
    shutil.rmtree(staging, ignore_errors=True)


def tool(name: str, pin: dict) -> Path:
    target = deps_root() / name
    if not target.exists():
        archive = download(pin["url"], pin["sha256"])
        partial = target.with_name(target.name + ".partial")
        shutil.rmtree(partial, ignore_errors=True)
        unpack(archive, partial)
        partial.rename(target)
    return target


def cmake_exe() -> Path:
    pin = QT_PINS["cmake"]
    return tool(f"tools/cmake-{pin['version']}", pin[HOST]) / "bin" / ("cmake.exe" if IS_WINDOWS else "cmake")


def ninja_exe() -> Path:
    pin = QT_PINS["ninja"]
    return tool(f"tools/ninja-{pin['version']}", pin[HOST]) / ("ninja.exe" if IS_WINDOWS else "ninja")


def zig_exe() -> Path:
    # Zig's caches go in the shared cache rather than the user profile, where it puts them by default.
    pin = TOOLCHAINS["zig"]
    caches = deps_root() / "toolchains" / "zig-cache"
    os.environ["ZIG_GLOBAL_CACHE_DIR"] = str(caches / "global")
    os.environ["ZIG_LOCAL_CACHE_DIR"] = str(caches / "local")
    return tool(f"toolchains/zig-{pin['version']}", pin[HOST]) / ("zig.exe" if IS_WINDOWS else "zig")


def crossgen2_exe() -> Path:
    pin = TOOLCHAINS["crossgen2"]
    if HOST not in pin:
        raise SystemExit(f"crossgen2: no package pinned for {HOST}")
    return tool(f"toolchains/crossgen2-{pin['version']}", pin[HOST]) / "tools" / ("crossgen2.exe" if IS_WINDOWS else "crossgen2")


TOOLS = {"crossgen2": crossgen2_exe}


def compilers():
    if TARGET == "windows":
        if not IS_WINDOWS:
            raise SystemExit("the Windows libraries build on Windows only")
        pin = QT_PINS["toolchains"]["llvm-mingw"]
        bin_dir = tool(f"toolchains/{pin['name']}", pin) / "bin"
        return [bin_dir / "x86_64-w64-mingw32-clang.exe"], [bin_dir / "x86_64-w64-mingw32-clang++.exe"]
    if IS_WINDOWS:
        # Zig turns on UBSan's traps in unoptimised builds only; said explicitly so no build of ours carries them
        target = ["-target", f"x86_64-linux-gnu.{TOOLCHAINS['zig']['glibc']}", "-fno-sanitize=undefined"]
        zig = zig_exe()
        return [zig, "cc", *target], [zig, "c++", *target]
    return [Path(shutil.which("cc") or "cc")], [Path(shutil.which("c++") or "c++")]


def shared_name(stem: str) -> str:
    return f"{stem}.dll" if TARGET == "windows" else f"lib{stem}.so"


# Linux shared libraries are linked with every reference resolved (-z defs), as on Windows, so a missing library is a
# link error here rather than a symbol lookup failure when the engine loads it
LINUX_LINK = ["-fPIC", "-Wl,-z,defs"]


def build_ufbx(source: Path, out: Path):
    # ufbx's internals are static, so exporting every external symbol exports exactly its C API
    cc, _ = compilers()
    flags = ["-O2", "-DNDEBUG", "-shared"] + (["-static", "-Wl,--export-all-symbols"] if TARGET == "windows" else [*LINUX_LINK, "-lm"])
    run([*cc, *flags, "-o", out / shared_name("ufbx"), source / "ufbx.c"])
    shutil.copy2(source / "ufbx.h", out / "ufbx.h")


def build_meshoptimizer(source: Path, out: Path):
    _, cxx = compilers()
    api = "__declspec(dllexport)" if TARGET == "windows" else '__attribute__((visibility("default")))'
    flags = ["-O2", "-DNDEBUG", f"-DMESHOPTIMIZER_API={api}", "-shared"] + (["-static"] if TARGET == "windows" else [*LINUX_LINK, "-fvisibility=hidden"])
    run([*cxx, *flags, "-o", out / shared_name("meshopt"), *sorted((source / "src").glob("*.cpp"))])
    shutil.copy2(source / "src" / "meshoptimizer.h", out / "meshoptimizer.h")


def import_library(dll: Path, into: Path) -> Path:
    # llvm-mingw's linker links against import libraries.
    bin_dir = compilers()[0][0].parent
    out = subprocess.run([str(bin_dir / "llvm-objdump.exe"), "-p", str(dll)], capture_output=True, text=True, timeout=120, check=True).stdout
    names, in_table = [], False
    for line in out.splitlines():
        parts = line.split()
        if "Ordinal" in parts and "Name" in parts:
            in_table = True
        elif in_table and len(parts) >= 3 and parts[0].isdigit():
            names.append(parts[-1])
        elif in_table and names:
            break
    if not names:
        raise SystemExit(f"no exports read from {dll}")
    definition = into / f"{dll.stem}.def"
    definition.write_text(f"LIBRARY {dll.name}\nEXPORTS\n" + "\n".join(names) + "\n", encoding="utf-8")
    library = into / f"lib{dll.stem}.dll.a"
    run([bin_dir / "llvm-dlltool.exe", "-m", "i386:x86-64", "-d", definition, "-l", library])
    return library


def build_assetlib(pin: dict, out: Path):
    ufbx = ensure("ufbx")
    work = out.with_name(out.name + ".source")
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir(parents=True)
    roots = {}
    for name, source in pin["sources"].items():
        unpack(download(source["url"], source["sha256"], source.get("file")), work / name)
        roots[name] = work / name
    shim = REPO / pin["repo"]
    miniz = roots["tinyexr"] / "deps" / "miniz"
    cc, cxx = compilers()
    includes = [f"-I{p}" for p in (ufbx, roots["mikktspace"], roots["stb"], roots["tinyexr"], miniz, roots["bc7enc"])]
    flags = ["-O2", "-DNDEBUG", "-fvisibility=hidden"] + ([] if TARGET == "windows" else ["-fPIC"])
    objects = []
    for source, compiler, std in ((shim / "frtbox_assetlib.c", cc, "-std=gnu11"), (shim / "images.cpp", cxx, "-std=c++17"),
                                  (shim / "blocks.cpp", cxx, "-std=c++17"),
                                  (roots["mikktspace"] / "mikktspace.c", cc, "-std=gnu11"), (miniz / "miniz.c", cc, "-std=gnu11"),
                                  (roots["bc7enc"] / "bc7enc.c", cc, "-std=gnu11"), (roots["bc7enc"] / "bc7decomp.cpp", cxx, "-std=c++17")):
        obj = work / (source.stem + ".o")
        run([*compiler, *flags, std, *includes, "-c", source, "-o", obj])
        objects.append(obj)
    library = out / shared_name("frtbox_assetlib")
    if TARGET == "windows":
        # libc++ and libunwind linked in, so it imports only the OS, the C runtime and ufbx
        run([*cxx, "-shared", "-static", "-o", library, *objects, import_library(ufbx / shared_name("ufbx"), work)])
    else:
        # $ORIGIN: the loader finds libufbx.so beside it, wherever the folder is
        run([*cxx, "-shared", *LINUX_LINK, "-o", library, *objects, f"-L{ufbx}", "-lufbx", "-lm", "-Wl,-rpath,$ORIGIN"])
    shutil.copy2(ufbx / shared_name("ufbx"), out / shared_name("ufbx"))
    for name, source in pin["sources"].items():
        shutil.copy2(roots[name] / source["license"], out / f"LICENSE-{name}")
    shutil.copy2(miniz / "LICENSE", out / "LICENSE-miniz")
    shutil.rmtree(work, ignore_errors=True)


def build_spirvopt(pin: dict, out: Path):
    if TARGET == "linux" and IS_WINDOWS:
        raise SystemExit("spirvopt: not built for Linux from Windows (the dedicated server compiles no shaders)")
    work = out.with_name(out.name + ".source")
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir(parents=True)
    roots = {}
    for name, source in pin["sources"].items():
        unpack(download(source["url"], source["sha256"], source.get("file")), work / name)
        roots[name] = work / name
    cc, cxx = compilers()
    build = work / "build"
    jobs = str(min(8, os.cpu_count() or 1))
    # Paths as CMake writes them (forward slashes): SPIRV-Tools' CMake puts them in strings, where a backslash is an escape
    posix = lambda p: Path(p).as_posix()
    run([cmake_exe(), "-S", roots["spirv-tools"], "-B", build, "-G", "Ninja", f"-DCMAKE_MAKE_PROGRAM={posix(ninja_exe())}",
         f"-DCMAKE_C_COMPILER={posix(cc[0])}", f"-DCMAKE_CXX_COMPILER={posix(cxx[0])}", "-DCMAKE_BUILD_TYPE=Release",
         f"-DSPIRV-Headers_SOURCE_DIR={posix(roots['spirv-headers'])}", f"-DPython3_EXECUTABLE={posix(sys.executable)}",
         "-DSPIRV_SKIP_TESTS=ON", "-DSPIRV_SKIP_EXECUTABLES=ON", "-DSPIRV_WERROR=OFF", "-DBUILD_SHARED_LIBS=OFF",
         "-DSPIRV_TOOLS_BUILD_STATIC=ON", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON"])
    run([cmake_exe(), "--build", build, "--parallel", jobs, "--target", "SPIRV-Tools-opt"])
    libraries = [next(build.rglob(f"lib{name}.a")) for name in ("SPIRV-Tools-opt", "SPIRV-Tools")]
    version = f"spirv-tools {pin['sources']['spirv-tools']['url'].rsplit('/', 1)[-1].removesuffix('.tar.gz')}, frtbox_spirvopt {pin['version']}"
    shim = REPO / pin["repo"] / "frtbox_spirvopt.cpp"
    flags = ["-O2", "-DNDEBUG", "-std=c++17", f'-DFRTBOX_SPIRVOPT_VERSION="{version}"', "-I", roots["spirv-tools"] / "include", "-shared"]
    # libc++ and libunwind linked in, so it imports only the OS and the C runtime
    flags += ["-static"] if TARGET == "windows" else [*LINUX_LINK, "-fvisibility=hidden", "-pthread"]
    run([*cxx, *flags, "-o", out / shared_name("frtbox_spirvopt"), shim, *libraries])
    for name, source in pin["sources"].items():
        shutil.copy2(roots[name] / source["license"], out / f"LICENSE-{name}")
    shutil.rmtree(work, ignore_errors=True)


def build_box3d(source: Path, out: Path):
    # As Box3D's CMake builds it: C17, box3d_EXPORTS exporting its B3_API functions; the pin's defines set its options. The headers go along for box3d_bindings.py.
    cc, _ = compilers()
    defines = [f"-D{d}" for d in PINS["box3d"].get("defines", [])]
    flags = ["-std=gnu17", "-O3", "-DNDEBUG", "-Dbox3d_EXPORTS", *defines, "-shared", "-I", source / "include", "-I", source / "src"]
    # libm as Box3D's CMake links it on Linux
    flags += ["-static"] if TARGET == "windows" else [*LINUX_LINK, "-fvisibility=hidden", "-pthread", "-lm"]
    run([*cc, *flags, "-o", out / shared_name("box3d"), *sorted((source / "src").glob("*.c"))])
    shutil.copytree(source / "include", out / "include")


def build_box2d(source: Path, out: Path):
    # As Box2D's CMake builds it: C17, SSE2 (AVX2 is an option it leaves off); the pin's defines set its options.
    cc, _ = compilers()
    defines = [f"-D{d}" for d in PINS["box2d"].get("defines", [])]
    flags = ["-std=gnu17", "-O3", "-DNDEBUG", "-Dbox2d_EXPORTS", *defines, "-shared", "-I", source / "include", "-I", source / "src"]
    # libm as Box2D's CMake links it on Linux
    flags += ["-static"] if TARGET == "windows" else [*LINUX_LINK, "-fvisibility=hidden", "-pthread", "-lm"]
    run([*cc, *flags, "-o", out / shared_name("box2d"), *sorted((source / "src").glob("*.c"))])
    shutil.copytree(source / "include", out / "include")


# Linux audio backends SDL can drive; a build with none of them has only the dummy driver and plays nothing
LINUX_AUDIO_DRIVERS = ("PIPEWIRE", "PULSEAUDIO", "ALSA", "JACK", "SNDIO", "OSS")


def build_sdl3(source: Path, out: Path):
    # SDL publishes Windows binaries only.
    if IS_WINDOWS:
        raise SystemExit("sdl3: the Linux library builds on Linux only (the dedicated server, built from Windows, loads no SDL)")
    build = source.with_name(source.name + ".build")
    shutil.rmtree(build, ignore_errors=True)
    cmake = cmake_exe()
    run([cmake, "-S", source, "-B", build, "-DCMAKE_BUILD_TYPE=Release", "-DSDL_SHARED=ON", "-DSDL_STATIC=OFF",
         "-DSDL_TESTS=OFF", "-DSDL_EXAMPLES=OFF"])
    run([cmake, "--build", build, "--parallel", str(min(8, os.cpu_count() or 1))])
    config = next(build.rglob("SDL_build_config.h"), None)
    text = config.read_text(encoding="utf-8", errors="replace") if config else ""
    if not any(f"#define SDL_AUDIO_DRIVER_{d} 1" in text for d in LINUX_AUDIO_DRIVERS):
        raise SystemExit("sdl3: built without a Linux audio driver (only dummy): install the PipeWire, PulseAudio or ALSA "
                         "development packages (libpipewire-0.3-dev, libpulse-dev, libasound2-dev) and fetch again with --force")
    # The soname link's target, under the soname the loader asks for
    shutil.copy2(build / "libSDL3.so.0", out / "libSDL3.so.0")
    shutil.rmtree(build, ignore_errors=True)


def check_sdl3_pin():
    # Frtbox.Audio stamps the SDL3 version RemoteDeps.cs pins into its assembly, so deps.json's must match it.
    remote = (REPO / "engine" / "Tools" / "SboxBuild" / "Native" / "RemoteDeps.cs").read_text(encoding="utf-8")
    match = re.search(r'"sdl3",\s*"release-([0-9.]+)"', remote)
    if not match or match.group(1) != PINS["sdl3"]["version"]:
        raise SystemExit(f"sdl3: RemoteDeps.cs pins {match.group(1) if match else 'nothing'}, deps.json {PINS['sdl3']['version']}: "
                         "pin the same release here, with its archives' SHA-256")


BUILDERS = {"ufbx": build_ufbx, "meshoptimizer": build_meshoptimizer, "box3d": build_box3d, "box2d": build_box2d}
# Built from source for one target only; the other target's pin is a release binary
TARGET_BUILDERS = {("sdl3", "linux"): build_sdl3}
# Built from several sources and the repo's own by a builder that fetches them itself
ASSEMBLED = {"assetlib": build_assetlib, "spirvopt": build_spirvopt}


def runtime_name(name: str):
    return {"ufbx": shared_name("ufbx"), "meshoptimizer": shared_name("meshopt"), "assetlib": shared_name("frtbox_assetlib"), "box3d": shared_name("box3d"), "box2d": shared_name("box2d"),
            "spirvopt": shared_name("frtbox_spirvopt")}.get(name)


def libraries():
    return [n for n in PINS if not n.startswith("_") and n != "toolchains"]


def without_comments(value):
    if isinstance(value, dict):
        return {k: without_comments(v) for k, v in value.items() if not k.startswith("_")}
    return value


def folder(name: str) -> Path:
    # Named by its pin, the repo sources it names and the toolchain that builds a Linux library on Windows, so a change to any of them builds a new one.
    pin = PINS[name]
    h = hashlib.sha256(json.dumps(without_comments(pin), sort_keys=True).encode())
    if "repo" in pin:
        for file in sorted(p for p in (REPO / pin["repo"]).rglob("*") if p.is_file()):
            h.update(file.relative_to(REPO).as_posix().encode())
            h.update(file.read_bytes().replace(b"\r\n", b"\n"))
    cross = TARGET == "linux" and IS_WINDOWS and (name in BUILDERS or name in ASSEMBLED)
    if cross:
        h.update(json.dumps(without_comments(TOOLCHAINS["zig"]), sort_keys=True).encode())
    digest = h.hexdigest()[:10]
    return deps_root() / "native" / f"{name}-{pin['version']}-{TARGET}{'-zig' if cross else ''}-{digest}"


def ensure(name: str, force: bool = False) -> Path:
    pin = PINS[name]
    if name == "sdl3":
        check_sdl3_pin()
    target = folder(name)
    if (target / MARKER).exists() and not force:
        return target
    if name in ASSEMBLED:
        shutil.rmtree(target, ignore_errors=True)
        target.mkdir(parents=True)
        ASSEMBLED[name](pin, target)
        (target / MARKER).write_text(json.dumps({"name": name, "version": pin["version"]}, indent=1))
        return target
    source = pin.get("source") or pin.get(TARGET)
    if source is None:
        raise SystemExit(f"{name}: nothing to fetch for {TARGET} ({pin['_comment']})")
    archive = download(source["url"], source["sha256"], source.get("file"))
    shutil.rmtree(target, ignore_errors=True)
    builder = BUILDERS.get(name) or TARGET_BUILDERS.get((name, TARGET))
    if builder:
        work = target.with_name(target.name + ".source")
        shutil.rmtree(work, ignore_errors=True)
        unpack(archive, work)
        target.mkdir(parents=True)
        builder(work, target)
        shutil.copy2(work / pin["license"], target / "LICENSE")
        shutil.rmtree(work, ignore_errors=True)
    else:
        unpack(archive, target, pin.get("keep", {}).get(TARGET))
    (target / MARKER).write_text(json.dumps({"name": name, "version": pin["version"], "sha256": source["sha256"]}, indent=1))
    return target


def runtime_files(name: str, target: Path):
    pin = PINS[name]
    if runtime_name(name):
        return [target / runtime_name(name)]
    pattern = pin.get("runtime", {}).get(TARGET)
    return sorted(Path(p) for p in glob.glob(str(target / pattern))) if pattern else []


def stage(source: Path, folder: Path) -> bool:
    # Same size and time is the same file (copy2 keeps it): a build that changed nothing copies nothing, and doesn't fail on a DLL a running process holds open.
    target = folder / source.name
    have, want = (target.stat() if target.exists() else None), source.stat()
    if have and have.st_size == want.st_size and have.st_mtime_ns == want.st_mtime_ns:
        return False
    folder.mkdir(parents=True, exist_ok=True)
    copy_replacing(source, target)
    return True


def copy_replacing(source: Path, target: Path):
    # Replaces the name, never writes into the file: a file in game/ can be a hard link the NuGet cache shares.
    temporary = target.with_name(f"{target.name}.{os.getpid()}.tmp")
    try:
        shutil.copy2(source, temporary)
        os.replace(temporary, target)
    finally:
        temporary.unlink(missing_ok=True)


def main() -> int:
    global TARGET
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = parser.add_subparsers(dest="command", required=True)
    fetch = sub.add_parser("fetch", help="fetch or build libraries into the cache")
    fetch.add_argument("names", nargs="*", default=["all"])
    fetch.add_argument("--stage", help="also copy their run-time files into this folder")
    fetch.add_argument("--force", action="store_true", help="fetch or build again even when the cache has it")
    path = sub.add_parser("path", help="print a fetched library's folder")
    path.add_argument("name")
    build_tool = sub.add_parser("tool", help="fetch a pinned build tool and print its executable")
    build_tool.add_argument("name", choices=sorted(TOOLS))
    for command in (fetch, path, build_tool):
        command.add_argument("--target", choices=["windows", "linux"], default=HOST, help="the platform the libraries are for (default: this one)")
    args = parser.parse_args()
    TARGET = args.target

    if args.command == "tool":
        print(TOOLS[args.name]())
        return 0

    if args.command == "path":
        target = folder(args.name)
        if not (target / MARKER).exists():
            raise SystemExit(f"{args.name} isn't fetched: python {Path(__file__).relative_to(REPO)} fetch {args.name} --target {TARGET}")
        print(target)
        return 0

    names = libraries() if args.names in ([], ["all"]) else args.names
    staged = copied = 0
    for name in names:
        if name not in libraries():
            raise SystemExit(f"unknown library {name}: {', '.join(libraries())}")
        pin = PINS[name]
        if pin.get("source") is None and pin.get(TARGET) is None and name not in ASSEMBLED:
            print(f"{name}: not fetched for {TARGET}", flush=True)
            continue
        if (name, TARGET) in TARGET_BUILDERS and TARGET != HOST:
            print(f"{name}: built for {TARGET} on {TARGET} only", flush=True)
            continue
        target = ensure(name, args.force)
        files = runtime_files(name, target)
        print(f"{name} {pin['version']}: {target}", flush=True)
        for f in files:
            print(f"  {f.relative_to(target)}", flush=True)
            if args.stage:
                copied += stage(f, Path(args.stage))
                staged += 1
    if args.stage:
        print(f"staged {staged} file(s) into {args.stage}: {copied} copied, {staged - copied} already there", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
