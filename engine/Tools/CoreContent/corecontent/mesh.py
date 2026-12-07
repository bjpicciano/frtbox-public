# OBJ has no axis metadata: the importer reads it Y-up as s&box reads a Y-up FBX, so the writer stores obj = (y, z, x) of engine space.
import math
import numpy as np


class Part:
    def __init__(self, name, material):
        self.name, self.material = name, material
        self.v, self.n, self.uv, self.tris = [], [], [], []

    def vert(self, p, n, uv):
        self.v.append(p); self.n.append(n); self.uv.append(uv)
        return len(self.v) - 1

    def quad(self, a, b, c, d):
        # a b c d counter-clockwise seen from outside
        self.tris += [(a, b, c), (a, c, d)]

    def centroid(self):
        return np.mean(np.array(self.v), axis=0)


def box(name, material, lo, hi):
    p = Part(name, material)
    lo, hi = np.array(lo, float), np.array(hi, float)
    for axis in range(3):
        for sign in (-1, 1):
            n = np.zeros(3); n[axis] = sign
            u_axis, v_axis = [(1, 2), (2, 0), (0, 1)][axis]
            if sign < 0:
                u_axis, v_axis = v_axis, u_axis
            corners = []
            for du, dv in ((0, 0), (1, 0), (1, 1), (0, 1)):
                q = np.where(n > 0, hi, lo).astype(float)
                q[u_axis] = hi[u_axis] if du else lo[u_axis]
                q[v_axis] = hi[v_axis] if dv else lo[v_axis]
                corners.append(p.vert(tuple(q), tuple(n), (float(du), float(dv))))
            p.quad(*corners)
    return p


def cylinder(name, material, base, top_z, radius, segments=16, radius_top=None):
    p = Part(name, material)
    rt = radius if radius_top is None else radius_top
    x0, y0, z0 = base
    h = top_z - z0
    slope = (radius - rt) / h
    ring_lo, ring_hi = [], []
    for i in range(segments + 1):
        a = 2 * math.pi * i / segments
        c, s = math.cos(a), math.sin(a)
        n = np.array([c, s, slope]); n /= np.linalg.norm(n)
        u = i / segments
        ring_lo.append(p.vert((x0 + radius * c, y0 + radius * s, z0), tuple(n), (u, 0.0)))
        ring_hi.append(p.vert((x0 + rt * c, y0 + rt * s, top_z), tuple(n), (u, 1.0)))
    for i in range(segments):
        # At a point the quad's two corners there coincide: one triangle, so the welded surface has no degenerate faces
        if rt == 0:
            p.tris.append((ring_lo[i], ring_lo[i + 1], ring_hi[i]))
        elif radius == 0:
            p.tris.append((ring_lo[i], ring_hi[i + 1], ring_hi[i]))
        else:
            p.quad(ring_lo[i], ring_lo[i + 1], ring_hi[i + 1], ring_hi[i])
    for z, r, nz in ((z0, radius, -1.0), (top_z, rt, 1.0)):
        if r == 0:
            continue
        center = p.vert((x0, y0, z), (0.0, 0.0, nz), (0.5, 0.5))
        rim = []
        for i in range(segments):
            a = 2 * math.pi * i / segments
            c, s = math.cos(a), math.sin(a)
            rim.append(p.vert((x0 + r * c, y0 + r * s, z), (0.0, 0.0, nz), (0.5 + 0.5 * c, 0.5 + 0.5 * s)))
        for i in range(segments):
            a, b = rim[i], rim[(i + 1) % segments]
            p.tris.append((center, a, b) if nz > 0 else (center, b, a))
    return p


def sphere(name, material, center, radius, segments=16, rings=8):
    p = Part(name, material)
    cx, cy, cz = center
    top = p.vert((cx, cy, cz + radius), (0.0, 0.0, 1.0), (0.5, 0.0))
    bottom = p.vert((cx, cy, cz - radius), (0.0, 0.0, -1.0), (0.5, 1.0))
    grid = []
    for r in range(1, rings):
        theta = math.pi * r / rings
        row = []
        for i in range(segments + 1):
            phi = 2 * math.pi * i / segments
            n = (math.sin(theta) * math.cos(phi), math.sin(theta) * math.sin(phi), math.cos(theta))
            row.append(p.vert((cx + radius * n[0], cy + radius * n[1], cz + radius * n[2]), n, (i / segments, r / rings)))
        grid.append(row)
    for i in range(segments):
        p.tris.append((top, grid[0][i], grid[0][i + 1]))
        p.tris.append((bottom, grid[-1][i + 1], grid[-1][i]))
    for r in range(rings - 2):
        for i in range(segments):
            p.quad(grid[r][i], grid[r + 1][i], grid[r + 1][i + 1], grid[r][i + 1])
    return p


def along_x(part):
    turn = lambda p: (p[2], p[1], -p[0])
    part.v = [turn(p) for p in part.v]
    part.n = [turn(n) for n in part.n]
    return part


def scaled(parts, factor):
    for part in parts:
        part.v = [tuple(c * factor for c in p) for p in part.v]
    return parts


def mapped(parts, point, normal):
    for part in parts:
        part.v = [point(p) for p in part.v]
        part.n = [normal(n) for n in part.n]
    return parts


def renamed(parts, name):
    for part in parts:
        part.name = name
    return parts


def write_obj(path, parts, header):
    lines = [f"# {h}" for h in header]
    base = 1
    for part in parts:
        lines.append(f"o {part.name}")
        lines.append(f"usemtl {part.material}")
        for x, y, z in part.v:
            lines.append(f"v {y:.3f} {z:.3f} {x:.3f}")
        for x, y, z in part.n:
            lines.append(f"vn {y:.4f} {z:.4f} {x:.4f}")
        for u, v in part.uv:
            lines.append(f"vt {u:.4f} {v:.4f}")
        for tri in part.tris:
            lines.append("f " + " ".join(f"{base + i}/{base + i}/{base + i}" for i in tri))
        base += len(part.v)
    # CRLF: .gitattributes checks game/** out with CRLF, and regenerated files must match the checkout byte for byte.
    with open(path, "w", newline="\r\n") as f:
        f.write("\n".join(lines) + "\n")
