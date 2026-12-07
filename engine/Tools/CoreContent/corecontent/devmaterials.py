# The images upstream's dev, tool and default materials name. Flat values, grids and labelled sheets: what each is for is
# in its name, and a mapper reads it off the surface.
import colorsys, os, re, zlib
import numpy as np
from . import effects as fx, images as im, pixelfont

BLACK, WHITE, GREY = (0, 0, 0), (255, 255, 255), (128, 128, 128)
CORE = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "..", "game", "core"))


def bytes_of(image):
    return np.rint(np.clip(image, 0, 1) * 255).astype(np.uint8)


def lines_of(text, img, color, scale):
    rows = text.split("\n")
    top = (img.shape[0] - (len(rows) * 9 - 2) * scale) // 2
    for i, row in enumerate(rows):
        pixelfont.stamp(img, row, (img.shape[1] - pixelfont.text_size(row, scale)[0]) // 2, top + i * 9 * scale, color, scale)
    return img


def tool(name, text=None, color=None):
    # A tool surface: its own colour, hazard stripes and its name, so two tool brushes are told apart in the viewport
    hue = zlib.crc32(name.encode()) % 360 / 360
    base = color or tuple(int(c * 255) for c in colorsys.hsv_to_rgb(hue, 0.6, 0.9))
    img = im.stripes(256, base, tuple(int(c * 0.85) for c in base), 32)
    im.border(img, BLACK, 3)
    return lines_of(text or name.upper(), img, BLACK, 2)


def hotspots(img, rect, color, labels=False):
    # A hotspot sheet shows where the rectangles of its .rect file are (in 32768ths of the image)
    text = open(os.path.join(CORE, rect), encoding="utf-8").read()
    size = img.shape[0]
    for x0, y0, x1, y1 in re.findall(r"min = \[ (\d+), (\d+) \]\s*max = \[ (\d+), (\d+) \]", text):
        x0, y0, x1, y1 = (int(v) * size // 32768 for v in (x0, y0, x1, y1))
        im.border(img[y0:y1, x0:x1], color, 1)
        if labels and x1 - x0 > 40 and y1 - y0 > 12:
            pixelfont.stamp(img, f"{(x1 - x0) * 512 // size}X{(y1 - y0) * 512 // size}", x0 + 4, y0 + 4, color, 1)
    return img


def measure(text, base, minor, major, ink):
    return im.label(im.measure(512, base, minor, major, ink), text, ink, 3, "c")


def grating(size=256, cells=8):
    x, y = fx.unit(size)
    return np.maximum(np.abs((x * cells) % 1 - 0.5), np.abs((y * cells) % 1 - 0.5)) > 0.32


def rail(size=256):
    # Mapped 128 wide and 32 high: a rail along the top, one along the bottom and four posts between them
    x, y = fx.unit(size)
    return (y < 0.2) | (y > 0.85) | (np.abs((x * 4) % 1 - 0.5) < 0.09)


def rope(braided):
    u, v = fx.unit(256)
    strand = lambda phase: np.abs(np.sin(np.pi * phase)) ** 0.7
    height = np.maximum(strand(u * 4 + v * 4), strand(u * 4 - v * 4)) if braided else strand(u * 3 + v * 3)
    fibre = fx.Field(fx.seeded(f"rope {braided}"), 32, 2).at(u, v * 0.25)
    height = np.clip(height * (0.85 + 0.15 * fibre), 0, 1)
    return {
        "color": bytes_of(np.array((0.72, 0.6, 0.42)) * (0.55 + 0.45 * height)[..., None]),
        "normal": bytes_of(fx.normal_map(height, 6.0)),
        "rough": bytes_of(np.repeat((0.9 - 0.2 * height)[..., None], 3, -1)),
        "ao": bytes_of(np.repeat((0.45 + 0.55 * height)[..., None], 3, -1)),
    }


def color_bars(size=256):
    img = np.zeros((size, size, 3), np.uint8)
    bars = [(255, 255, 255), (255, 255, 0), (0, 255, 255), (0, 255, 0), (255, 0, 255), (255, 0, 0), (0, 0, 255), (0, 0, 0)]
    for i, c in enumerate(bars):
        img[:size * 3 // 4, i * size // 8:(i + 1) * size // 8] = c
    img[size * 3 // 4:] = (np.arange(size) * 255 // (size - 1))[None, :, None]
    return img


def target(size=256):
    x, y = fx.grid(size)
    ring = (np.hypot(x, y) * 5).astype(int)
    img = np.where((ring % 2 == 0)[..., None], (200, 40, 40), (235, 235, 235)).astype(np.uint8)
    img[ring >= 5] = (235, 235, 235)
    return im.border(img, (60, 60, 60), 2)


def grid_lines(size=256, cells=8, width=2):
    x, y = np.meshgrid(np.arange(size), np.arange(size))
    return (x % (size // cells) < width) | (y % (size // cells) < width)


def mask_image(mask, on=WHITE, off=BLACK):
    return np.where(mask[..., None], on, off).astype(np.uint8)


def handle(distance, edged=False, size=32):
    # A point handle the editor draws as a sprite cut out by alpha test; an edged one keeps a dark rim so it reads on white
    x, y = fx.grid(size)
    d = distance(x, y)
    rgb = np.where((d > -0.22)[..., None], (0.1, 0.1, 0.1), (1.0, 1.0, 1.0)) if edged else np.ones((size, size, 3))
    return bytes_of(fx.paint(rgb, fx.cover(d, size)))


TOOLS = {  # name: (label, has a _trans image)
    "blockbullets": ("BLOCK\nBULLETS", True), "blocklight": ("BLOCK\nLIGHT", False), "blocklos": ("BLOCK\nLOS", True), "blocksound": ("BLOCK\nSOUND", False),
    "capturezone": ("CAPTURE\nZONE", True), "checkpoint": ("CHECKPOINT", True), "clip": ("CLIP", True), "emptytile": ("EMPTY\nTILE", True),
    "fog": ("FOG", True), "fogvolume": ("FOG\nVOLUME", True), "invisible": ("INVISIBLE", True), "killtrigger": ("KILL", True), "ladder": ("LADDER", True),
    "lightmapres": ("LIGHTMAP\nRES", True), "lightvolumeboundary": ("LIGHT\nVOLUME\nBOUNDARY", False), "navattribute": ("NAV\nATTRIBUTE", True),
    "navclip": ("NAV\nCLIP", True), "nodrawbounce": ("NODRAW\nBOUNCE", False), "nodrawgrate": ("NODRAW\nGRATE", False), "nodrawmetal": ("NODRAW\nMETAL", False),
    "nodrawwood": ("NODRAW\nWOOD", False), "npcclip": ("NPC\nCLIP", True), "occluder": ("OCCLUDER", True), "otherclip": ("OTHER\nCLIP", True),
    "playerclip": ("PLAYER\nCLIP", True), "playercontrolclip": ("PLAYER\nCONTROL\nCLIP", False), "postprocessing": ("POST\nPROCESSING", True),
    "precipitation": ("PRECIPITATION", True), "skip": ("SKIP", True), "skybox": ("SKYBOX", False), "skyvisblocker": ("SKY VIS\nBLOCKER", False),
    "solidblocklight": ("SOLID\nBLOCK\nLIGHT", False), "spawnvolume": ("SPAWN\nVOLUME", True), "toolsgeneric": ("TOOLS", True), "visblocker": ("VIS\nBLOCKER", False),
}
SET_COLORS = {"skybox": (120, 176, 232), "nodrawbounce": (232, 200, 40), "nodrawgrate": (232, 200, 40), "nodrawmetal": (232, 200, 40), "nodrawwood": (232, 200, 40)}


def assets(tex, reflectivity, dev_floor):
    D, T, out = "materials/dev/", "materials/tools/", {}
    def add(rel, build):
        out[rel] = tex(build)
    flat = lambda color, size=16: (lambda: im.flat(size, color))

    for name in ("10", "10b", "20", "20b", "30b", "40", "60", "60b", "70", "80", "80b", "90", "90b"):
        add(D + f"reflectivity_{name}_color.tga", reflectivity(int(name.rstrip("b")), name.endswith("b")))
    add("dev/helper/reflectivity_90b_color.tga", reflectivity(90, True))
    for percent in range(10, 100, 10):
        ink = tuple([im.srgb(percent / 100) + (-40 if im.srgb(percent / 100) > 100 else 40)] * 3)
        add(D + f"hs/reflectivity_hs_{percent}_color.png", lambda percent=percent, ink=ink: hotspots(reflectivity(percent)(), "materials/dev/hs/reflectivity_hs.rect", ink))
    add(D + "gray_25_color.tga", flat((im.srgb(0.25),) * 3))
    add(D + "gray_75_color.tga", flat((im.srgb(0.75),) * 3))
    add(D + "black_color.tga", flat(BLACK))
    add(D + "primary_black_color.tga", flat(BLACK))
    add(D + "primary_black_color_alpha0.tga", flat((0, 0, 0, 0)))
    add("materials/models/solids/black_color.tga", flat(BLACK))
    add(D + "purple_color.tga", flat((128, 0, 160)))
    add(D + "noillum_primary_green_color.tga", flat((56, 160, 80)))
    add(D + "whitepanel_color.tga", lambda: im.border(im.flat(256, (232, 232, 232)), (200, 200, 200), 2))
    add(D + "panel_normal.tga", flat((128, 128, 255)))
    add(D + "flat_normal.png", flat((128, 128, 255)))
    add(D + "tiling_normal.png", lambda: bytes_of(fx.water_normals("tiling_normal", 256, 14.0)))
    add(D + "color_test_image.png", color_bars)
    add(D + "target_circle_color.png", target)
    add(D + "dev_grating_color.png", lambda: mask_image(grating(), (110, 112, 116), (40, 40, 42)))
    add(D + "dev_grating_trans.png", lambda: mask_image(grating()))
    add(D + "grid_editor_clear_color.tga", lambda: im.flat(256, (200, 200, 200)))
    add(D + "grid_editor_clear_trans.tga", lambda: mask_image(grid_lines(), (160, 160, 160), (24, 24, 24)))
    add(D + "dev_hotspot_layout01_color.png", lambda: hotspots(im.flat(512, (140, 140, 140)), "materials/hotspots/dev/dev_hotspot_layout01.rect", (84, 84, 84), True))
    orange, grey = ((214, 128, 52), (176, 98, 36), (92, 52, 24), (60, 32, 12)), ((150, 150, 150), (120, 120, 120), (64, 64, 64), (40, 40, 40))
    add(D + "dev_measuredoor01_color.tga", lambda: measure("DOOR", *orange))
    add(D + "dev_measuredoor_112_color.png", lambda: measure("DOOR 112", *orange))
    add(D + "dev_measurewall_112_color.png", lambda: measure("WALL 112", *grey))
    add(D + "dev_measurewall_128x112_color.png", lambda: measure("WALL 128X112", *grey))
    add(D + "dev_measurewall_96x112_color.png", lambda: measure("WALL 96X112", *grey))
    add(D + "simple/simple_rail_32_color.png", lambda: mask_image(rail(), (200, 200, 196), (60, 60, 60)))
    add(D + "simple/simple_rail_32_mask.png", flat(WHITE))
    add(D + "simple/simple_rail_32_rough.png", flat((160, 160, 160)))
    add(D + "simple/simple_rail_32_trans.png", lambda: mask_image(rail()))

    S, simple_rect = "textures/dev/simple/", "materials/dev/simple/simple_dev_hs.rect"
    add(S + "floor_simple_hs_color.tga", lambda: hotspots(dev_floor((98, 96, 93), (130, 129, 130), (170, 170, 168)), simple_rect, (170, 170, 168)))
    add(S + "floor_simple_hs_rough.tga", lambda: dev_floor((210, 210, 210), (222, 222, 222), (235, 235, 235)))
    add(S + "wall_simple_hs_color.tga", lambda: hotspots(im.flat(1024, (190, 182, 168)), simple_rect, (150, 144, 132)))
    add(S + "simple_tint_hs_mask.tga", flat(WHITE))

    add("materials/default/default_refl.tga", flat(GREY))
    add("materials/default/default_specmask.tga", flat(WHITE))
    for stem, braided in (("rope", False), ("rope_02", True)):
        for kind in ("color", "normal", "rough", "ao"):
            add(f"materials/default/{stem}_{kind}.png", lambda braided=braided, kind=kind: rope(braided)[kind])

    add("materials/debug/debugempty.tga", flat((0, 0, 0, 0)))
    add("materials/debug/debugempty_color.tga", flat((0, 0, 0, 0)))
    add("materials/debug/particleerror.tga", lambda: bytes_of(fx.error_sprite(64)))
    add("dev/materialsystem2utils/pixel.tga", flat(WHITE, 4))
    add("materials/startup_background_color.png", flat((16, 16, 18)))
    # Added to what is behind it, so black where it adds nothing
    add("materials/sun/overlay_color.tga", lambda: bytes_of(fx.glow(128, 2.5, 0.6)[..., 3:] * np.array((1.0, 0.95, 0.85))))
    add("models/dev/new_model/materials/new_model_color.png", flat((200, 200, 200)))
    add("models/dev/new_model/materials/new_model_trans.png", flat(WHITE))
    add("models/editor/spawnpoint_color.png", flat((232, 232, 232)))
    add("models/vr/autochap_hand.png", flat((190, 190, 195)))

    for name, (text, trans) in TOOLS.items():
        add(T + f"new/{name}_color.png", lambda name=name, text=text: tool(name, text, SET_COLORS.get(name)))
        if trans:
            add(T + f"new/{name}_trans.png", flat(GREY))
    add(T + "new/toolsgeneric_mask.png", flat(WHITE))
    add(T + "func_occluder_color.tga", lambda: tool("func_occluder", "OCCLUDER"))
    add(T + "wrongway_color.tga", lambda: tool("wrongway", "WRONG\nWAY", (200, 40, 40)))
    add(T + "wrongway_trans.tga", flat(WHITE))
    add(T + "static_overlay_trans.png", flat(GREY))
    add(T + "grid_overlay_color.tga", flat(WHITE))
    add(T + "grid_overlay_trans.tga", lambda: mask_image(grid_lines(), (200, 200, 200), BLACK))
    add(T + "hlmv_ground_color.tga", lambda: im.border(im.grid(256, 8, (128, 128, 128), (100, 100, 100)), (80, 80, 80), 2))
    add(T + "preview_plane_tex_color.tga", lambda: im.checker(256, 8, (200, 200, 200), (120, 120, 120)))
    circle, diamond = (lambda x, y: np.hypot(x, y) - 0.85), (lambda x, y: (np.abs(x) + np.abs(y) - 0.9) * 0.7071)
    add(T + "handle_circle_color.tga", lambda: handle(circle))
    add(T + "handle_edged_circle.tga", lambda: handle(circle, True))
    add(T + "handle_diamond.tga", lambda: handle(diamond))
    add(T + "handle_edged_diamond.tga", lambda: handle(diamond, True))
    add(T + "handle_ring_color.tga", lambda: handle(lambda x, y: np.abs(np.hypot(x, y) - 0.68) - 0.17))
    add(T + "handle_square_ring_color.tga", lambda: handle(lambda x, y: np.abs(fx.box(x, y, 0.68, 0.68)) - 0.17))
    add(T + "handle_cross_color.tga", lambda: handle(lambda x, y: np.minimum(fx.box((x + y) * 0.7071, (x - y) * 0.7071, 1.1, 0.16), fx.box((x + y) * 0.7071, (x - y) * 0.7071, 0.16, 1.1))))
    return out
