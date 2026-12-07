"""Generate f&rtbox's own core content (textures, skies, meshes, sounds, decal images, gizmo icons) into game/core.

Every file this writes is listed in ASSETS below, keyed by its path under game/core, and gets its own entry in
asset_provenance.json. --check regenerates into a temporary folder and compares with what is committed: exactly
for plain images, by decoded values within a small tolerance where floating-point maths or FreeType can move the
last bit on another machine (skies, sounds, meshes, glyph renders), and checks the provenance entries are current.
Requires Python 3.12 with numpy and Pillow; gizmo icons also need game/core/fonts (fetch_fonts.py) for the
Material Symbols glyphs.
"""
import argparse, filecmp, os, re, sys, tempfile, wave
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from corecontent import images as im, skies, exr, mesh, sounds, provenance, toolicons, decals, effects, cookies, devmaterials  # noqa: E402

REPO = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
CORE = os.path.join(REPO, "game", "core")

WHITE, BLACK, GREY = (255, 255, 255), (0, 0, 0), (128, 128, 128)
FLAT_NORMAL = (128, 128, 255)


def tex(fn):
    return lambda path: im.save(path, fn())


def sky(fn, width):
    return lambda path: exr.write(path, fn(width))


def wav(fn):
    return lambda path: sounds.write(path, fn())


def dev_primary(color):
    return lambda: im.flat(256, color)


def dev_floor(base, fine, major, size=1024):
    # s&box's dev box maps each face over the texture once, so the border is half a major line wide and faces meet in one.
    img = im.lines(im.flat(size, base), size // 16, fine, 2, size // 16 - 1)
    img = im.lines(img, size // 4, major, 6, size // 4 - 3)
    return im.border(img, major, 3)


def reflectivity(percent, variant_b=False):
    v = im.srgb(percent / 100)
    def build():
        img = im.flat(256, (v, v, v))
        ink = (v - 40, v - 40, v - 40) if v > 100 else (v + 40, v + 40, v + 40)
        if variant_b:
            im.lines(img, 32, ink)
        im.border(img, ink, 1)
        return im.label(img, f"{percent}%", ink, 2, "c")
    return build


def tool_texture(color, text, stripe=None):
    def build():
        img = im.stripes(256, color, stripe, 32) if stripe else im.flat(256, color)
        im.border(img, BLACK, 3)
        return im.label(img, text, BLACK, 3, "c")
    return build


def placeholder():
    img = im.stripes(256, (232, 190, 40), (30, 30, 30), 32)
    img[20:-20, 20:-20] = (200, 200, 200)
    return im.label(img, "PLACEHOLDER", (30, 30, 30), 2, "c")


def foam_wake(size=256):
    # WaterOverlay's default: white foam, its coverage in alpha, clear at the edges because the water shader clamps
    y, x = (np.mgrid[0:size, 0:size] + 0.5) / size * 2 - 1
    r, a = np.hypot(x, y), np.arctan2(y, x)
    rng = np.random.default_rng(11)
    breakup = sum(rng.uniform(0.3, 1) / k * np.cos(k * a + rng.uniform(0, 2 * np.pi) + 6 * r * rng.uniform(-1, 1)) for k in range(2, 9))
    breakup = 0.5 + 0.5 * breakup / np.abs(breakup).max()
    ring = lambda at, width: np.exp(-((r - at) / width) ** 2)
    cover = ring(0.66, 0.11) * (0.35 + 0.65 * breakup) + 0.45 * ring(0.36, 0.08) * (1 - breakup)
    cover *= np.clip((0.96 - r) / 0.12, 0, 1)
    alpha = np.rint(np.clip(cover, 0, 1) * 255).astype(np.uint8)
    return np.dstack([np.full((size, size, 3), 255, np.uint8), alpha])


def glyph_image(codepoint, size):
    font = ImageFont.truetype(os.path.join(CORE, "fonts", "MaterialSymbolsOutlined-Regular.ttf"), int(size * 0.8))
    glyph = Image.new("L", (size, size), 0)
    ImageDraw.Draw(glyph).text((size / 2, size / 2), chr(codepoint), fill=255, font=font, anchor="mm")
    outline = glyph.filter(ImageFilter.MaxFilter(5))
    rgba = np.zeros((size, size, 4), np.uint8)
    g, o = np.asarray(glyph, float) / 255, np.asarray(outline, float) / 255
    rgba[..., :3] = (g * 255)[..., None].astype(np.uint8)
    rgba[..., 3] = (np.maximum(g, o * 0.85) * 255).astype(np.uint8)
    return Image.fromarray(rgba, "RGBA")


def gizmo(codepoint, size=64):
    def build(path):
        glyph_image(codepoint, size).save(path, optimize=True)
    return build


def tip_centred_cursor(codepoint, size=32):
    # The editor sets these cursors with no hotspot and Qt then puts it at the centre (Widget.PixmapCursor), so the tip goes there.
    def build(path):
        half = size // 2
        glyph = glyph_image(codepoint, half)
        inset = round(half * 0.1)  # the glyph is drawn at 0.8 of its box, so its corner sits a tenth in from each edge
        image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        image.alpha_composite(glyph, (half - inset, inset))
        image.save(path, optimize=True)
    return build


def mannequin(path):
    B, J, A = "mannequin_body", "mannequin_joint", "mannequin_accent"
    parts = []
    for side, y in (("l", 4.5), ("r", -4.5)):
        parts += [
            mesh.box(f"foot_{side}", J, (-2.5, y - 2, 0), (7.5, y + 2, 3)),
            mesh.cylinder(f"shin_{side}", B, (0, y, 3), 19, 2.6, radius_top=3.0),
            mesh.sphere(f"knee_{side}", J, (0, y, 20.5), 3.1),
            mesh.cylinder(f"thigh_{side}", B, (0, y, 22), 35, 3.2, radius_top=3.8),
        ]
    parts += [
        mesh.box("hips", J, (-3.5, -7.5, 34), (3.5, 7.5, 40)),
        mesh.cylinder("waist", B, (0, 0, 40), 45, 5.2, radius_top=6.0, segments=24),
        mesh.box("chest", B, (-4.0, -8.0, 45), (4.5, 8.0, 57.5)),
        mesh.cylinder("neck", J, (0, 0, 57.5), 61.5, 2.2),
        mesh.sphere("head", B, (0, 0, 66.5), 5.0, 24, 12),
        mesh.box("visor", A, (2.8, -3.2, 65.5), (5.4, 3.2, 68.0)),
    ]
    for side, y in (("l", 10.0), ("r", -10.0)):
        parts += [
            mesh.sphere(f"shoulder_{side}", J, (0, y, 55.5), 3.0),
            mesh.cylinder(f"upperarm_{side}", B, (0, y, 44.5), 54.5, 2.0, radius_top=2.4),
            mesh.sphere(f"elbow_{side}", J, (0, y, 43.5), 2.3),
            mesh.cylinder(f"forearm_{side}", B, (0, y, 32.5), 42.5, 1.7, radius_top=2.0),
            mesh.box(f"hand_{side}", J, (-1.5, y - 1.0, 27.0), (1.5, y + 1.0, 32.5)),
        ]
    mesh.write_obj(path, parts, ["f&rtbox placeholder mannequin, generated by engine/Tools/CoreContent/generate.py (MIT)", "Units: inches. Axes: Y up; engine space is (z, x, y) of the file, facing engine +X."])


OBJ_AXES = "Units: inches. Axes: Y up; engine space is (z, x, y) of the file."
WHITE_MTL, RED_MTL, BLUE_MTL = "materials/dev/primary_white", "materials/dev/primary_red", "materials/dev/primary_blue"


def x_arrow(name, m, start, length, radius, y=0.0, z=0.0):
    shaft_end = start + length * 0.6
    return [mesh.along_x(mesh.cylinder(f"{name}_shaft", m, (-z, y, start), shaft_end, radius, segments=12)),
            mesh.along_x(mesh.cylinder(f"{name}_head", m, (-z, y, shaft_end), start + length, radius * 2.5, segments=12, radius_top=0))]


def standing_figure(m):
    return [
        mesh.cylinder("base", m, (0, 0, 0), 2, 16, segments=24),
        mesh.cylinder("body", m, (0, 0, 2), 50, 9, segments=24, radius_top=7),
        mesh.sphere("head", m, (0, 0, 59), 9, 24, 12),
        mesh.box("visor", m, (5, -4.5, 57), (10, 4.5, 62)),
        mesh.box("arrow_shaft", m, (16, -2, 0), (26, 2, 1.5)),
        mesh.cylinder("arrow_head", m, (29, 0, 0), 1.5, 6, segments=3),
    ]


# models/arrow.vmdl imports its mesh pitched 90 degrees (file +Z to +X, file +X to -Z), doubled, then raised 12: the arrow is
# drawn standing on the origin, 32 tall, and put through the inverse, so that is how that model shows it.
# models/editor/arrow.vmdl and models/light_arrow.vmdl import the same file unturned.
def arrow(m):
    standing = [mesh.cylinder("shaft", m, (0, 0, 0), 20, 1.5), mesh.cylinder("head", m, (0, 0, 20), 32, 4.5, radius_top=0)]
    return mesh.mapped(standing, lambda p: ((12 - p[2]) / 2, p[1] / 2, p[0] / 2), lambda n: (-n[2], n[1], n[0]))


# models/dev/plane_blend.vmdl takes only the node named hammermesh_2, and gives it its own material whatever this names.
def blend_plane(path):
    p = mesh.Part("hammermesh_2", WHITE_MTL)
    corners = [p.vert((x, y, 0.0), (0.0, 0.0, 1.0), (u, v)) for (x, y), (u, v) in (((-50, -50), (0, 0)), ((50, -50), (1, 0)), ((50, 50), (1, 1)), ((-50, 50), (0, 1)))]
    p.quad(*corners)
    mesh.write_obj(path, [p], ["f&rtbox stand-in for the blend preview plane, generated by engine/Tools/CoreContent/generate.py (MIT)", OBJ_AXES])


def helper(build, what):
    def write(path):
        mesh.write_obj(path, build(), [f"f&rtbox stand-in for {what}, generated by engine/Tools/CoreContent/generate.py (MIT)", OBJ_AXES])
    return write


# The models' own import scale, rotation and translation still apply.
HELPERS = {
    # playerstart.vmdl and playerstart_tint.vmdl (the scene SpawnPoint, which tints it): all white, so the tint shows
    "models/editor/dmx/playerstart_mesh.obj": (lambda: standing_figure(WHITE_MTL), "the player start"),
    # spawnpoint.vmdl imports its mesh at 0.3937 (centimetres): drawn 2.54 times larger to stand the same height. Its
    # import filter takes only the node named "spawnpoint", so every part is named that
    "models/editor/spawnpoint.obj": (lambda: mesh.renamed(mesh.scaled(standing_figure(WHITE_MTL), 2.54), "spawnpoint"), "the map spawn point"),
    "models/editor/dmx/env_cubemap_mesh.obj": (lambda: [mesh.sphere("probe", WHITE_MTL, (0, 0, 0), 8, 24, 12)], "the cubemap probe"),
    "models/editor/dmx/iv_helper_mesh.obj": (lambda: [mesh.box("core", WHITE_MTL, (-3, -3, -3), (3, 3, 3))] + [
        mesh.sphere(f"corner_{i}", BLUE_MTL, (8 * sx, 8 * sy, 8 * sz), 1.5) for i, (sx, sy, sz) in enumerate(
            (sx, sy, sz) for sx in (-1, 1) for sy in (-1, 1) for sz in (-1, 1))], "the light probe volume"),
    "models/editor/dmx/omni.obj": (lambda: [mesh.sphere("bulb", WHITE_MTL, (0, 0, 0), 6, 24, 12),
                                            mesh.cylinder("socket", RED_MTL, (0, 0, -10), -5, 2.5, segments=16)], "the point light"),
    "models/editor/fbx/ortho.obj": (lambda: [mesh.box("panel", WHITE_MTL, (-3, -10, -10), (0, 10, 10))] + x_arrow("beam", RED_MTL, 0, 16, 1.5), "the orthographic light"),
    "models/editor/fbx/rect.obj": (lambda: [mesh.box("panel", WHITE_MTL, (-1, -8, -5), (0, 8, 5))] + x_arrow("beam", RED_MTL, 0, 12, 1), "the rectangle light"),
    "models/editor/fbx/tube.obj": (lambda: [mesh.along_x(mesh.cylinder("tube", WHITE_MTL, (0, 0, -12), 12, 2, segments=16))], "the tube light"),
    "models/editor/dmx/spot_mesh.obj": (lambda: [mesh.box("housing", RED_MTL, (-6, -3, -3), (0, 3, 3)),
                                                 mesh.along_x(mesh.cylinder("cone", WHITE_MTL, (0, 0, 0), 14, 2, segments=16, radius_top=8))], "the spot light"),
    "models/editor/dmx/sun_mesh.obj": (lambda: [mesh.sphere("disc", WHITE_MTL, (0, 0, 0), 6, 24, 12)] + [
        mesh.box(f"ray_{i}", WHITE_MTL, lo, hi) for i, (lo, hi) in enumerate((
            ((7, -1, -1), (11, 1, 1)), ((-11, -1, -1), (-7, 1, 1)), ((-1, 7, -1), (1, 11, 1)), ((-1, -11, -1), (1, -7, 1)),
            ((-1, -1, 7), (1, 1, 11)), ((-1, -1, -11), (1, 1, -7))))] + x_arrow("direction", RED_MTL, 12, 14, 1.2), "the sun"),
    "models/editor/dmx/overlay_helper_mesh.obj": (lambda: [mesh.box("plate", WHITE_MTL, (-0.5, -8, -8), (0, 8, 8))] + x_arrow("facing", RED_MTL, 0, 8, 0.75), "the overlay"),
    "models/editor/dmx/sky_camera_mesh.obj": (lambda: [mesh.box("body", BLUE_MTL, (-8, -5, -6), (8, 5, 6)),
                                                       mesh.along_x(mesh.cylinder("lens", WHITE_MTL, (0, 0, 8), 16, 3, segments=16, radius_top=6))], "the sky camera"),
    # error.vmdl has no material remap, so the mesh names the material by its path
    "models/dev/dmx/mesh/error_mesh.obj": (lambda: [mesh.box("bar", "materials/error", (-4, -6, 14), (4, 6, 48)),
                                                    mesh.box("dot", "materials/error", (-4, -6, 0), (4, 6, 9))], "the error model"),
    "models/editor/dmx/mesh/arrow.obj": (lambda: arrow(RED_MTL), "the arrow"),
    "models/editor/dmx/skybox_reference_mesh.obj": (lambda: [mesh.box("cube", BLUE_MTL, (-6, -6, -6), (6, 6, 6)),
                                                             mesh.cylinder("up", WHITE_MTL, (0, 0, 6), 14, 3, segments=16, radius_top=0)] + x_arrow("forward", RED_MTL, 6, 10, 1), "the skybox reference"),
}


def paper_grain(size=256):
    # White specks of uneven strength; each is averaged with its neighbours around the edges, so the image tiles
    n = np.random.default_rng(7).random((size, size))
    n = (n + np.roll(n, 1, 0) + np.roll(n, 1, 1) + np.roll(n, (1, 1), (0, 1))) / 4
    img = np.full((size, size, 4), 255, dtype=np.uint8)
    img[..., 3] = np.clip((n - 0.25) * 510, 0, 255).astype(np.uint8) & 0xF0
    return img

ASSETS = {
    # A light grey, 0.6 linear, not white: the minimal template's plane and boxes (default.vmat under their tints) match
    # s&box at that albedo in direct sun and in shade alike, with its sky and the city's own textures matching as they are
    "materials/default/default_color.tga": tex(lambda: im.flat(16, (204, 204, 204))),
    "materials/default/default.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/default/default_ao.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/default/default_mask.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/default/default_trans.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/default/default_detailmask.tga": tex(lambda: im.flat(16, WHITE)),
    # Mid-grey, as the MIT Material.CommonInputs.hlsl declares TextureRoughness Default(0.5).
    "materials/default/default_rough.tga": tex(lambda: im.flat(16, GREY)),
    "materials/default/default_black_mask.tga": tex(lambda: im.flat(16, BLACK)),
    "materials/default/default_metal.tga": tex(lambda: im.flat(16, BLACK)),
    "materials/default/default_gloss.tga": tex(lambda: im.flat(16, BLACK)),
    "materials/default/default_blend.tga": tex(lambda: im.flat(16, BLACK)),
    "materials/default/default_height.tga": tex(lambda: im.flat(16, GREY)),
    "materials/default/default_normal.tga": tex(lambda: im.flat(16, FLAT_NORMAL)),
    "materials/default/default_noise.tga": tex(lambda: im.noise(64, 7)),
    "materials/dev/white_color.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/tools/toolsblack_color.tga": tex(lambda: im.flat(16, BLACK)),
    "materials/frtbox/placeholder_color.tga": tex(placeholder),

    # Dev grids and measurement sheets: our own designs, in the customary greys and orange.
    "dev/helper/testgrid_color.tga": tex(lambda: im.grid(512, 16, (140, 140, 140), (118, 118, 118), (84, 84, 84), 4, "FRTBOX", (84, 84, 84))),
    "materials/dev/gray_grid_8_color.tga": tex(lambda: im.border(im.grid(256, 8, (128, 128, 128), (100, 100, 100)), (80, 80, 80), 2)),
    "materials/dev/gray_grid_4_color.tga": tex(lambda: im.border(im.grid(256, 4, (128, 128, 128), (100, 100, 100)), (80, 80, 80), 2)),
    "materials/dev/black_grid_8_color.tga": tex(lambda: im.border(im.grid(256, 8, (28, 28, 28), (60, 60, 60)), (80, 80, 80), 2)),
    "materials/dev/dev_measuregeneric01_color.tga": tex(lambda: im.measure(512, (214, 128, 52), (176, 98, 36), (92, 52, 24), (60, 32, 12))),
    "materials/dev/dev_measuregeneric01b_color.tga": tex(lambda: im.measure(512, (150, 150, 150), (120, 120, 120), (64, 64, 64), (40, 40, 40))),
    "materials/dev/primary_white_color.tga": tex(dev_primary((232, 232, 232))),
    "materials/dev/primary_red_color.tga": tex(dev_primary((200, 56, 56))),
    "materials/dev/primary_green_color.tga": tex(dev_primary((56, 160, 80))),
    "materials/dev/primary_blue_color.tga": tex(dev_primary((56, 100, 200))),
    "materials/dev/sky_helper_color.tga": tex(dev_primary((120, 176, 232))),
    "materials/dev/reflectivity_30_color.tga": tex(reflectivity(30)),
    "materials/dev/reflectivity_50_color.tga": tex(reflectivity(50)),
    "materials/dev/reflectivity_40b_color.tga": tex(reflectivity(40, True)),
    "materials/dev/reflectivity_50b_color.tga": tex(reflectivity(50, True)),
    "materials/dev/reflectivity_70b_color.tga": tex(reflectivity(70, True)),
    "textures/dev/checkerboard.tga": tex(lambda: im.checker(256, 8, (255, 255, 255), (0, 0, 0))),
    # As s&box shows its dev floor: neutral dark grey, a light line at each tile's edge and fainter ones dividing it 4 by 4
    "textures/dev/simple/floor_simple_128_color.tga": tex(lambda: dev_floor((98, 96, 93), (130, 129, 130), (170, 170, 168))),
    "textures/dev/simple/floor_simple_128_rough.tga": tex(lambda: dev_floor((210, 210, 210), (222, 222, 222), (235, 235, 235))),
    "textures/dev/simple/wall_simple_128_color.tga": tex(lambda: im.lines(im.flat(256, (190, 182, 168)), 128, (150, 144, 132), 2)),
    "textures/dev/simple/simple_tint_128_mask.tga": tex(lambda: im.flat(16, WHITE)),
    "materials/dev/simple/simple_tile_color.png": tex(lambda: im.border(im.grid(256, 2, (200, 200, 196), (170, 170, 166)), (150, 150, 146), 3)),
    "materials/dev/simple/simple_tile_rough.png": tex(lambda: im.lines(im.flat(256, (160, 160, 160)), 128, (235, 235, 235), 3)),
    "materials/tools/new/nodraw_color.png": tex(tool_texture((232, 200, 40), "NODRAW", (200, 170, 30))),
    "materials/tools/new/trigger_color.png": tex(tool_texture((232, 120, 40), "TRIGGER")),
    "materials/tools/new/trigger_trans.png": tex(lambda: im.flat(16, GREY)),
    "textures/water/splashwake1.png": tex(foam_wake),

    "materials/skybox/skybox_day_01.exr": sky(skies.day, 1024),
    "materials/skybox/skybox_sunrise_01.exr": sky(skies.sunrise, 1024),
    "materials/skybox/skybox_dark_01.exr": sky(skies.dark, 1024),
    "materials/skybox/light_test_sky_sunny02.exr": sky(lambda w: skies.sunny(w, hazy=True), 1024),
    "materials/skybox/light_test_sky_sunny03.exr": sky(skies.sunny, 1024),
    "materials/skybox/skybox_overcast_01.exr": sky(lambda w: skies.overcast(w), 512),
    "materials/skybox/overcast_soil_puresky_4k.exr": sky(lambda w: skies.overcast(w, (0.9, 0.95, 1.05), 0.7), 512),
    "materials/skybox/skybox_studio_01.exr": sky(lambda w: skies.studio(w), 512),
    "materials/skybox/skybox_studio_02.exr": sky(lambda w: skies.studio(w, warm=True), 512),
    "materials/skybox/skybox_workshop.exr": sky(skies.workshop, 512),
    "textures/cubemaps/default.exr": sky(lambda w: skies.studio(w), 256),
    "textures/cubemaps/default2.exr": sky(lambda w: skies.day(w, sun=False), 256),
    "dev/env_cubemap_black.exr": sky(skies.black, 32),

    "models/dev/plane_blend.obj": blend_plane,
    "models/frtbox/mannequin/mannequin.obj": mannequin,
    **{rel: helper(build, what) for rel, (build, what) in HELPERS.items()},

    "sounds/editor/success.wav": wav(sounds.success),
    "sounds/editor/fail.wav": wav(sounds.fail),
    "sounds/editor/exported.wav": wav(sounds.exported),

    # Gizmo sprites the engine and editor draw by path, rendered from Material Symbols Outlined (Apache-2.0).
    **{f"materials/gizmo/{name}.png": gizmo(cp) for name, cp in {
        "downloads": 0xF090, "tracked_object": 0xE55C, "spotlight": 0xE25F, "sound": 0xE050, "spring": 0xE94D,
        "navmeshagent": 0xE536, "soundscape": 0xE049, "particles": 0xE6DD, "lpv": 0xE3A5, "directionallight": 0xE430,
        "ui": 0xE66A, "audiolistener": 0xE023, "camera": 0xE04B, "charactercontroller": 0xE92C, "spawnpoint": 0xF0C6,
        "pinned": 0xF10D, "hinge": 0xE250, "slider": 0xE260, "pointlight": 0xE90F, "decal": 0xE421, "2dskybox": 0xE564,
        "text_renderer": 0xE262, "volumetricfogvolume": 0xE818, "anchor": 0xF1CD, "hand": 0xE925,
    }.items()},
    **{f"tools/images/common/{name}.png": gizmo(cp, 32) for name, cp in {"busy": 0xEA5B, "save": 0xE161, "open": 0xE2C8}.items()},
    **{f"tools/images/assettypes/{name}_{size}.png": gizmo(cp, px) for name, cp in {
        "model": 0xF720, "material": 0xE40A, "texture": 0xE421, "shader": 0xE86F, "shadergraph": 0xE97A,
        "shaderfunction": 0xE24A, "sound": 0xE050, "animgraph": 0xE71C, "particles": 0xE6DD, "physics": 0xE574,
        "map": 0xE55B, "image": 0xE3F4, "mesh": 0xE9FE, "text": 0xE873, "generic": 0xE24D,
    }.items() for size, px in (("lg", 128), ("sm", 32))},
    # Cursors: the scene view's while rotating the camera (centred, as an eye has no tip), and the eyedropper's. The editor
    # sets eyedropper_centered (the eyedropper tool, the work plane picker, the gradient editor), whose hotspot Qt puts at
    # the centre, so the dropper's tip is drawn there; eyedropper (the colour sampler's, commented out upstream) is the
    # whole glyph, its tip at the bottom-left corner, for a caller that gives that hotspot.
    "tools/images/scene_view/cursor_eye.png": gizmo(0xE8F4, 32),
    "tools/images/cursors/eyedropper.png": gizmo(0xE3B8, 32),
    "tools/images/cursors/eyedropper_centered.png": tip_centred_cursor(0xE3B8, 32),
    **{f"materials/tools/terrain/brushes/{name}.png": tex(lambda kind=kind: toolicons.terrain_brush(kind)) for name, kind in toolicons.TERRAIN_BRUSHES.items()},
}
ASSETS.update(toolicons.assets(glyph_image))
ASSETS.update(decals.assets(tex))
ASSETS.update(effects.assets())
ASSETS.update(cookies.assets())
ASSETS.update(devmaterials.assets(tex, reflectivity, dev_floor))
ASSETS["materials/skybox/tests/src/lightingtest_default.exr"] = sky(skies.sunny, 512)
# The colour pickers' alpha checkerboard: the editor names it "/image/transparent-small.png" and the Qt glue finds it here.
ASSETS["tools/images/image/transparent-small.png"] = tex(toolicons.transparent_checker)
# The grain the developer console's panels lay over their glass: upstream's menu styles name "/ui/panel-paper.png", and
# the image it names there is the platform menu's art.
ASSETS["ui/panel-paper.png"] = tex(paper_grain)

# Drawn with floating-point maths, whose last bit can land differently on another machine.
EFFECTS = set(effects.assets()) | set(cookies.assets()) | set(devmaterials.assets(tex, reflectivity, dev_floor))

# Gizmo sprites and tool images are glyph renders or resampled drawings, so their bytes depend on the FreeType build.
RENDERED = tuple(p for p in ASSETS if p.startswith(("materials/gizmo/", "tools/images/")))
# Of those, the drawings and plain images of ours carry no glyph.
DRAWN = {f"tools/images/{rel}" for rel in toolicons.DRAWN} | {"tools/images/image/transparent-small.png"}

OWNER = "engine/Tools/CoreContent/generate.py"
MATERIAL_SYMBOLS = "glyphs of Material Symbols Outlined (https://github.com/google/material-design-icons, commit 10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7) rendered by " + OWNER


def provenance_entries():
    return [provenance.entry(f"game/core/{rel}", MATERIAL_SYMBOLS, "Google LLC", "Apache-2.0") if rel in RENDERED and rel not in DRAWN
            else provenance.entry(f"game/core/{rel}", f"original work, generated by {OWNER}", "f&rtbox contributors", "MIT")
            for rel in ASSETS]


def generate(root, only=None):
    for rel, build in ASSETS.items():
        if only and not any(rel.startswith(o) for o in only):
            continue
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        build(path)


def wav_samples(path):
    with wave.open(path) as w:
        return w.getparams()[:3], np.frombuffer(w.readframes(w.getnframes()), "<i2").astype(int)


def obj_numbers(path):
    text = open(path, encoding="utf-8").read()
    return re.sub(r"-?\d+\.\d+", "#", text), np.array([float(x) for x in re.findall(r"-?\d+\.\d+", text)])


def pixels(path):
    if path.endswith(".exr"):
        return np.rint(exr.read(path) * 255).astype(int)
    return np.asarray(Image.open(path), int)


def same(rel, a, b):
    ext = os.path.splitext(rel)[1]
    if rel in EFFECTS:
        x, y = pixels(a), pixels(b)
        return x.shape == y.shape and np.abs(x - y).max() <= (3 if ext == ".jpg" else 1)  # a JPEG is also its encoder's
    if rel in RENDERED:
        x, y = Image.open(a), Image.open(b)
        return x.size == y.size and x.mode == y.mode and np.abs(np.asarray(x, int) - np.asarray(y, int)).max() <= 8
    if ext == ".exr":
        x, y = exr.read(a), exr.read(b)
        return x.shape == y.shape and np.allclose(x, y, rtol=2e-3, atol=1e-4)
    if ext == ".wav":
        (pa, sa), (pb, sb) = wav_samples(a), wav_samples(b)
        return pa == pb and len(sa) == len(sb) and np.abs(sa - sb).max() <= 2
    if ext == ".obj":
        (ta, na), (tb, nb) = obj_numbers(a), obj_numbers(b)
        return ta == tb and na.shape == nb.shape and np.abs(na - nb).max() <= 0.0011
    if rel == "textures/water/splashwake1.png":
        x, y = Image.open(a), Image.open(b)
        return x.size == y.size and x.mode == y.mode and np.abs(np.asarray(x, int) - np.asarray(y, int)).max() <= 1
    if rel.startswith("decals/"):
        # Their pixels are exact; how a PNG packs them is the zlib build's
        x, y = Image.open(a), Image.open(b)
        return x.mode == y.mode and np.array_equal(np.asarray(x), np.asarray(y))
    return filecmp.cmp(a, b, shallow=False)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--check", action="store_true", help="regenerate into a temp folder and compare with game/core")
    ap.add_argument("only", nargs="*", help="path prefixes under game/core to generate (default: everything)")
    args = ap.parse_args()
    if not args.check:
        generate(CORE, args.only)
        provenance.update(OWNER, provenance_entries())
        print("wrote " + ("everything" if not args.only else ", ".join(args.only)) + " under game/core, and their provenance")
        return
    with tempfile.TemporaryDirectory() as tmp:
        generate(tmp, args.only)
        bad = [rel for rel in ASSETS
               if (not args.only or any(rel.startswith(o) for o in args.only))
               and not (os.path.exists(os.path.join(CORE, rel)) and same(rel, os.path.join(tmp, rel), os.path.join(CORE, rel)))]
    for rel in bad:
        print(f"differs: game/core/{rel}")
    if not provenance.is_current(OWNER, provenance_entries()):
        print("asset_provenance.json: the entries for generated files are out of date; run generate.py")
        bad.append("provenance")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
