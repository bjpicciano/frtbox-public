"""
Draws the f&rtbox icons: an isometric box with three shaded faces, one colour per executable family.

    python engine/Launcher/Shared/Icons/make_icons.py

Writes frtbox.ico (the development game client and the benchmark; an exported game carries its own), frtbox-dev.ico (editor and its launcher) and
frtbox-server.ico beside this script, game/core/tools/images/logo_rounded.png, which the editor's
windows and splash screen use, and game/core/materials/startup_backdrop_color.png, the dark diagonal
gradient behind the editor's splash. Nothing here is for a game's window: a game shows its own startup
image (game/core/materials/startup_background_color.png, which only a game supplies) or none. Standard
library only, so it runs anywhere Python 3 does.
"""

import os
import struct
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", "..", ".."))

ICONS = {
    "frtbox": (232, 126, 44),
    "frtbox-dev": (112, 84, 230),
    "frtbox-server": (38, 140, 128),
}
ICO_SIZES = [16, 24, 32, 48, 64, 128, 256]
SUPERSAMPLE = 4

TOP, BOTTOM = (0.5, 0.05), (0.5, 0.95)
UPPER_LEFT, UPPER_RIGHT = (0.11, 0.275), (0.89, 0.275)
LOWER_LEFT, LOWER_RIGHT = (0.11, 0.725), (0.89, 0.725)
CENTRE = (0.5, 0.5)
# Each face shrinks toward its own centre by this much, leaving a seam that keeps the edges readable when small.
SEAM = 0.022

FACES = [
    ([TOP, UPPER_RIGHT, CENTRE, UPPER_LEFT], 0.45),
    ([UPPER_LEFT, CENTRE, BOTTOM, LOWER_LEFT], 0.0),
    ([CENTRE, UPPER_RIGHT, LOWER_RIGHT, BOTTOM], -0.35),
]


def shrink(polygon, amount):
    cx = sum(p[0] for p in polygon) / len(polygon)
    cy = sum(p[1] for p in polygon) / len(polygon)
    out = []
    for x, y in polygon:
        dx, dy = cx - x, cy - y
        length = (dx * dx + dy * dy) ** 0.5
        out.append((x + dx / length * amount, y + dy / length * amount))
    return out


def inside(polygon, x, y):
    hit = False
    j = len(polygon) - 1
    for i in range(len(polygon)):
        xi, yi = polygon[i]
        xj, yj = polygon[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi) + xi:
            hit = not hit
        j = i
    return hit


def shade(colour, amount):
    target = 255 if amount > 0 else 0
    return [c + (target - c) * abs(amount) for c in colour]


def render(size, colour):
    """Rows of straight-alpha RGBA pixels, top row first."""
    faces = [(shrink(polygon, SEAM), shade(colour, amount)) for polygon, amount in FACES]
    rows = []
    n = SUPERSAMPLE
    for py in range(size):
        row = bytearray()
        for px in range(size):
            total = [0.0, 0.0, 0.0]
            covered = 0
            for sy in range(n):
                for sx in range(n):
                    x = (px + (sx + 0.5) / n) / size
                    y = (py + (sy + 0.5) / n) / size
                    for polygon, rgb in faces:
                        if inside(polygon, x, y):
                            covered += 1
                            total = [t + c for t, c in zip(total, rgb)]
                            break
            if covered == 0:
                row += bytes(4)
                continue
            row += bytes([round(t / covered) for t in total] + [round(255 * covered / (n * n))])
        rows.append(bytes(row))
    return rows


def backdrop(width, height):
    """The editor splash's backdrop: a 160 degree gradient from #1d2129 through #121418 to #0d0e12."""
    stops = [(0.0, (29, 33, 41)), (0.55, (18, 20, 24)), (1.0, (13, 14, 18))]
    rows = []
    for y in range(height):
        row = bytearray()
        for x in range(width):
            # Along the gradient's line: top left to bottom right, leaning as 160deg does
            t = min(1.0, max(0.0, (0.34 * x / width + 0.94 * y / height) / 1.28))
            for (a, ca), (b, cb) in zip(stops, stops[1:]):
                if t <= b:
                    f = (t - a) / (b - a)
                    row += bytes([round(ca[i] + (cb[i] - ca[i]) * f) for i in range(3)] + [255])
                    break
        rows.append(bytes(row))
    return rows


def png(size, rows, height=None):
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", size, height or size, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def dib(size, rows):
    """A 32-bit BMP icon image: BITMAPINFOHEADER (double height), bottom-up BGRA, then the AND mask."""
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    pixels = bytearray()
    for r in reversed(rows):
        for i in range(0, len(r), 4):
            red, green, blue, alpha = r[i:i + 4]
            pixels += bytes((blue, green, red, alpha))
    mask_stride = ((size + 31) // 32) * 4
    mask = bytearray()
    for r in reversed(rows):
        line = bytearray(mask_stride)
        for x in range(size):
            if r[x * 4 + 3] == 0:
                line[x // 8] |= 0x80 >> (x % 8)
        mask += line
    return header + bytes(pixels) + bytes(mask)


def ico(colour):
    # BMP entries below 256 for every Windows icon reader; the 256 entry is PNG, as Windows expects at that size.
    images = []
    for size in ICO_SIZES:
        rows = render(size, colour)
        images.append((size, png(size, rows) if size >= 256 else dib(size, rows)))
    out = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    for size, data in images:
        dim = 0 if size >= 256 else size
        out += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    return out + b"".join(data for _, data in images)


def write(path, data):
    with open(path, "wb") as f:
        f.write(data)
    print(os.path.relpath(path, ROOT).replace(os.sep, "/"))


def main():
    for name, colour in ICONS.items():
        write(os.path.join(HERE, name + ".ico"), ico(colour))
    write(os.path.join(ROOT, "game", "core", "tools", "images", "logo_rounded.png"), png(256, render(256, ICONS["frtbox"])))
    materials = os.path.join(ROOT, "game", "core", "materials")
    write(os.path.join(materials, "startup_backdrop_color.png"), png(480, backdrop(480, 270), 270))


if __name__ == "__main__":
    main()
