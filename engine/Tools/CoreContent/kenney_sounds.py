"""Write the Kenney interface sounds upstream's core events name into game/core/sounds/kenney/ui, from Kenney's CC0 packs.

kenney.nl doesn't serve its downloads to a script: download each pack in PACKS from its page and pass the zip's path.
A zip is recognised by its pinned Sha256. Each member is decoded and written as a 32-bit float WAV under the name its
event uses: the events and their upstream .meta files name .wav, and float keeps the decoded audio as it is, Vorbis
overshoot past full scale included. The pack's licence goes to game/thirdpartylegalnotices/licenses and each file
gets its entry in asset_provenance.json. Needs numpy and soundfile.
"""
import argparse, hashlib, io, os, struct, sys, zipfile
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from corecontent import provenance  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
OUT = "game/core/sounds/kenney/ui"
LICENSES = os.path.join(REPO, "game", "thirdpartylegalnotices", "licenses")
OWNER = "engine/Tools/CoreContent/kenney_sounds.py"

PACKS = {
    "f2193d072726d6758a5f7871b2dcc54dcce0d5c35c6f0a62f92549b327c81232": {
        "Name": "Interface Sounds 1.0",
        "Url": "https://kenney.nl/assets/interface-sounds",
        "LicenseFile": "kenney-interface-sounds",
        "Files": ["click_001", "confirmation_003", "drop_001", "drop_002", *(f"error_00{n}" for n in range(1, 8)),
                  "maximize_007", "maximize_008", "minimize_008", "select_006"],
    },
    "946fc23a63d535d693eb31b2eabb80c8c28d6351e2186b344ceb71b2cb1d5eb6": {
        "Name": "UI Audio",
        "Url": "https://kenney.nl/assets/ui-audio",
        "LicenseFile": "kenney-ui-audio",
        "Files": ["mouseclick1", "rollover2"],
    },
}


def files():
    return [f"{OUT}/{name}.wav" for pack in PACKS.values() for name in pack["Files"]]


def float_wav(samples, rate):
    frames, channels = samples.shape
    data = samples.astype("<f4").tobytes()
    fmt = struct.pack("<HHIIHH", 3, channels, rate, rate * channels * 4, channels * 4, 32)
    # A WAV that isn't integer PCM carries a fact chunk with its frame count.
    body = b"WAVE" + b"fmt " + struct.pack("<I", len(fmt)) + fmt + b"fact" + struct.pack("<II", 4, frames) + b"data" + struct.pack("<I", len(data)) + data
    return b"RIFF" + struct.pack("<I", len(body)) + body


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("zips", nargs="+", help="the downloaded pack zips")
    args = ap.parse_args()
    import soundfile

    # Every pack is matched before anything is written, so a run either rewrites all the files and their provenance or nothing.
    given = {}
    for path in args.zips:
        archive = open(path, "rb").read()
        digest = hashlib.sha256(archive).hexdigest()
        if digest not in PACKS:
            sys.exit(f"{path}: not a pack this script knows (by its Sha256): {', '.join(p['Name'] for p in PACKS.values())}")
        given[digest] = archive
    missing = [p["Name"] for digest, p in PACKS.items() if digest not in given]
    if missing:
        sys.exit("no zip given for " + ", ".join(missing))

    entries = []
    for digest, archive in given.items():
        pack = PACKS[digest]
        zf = zipfile.ZipFile(io.BytesIO(archive))
        # CRLF like the rest of game/** (.gitattributes), so a rerun leaves the checkout unchanged.
        with open(os.path.join(LICENSES, pack["LicenseFile"]), "wb") as f:
            f.write(zf.read("License.txt").replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))
        for name in pack["Files"]:
            member = f"Audio/{name}.ogg"
            samples, rate = soundfile.read(io.BytesIO(zf.read(member)), dtype="float32", always_2d=True)
            data = float_wav(samples, rate)
            rel = f"{OUT}/{name}.wav"
            with open(os.path.join(REPO, rel), "wb") as f:
                f.write(data)
            print(f"{len(data):>10}  {rel}")
            origin = f"Kenney's {pack['Name']} ({pack['Url']}), member {member}, decoded to a 32-bit float WAV by {OWNER}"
            entries.append(provenance.entry(rel, origin, "Kenney (kenney.nl)", "CC0-1.0"))
    provenance.update(OWNER, entries)


if __name__ == "__main__":
    main()
