# Effect textures drawn from their names: particle sprites and flipbooks, shapes, beams and the water surface's images.
# Every drawing is float RGBA, 0 to 1, x right and y down in -1 to 1, with straight alpha as sprite_ps.shader blends it
# (colour kept under transparent pixels, so no dark fringe). Each is seeded by its own name.
import math, zlib
import numpy as np
from PIL import Image
from . import exr

WHITE = (1.0, 1.0, 1.0)
TAU = 2 * math.pi


def seeded(name):
    return np.random.default_rng(zlib.crc32(name.encode()))


def grid(size, height=None):
    x = (np.arange(size) + 0.5) / size * 2 - 1
    y = (np.arange(height or size) + 0.5) / (height or size) * 2 - 1
    return np.meshgrid(x, y)


def smooth(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


def step(lo, hi, v):
    return smooth((v - lo) / (hi - lo))


def paint(color, alpha):
    out = np.empty(np.shape(alpha) + (4,))
    out[..., :3] = color
    out[..., 3] = np.clip(alpha, 0, 1)
    return out


def tint(color, mix):
    # From color to white as mix goes 0 to 1
    return np.asarray(color) + (1 - np.asarray(color)) * np.clip(mix, 0, 1)[..., None]


def over(dst, src, left=0, top=0, wrap=False):
    h, w = src.shape[:2]
    rows, cols = np.arange(top, top + h), np.arange(left, left + w)
    if wrap:
        rows, cols = rows % dst.shape[0], cols % dst.shape[1]
    else:
        keep_r, keep_c = (rows >= 0) & (rows < dst.shape[0]), (cols >= 0) & (cols < dst.shape[1])
        src, rows, cols = src[keep_r][:, keep_c], rows[keep_r], cols[keep_c]
    at = np.ix_(rows, cols)
    under = dst[at]
    a = src[..., 3:4]
    alpha = a + under[..., 3:4] * (1 - a)
    rgb = np.where(alpha > 0, (src[..., :3] * a + under[..., :3] * under[..., 3:4] * (1 - a)) / np.maximum(alpha, 1e-6), src[..., :3])
    dst[at] = np.concatenate([rgb, alpha], -1)
    return dst


def lookup(lattice, u, v):
    rows, cols = lattice.shape
    i, j = np.floor(v).astype(int), np.floor(u).astype(int)
    fy, fx = smooth(v - i), smooth(u - j)
    i0, i1, j0, j1 = i % rows, (i + 1) % rows, j % cols, (j + 1) % cols
    return (lattice[i0, j0] * (1 - fx) + lattice[i0, j1] * fx) * (1 - fy) + (lattice[i1, j0] * (1 - fx) + lattice[i1, j1] * fx) * fy


class Field:
    """Value noise over u, v in 0 to 1 that tiles, and changes over time 0 to 1 (finer octaves faster), looping if asked."""

    def __init__(self, rng, cells, octaves=4, keys=1, loop=True):
        self.loop = loop
        self.lattices = [rng.random((keys * (k + 1) + (0 if loop or keys == 1 else 1), cells << k, cells << k)) for k in range(octaves)]

    def at(self, u, v, time=0.0):
        total = 0.0
        for k, keys in enumerate(self.lattices):
            count = len(keys)
            pos = time * count if self.loop else time * (count - 1)
            i = min(int(pos), count - 1)
            f = float(smooth(pos - i))
            lattice = keys[i] * (1 - f) + keys[(i + 1) % count if self.loop else min(i + 1, count - 1)] * f
            cells = lattice.shape[0]
            total = total + lookup(lattice, u * cells, v * cells) * 0.5 ** k
        n = total / (2 - 0.5 ** (len(self.lattices) - 1))
        return np.clip((n - 0.5) * 2.2 + 0.5, 0, 1)


def unit(size, height=None):
    x, y = grid(size, height)
    return (x + 1) / 2, (y + 1) / 2


def polygon(x, y, points):
    # Signed distance to a closed polygon, negative inside
    p = np.asarray(points, float)
    d2 = np.full(x.shape, np.inf)
    inside = np.zeros(x.shape, bool)
    for (ax, ay), (bx, by) in zip(p, np.roll(p, -1, 0)):
        ex, ey, wx, wy = bx - ax, by - ay, x - ax, y - ay
        h = np.clip((wx * ex + wy * ey) / (ex * ex + ey * ey + 1e-30), 0, 1)
        d2 = np.minimum(d2, (wx - ex * h) ** 2 + (wy - ey * h) ** 2)
        if ay != by:
            inside ^= ((ay > y) != (by > y)) & (x < ex * (y - ay) / ey + ax)
    return np.where(inside, -1.0, 1.0) * np.sqrt(d2)


def cover(distance, size):
    # A signed distance in the grid's units as antialiased coverage
    return np.clip(0.5 - distance * size / 2, 0, 1)


def stroke(distance, width, size):
    return cover(np.abs(distance) - width / 2, size)


def polar(radius_at, count=128):
    a = np.arange(count) / count * TAU
    r = radius_at(a)
    return np.stack([r * np.cos(a), r * np.sin(a)], 1)


def star(points, inner, outer=0.92, turn=-math.pi / 2):
    a = turn + np.arange(points * 2) * math.pi / points
    r = np.where(np.arange(points * 2) % 2 == 0, outer, inner)
    return np.stack([r * np.cos(a), r * np.sin(a)], 1)


def blob(rng, base=0.55, wobble=0.1, lobes=range(2, 8)):
    terms = [(k, rng.uniform(0.3, 1) * wobble, rng.uniform(0, TAU)) for k in lobes]
    return polar(lambda a: base + sum(w * np.cos(k * a + p) for k, w, p in terms))


def normal_map(height, strength, wrap=True):
    if wrap:
        dx, dy = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) / 2, (np.roll(height, -1, 0) - np.roll(height, 1, 0)) / 2
    else:
        dy, dx = np.gradient(height)
    n = np.stack([-dx * strength, -dy * strength, np.ones_like(height)], -1)
    return n / np.linalg.norm(n, axis=-1, keepdims=True) * 0.5 + 0.5


def worley(size, cells, rng, points=None):
    # Distances to the nearest and second nearest of one point a cell, tiling
    points = rng.random((cells, cells, 2)) if points is None else points
    u, v = unit(size)
    px, py = u * cells, v * cells
    ci, cj = np.floor(py).astype(int), np.floor(px).astype(int)
    f1, f2 = np.full(px.shape, 9.0), np.full(px.shape, 9.0)
    for di in (-1, 0, 1):
        for dj in (-1, 0, 1):
            p = points[(ci + di) % cells, (cj + dj) % cells]
            d = np.hypot(cj + dj + p[..., 0] - px, ci + di + p[..., 1] - py)
            f1, f2 = np.minimum(f1, d), np.maximum(f1, np.minimum(f2, d))
    return f1, f2


# ---- sprites ----

def glow(size, power=2.0, core=0.0, color=WHITE, reach=1.0):
    x, y = grid(size)
    r = np.hypot(x, y) / reach
    a = np.clip(1 - r, 0, 1) ** power + core * np.clip(1 - r / 0.3, 0, 1) ** 2
    return paint(color, a)


def flare(name, size, rays, length=0.95, width=0.035, power=3.0, color=WHITE):
    rng = seeded(name)
    x, y = grid(size)
    a = np.clip(1 - np.hypot(x, y), 0, 1) ** power
    turn = rng.uniform(0, math.pi)
    for k in range(rays):
        angle = turn + k * math.pi / rays + rng.uniform(-0.08, 0.08)
        along, across = x * math.cos(angle) + y * math.sin(angle), -x * math.sin(angle) + y * math.cos(angle)
        reach = length * rng.uniform(0.6, 1)
        a = a + np.exp(-(across / width) ** 2) * np.clip(1 - np.abs(along) / reach, 0, 1) ** 2 * rng.uniform(0.6, 1)
    return paint(tint(color, a - 0.6), a)


def ring(name, size, radius=0.7, width=0.12, breakup=0.0, streaks=0, twist=0.0, inner=None, color=WHITE):
    rng = seeded(name)
    x, y = grid(size)
    r, angle = np.hypot(x, y), np.arctan2(y, x)
    a = np.exp(-((r - radius) / np.where(r < radius, inner or width, width)) ** 2)
    if breakup:
        a = a * (1 - breakup + breakup * Field(rng, 8, 3).at((angle + twist * r * TAU) / TAU, r * 0.7))
    if streaks:
        a = a * (0.55 + 0.45 * np.cos(streaks * (angle + twist * r * TAU) + rng.uniform(0, TAU)))
    return paint(color, a * np.clip((1 - r) / 0.06, 0, 1))


def swirl(name, size, arms, twist):
    rng = seeded(name)
    x, y = grid(size)
    r, angle = np.hypot(x, y), np.arctan2(y, x)
    spiral = 0.5 + 0.5 * np.cos(arms * angle + twist * np.log(r + 0.05) + rng.uniform(0, TAU))
    return paint(WHITE, np.clip(1 - r, 0, 1) ** 1.3 * spiral ** 2 * (0.6 + 0.4 * Field(rng, 6, 3).at(x * 0.5 + 0.5, y * 0.5 + 0.5)))


def cone(size, spread, falloff):
    x, y = grid(size)
    down = (y + 1) / 2
    return paint(WHITE, np.clip(1 - np.abs(x) / (spread * down + 0.04), 0, 1) ** 1.5 * (1 - down) ** falloff * np.clip(down / 0.03, 0, 1))


def chunk(name, size, color, stretch=1.0, opacity=1.0, soft=1.0, reach=(0.45, 0.85)):
    # A faceted fragment: the overlap of a few half planes, each face lit by where it points
    rng = seeded(name)
    x, y = grid(size)
    turn = rng.uniform(0, math.pi)
    x, y = x * math.cos(turn) + y * math.sin(turn), (-x * math.sin(turn) + y * math.cos(turn)) * stretch
    count = int(rng.integers(5, 9))
    angles = (np.arange(count) + rng.uniform(-0.35, 0.35, count)) * TAU / count
    faces = np.stack([x * math.cos(a) + y * math.sin(a) - d for a, d in zip(angles, rng.uniform(*reach, count))])
    edge, face = faces.max(0), faces.argmax(0)
    light = 0.8 + 0.22 * np.cos(angles - 2.2)[face] + 0.12 * np.clip(-edge / 0.3, 0, 1) + 0.25 * (Field(rng, 8, 2).at(x * 0.5 + 0.5, y * 0.5 + 0.5) - 0.5)
    return paint(np.clip(np.asarray(color) * light[..., None], 0, 1), opacity * np.clip(0.5 - edge * size / 2 / stretch / soft, 0, 1))


def scatter(name, size, count, piece, scale=(0.08, 0.22), wrap=False, margin=0.15):
    rng = seeded(name)
    out = np.zeros((size, size, 4))
    for k in range(count):
        s = max(4, int(size * rng.uniform(*scale)))
        sprite = piece(f"{name} {k}", s)
        lo, hi = (0, size) if wrap else (int(size * margin), int(size * (1 - margin)) - s)
        over(out, sprite, int(rng.integers(lo, max(lo + 1, hi))), int(rng.integers(lo, max(lo + 1, hi))), wrap)
    return out


def leaf(name, size, dead=False):
    rng = seeded(name)
    x, y = grid(size)
    turn = rng.uniform(0, TAU)
    x, y = x * math.cos(turn) + y * math.sin(turn), -x * math.sin(turn) + y * math.cos(turn)
    length, fat = 0.88, rng.uniform(0.3, 0.48)
    along = np.clip(x / length, -1, 1)
    half = fat * (1 - along ** 2) * (1 + rng.uniform(-0.4, 0.4) * along) * (1 + (0.12 * np.sin(rng.integers(9, 16) * x) if dead else 0))
    edge = np.abs(y) - half
    hue = rng.uniform(-1, 1)
    base = np.array((0.45 + 0.1 * hue, 0.3 + 0.05 * hue, 0.12)) if dead else np.array((0.2 + 0.08 * hue, 0.5 + 0.1 * hue, 0.12))
    veins = np.exp(-(y / 0.035) ** 2) + 0.4 * np.exp(-(((x * 6 + np.abs(y) * 4) % 1 - 0.5) / 0.12) ** 2)
    shade = 0.85 + 0.2 * (Field(rng, 6, 2).at(x * 0.5 + 0.5, y * 0.5 + 0.5) - 0.5) - 0.22 * np.clip(veins, 0, 1)
    return paint(np.clip(base * shade[..., None], 0, 1), cover(edge, size) * (np.abs(x) < length))


def moth(size, spread):
    x, y = grid(size)
    wings = np.minimum(np.hypot((np.abs(x) - 0.42 * spread) / (0.42 * spread), (y + 0.12) / 0.5), np.hypot((np.abs(x) - 0.3 * spread) / (0.3 * spread), (y - 0.38) / 0.3)) - 1
    body = np.hypot(x / 0.08, y / 0.5) - 1
    pattern = 0.75 + 0.25 * np.cos(np.hypot(np.abs(x) - 0.4 * spread, y) * 18)
    rgb = np.where((body < 0)[..., None], (0.25, 0.2, 0.16), np.array((0.78, 0.7, 0.58)) * pattern[..., None])
    return paint(rgb, np.maximum(cover(wings * 0.3, size), cover(body * 0.08, size)))


def shell(size, turn, long, body):
    # A spent casing seen from the side: brass base and rim, the body in its own colour
    x, y = grid(size)
    x, y = x * math.cos(turn) + y * math.sin(turn), -x * math.sin(turn) + y * math.cos(turn)
    half = 0.2 * (1 - 0.25 * np.clip((x - long * 0.5) / (long * 0.5), 0, 1) * (long > 0.7))
    edge = np.maximum(np.abs(x) - long, np.abs(y) - np.where(x < -long + 0.1, 0.26, half))
    rgb = np.where((x < -long * 0.45)[..., None], (0.78, 0.6, 0.25), body) * (0.65 + 0.5 * np.exp(-((y + 0.07) / 0.09) ** 2))[..., None]
    return paint(np.clip(rgb, 0, 1), cover(edge, size))


def muzzle_flash(name, size):
    rng = seeded(name)
    x, y = grid(size)
    r, angle = np.hypot(x, y), np.arctan2(y, x)
    spikes = sum(rng.uniform(0.15, 0.5) * np.exp(-(((angle - a + math.pi) % TAU - math.pi) / rng.uniform(0.08, 0.2)) ** 2) for a in rng.uniform(0, TAU, int(rng.integers(5, 9))))
    heat = np.clip(1 - r / (0.3 + spikes + 0.1 * Field(rng, 6, 2).at(angle / TAU, r)), 0, 1)
    return paint(np.stack([np.ones_like(heat), 0.55 + 0.45 * step(0.2, 0.8, heat), 0.15 + 0.85 * step(0.5, 1, heat)], -1), step(0, 0.5, heat))


def streak(size, width=0.07, color=WHITE, vertical=False, taper=0.6):
    x, y = grid(size)
    if vertical:
        x, y = -y, x
    along = (x + 1) / 2
    a = np.exp(-(y / (width * (1 - taper * (1 - along)))) ** 2) * np.clip(1 - np.abs(x), 0, 1) ** 0.7 * along ** 0.5
    return paint(tint(color, a - 0.5), a)


def teardrop(name, size, pinch, color=(0.82, 0.9, 1.0), opacity=0.85):
    rng = seeded(name)
    x, y = grid(size)
    t = np.arange(96) / 96 * TAU
    outline = np.stack([0.62 * np.sin(t) * np.sin(t / 2) ** pinch, -0.85 * np.cos(t)], 1)
    turn = rng.uniform(-0.5, 0.5)
    d = polygon(x * math.cos(turn) + y * math.sin(turn), -x * math.sin(turn) + y * math.cos(turn), outline)
    shine = np.exp(-(np.hypot(x + 0.15, y - 0.25) / 0.14) ** 2)
    return paint(tint(np.asarray(color) * (0.8 + 0.2 * np.clip(-d / 0.3, 0, 1))[..., None], shine), opacity * cover(d, size))


def splat(name, size, color=WHITE, drops=9, grow=1.0):
    rng = seeded(name)
    x, y = grid(size)
    d = polygon(x, y, blob(rng, 0.45 * grow, 0.07 * grow, range(2, 11)))
    for a, far, r in zip(rng.uniform(0, TAU, drops), rng.uniform(0.55, 0.9, drops), rng.uniform(0.03, 0.08, drops)):
        d = np.minimum(d, np.hypot(x - far * grow * math.cos(a), y - far * grow * math.sin(a)) - r * grow)
    return paint(np.asarray(color) * (0.8 + 0.2 * np.clip(-d / 0.25, 0, 1))[..., None], cover(d, size))


def sphere(size, kind):
    x, y = grid(size)
    r = np.hypot(x, y) / 0.92
    z = np.sqrt(np.clip(1 - r * r, 0, 1))
    lit = np.clip(-0.4 * x / 0.92 - 0.5 * y / 0.92 + 0.76 * z, 0, 1)
    if kind == 1:
        return paint(np.repeat((0.25 + 0.75 * lit)[..., None], 3, -1), cover((r - 1) * 0.92, size))
    if kind == 2:
        shade = 0.2 + 0.6 * lit + 0.9 * lit ** 24 + 0.25 * (1 - z) ** 3
        return paint(np.repeat(np.clip(shade, 0, 1)[..., None], 3, -1), cover((r - 1) * 0.92, size))
    return paint(WHITE, z ** 1.5)


def noise_sphere(name, size):
    rng = seeded(name)
    x, y = grid(size)
    z = np.sqrt(np.clip(1 - x * x - y * y, 0, 1))
    n = Field(rng, 5, 4).at(x * 0.5 + 0.5, y * 0.5 + 0.5)
    return paint(np.repeat((z * (0.45 + 0.55 * n))[..., None], 3, -1), step(0, 0.35, z))


def modulate(name, size):
    # Around mid grey: a modulating blend leaves what is behind it unchanged there
    rng = seeded(name)
    x, y = grid(size)
    fade = np.clip(1 - np.hypot(x, y), 0, 1) ** 0.8
    n = Field(rng, 5, 4).at(x * 0.5 + 0.5, y * 0.5 + 0.5)
    return paint(np.repeat((0.5 + (n - 0.5) * 0.7 * fade)[..., None], 3, -1), fade)


def half_circle(size, soft):
    x, y = grid(size)
    r = np.hypot(x, y)
    a = np.clip(1 - r, 0, 1) ** 1.5 if soft else cover(r - 0.9, size)
    return paint(WHITE, a * cover(y, size))


def bars(size, count=3):
    x, y = grid(size)
    d = np.minimum.reduce([np.maximum(np.abs(x) - 0.7, np.abs(y - (k - (count - 1) / 2) * 0.5) - 0.09) for k in range(count)])
    return paint(WHITE, cover(d, size))


def square(size, kind):
    x, y = grid(size)
    edge = np.maximum(np.abs(x), np.abs(y))
    if kind == "gradient":
        return paint(WHITE, np.clip(1 - edge, 0, 1))
    return paint(WHITE, cover(edge - 0.9, size) * (0.25 + 0.75 * (np.abs((y * 4 + 0.5) % 1 - 0.5) < 0.12)))


def error_sprite(size):
    u, v = unit(size)
    on = ((u * 4).astype(int) + (v * 4).astype(int)) % 2 == 0
    return paint(np.where(on[..., None], (1.0, 0.0, 1.0), (0.0, 0.0, 0.0)), np.ones((size, size)))


def ripple_normal(size, waves, kind="ripple"):
    x, y = grid(size)
    r = np.hypot(x, y)
    if kind == "ring":
        height, fade = 0.08 * np.exp(-((r - 0.6) / 0.15) ** 2), np.exp(-((r - 0.6) / 0.22) ** 2)
    else:
        fade = np.clip(1 - r, 0, 1)
        height = 0.02 * np.cos(waves * math.pi * r) * fade
    out = np.empty((size, size, 4))
    out[..., :3] = normal_map(height, size, wrap=False)
    out[..., 3] = fade
    return out


# ---- flipbooks ----

def sheet(frame, size, columns, rows, frames):
    out = np.zeros((rows * size, columns * size, 4))
    out[..., :3] = 1
    count = min(frames, columns * rows)
    for i in range(count):
        out[(i // columns) * size:(i // columns + 1) * size, (i % columns) * size:(i % columns + 1) * size] = frame(i, count)
    return out


def fire_color(heat):
    return np.stack([step(0, 0.35, heat), 0.95 * step(0.2, 0.75, heat), 0.9 * step(0.6, 1, heat)], -1)


def smoke(name, size, columns, rows, frames, kind="loop", wispy=False, curl=0.0):
    rng = seeded(name)
    loop = kind == "loop"
    field, warp = Field(rng, 3, 5, 2, loop), Field(rng, 2, 2, 1, loop)
    x, y = grid(size)
    u, v = unit(size)
    def frame(i, count):
        t = i / count if loop else i / max(count - 1, 1)
        reach = 0.92 if loop else 0.4 + 0.52 * math.sqrt(t)
        shape = np.clip(1 - (np.hypot(x, y) / reach) ** 2, 0, 1)
        bend = curl * (warp.at(u, v, t) - 0.5)
        n = field.at(u + bend, v + bend + (t if loop else 0.3 * t), t)
        if wispy:
            n = (1 - 2 * np.abs(n - 0.5)) ** 2
        density = step(0.3, 0.7, shape * (0.35 + n)) if wispy else step(0.3, 0.75, shape * (0.55 + 0.7 * n))
        fade = 1 if loop else 1 - step(0.6, 1, t)
        return paint(np.repeat((0.72 + 0.28 * n)[..., None], 3, -1), 0.9 * density * fade)
    return sheet(frame, size, columns, rows, frames)


def flames(name, size, columns, rows, frames, above=False):
    rng = seeded(name)
    field = Field(rng, 3, 4, 2, True)
    x, y = grid(size)
    u, v = unit(size)
    def frame(i, count):
        t = i / count
        if above:
            away = np.hypot(x, y)
            shape, foot = np.clip(1 - away * away, 0, 1), 1.0
            n = field.at(u, v, t)
        else:
            away = (1 - y) / 2
            shape = (1 - away) ** 0.8 * np.clip(1 - (np.abs(x) / (0.6 * (1 - 0.6 * away))) ** 2, 0, 1)
            foot = step(0, 0.1, away)
            n = field.at(u, v + 2 * t, t)  # two whole turns of the lattice a loop: the flame climbs and still loops
        heat = np.clip(shape * 1.25 - (1 - n) * (0.25 + 1.1 * away), 0, 1)
        return paint(fire_color(heat), step(0.02, 0.3, heat) * foot)
    return sheet(frame, size, columns, rows, frames)


def fireball(name, size, columns, rows, frames):
    rng = seeded(name)
    field = Field(rng, 3, 5, 2, False)
    x, y = grid(size)
    u, v = unit(size)
    r = np.hypot(x, y)
    def frame(i, count):
        t = i / (count - 1)
        shape = np.clip(1 - (r / (0.45 + 0.47 * math.sqrt(t))) ** 2, 0, 1)
        n = field.at(u, v + 0.2 * t, t)
        heat = (1 - t) ** 1.3 * step(0.1, 0.7, shape * (0.3 + 1.1 * n))
        hot = np.clip(heat * 1.5, 0, 1)[..., None]
        soot = np.repeat((0.12 + 0.2 * n)[..., None], 3, -1)
        return paint(soot * (1 - hot) + fire_color(heat) * hot, step(0.25, 0.6, shape * (0.5 + n)) * (1 - step(0.75, 1, t)))
    return sheet(frame, size, columns, rows, frames)


def crown(name, size, columns, rows, frames):
    # A splash seen from above: a ring of water running outward and breaking up
    rng = seeded(name)
    field = Field(rng, 8, 3, 2, False)
    x, y = grid(size)
    r, angle = np.hypot(x, y), np.arctan2(y, x) / TAU
    def frame(i, count):
        t = i / (count - 1)
        at, width = 0.12 + 0.75 * t ** 0.7, 0.05 + 0.1 * (1 - t)
        a = np.exp(-((r - at) / width) ** 2) * (0.35 + 0.65 * field.at(angle, r * 0.5, t)) + 0.5 * np.exp(-(r / (0.1 + 0.2 * t)) ** 2) * (1 - t)
        return paint(WHITE, a * (1 - t) ** 1.2 * np.clip((1 - r) / 0.06, 0, 1))
    return sheet(frame, size, columns, rows, frames)


def spout(name, size, columns, rows, frames, runs=1, jets=1):
    # A splash seen from the side: jets thrown up from the bottom edge, and drops flung out on arcs. Each run is its own splash
    x, y = grid(size)
    per = min(frames, columns * rows) // runs
    def frame(i, count):
        rng = seeded(f"{name} {i // per}")
        t = (i % per) / (per - 1)
        rise = math.sin(math.pi * t ** 0.6)
        d = np.full(x.shape, np.inf)
        for j in range(jets):
            lean = 0.0 if jets == 1 else (j / (jets - 1) * 2 - 1) * 0.75 + rng.uniform(-0.1, 0.1)
            height = (1.6 if jets == 1 else rng.uniform(0.6, 1.2)) * rise + 1e-3
            bx, ex, ey = lean * 0.25, lean * height * 0.9, -height
            along = np.clip(((x - bx) * ex + (y - 0.95) * ey) / (ex * ex + ey * ey), 0, 1)
            sway = 0.04 * np.sin(along * rng.uniform(6, 10) + rng.uniform(0, TAU))
            d = np.minimum(d, np.hypot(x - bx - ex * along - sway, y - 0.95 - ey * along) - (0.14 if jets == 1 else 0.07) * (1 - 0.8 * along) * (1 - 0.5 * t))
        for vx, vy, drop in zip(rng.uniform(-1.3, 1.3, 14) * (1 if jets == 1 else 1.5), rng.uniform(1.6, 3.4, 14), rng.uniform(0.02, 0.06, 14)):
            d = np.minimum(d, np.hypot(x - vx * t * 0.7, y - (0.95 - (vy * t - 3.2 * t * t) * 0.62)) - drop * (1 - 0.5 * t))
        return paint(WHITE, 0.9 * np.clip(0.5 - d * size / 4, 0, 1) * (1 - step(0.75, 1, t)) * (y < 0.97))
    return sheet(frame, size, columns, rows, frames)


def spout_normals(colour):
    out = colour.copy()
    out[..., :3] = normal_map(colour[..., 3], 1.5, wrap=False)
    return out


def spatter(name, size, columns, rows, frames, color):
    def frame(i, count):
        return splat(name, size, color, drops=12, grow=0.35 + 0.65 * math.sqrt((i + 1) / count))
    return sheet(frame, size, columns, rows, frames)


# ---- shapes ----

def shape(size, distance, outline=0.0):
    x, y = grid(size)
    d = distance(x, y)
    return paint(WHITE, stroke(d, outline, size) if outline else cover(d, size))


def heart():
    t = np.arange(128) / 128 * TAU
    return np.stack([16 * np.sin(t) ** 3, -(13 * np.cos(t) - 5 * np.cos(2 * t) - 2 * np.cos(3 * t) - np.cos(4 * t)) - 2.5], 1) / 18.5


ARROW = [(0, -0.9), (0.62, -0.1), (0.22, -0.1), (0.22, 0.9), (-0.22, 0.9), (-0.22, -0.1), (-0.62, -0.1)]
CHEVRON = [(0, -0.3), (0.75, 0.3), (0.52, 0.55), (0, 0.15), (-0.52, 0.55), (-0.75, 0.3)]
THIN_ARROW = [(0, -0.92), (0.4, -0.3), (0.07, -0.3), (0.07, 0.92), (-0.07, 0.92), (-0.07, -0.3), (-0.4, -0.3)]
TRIANGLE = [(0, -0.88), (0.86, 0.72), (-0.86, 0.72)]


def box(x, y, half_w, half_h, round_=0.0):
    qx, qy = np.abs(x) - half_w + round_, np.abs(y) - half_h + round_
    return np.hypot(np.maximum(qx, 0), np.maximum(qy, 0)) + np.minimum(np.maximum(qx, qy), 0) - round_


def dollar(x, y, scale):
    a = np.radians(np.concatenate([np.linspace(-20, -270, 24), np.linspace(-90, 160, 24)]))
    centre = np.where(np.arange(48) < 24, -0.32, 0.32)
    curve = np.stack([0.32 * np.cos(a), centre + 0.32 * np.sin(a)], 1) * scale
    d = np.full(x.shape, np.inf)
    for (ax, ay), (bx, by) in list(zip(curve, curve[1:])) + [((0, -0.86 * scale), (0, 0.86 * scale))]:
        ex, ey, wx, wy = bx - ax, by - ay, x - ax, y - ay
        h = np.clip((wx * ex + wy * ey) / (ex * ex + ey * ey), 0, 1)
        d = np.minimum(d, np.hypot(wx - ex * h, wy - ey * h))
    return d - 0.075 * scale


def dashes(x, y):
    return np.minimum.reduce([box(x - c, y, 0.13, 0.07) for c in (-0.76, -0.38, 0, 0.38, 0.76)])


def rays_shape(size, count, width):
    x, y = grid(size)
    a = np.clip(1 - np.hypot(x, y) / 0.35, 0, 1) ** 2
    for k in range(count):
        angle = k * math.pi / count
        along, across = x * math.cos(angle) + y * math.sin(angle), -x * math.sin(angle) + y * math.cos(angle)
        a = np.maximum(a, np.exp(-(across / width) ** 2) * np.clip(1 - np.abs(along) / 0.95, 0, 1) ** 1.5)
    return paint(WHITE, a)


def shapes():
    S = 256
    circle = lambda r: (lambda x, y: np.hypot(x, y) - r)
    both = lambda a, b: (lambda x, y: np.minimum(a(x, y), b(x, y)))
    ring_ = lambda r, w: (lambda x, y: np.abs(np.hypot(x, y) - r) - w / 2)
    poly = lambda pts: (lambda x, y: polygon(x, y, pts))
    coin = both(both(ring_(0.84, 0.1), ring_(0.66, 0.03)), lambda x, y: dollar(x, y, 0.55))
    note = both(both(lambda x, y: np.abs(box(x, y, 0.9, 0.5, 0.06)) - 0.035, ring_(0.3, 0.05)), lambda x, y: dollar(x, y, 0.2))
    return {
        "circle1": lambda: shape(S, circle(0.9)),
        "ring1": lambda: shape(S, ring_(0.84, 0.08)),
        "ring2": lambda: shape(S, ring_(0.72, 0.3)),
        "ring-dot1": lambda: shape(S, both(ring_(0.84, 0.08), circle(0.16))),
        "ring-dot2": lambda: shape(S, both(ring_(0.76, 0.22), circle(0.32))),
        "square1": lambda: shape(S, lambda x, y: box(x, y, 0.86, 0.86)),
        "square2": lambda: shape(S, lambda x, y: box(x, y, 0.8, 0.8), 0.14),
        "square3": lambda: shape(S, lambda x, y: box(x, y, 0.86, 0.86, 0.28)),
        "triangle1": lambda: shape(S, poly(TRIANGLE)),
        "triangle2": lambda: shape(S, poly(TRIANGLE), 0.13),
        "star1": lambda: shape(S, poly(star(5, 0.38))),
        "star2": lambda: shape(S, poly(star(5, 0.38, 0.86)), 0.1),
        "star3": lambda: shape(S, poly(star(6, 0.5))),
        "sharp1": lambda: shape(S, poly(star(4, 0.18))),
        "sharp2": lambda: shape(S, poly(np.stack([r * np.array((math.cos(a), math.sin(a))) for a, r in zip(np.arange(16) * TAU / 16, [0.94, 0.18, 0.5, 0.18] * 4)]))),
        "spark1": lambda: rays_shape(S, 2, 0.035),
        "spark2": lambda: rays_shape(S, 3, 0.03),
        "spark3": lambda: rays_shape(S, 4, 0.022),
        "sphere1": lambda: sphere(S, 1),
        "sphere2": lambda: sphere(S, 2),
        "sphere3": lambda: sphere(S, 3),
        "splotch1": lambda: shape(S, poly(blob(seeded("splotch1"), 0.62, 0.11))),
        "splotch2": lambda: splat("splotch2", S),
        "heart1": lambda: shape(S, poly(heart())),
        "heart2": lambda: shape(S, poly(heart() * 0.93), 0.12),
        "line1": lambda: shape(S, lambda x, y: box(x, y, 0.94, 0.04)),
        "line2": lambda: shape(S, lambda x, y: box(x, y, 0.94, 0.14)),
        "line3": lambda: shape(S, poly([(-0.95, 0), (0, -0.09), (0.95, 0), (0, 0.09)])),
        "line4": lambda: shape(S, dashes),
        "line5": lambda: shape(S, lambda x, y: np.minimum.reduce([np.hypot(x - c, y) - 0.07 for c in np.linspace(-0.84, 0.84, 7)])),
        "arrow1": lambda: shape(S, poly(ARROW)),
        "arrow2": lambda: shape(S, poly(CHEVRON)),
        "arrow3": lambda: shape(S, both(poly(np.array(CHEVRON) - (0, 0.3)), poly(np.array(CHEVRON) + (0, 0.3)))),
        "arrow5": lambda: shape(S, poly(np.array(ARROW) * 0.94), 0.1),
        "arrow6": lambda: shape(S, poly(THIN_ARROW)),
        "bean1": lambda: shape(S, poly(np.stack([0.82 * np.cos(np.arange(96) / 96 * TAU), 0.42 * np.sin(np.arange(96) / 96 * TAU) + 0.4 * (0.82 * np.cos(np.arange(96) / 96 * TAU)) ** 2 - 0.16], 1))),
        "money1": lambda: shape(S, coin),
        "money2": lambda: shape(S, note),
        "money3": lambda: shape(S, lambda x, y: dollar(x, y, 1.0)),
    }


# ---- beams: u runs along the beam, v across it, and they tile along u ----

def beam(name, kind, size=128):
    rng = seeded(name)
    x, y = grid(size)
    u, v = unit(size)
    wave = lambda count, reach: sum(rng.uniform(0.3, 1) * np.sin(TAU * k * u + rng.uniform(0, TAU)) for k in range(1, count + 1)) * reach / count ** 0.5
    edge = np.clip(1 - np.abs(y), 0, 1)
    field = Field(rng, 4, 4)
    if kind == "soft":
        return paint(WHITE, edge ** 2)
    if kind == "core":
        return paint(WHITE, np.exp(-(y / 0.35) ** 2))
    if kind == "hard":
        return paint(WHITE, np.maximum(0.5 * np.exp(-(y / 0.5) ** 2), cover(np.abs(y) - 0.12, size)) * np.clip(edge / 0.1, 0, 1))
    if kind == "double":
        return paint(WHITE, np.exp(-((np.abs(y) - 0.4) / 0.15) ** 2))
    if kind == "hot":
        return paint(WHITE, np.clip(np.exp(-(y / 0.6) ** 2) ** 0.7 + np.exp(-(y / 0.15) ** 2), 0, 1) * np.clip(edge / 0.1, 0, 1))
    if kind == "flashlight":
        return paint(WHITE, np.exp(-(y / 0.7) ** 2) * (1 - u) ** 1.5 * np.clip(edge / 0.1, 0, 1))
    if kind == "plasma":
        off = y - wave(5, 0.45)
        core = np.exp(-(off / 0.07) ** 2)
        return paint(tint(rng.uniform(0.45, 1, 3), core), np.clip(core + 0.4 * np.exp(-(off / 0.3) ** 2), 0, 1) * np.clip(edge / 0.1, 0, 1))
    if kind == "smoke":
        return paint(WHITE, field.at(u, v * 2) ** 1.5 * edge ** 1.5)
    if kind == "noise":
        return paint(WHITE, Field(rng, 2, 5).at(u, v * 4) * edge)
    if kind == "blood":
        return paint((0.55, 0.02, 0.02), step(0.3, 0.6, edge * (0.5 + field.at(u, v * 2))))
    if kind == "liquid":
        n = field.at(u, v * 2)
        return paint(tint((0.7, 0.85, 1.0), n ** 3), edge * (0.5 + 0.5 * n))
    if kind == "crack":
        return paint((0.05, 0.05, 0.05), cover(np.abs(y - wave(9, 0.5)) - 0.03 - 0.05 * Field(rng, 16, 2).at(u, v), size))
    half = 0.55 + 0.12 * np.sin(TAU * 4 * u)  # the gut: a tube that bulges four times a tile
    round_ = np.sqrt(np.clip(1 - (y / half) ** 2, 0, 1))
    return paint(np.array((0.85, 0.45, 0.5)) * (0.45 + 0.55 * round_)[..., None], cover(np.abs(y) - half, size))


# ---- water ----

def caustics(name, size=256):
    rng = seeded(name)
    f1, f2 = worley(size, 6, rng)
    g1, g2 = worley(size, 11, rng)
    v = np.clip(1 - (f2 - f1) * 3.2, 0, 1) ** 3 + 0.5 * np.clip(1 - (g2 - g1) * 3.2, 0, 1) ** 3
    return np.repeat(np.clip(0.06 + 0.9 * v, 0, 1)[..., None], 3, -1)


def water_normals(name, size=256, strength=8.0):
    rng = seeded(name)
    u, v = unit(size)
    return normal_map(Field(rng, 5, 4).at(u, v), strength)


def foam(name, size=256):
    rng = seeded(name)
    u, v = unit(size)
    f1, _ = worley(size, 14, rng)
    return paint(WHITE, step(0.35, 0.7, Field(rng, 4, 4).at(u, v) * (0.55 + 0.6 * np.clip(1 - f1 * 1.6, 0, 1))))


def write(path, image):
    """Save a drawing in the format its path names: 8 bits a channel, or halves of those 8-bit steps in an EXR (which keeps it small)."""
    ext = path.lower().rsplit(".", 1)[1]
    pixels = np.rint(np.clip(image, 0, 1) * 255).astype(np.uint8)
    if ext == "exr":
        exr.write(path, pixels.astype(np.float32) / 255)
    elif ext == "jpg":
        Image.fromarray(pixels[..., :3], "RGB").save(path, quality=90)
    elif ext == "tga":
        Image.fromarray(pixels, "RGBA" if pixels.shape[2] == 4 else "RGB").save(path, compression="tga_rle")
    else:
        Image.fromarray(pixels, "RGBA" if pixels.shape[2] == 4 else "RGB").save(path, optimize=True)


IMPACT = {
    "asphalt": (0.2, 0.2, 0.22), "brick": (0.6, 0.28, 0.22), "cardboard": (0.66, 0.5, 0.33), "concrete": (0.58, 0.58, 0.56),
    "electronic": (0.16, 0.36, 0.2), "plaster": (0.88, 0.86, 0.82), "plastic": (0.78, 0.78, 0.8), "sheetrock": (0.92, 0.91, 0.88), "tile": (0.86, 0.88, 0.9),
}
# particle_shells_handgun, _shotgun and _rifle take three, three and two of these in turn: the casing tumbling
SHELLS = [(0.42, (0.78, 0.6, 0.25))] * 3 + [(0.62, (0.7, 0.12, 0.1))] * 3 + [(0.85, (0.78, 0.6, 0.25))] * 2
BEAMS = {
    "soft.png": "soft", "beam_generic_2.tga": "core", "beam_generic_2.png": "core", "beam_generic_3.png": "hard", "beam_generic_4.png": "double",
    "beam_hotwhite.tga": "hot", "beam_flashlight.tga": "flashlight", "beam_plasma_01.tga": "plasma", "beam_plasma_02.tga": "plasma",
    "beam_plasma_03.tga": "plasma", "beam_smoke_01.tga": "smoke", "beam_smoke_02.png": "smoke", "beam_noise.png": "noise",
    "beam_blood_01.tga": "blood", "beam_liquid_01.png": "liquid", "beam_crack_01.tga": "crack", "bendibeam.tga": "core", "intestine_beam.tga": "gut",
}
EMBER, BLOOD = (1.0, 0.55, 0.15), (0.5, 0.02, 0.02)
# The flipbooks, by the columns, rows and frames their .vtex gives: path, frame size, columns, rows, frames, drawing
SHEETS = {
    "textures/particles/flame/explosion/explosion_01_color.png": (128, 8, 8, 64, fireball),
    "textures/particles/flame/explosion/explosion_02_color.png": (128, 8, 8, 64, fireball),
    "textures/particles/flame/explosion/explosion_03_color.png": (128, 8, 8, 64, fireball),
    "textures/particles/flame/flame_01_above_color.png": (128, 8, 8, 64, lambda *a: flames(*a, above=True)),
    "textures/particles/flame/flame_01_side_color.png": (128, 8, 8, 64, flames),
    "textures/particles/fluid/blood_splatter_1.tga": (64, 7, 7, 24, lambda *a: spatter(*a, BLOOD)),
    "textures/particles/fluid/watersplash-1.tga": (64, 6, 6, 36, crown),
    "textures/particles/fluid/water_splashes_mask.png": (64, 8, 8, 64, crown),
    "textures/particles/fluid/watersplash_bullet.tga": (64, 5, 10, 50, lambda *a: spout(*a, runs=2)),
    "textures/particles/fluid/watersplash_side.tga": (64, 8, 7, 56, lambda *a: spout(*a, jets=6)),
    "textures/particles/smoke/smoke_burst_a.exr": (128, 8, 8, 64, lambda *a: smoke(*a, kind="burst")),
    "textures/particles/smoke/smoke_burst_b.exr": (128, 8, 8, 64, lambda *a: smoke(*a, kind="burst", curl=0.15)),
    "textures/particles/smoke/smoke_burst_c.exr": (128, 8, 8, 64, lambda *a: smoke(*a, kind="burst", wispy=True)),
    "textures/particles/smoke/smoke_burst_d.tga": (64, 6, 6, 36, lambda *a: smoke(*a, kind="burst")),
    "textures/particles/smoke/smoke_curls_a.tga": (64, 8, 8, 64, lambda *a: smoke(*a, curl=0.3)),
    "textures/particles/smoke/smoke_curls_b.tga": (64, 6, 6, 36, lambda *a: smoke(*a, curl=0.4)),
    "textures/particles/smoke/smoke_curls_c.tga": (64, 6, 6, 35, lambda *a: smoke(*a, curl=0.5)),
    "textures/particles/smoke/smoke_loop_a.exr": (128, 8, 4, 32, smoke),
    "textures/particles/smoke/smoke_loop_b.exr": (128, 8, 8, 64, smoke),
    "textures/particles/smoke/smoke_loop_c.exr": (128, 8, 8, 64, lambda *a: smoke(*a, curl=0.15)),
    "textures/particles/smoke/smoke_loop_d_color.png": (128, 8, 8, 64, smoke),
    "textures/particles/smoke/smoke_loop_e_color.png": (128, 8, 8, 64, lambda *a: smoke(*a, kind="burst", curl=0.1)),
    "textures/particles/smoke/smoke_wispy_a.tga": (64, 6, 6, 36, lambda *a: smoke(*a, wispy=True)),
    "textures/particles/smoke/smoke_wispy_b.tga": (64, 6, 6, 36, lambda *a: smoke(*a, wispy=True, curl=0.3)),
    "textures/particles/smoke/smoke_wispy_burst.tga": (64, 5, 5, 25, lambda *a: smoke(*a, kind="burst", wispy=True)),
    # Two sequences of 25 frames, one after the other
    "textures/water/watersplash_bullet.png": (64, 5, 10, 50, lambda *a: spout(*a, runs=2)),
    "textures/water/watersplash_bullet_nrm.png": (64, 5, 10, 50, lambda *a: spout_normals(spout("textures/water/watersplash_bullet.png", *a[1:], runs=2))),
}


def singles():
    P, out = "textures/particles/", {}
    def add(rel, draw):
        out[rel] = draw
    def named(rel, draw, *args, **kwargs):
        add(rel, lambda: draw(rel, *args, **kwargs))

    add(P + "base_sprite.tga", lambda: glow(64, 1.6))
    add(P + "base_trail.tga", lambda: beam("base_trail", "soft", 64))
    add(P + "glow_simple_01.png", lambda: glow(128, 2.0))
    add(P + "soft_gradient.png", lambda: paint(WHITE, unit(128)[1] ** 1.5))
    add(P + "spark_white.png", lambda: streak(128))
    add(P + "square_gradient.png", lambda: square(128, "gradient"))
    add(P + "square_lines.png", lambda: square(128, "lines"))
    add(P + "half_circle_01.png", lambda: half_circle(128, False))
    add(P + "half_circle_02.png", lambda: half_circle(128, True))
    add(P + "hamburger_menu.png", lambda: bars(128))
    add(P + "error_particle.tga", lambda: error_sprite(64))
    add("materials/particles/error_particle.tga", lambda: error_sprite(64))
    add(P + "blood_drop.tga", lambda: teardrop("blood_drop", 64, 1.6, BLOOD, 1.0))
    named(P + "billownormalmap_normal.tga", lambda rel: billow_normals(rel, 128))
    named(P + "particle_modulate_01.tga", modulate, 128)
    named(P + "particle_noisesphere_color.tga", noise_sphere, 128)
    named(P + "noise_ring.png", ring, 128, 0.68, 0.16, breakup=0.9)
    named(P + "particle_ring_soft_inner.png", ring, 128, 0.82, 0.08, inner=0.5)
    for suffix, radius, width, breakup in (("", 0.72, 0.1, 0.0), ("_2", 0.72, 0.18, 0.3), ("_8", 0.8, 0.05, 0.0), ("_9", 0.66, 0.24, 0.6), ("_10", 0.78, 0.08, 0.5), ("_12", 0.6, 0.3, 0.2)):
        named(P + f"particle_ring_wave{suffix}.tga", ring, 128, radius, width, breakup=breakup)
    named(P + "ring_wave_radial.png", ring, 128, 0.7, 0.16, streaks=24)
    named(P + "ring_wave_subtle.png", ring, 128, 0.72, 0.22, breakup=0.3)
    named(P + "ring_wave_vortex.png", ring, 128, 0.66, 0.2, streaks=9, twist=0.35)
    named(P + "ring_wave_vortex_2.png", ring, 128, 0.7, 0.14, streaks=14, twist=-0.6, breakup=0.4)
    named(P + "particle_swirl_03.tga", swirl, 128, 3, 5.0)
    named(P + "particle_swirl_04.tga", swirl, 128, 2, -8.0)
    for i, (power, core) in enumerate(((1.2, 0.0), (2.0, 0.0), (3.0, 0.0), (2.0, 0.6), (4.0, 0.0), (1.5, 1.0), (6.0, 0.0), (3.0, 1.0)), 1):
        add(P + f"particle_glow_{i:02}.tga", lambda power=power, core=core: glow(64, power, core))
    named(P + "particle_debris_02.tga", scatter, 128, 14, lambda n, s: chunk(n, s, (0.45, 0.42, 0.38)))
    named(P + "particle_debris_02b.tga", scatter, 128, 22, lambda n, s: chunk(n, s, (0.3, 0.28, 0.26)), (0.05, 0.14))
    add(P + "warp5_explosion.tga", lambda: ripple_normal(128, 0, "ring"))
    add(P + "warp_ripple2_normal.tga", lambda: ripple_normal(128, 10))

    add(P + "flame/ember.tga", lambda: glow(32, 2.5, 1.0, EMBER))
    for i, count in ((1, 8), (2, 14), (3, 22)):
        named(P + f"flame/fire_embers{i}_color.tga", scatter, 64, count, lambda n, s: glow(s, 2.0, 1.0, EMBER), (0.06, 0.16))
    for i in (1, 2, 3):
        named(P + f"flame/fleck_ash{i}.tga", chunk, 32, (0.22, 0.21, 0.2), stretch=1.0 + 0.6 * i, soft=3.0)

    add(P + "flares/light_cone_01_color.png", lambda: cone(128, 0.7, 1.2))
    add(P + "flares/light_cone_02_color.png", lambda: cone(128, 0.4, 0.8))
    named(P + "flares/light_flare_01_color.png", flare, 128, 3)
    add(P + "flares/light_glow_01_color.png", lambda: glow(128, 2.5, 0.5))
    for i, (power, core) in zip(range(2, 7), ((1.5, 0.0), (2.5, 0.3), (3.5, 0.0), (2.0, 1.0), (5.0, 0.5))):
        add(P + f"flares/light_glow_{i:02}.tga", lambda power=power, core=core: glow(64, power, core))
    for tag, rays in (("1", 2), ("2", 3), ("3", 4), ("4", 6), ("4b", 6), ("5", 1), ("6", 8), ("7b", 5), ("8", 12)):
        named(P + f"flares/particle_flare_{tag}.tga", flare, 128, rays, width=0.03 if rays < 6 else 0.02)

    for i, pinch in enumerate((0.6, 1.2, 2.0, 3.0)):
        named(P + f"fluid/droplet_a_{i:02}.tga", teardrop, 64, pinch)
    named(P + "fluid/water_drop.tga", teardrop, 64, 0.9)
    add(P + "fluid/rain_streak.tga", lambda: streak(64, 0.05, (0.85, 0.92, 1.0), vertical=True))
    named(P + "fluid/splashwake1.tga", ring, 128, 0.66, 0.11, breakup=0.7)
    named(P + "fluid/splashwake2.tga", ring, 128, 0.6, 0.18, breakup=0.85, streaks=5)
    named(P + "fluid/splatter.tga", splat, 128)
    for suffix, drops in (("", 9), ("_1", 5), ("_2", 12), ("_3", 3)):
        named(P + f"fluid/sludge_color{suffix}.png", splat, 128, drops=drops)

    for material, color in IMPACT.items():
        for i in range(1, 5 if material == "plaster" else 6):
            named(P + f"impact/{material}{i:02}.tga", chunk, 64, color)
    for i in range(1, 5):
        named(P + f"impact/brick_chunk_{i:02}_color.png", chunk, 64, IMPACT["brick"])
        named(P + f"impact/glass_chunk_{i:02}_color.png", chunk, 64, (0.75, 0.9, 0.92), opacity=0.55, reach=(0.3, 0.85))
    for i in range(1, 7):
        named(P + f"impact/rock_chunk_{i:02}.png", chunk, 64, (0.47, 0.45, 0.41))
    for letter in "abcdefgh":
        named(P + f"impact/wood_chunks_01{letter}.tga", chunk, 64, (0.65, 0.47, 0.27), stretch=3.5)

    for number in (2, 4, 5, 8, 9, 13, 22, 26, 28, 29):
        named(P + f"leaves/leaf{number:04}.tga", leaf, 64)
    for number in (1, 2, 5, 8, 15, 17, 20, 23):
        named(P + f"leaves/leafdead{number:04}.tga", leaf, 64, dead=True)
    for i, spread in enumerate((1.0, 0.65, 0.3), 1):
        add(P + f"moth/moth{i:03}.tga", lambda spread=spread: moth(64, spread))
    for i in range(1, 5):
        named(P + f"muzzleflash/muzzleflash{i}.tga", muzzle_flash, 128)
        add(P + f"sparks/spark{i:02}.tga", lambda i=i: streak(64, 0.04 + 0.02 * i, (1.0, 0.8, 0.4), taper=0.2 * i))
    for i, (long, body) in enumerate(SHELLS, 1):
        add(P + f"shells/shell_{i:02}.tga", lambda i=i, long=long, body=body: shell(64, 0.5 + i * 0.9, long, body))
    for letter, count, wispy in (("a", 6, False), ("b", 5, True)):
        for i in range(1, count + 1):
            named(P + f"smoke/smoke_static_{letter}{i}.tga", lambda rel, wispy=wispy: smoke(rel, 128, 1, 1, 1, wispy=wispy, curl=0.2))

    for name, draw in shapes().items():
        add(f"textures/shapes/{name}.png", draw)
    for file, kind in BEAMS.items():
        named(f"textures/beams/{file}", beam, kind)

    W = "textures/water/"
    named(W + "caustics1.png", caustics)
    named(W + "waternormals01.png", water_normals)
    named(W + "water_normal.jpg", water_normals)
    named(W + "waterfoam1.png", foam)
    named(W + "waterfoam2.png", foam)
    named(W + "waterleaves1.png", scatter, 256, 12, lambda n, s: leaf(n, s, dead=True), (0.1, 0.18), True)
    named(W + "watertrash1.png", scatter, 256, 16, lambda n, s: chunk(n, s, seeded(n).uniform(0.3, 0.9, 3), stretch=seeded(n).uniform(1, 3)), (0.04, 0.12), True)
    return out


def billow_normals(name, size):
    puff = smoke(name, size, 1, 1, 1)
    out = puff.copy()
    out[..., :3] = normal_map(puff[..., 3] * puff[..., 0], 12.0, wrap=False)
    return out


def assets():
    out = {rel: (lambda path, draw=draw: write(path, draw())) for rel, draw in singles().items()}
    for rel, (size, columns, rows, frames, draw) in SHEETS.items():
        out[rel] = lambda path, rel=rel, a=(size, columns, rows, frames), draw=draw: write(path, draw(rel, *a))
    return out
