# Light cookies: what a spot light shines through, white where light passes. The .vtex files number them without naming
# them, so each number is given a mask of its own; all fade to black at the rim, where the texture clamps.
import math
import numpy as np
from . import effects as fx

SIZE = 256


def mask(distance, soft=3.0):
    # A signed distance, in the grid's units, as light: 1 inside, falling to 0 over `soft` pixels
    x, y = fx.grid(SIZE)
    return np.clip(0.5 - distance(x, y) * SIZE / 2 / soft, 0, 1)


def panes(columns, rows, bar=0.05, half_w=0.7, half_h=0.8):
    def distance(x, y):
        w, h = half_w / columns, half_h / rows
        to_bar = np.minimum(w - np.abs((x + half_w) % (2 * w) - w), h - np.abs((y + half_h) % (2 * h) - h))
        return np.maximum(fx.box(x, y, half_w, half_h), bar / 2 - to_bar)
    return distance


def lit(light):
    x, y = fx.grid(SIZE)
    rim = fx.step(0, 0.12, 1 - np.hypot(x, y))
    return np.repeat((light * rim)[..., None], 3, -1)


def patterns():
    x, y = fx.grid(SIZE)
    r, angle = np.hypot(x, y), np.arctan2(y, x)
    arch = lambda x, y: np.minimum(np.hypot(x, y + 0.2) - 0.55, fx.box(x, y - 0.3, 0.55, 0.5))
    mullion = lambda inside, bar: (lambda x, y: np.maximum(inside(x, y), bar / 2 - np.minimum(np.abs(x), np.abs(y))))
    leaves = fx.Field(fx.seeded("lightcookies leaves"), 9, 2).at(x * 0.5 + 0.5, y * 0.5 + 0.5)
    haze = fx.Field(fx.seeded("lightcookies haze"), 3, 4).at(x * 0.5 + 0.5, y * 0.5 + 0.5)
    return [
        np.clip(1 - r, 0, 1) ** 0.8,                                                             # a plain soft spot
        mask(panes(2, 2)),                                                                       # a window of four panes
        mask(panes(3, 4, 0.04)),                                                                 # a window of twelve
        mask(lambda x, y: np.maximum(fx.box(x, y, 0.85, 0.85), 0.07 - np.abs((y + 0.85) % 0.2 - 0.1)), 4),   # blinds
        mask(lambda x, y: np.maximum(fx.box(x, y, 0.85, 0.85), 0.06 - np.abs((x + 0.85) % 0.34 - 0.17)), 2),  # bars
        fx.step(0.42, 0.62, leaves),                                                             # light through leaves
        mask(lambda x, y: 0.05 - np.minimum(np.abs((x + y) % 0.4 - 0.2), np.abs((x - y) % 0.4 - 0.2)), 2),     # a grate
        mask(mullion(lambda x, y: np.hypot(x, y) - 0.75, 0.07)),                                 # a round window
        mask(mullion(arch, 0.05)),                                                               # an arched window
        np.clip(np.exp(-(r / 0.35) ** 2) + 0.35 * (0.5 + 0.5 * np.cos(r * 34)) * (r > 0.3), 0, 1),  # a torch: hot spot and rings
        0.25 + 0.75 * haze,                                                                      # uneven haze
        fx.step(-0.15, 0.15, np.cos(angle * 4 + r * 1.5)) * (r > 0.12),                          # fan blades
        mask(lambda x, y: fx.box(x, y, 0.9, 0.22), 6),                                           # a slit
    ]


def caustic_frames(size=128, columns=4, rows=4):
    # Cell points circling once a loop: the light net shifts and comes back to where it began
    rng = fx.seeded("lightcookies caustic_a")
    cells = 5
    home, phase = rng.random((cells, cells, 2)), rng.uniform(0, fx.TAU, (cells, cells))
    x, y = fx.grid(size)
    rim = fx.step(0, 0.12, 1 - np.hypot(x, y))
    def frame(i, count):
        turn = fx.TAU * i / count + phase
        f1, f2 = fx.worley(size, cells, None, home + 0.22 * np.stack([np.cos(turn), np.sin(turn)], -1))
        light = np.clip(0.08 + np.clip(1 - (f2 - f1) * 3.0, 0, 1) ** 3, 0, 1) * rim
        return np.dstack([light, light, light, np.ones_like(light)])
    return fx.sheet(frame, size, columns, rows, columns * rows)[..., :3]


def assets():
    out = {f"textures/lightcookies/lightcookies_z{i:03}.tga": (lambda path, i=i: fx.write(path, lit(patterns()[i - 1]))) for i in range(1, 14)}
    out["textures/lightcookies/caustic_a.tga"] = lambda path: fx.write(path, caustic_frames())
    return out
