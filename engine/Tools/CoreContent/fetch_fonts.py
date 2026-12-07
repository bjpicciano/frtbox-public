"""Fetch the open-licensed fonts listed in fonts.json into game/core/fonts.

Every download and every written file is checked against the Sha256 pinned in fonts.json. A source whose Url ends
in "/" is a raw-file base (members are fetched one by one); any other Url is a zip archive read in memory. Run with
--pin to fill in empty or changed hashes after deliberately moving a source to a new release. Each font gets its own
entry in asset_provenance.json. Downloads go through curl, which uses the system certificate store.
"""
import argparse, hashlib, io, json, os, subprocess, sys, zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from corecontent import provenance  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
OUT = os.path.join(REPO, "game", "core", "fonts")
LICENSES = os.path.join(REPO, "game", "thirdpartylegalnotices", "licenses")
MANIFEST = os.path.join(HERE, "fonts.json")
OWNER = "engine/Tools/CoreContent/fetch_fonts.py"


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def download(url):
    # -g: the Material Symbols file name has [ ] in it, which curl would otherwise read as a URL range.
    cmd = ["curl", "-fsSL", "-g", "--retry", "2", "--connect-timeout", "30", "--max-time", "600", "-A", "frtbox-fetch-fonts", url]
    r = subprocess.run(cmd, capture_output=True, timeout=1300)
    if r.returncode != 0:
        sys.exit(f"download failed ({r.returncode}): {url}: {r.stderr.decode(errors='replace').strip()}")
    return r.stdout


def check(entry, data, what, pin):
    want = entry.get("Sha256", "")
    got = sha256(data)
    if want == got:
        return False
    if not pin:
        sys.exit(f"checksum mismatch for {what}: manifest {want or '(empty)'}, downloaded {got}; run with --pin only if the source moved on purpose")
    entry["Sha256"] = got
    return True


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--pin", action="store_true", help="record hashes instead of failing on a mismatch")
    args = ap.parse_args()

    manifest = json.load(open(MANIFEST, encoding="utf-8"))
    os.makedirs(OUT, exist_ok=True)
    changed = False
    entries = []

    for src in manifest["Sources"]:
        url = src["Url"]
        if url.endswith("/"):
            def member(name):
                return download(url + name)
        else:
            archive = download(url)
            changed |= check(src, archive, url, args.pin)
            zf = zipfile.ZipFile(io.BytesIO(archive))
            def member(name, zf=zf):
                return zf.read(name)

        lic = member(src["LicenseMember"])
        # CRLF like the rest of game/** (.gitattributes), so a re-fetch leaves the checkout unchanged.
        with open(os.path.join(LICENSES, src["LicenseFile"]), "wb") as f:
            f.write(lic.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))

        for file in src["Files"]:
            data = member(file["Member"])
            name = file.get("Name") or os.path.basename(file["Member"])
            changed |= check(file, data, f"{src['Family']}: {name}", args.pin)
            with open(os.path.join(OUT, name), "wb") as f:
                f.write(data)
            print(f"{len(data):>10}  fonts/{name}")
            origin = url + file["Member"] if url.endswith("/") else f"{url}, member {file['Member']}"
            entries.append(provenance.entry(f"game/core/fonts/{name}", f"{origin} (fetched by {OWNER})", src["Author"], src["License"]))

    provenance.update(OWNER, entries)

    if changed:
        with open(MANIFEST, "w", encoding="utf-8", newline="\n") as f:
            json.dump(manifest, f, indent="\t", ensure_ascii=False)
            f.write("\n")
        print("pinned new hashes in fonts.json")


if __name__ == "__main__":
    main()
