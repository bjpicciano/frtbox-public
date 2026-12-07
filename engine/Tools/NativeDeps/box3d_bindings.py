#!/usr/bin/env python3
# Regenerates the committed engine/Frtbox.Box3D/Generated/Box3D.g.cs from the pinned build's headers through clang: python engine/Tools/NativeDeps/box3d_bindings.py. Struct layouts are measured by a probe program compiled with the same clang, not reconstructed.

from __future__ import annotations

import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
sys.path.insert(0, str(HERE))
import nativedeps  # noqa: E402

OUT = REPO / "engine" / "Frtbox.Box3D" / "Generated" / "Box3D.g.cs"

PRIMITIVES = {
    "void": "void", "float": "float", "double": "double", "_Bool": "CBool", "bool": "CBool", "char": "byte",
    "signed char": "sbyte", "unsigned char": "byte", "short": "short", "unsigned short": "ushort", "int": "int",
    "unsigned int": "uint", "long long": "long", "unsigned long long": "ulong", "int8_t": "sbyte", "uint8_t": "byte",
    "int16_t": "short", "uint16_t": "ushort", "int32_t": "int", "uint32_t": "uint", "int64_t": "long",
    "uint64_t": "ulong", "size_t": "nuint", "uintptr_t": "nuint", "intptr_t": "nint",
}
KEYWORDS = {"base", "object", "string", "event", "params", "ref", "out", "in", "lock", "fixed", "checked", "operator",
            "delegate", "internal", "is", "as", "new", "this", "default", "class", "struct", "namespace", "public"}


def ident(name: str) -> str:
    return "@" + name if name in KEYWORDS else name


class Generator:
    def __init__(self, ast: dict):
        self.layouts: dict[str, dict] = {}
        self.exports: set[str] | None = None  # the library's export table: a header declaration it lacks is not bound
        self.collected = False
        self.decls = list(self.box3d_decls(ast))
        self.typedefs: dict[str, str] = {}
        self.records: dict[str, dict] = {}
        self.enums: dict[str, dict] = {}
        self.inline_arrays: dict[str, tuple[str, int]] = {}
        self.functions: list[dict] = []
        self.anonymous_record_names: dict[str, str] = {}

    @staticmethod
    def box3d_decls(ast: dict):
        # clang names a node's file only when it changes.
        current = ""
        for d in ast["inner"]:
            for loc in (d.get("loc", {}), d.get("loc", {}).get("spellingLoc", {}), d.get("loc", {}).get("expansionLoc", {}), d.get("range", {}).get("begin", {})):
                if "file" in loc:
                    current = loc["file"]
                    break
            if "box3d" in current.replace("\\", "/").split("/include/")[-1]:
                yield d

    def collect(self) -> None:
        if self.collected:
            return
        self.collected = True
        pending_anonymous = {}
        for d in self.decls:
            kind = d["kind"]
            if kind == "RecordDecl" and d.get("completeDefinition"):
                name = d.get("name")
                if name:
                    self.records[name] = d
                else:
                    pending_anonymous[d["id"]] = d
            elif kind == "EnumDecl":
                name = d.get("name")
                if name:
                    self.enums[name] = d
                else:
                    pending_anonymous[d["id"]] = d
            elif kind == "TypedefDecl":
                name = d["name"]
                qual = d["type"]["qualType"]
                first = d.get("inner", [{}])[0] if d.get("inner") else {}
                owned = first.get("ownedTagDecl") or first.get("decl")
                anon = None
                if owned and owned["id"] in pending_anonymous:
                    anon = pending_anonymous.pop(owned["id"])
                elif ("unnamed" in qual or "anonymous" in qual) and pending_anonymous:
                    # typedef enum { ... } X; names the anonymous declaration just before it
                    anon = pending_anonymous.pop(list(pending_anonymous)[-1])
                if anon is not None:
                    (self.records if anon["kind"] == "RecordDecl" else self.enums)[name] = anon
                    continue
                self.typedefs[name] = qual
            elif kind == "FunctionDecl":
                if d.get("inline") or d.get("storageClass") == "static" or d.get("isImplicit"):
                    continue
                self.functions.append(d)

    def strip(self, qual: str) -> str:
        return re.sub(r"\b(const|volatile|struct|enum|restrict)\b", "", qual).strip()

    def resolve_typedef(self, name: str) -> str | None:
        if name in self.records or name in self.enums:
            return name
        if name in PRIMITIVES:
            return PRIMITIVES[name]
        if name in self.typedefs:
            under = self.typedefs[name]
            if self.strip(under) == name:
                return None  # typedef struct X X; with no definition: an opaque handle
            if "(" in under:
                return "FUNC:" + under
            return self.cs(under)
        return None

    def split_params(self, text: str) -> list[str]:
        out, depth, cur = [], 0, ""
        for ch in text:
            if ch == "(":
                depth += 1
            elif ch == ")":
                depth -= 1
            if ch == "," and depth == 0:
                out.append(cur.strip())
                cur = ""
            else:
                cur += ch
        if cur.strip():
            out.append(cur.strip())
        return [] if out == ["void"] else out

    def function_pointer(self, signature: str) -> str:
        m = re.match(r"^(.*?)\s*\((?:\*\s*)?\)\s*\((.*)\)\s*$", signature) or re.match(r"^(.*?)\s*\((.*)\)\s*$", signature)
        if not m:
            raise SystemExit(f"cannot read function type '{signature}'")
        ret, params = m.group(1), m.group(2)
        types = [self.cs(p) for p in self.split_params(params)] + [self.cs(ret)]
        return "delegate* unmanaged[Cdecl]<" + ", ".join(types) + ">"

    def cs(self, qual: str) -> str:
        qual = qual.strip()
        if re.search(r"\(\s*\*\s*\)", qual):
            return self.function_pointer(qual)
        base = self.strip(qual)
        stars = len(base) - len(base.rstrip("* "))
        stars = base.count("*")
        base = base.replace("*", "").strip()
        base = re.sub(r"\s+", " ", base)
        if base in PRIMITIVES:
            t = PRIMITIVES[base]
        else:
            resolved = self.resolve_typedef(base)
            if resolved is None:
                # An opaque struct (declared, never defined): a pointer to it is a pointer to nothing in particular
                if stars:
                    return "void" + "*" * stars
                raise SystemExit(f"unknown type '{qual}'")
            if resolved.startswith("FUNC:"):
                if stars == 0:
                    raise SystemExit(f"function type used by value: '{qual}'")
                return self.function_pointer(resolved[5:]) + "*" * (stars - 1)
            t = resolved
        if t == "CBool" and stars:
            t = "byte"
        return t + "*" * stars

    def emit_enum(self, name: str, d: dict, w: list[str]) -> None:
        w.append(f"public enum {name}")
        w.append("{")
        value = -1
        for c in d.get("inner", []):
            if c["kind"] != "EnumConstantDecl":
                continue
            explicit = next((i for i in c.get("inner", []) if "value" in i), None)
            value = int(explicit["value"]) if explicit else value + 1
            w.append(f"\t{c['name']} = {value},")
        w.append("}")
        w.append("")

    def layout_probe(self) -> str:
        # Bitfields have no offset and are left out.
        self.collect()
        lines = ['#include <stdio.h>', '#include <stddef.h>', '#include "box3d/box3d.h"', '#include "box3d/collision.h"', 'int main(void)', '{']
        for name, d in sorted(self.records.items()):
            lines.append(f'\tprintf("{name} %zu\\n", sizeof({name}));')
            for f in self.record_fields(d):
                if not f.get("isBitfield"):
                    lines.append(f'\tprintf("{name}.{f["name"]} %zu\\n", offsetof({name}, {f["name"]}));')
        lines += ['\treturn 0;', '}']
        return "\n".join(lines) + "\n"

    def read_layouts(self, output: str) -> None:
        for line in output.splitlines():
            key, value = line.rsplit(" ", 1)
            record, _, field = key.partition(".")
            entry = self.layouts.setdefault(record, {"size": None, "fields": {}})
            if field:
                entry["fields"][field] = int(value)
            else:
                entry["size"] = int(value)

    def record_fields(self, d: dict):
        inner = d.get("inner", [])
        for i, f in enumerate(inner):
            if f["kind"] == "RecordDecl" and not f.get("name") and f.get("completeDefinition"):
                # An anonymous member (its fields belong to this record) is followed by an implicit, unnamed field; an
                # unnamed type given to a named field (union { ... } data;) is not, and that field is a field as any
                following = inner[i + 1] if i + 1 < len(inner) else {}
                if not (following.get("kind") == "FieldDecl" and following.get("name")):
                    yield from self.record_fields(f)
            elif f["kind"] == "FieldDecl" and f.get("name"):
                yield f

    def emit_record(self, name: str, d: dict, w: list[str]) -> None:
        layout = self.layouts.get(name)
        if layout is None or layout["size"] is None:
            raise SystemExit(f"{name}: no record layout from clang")
        w.append(f"[StructLayout( LayoutKind.Explicit, Size = {layout['size']} )]")
        w.append(f"public unsafe partial struct {name}")
        w.append("{")
        fields = list(self.record_fields(d))
        if any(f["name"] not in layout["fields"] or "unnamed" in f["type"]["qualType"] or "anonymous" in f["type"]["qualType"] for f in fields):
            # Bitfields or a named member of an unnamed type (Box3D's internal tree nodes): kept as its size only
            w.append("\t// Opaque here: its fields are bitfields or of unnamed types, which C# cannot lay out.")
            w.append("}")
            w.append("")
            return
        for f in fields:
            prefix = f"\t[FieldOffset( {layout['fields'][f['name']]} )] public "
            qual = f["type"]["qualType"]
            m = re.match(r"^(.*)\[(\d+)\]$", self.strip(qual))
            if m:
                element, count = self.cs(m.group(1)), int(m.group(2))
                if element in ("float", "double", "int", "uint", "byte", "sbyte", "short", "ushort", "long", "ulong"):
                    w.append(f"{prefix}fixed {element} {ident(f['name'])}[{count}];")
                else:
                    array = f"{element.replace('*', 'Ptr')}_{count}"
                    self.inline_arrays[array] = (element, count)
                    w.append(f"{prefix}{array} {ident(f['name'])};")
                continue
            w.append(f"{prefix}{self.cs(qual)} {ident(f['name'])};")
        w.append("}")
        w.append("")

    def emit_function(self, d: dict, w: list[str]) -> None:
        signature = d["type"]["qualType"]
        ret = signature[: signature.index("(")].strip()
        params = [p for p in d.get("inner", []) if p["kind"] == "ParmVarDecl"]
        args = ", ".join(f"{self.cs(p['type']['qualType'])} {ident(p.get('name') or f'arg{i}')}" for i, p in enumerate(params))
        w.append(f"\t[DllImport( Box3DLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true )]")
        w.append(f"\tpublic static extern {self.cs(ret)} {d['name']}( {args} );".replace("(  )", "()"))
        w.append("")

    def generate(self) -> str:
        self.collect()
        body: list[str] = []
        for name, d in sorted(self.enums.items()):
            self.emit_enum(name, d, body)
        for name, d in sorted(self.records.items()):
            self.emit_record(name, d, body)
        for name, (element, count) in sorted(self.inline_arrays.items()):
            body.append(f"[InlineArray( {count} )]")
            body.append(f"public struct {name} {{ {element} element0; }}")
            body.append("")
        body.append("public static unsafe partial class B3")
        body.append("{")
        bound = set()
        for d in sorted(self.functions, key=lambda f: f["name"]):
            # A function declared in two headers is bound once
            if (self.exports is None or d["name"] in self.exports) and d["name"] not in bound:
                bound.add(d["name"])
                self.emit_function(d, body)
        body.append("}")
        pin = nativedeps.PINS["box3d"]
        head = [
            "// <auto-generated>",
            f"// Generated by engine/Tools/NativeDeps/box3d_bindings.py from the public headers of Box3D {pin['version']} ({pin['commit']}).",
            "// Do not edit: change the pin in engine/Tools/NativeDeps/deps.json and regenerate.",
            "// </auto-generated>",
            "#pragma warning disable CS0649, CS0169, IDE1006",
            "using System.Runtime.CompilerServices;",
            "using System.Runtime.InteropServices;",
            "",
            "namespace Frtbox.Box3D;",
            "",
        ]
        return "\n".join(head + body).rstrip() + "\n"


def exported(library: Path) -> set[str]:
    if sys.platform == "win32":
        text = subprocess.run([str(nativedeps.compilers()[0][0].parent / "llvm-objdump.exe"), "-p", str(library)], capture_output=True, text=True, timeout=120, check=True).stdout
        table = text.split("Export Table:", 1)[1] if "Export Table:" in text else ""
        return set(re.findall(r"^\s+\d+\s+0x[0-9a-fA-F]+\s+(\w+)\s*$", table, re.M))
    text = subprocess.run(["nm", "-D", "--defined-only", str(library)], capture_output=True, text=True, timeout=120, check=True).stdout
    return {line.split()[-1] for line in text.splitlines() if " T " in line}


def main() -> None:
    target = nativedeps.ensure("box3d")
    include = target / "include"
    clang = nativedeps.compilers()[0][0].parent / ("clang.exe" if sys.platform == "win32" else "clang")
    with tempfile.TemporaryDirectory() as tmp:
        unit = Path(tmp) / "box3d_all.c"
        unit.write_text('#include "box3d/box3d.h"\n#include "box3d/collision.h"\n#include "box3d/math_functions.h"\n', encoding="utf-8")
        out = subprocess.run([str(clang), "--target=x86_64-w64-mingw32", "-Xclang", "-ast-dump=json", "-fsyntax-only", "-I", str(include), str(unit)],
                             capture_output=True, timeout=600)
        if out.returncode != 0:
            raise SystemExit(out.stderr.decode(errors="replace"))
        generator = Generator(json.loads(out.stdout))

        probe = Path(tmp) / "layouts.c"
        probe.write_text(generator.layout_probe(), encoding="utf-8")
        exe = Path(tmp) / "layouts.exe"
        built = subprocess.run([str(clang), "--target=x86_64-w64-mingw32", "-I", str(include), str(probe), "-o", str(exe)], capture_output=True, timeout=600)
        if built.returncode != 0:
            raise SystemExit(built.stderr.decode(errors="replace"))
        ran = subprocess.run([str(exe)], capture_output=True, text=True, timeout=60, env={**__import__("os").environ, "PATH": str(clang.parent)})
        if ran.returncode != 0:
            raise SystemExit(f"layout probe failed: {ran.stderr}")
        generator.read_layouts(ran.stdout)
        generator.exports = exported(target / nativedeps.shared_name("box3d"))
    text = generator.generate()
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(text, encoding="utf-8", newline="\n")
    print(f"wrote {OUT.relative_to(REPO)} ({text.count('public static extern')} functions, {text.count('partial struct')} structs, {text.count('public enum')} enums)")


if __name__ == "__main__":
    main()
