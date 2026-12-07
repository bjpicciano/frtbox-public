#!/usr/bin/env python3
"""Put the Steamworks redistributable pinned in deps.json into the shared dependency cache, and optionally beside the
engine binaries.

    python engine/Frtbox.Backend.Steam/fetch_deps.py [--force] [--rid win-x64|linux-x64] [--install <game folder>]

The library comes out of the NuGet package named in deps.json; the package and the library are both checked against
their pinned SHA-256. The cache root is FRTBOX_DEPS, else %LOCALAPPDATA%\\frtbox\\deps on Windows and
~/.cache/frtbox/deps elsewhere. --install copies the library to <game folder>/bin/<platform>/, where the engine loads
it from; the build runs this after compiling Frtbox.Backend.Steam. --rid picks the platform's library (default this
machine's; SboxBuild linux-server takes Linux's on Windows). Prints the cached library path on success.
"""

import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
DOWNLOAD_TIMEOUT = 300


def deps_root():
    env = os.environ.get("FRTBOX_DEPS")
    if env:
        return env
    if os.name == "nt":
        return os.path.join(os.environ["LOCALAPPDATA"], "frtbox", "deps")
    cache = os.environ.get("XDG_CACHE_HOME") or os.path.join(os.path.expanduser("~"), ".cache")
    return os.path.join(cache, "frtbox", "deps")


def host_rid():
    machine = platform.machine().lower()
    if machine not in ("amd64", "x86_64"):
        sys.exit(f"unsupported architecture {machine}: deps.json pins x64 only")
    if os.name == "nt":
        return "win-x64"
    if sys.platform.startswith("linux"):
        return "linux-x64"
    sys.exit(f"unsupported platform {sys.platform}")


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def download(url, expected, downloads):
    os.makedirs(downloads, exist_ok=True)
    path = os.path.join(downloads, url.rsplit("/", 1)[1])
    if os.path.exists(path) and sha256(path) == expected:
        return path
    # Several checkouts share the cache: each download writes its own partial file and renames it into place
    partial = f"{path}.{os.getpid()}.partial"
    # curl rather than urllib: it uses the system certificate store on Windows, which Python's ssl module does not.
    try:
        subprocess.run(["curl", "-fL", "--retry", "3", "-sS", "--max-time", str(DOWNLOAD_TIMEOUT), "-o", partial, url],
                       check=True, timeout=DOWNLOAD_TIMEOUT + 30)
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired, FileNotFoundError) as e:
        if os.path.exists(partial):
            os.remove(partial)
        sys.exit(f"could not download {url} ({e.__class__.__name__}); the cache has no copy yet, so Steam stays unavailable")
    actual = sha256(partial)
    if actual != expected:
        os.remove(partial)
        sys.exit(f"checksum mismatch for {url}: expected {expected}, got {actual}")
    os.replace(partial, path)
    return path


def fetch(pin, rid, force):
    root = deps_root()
    target = os.path.join(root, f"steamworks-{pin['sdk']}", rid)
    lib = pin[rid]
    library = os.path.join(target, lib["library"])
    if not force and os.path.exists(library) and sha256(library) == lib["sha256"]:
        return library

    package = download(pin["url"], pin["sha256"], os.path.join(root, "downloads"))
    os.makedirs(target, exist_ok=True)
    partial = f"{library}.{os.getpid()}.partial"
    with zipfile.ZipFile(package) as z, z.open(lib["entry"]) as src, open(partial, "wb") as dst:
        shutil.copyfileobj(src, dst)
    actual = sha256(partial)
    if actual != lib["sha256"]:
        os.remove(partial)
        sys.exit(f"checksum mismatch for {lib['entry']}: expected {lib['sha256']}, got {actual}")
    os.replace(partial, library)
    return library


def install(library, lib, game):
    dest_dir = os.path.join(game, "bin", lib["bin"])
    dest = os.path.join(dest_dir, lib["library"])
    if os.path.exists(dest) and sha256(dest) == lib["sha256"]:
        return dest
    os.makedirs(dest_dir, exist_ok=True)
    # By replacing the name, never writing into the file there, which in game/ can be a hard link other files share
    temporary = f"{dest}.{os.getpid()}.tmp"
    try:
        shutil.copy2(library, temporary)
        os.replace(temporary, dest)
    finally:
        if os.path.exists(temporary):
            os.remove(temporary)
    return dest


def main():
    args = sys.argv[1:]
    force = "--force" in args
    game = None
    if "--install" in args:
        i = args.index("--install")
        if i + 1 >= len(args):
            sys.exit("--install needs the game folder")
        game = args[i + 1]

    with open(os.path.join(HERE, "deps.json"), encoding="utf-8") as f:
        pin = json.load(f)["steamworks"]
    rid = host_rid()
    if "--rid" in args:
        i = args.index("--rid")
        if i + 1 >= len(args) or not isinstance(pin.get(args[i + 1]), dict):
            sys.exit("--rid needs one of: " + ", ".join(k for k, v in pin.items() if isinstance(v, dict)))
        rid = args[i + 1]
    library = fetch(pin, rid, force)
    if game:
        dest = install(library, pin[rid], game)
        print(f"Steamworks SDK {pin['sdk']} redistributable: {dest}")
    else:
        print(library)


if __name__ == "__main__":
    main()
