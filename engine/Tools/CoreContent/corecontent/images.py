import numpy as np
from PIL import Image
from . import pixelfont


def srgb(linear):
    c = np.clip(linear, 0, 1)
    s = np.where(c <= 0.0031308, 12.92 * c, 1.055 * np.power(c, 1 / 2.4) - 0.055)
    return int(round(float(s) * 255))


def hexrgb(h):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def flat(size, color):
    return np.full((size, size, len(color)), color, dtype=np.uint8)


def lines(img, every, color, width=1, offset=0):
    for k in range(offset, img.shape[0], every):
        img[k:k + width, :] = color
    for k in range(offset, img.shape[1], every):
        img[:, k:k + width] = color
    return img


def border(img, color, width=2):
    img[:width, :] = color; img[-width:, :] = color
    img[:, :width] = color; img[:, -width:] = color
    return img


def label(img, text, color, scale=1, where="tl", pad=4):
    w, h = pixelfont.text_size(text, scale)
    H, W = img.shape[:2]
    x = {"tl": pad, "c": (W - w) // 2, "br": W - w - pad}[where]
    y = {"tl": pad, "c": (H - h) // 2, "br": H - h - pad}[where]
    pixelfont.stamp(img, text, x, y, color, scale)
    return img


def grid(size, cells, base, line, major=None, major_every=None, text=None, text_color=None):
    img = flat(size, base)
    step = size // cells
    lines(img, step, line)
    if major is not None:
        lines(img, step * major_every, major, width=2)
    if text:
        label(img, text, text_color or line, 1, "tl", pad=step // 4 + 2)
    return img


def checker(size, cells, a, b):
    step = size // cells
    yy, xx = np.mgrid[0:size, 0:size]
    mask = ((yy // step + xx // step) % 2).astype(bool)
    img = np.empty((size, size, len(a)), dtype=np.uint8)
    img[:] = a
    img[mask] = b
    return img


def measure(size, base, minor, major, text):
    img = flat(size, base)
    ppu = size // 128
    lines(img, 16 * ppu, minor)
    lines(img, 64 * ppu, major, width=3)
    for k in range(0, size, 4 * ppu):
        img[0:6, k] = major
        img[k, 0:6] = major
    for units in range(16, 128, 16):
        k = units * ppu
        pixelfont.stamp(img, str(units), k + 3, 9, text, 1)
        pixelfont.stamp(img, str(units), 9, k + 3, text, 1)
    return img


def stripes(size, a, b, period):
    yy, xx = np.mgrid[0:size, 0:size]
    mask = (((xx + yy) // (period // 2)) % 2).astype(bool)
    img = np.empty((size, size, 3), dtype=np.uint8)
    img[:] = a
    img[mask] = b
    return img


def noise(size, seed, lo=0, hi=255):
    rng = np.random.default_rng(seed)
    v = rng.integers(lo, hi + 1, size=(size, size), dtype=np.int32).astype(np.uint8)
    return v[:, :, None]


def save(path, img):
    # TGA is always written as RGB(A): greyscale TGA is the variant TGA readers most often lack.
    if path.lower().endswith(".tga") and img.shape[2] == 1:
        img = np.repeat(img, 3, axis=2)
    mode = {1: "L", 3: "RGB", 4: "RGBA"}[img.shape[2]]
    im = Image.fromarray(img[:, :, 0] if mode == "L" else img, mode)
    if path.lower().endswith(".tga"):
        im.save(path, compression="tga_rle")
    else:
        im.save(path, optimize=True)
