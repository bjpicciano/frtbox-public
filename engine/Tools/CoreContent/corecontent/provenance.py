# One entry per file with its exact path, so a file dropped next to ours later is never claimed as ours.
import json, os

REPO = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", ".."))
MANIFEST = os.path.join(REPO, "game", "thirdpartylegalnotices", "asset_provenance.json")


def load():
    with open(MANIFEST, encoding="utf-8") as f:
        return json.load(f)


def owned(doc, owner):
    return [a for a in doc["Assets"] if owner in a.get("Origin", "")]


def merged(doc, owner, entries):
    others = [a for a in doc["Assets"] if owner not in a.get("Origin", "")]
    return {**doc, "Assets": others + sorted(entries, key=lambda e: e["Path"])}


def update(owner, entries):
    doc = merged(load(), owner, entries)
    text = json.dumps(doc, indent="\t", ensure_ascii=False) + "\n"
    # CRLF like the checkout of game/** (.gitattributes), so rewriting an unchanged manifest changes nothing.
    with open(MANIFEST, "w", encoding="utf-8", newline="\r\n") as f:
        f.write(text)


def is_current(owner, entries):
    return owned(load(), owner) == sorted(entries, key=lambda e: e["Path"])


def entry(path, origin, author, license):
    return {"Path": path, "Origin": origin, "Author": author, "License": license}
