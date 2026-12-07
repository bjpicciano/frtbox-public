# Upstream's images were Facepunch's and Valve's art and are not in the tree. White on transparent with a dark outline: the editor tints nothing it draws from a file and draws on its dark theme.
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

G = {
    "account_tree": 0xE97A, "add_box": 0xE146, "ads_click": 0xE762, "adjust": 0xE39E, "align_horizontal_center": 0xE00F,
    "align_horizontal_left": 0xE00D, "align_horizontal_right": 0xE010, "align_vertical_bottom": 0xE015,
    "align_vertical_top": 0xE00C, "all_inclusive": 0xEB3D, "animation": 0xE71C, "arrow_back": 0xE5C4,
    "arrow_downward": 0xE5DB, "arrow_drop_down": 0xE5C5, "arrow_forward": 0xE5C8, "arrow_upward": 0xE5D8,
    "attach_file": 0xE226, "bolt": 0xEA0B, "cable": 0xEFE6, "call_merge": 0xE0B3, "call_split": 0xE0B6, "category": 0xE574,
    "change_history": 0xE86B, "chevron_right": 0xE409, "circle": 0xEF4A, "close": 0xE14C, "compare": 0xE3B9,
    "compress": 0xE94D, "content_copy": 0xE14D, "content_cut": 0xE14E, "content_paste": 0xE14F, "conversion_path": 0xF0C1,
    "crop_free": 0xE3C2, "crop_square": 0xE3C1, "cut": 0xF08B, "deployed_code": 0xF720, "description": 0xE873,
    "edit": 0xE150, "expand": 0xE94F, "expand_more": 0xE5CF, "filter_center_focus": 0xE3DC, "filter_none": 0xE3E0,
    "fit_screen": 0xEA10, "flip_to_back": 0xE882, "flip_to_front": 0xE883, "format_align_justify": 0xE235,
    "format_color_fill": 0xE23A, "format_paint": 0xE243, "gradient": 0xE3E9, "grid_4x4": 0xF016, "grid_on": 0xE3EC,
    "head_mounted_device": 0xF4C5, "healing": 0xE3F3, "height": 0xEA16, "hide_source": 0xF023, "home": 0xE88A,
    "image": 0xE251, "ink_eraser": 0xE6D0, "insert_drive_file": 0xE06F, "landscape": 0xE3F7, "layers": 0xE53B,
    "linear_scale": 0xE260, "link": 0xE157, "link_off": 0xE16F, "loop": 0xE028, "merge": 0xEB98, "my_location": 0xE1B3,
    "note_add": 0xE89C, "opacity": 0xE91C, "open_in_full": 0xF1CE, "open_in_new": 0xE895, "open_with": 0xE89F,
    "pentagon": 0xEB50, "photo_size_select_large": 0xE433, "picture_in_picture": 0xE8AA, "public": 0xE80B,
    "push_pin": 0xF10D, "remove": 0xE15B, "rotate_left": 0xE419, "rotate_right": 0xE41A, "rounded_corner": 0xE920,
    "route": 0xEACD, "save_as": 0xEB60, "schema": 0xE4FD, "settings": 0xE8B8, "settings_backup_restore": 0xE8BA,
    "skeleton": 0xF899, "skip_next": 0xE044, "skip_previous": 0xE045, "sticky_note_2": 0xF1FC, "straighten": 0xE41C,
    "subdirectory_arrow_right": 0xE5DA, "swap_vert": 0xE0C3, "texture": 0xE421, "timeline": 0xE922, "touch_app": 0xE913,
    "transform": 0xE428, "trip_origin": 0xE57B, "view_week": 0xE8F3, "visibility": 0xE417, "visibility_off": 0xE8F5,
    "warning": 0xE002, "width": 0xF730,
}

# Path under tools/images -> glyph name, or (glyph name, degrees anticlockwise, opacity).
GLYPHS = {
    "common/new.png": "note_add", "common/copy.png": "content_copy", "common/cut.png": "content_cut",
    "common/paste.png": "content_paste", "common/edit.png": "edit", "common/home.png": "home",
    "common/document_sm.png": "description", "common/icon_warning_sm.png": "warning", "common/image_sm_bw.png": "image",
    "common/virtual_reality.png": "head_mounted_device",
    # An asset type that names no icon of its own (AssetType.Init's fallback)
    "assettypes/dmx_lg.png": "insert_drive_file", "assettypes/dmx_sm.png": "insert_drive_file",
    # Asset browser tags (AssetSystem.Tags.cs)
    "assetbrowser/asset_badges/asset_is_trivial_child.png": "subdirectory_arrow_right",
    "assetbrowser/asset_badges/asset_unreferenced_by_content.png": "link_off",
    "assetbrowser/asset_badges/asset_with_no_content.png": "hide_source",
    "assetbrowser/asset_badges/vmat_alphatest.png": "texture", "assetbrowser/asset_badges/vmat_blend.png": "gradient",
    "assetbrowser/asset_badges/vmat_decal.png": "sticky_note_2", "assetbrowser/asset_badges/vmat_tools_nodraw.png": "visibility_off",
    "assetbrowser/asset_badges/vmat_translucent.png": "opacity",
    "animgraph_editor/search_result_node.png": "schema", "animgraph_editor/single_frame_icon.png": "animation",
    "modeldoc_editor/preview_outliner_bone.png": "skeleton", "modeldoc_editor/preview_outliner_attachment.png": "attach_file",
    "hammer/clipper_keep_front.png": "flip_to_front", "hammer/clipper_keep_back.png": "flip_to_back",
    "hammer/clipper_keep_both.png": "filter_none",
    "meshtools/additionals/settings.png": "settings",
    "meshtools/sub-tools/displacement_tool.png": "landscape", "meshtools/sub-tools/vertex_paint_tool.png": "format_paint",
    "meshtools/primitve_tools/create.png": "add_box", "meshtools/primitve_tools/block.png": "deployed_code",
    "meshtools/primitve_tools/cable.png": "cable", "meshtools/primitve_tools/polygon.png": "pentagon",
    "meshtools/move_modes/move-position.png": "open_with", "meshtools/move_modes/pivot_tool.png": "my_location",
    "meshtools/move_modes/resize.png": "crop_free", "meshtools/move_modes/rotate.png": "rotate_right",
    "meshtools/move_modes/scale.png": "open_in_full", "meshtools/move_modes/shear.png": "transform",
    "meshtools/pivot_tools/previous.png": "skip_previous", "meshtools/pivot_tools/next.png": "skip_next",
    "meshtools/pivot_tools/clear.png": "close", "meshtools/pivot_tools/center.png": "filter_center_focus",
    "meshtools/pivot_tools/world_origin.png": "public",
    "meshtools/object_selection_buttons/set_origin_to_pivot.png": "my_location",
    "meshtools/object_selection_buttons/center_origin.png": "filter_center_focus",
    "meshtools/object_selection_buttons/merge_meshes.png": "merge",
    "meshtools/object_selection_buttons/merge_meshes_by_edge.png": "call_merge",
    "meshtools/object_selection_buttons/separate_mesh_components.png": "category",
    "meshtools/object_selection_buttons/flip_faces.png": "swap_vert",
    "meshtools/object_selection_buttons/bake_scale.png": "photo_size_select_large",
    "meshtools/object_selection_buttons/convert_to_mesh.png": "deployed_code",
    "meshtools/object_selection_buttons/save_to_model.png": "save_as",
    "meshtools/object_selection_buttons/mirror_tool.png": "compare",
    "meshtools/object_selection_buttons/boolean_tool.png": "join",
    "meshtools/vertex_tools/merge.png": "merge", "meshtools/vertex_tools/connect.png": "timeline",
    "meshtools/vertex_tools/bevel.png": "rounded_corner", "meshtools/vertex_tools/snap_to_vertex.png": "adjust",
    "meshtools/vertex_tools/weld_uvs.png": "link", "meshtools/vertex_tools/edge_cut_tool.png": "cut",
    "meshtools/edge_tool_button/dissolve.png": "ink_eraser", "meshtools/edge_tool_button/collapse.png": "compress",
    "meshtools/edge_tool_button/connect_1.png": "linear_scale", "meshtools/edge_tool_button/extend.png": "expand",
    "meshtools/edge_tool_button/merge_1.png": "merge", "meshtools/edge_tool_button/split.png": "call_split",
    "meshtools/edge_tool_button/snap_edge_to_edge.png": "align_horizontal_center",
    "meshtools/edge_tool_button/fill_hole.png": "format_color_fill", "meshtools/edge_tool_button/bridge.png": "conversion_path",
    "meshtools/edge_tool_button/hard_normals.png": "change_history", "meshtools/edge_tool_button/soft_normals.png": "circle",
    "meshtools/edge_tool_button/default_normals.png": "settings_backup_restore",
    "meshtools/edge_tool_button/weld_uvs.png": "link", "meshtools/edge_tool_button/select_loop.png": "all_inclusive",
    "meshtools/edge_tool_button/select_ring.png": "trip_origin", "meshtools/edge_tool_button/select_ribs.png": "view_week",
    "meshtools/edge_tool_button/select_path.png": "route", "meshtools/edge_tool_button/bevel_1.png": "rounded_corner",
    "meshtools/edge_tool_button/edge_cut_tool_1.png": "cut", "meshtools/edge_tool_button/edge_arch.png": "loop",
    "meshtools/edge_tool_button/quick_bevel.png": "bolt",
    "meshtools/face_tool/extract_faces.png": "content_copy", "meshtools/face_tool/detach_faces.png": "open_in_new",
    "meshtools/face_tool/combine_faces.png": "crop_square", "meshtools/face_tool/collapse_faces.png": "compress",
    "meshtools/face_tool/remove_bad_faces.png": "healing", "meshtools/face_tool/flip_all_faces.png": "swap_vert",
    "meshtools/face_tool/thicken_faces.png": "layers", "meshtools/face_tool/slice.png": "grid_4x4",
    "meshtools/face_tool/edge_cut_tool.png": "cut", "meshtools/face_tool/mirror_tool.png": "compare",
    "meshtools/face_tool/clipping_tool.png": "content_cut", "meshtools/face_tool/bridge_1.png": "conversion_path",
    "meshtools/face_tool/insert_face.png": "picture_in_picture",
    "meshtools/texture_tool_buttons/texture_align.png": "straighten",
    "meshtools/texture_tool_buttons/texture_scale.png": "photo_size_select_large",
    "meshtools/texture_tool_buttons/texture_shift.png": "open_with", "meshtools/texture_tool_buttons/texture_fit.png": "fit_screen",
    "meshtools/texture_tool_buttons/texture_justify.png": "format_align_justify",
    "meshtools/texture_tool_buttons/texture_hotspot.png": "ads_click",
    "meshtools/texture_tool_buttons/align_to_grid.png": "grid_on", "meshtools/texture_tool_buttons/align_to_face.png": "crop_square",
    "meshtools/texture_tool_buttons/align_to_view.png": "visibility", "meshtools/texture_tool_buttons/fit_both.png": "fit_screen",
    "meshtools/texture_tool_buttons/fit_x.png": "width", "meshtools/texture_tool_buttons/fit_y.png": "height",
    "meshtools/texture_tool_buttons/apply_by_hotspot.png": "ads_click",
    "meshtools/texture_tool_buttons/apply_by_hotspot_(per_face).png": "touch_app",
    "meshtools/texture_tool_buttons/fast_texture_tool.png": "bolt",
    "meshtools/texture_tool_buttons/justify_left.png": "align_horizontal_left",
    "meshtools/texture_tool_buttons/justify_right.png": "align_horizontal_right",
    "meshtools/texture_tool_buttons/justify_center.png": "align_horizontal_center",
    "meshtools/texture_tool_buttons/justify_top.png": "align_vertical_top",
    "meshtools/texture_tool_buttons/justify_bottom.png": "align_vertical_bottom",
    "meshtools/texture_tool_buttons/rotate_ccw.png": "rotate_left", "meshtools/texture_tool_buttons/rotate_cw.png": "rotate_right",
    "meshtools/texture_tool_buttons/scale_x_up.png": ("expand", 90, 1.0), "meshtools/texture_tool_buttons/scale_x_down.png": ("compress", 90, 1.0),
    "meshtools/texture_tool_buttons/scale_y_up.png": "expand", "meshtools/texture_tool_buttons/scale_y_down.png": "compress",
    "meshtools/texture_tool_buttons/shift_left.png": "arrow_back", "meshtools/texture_tool_buttons/shift_right.png": "arrow_forward",
    "meshtools/texture_tool_buttons/shift_up.png": "arrow_upward", "meshtools/texture_tool_buttons/shift_down.png": "arrow_downward",
    # Dock buttons (addons/tools/assets/styles/dockmanager.css)
    "dockmanager/close_button.png": "close", "dockmanager/close_button_dim.png": ("close", 0, 0.45),
    "dockmanager/restore_button.png": "filter_none", "dockmanager/pin_button.png": "push_pin",
    "dockmanager/tabs_menu_button.png": "arrow_drop_down", "dockmanager/maximize_button.png": "crop_square",
    "dockmanager/minimize_button.png": "remove",
    # Tree branches, a combo box's arrow and a tab's close button (qtreeview.css, qcombobox.css, qtabbar.css name them
    # "toolimages://image/...", which Qt resolves under the search path's image folder)
    "image/tree-closed.png": "chevron_right", "image/tree-open.png": "expand_more",
    "image/close_20.png": ("close", 0, 0.2), "image/close_100.png": "close",
}
G["join"] = 0xEAEB

# Sizes: tool buttons draw their image at 24 logical pixels and up (more on a scaled desktop); menus, badges and docks smaller.
SMALL = ("common/", "assetbrowser/", "assettypes/dmx_sm", "animgraph_editor/", "modeldoc_editor/", "dockmanager/", "image/")


def size_of(rel):
    return 128 if rel.endswith("_lg.png") else 32 if rel.startswith(SMALL) else 64


def outlined(mask, tone=None, opacity=1.0):
    size = mask.shape[0]
    outline = np.asarray(Image.fromarray((mask * 255).astype(np.uint8), "L").filter(ImageFilter.MaxFilter(5 if size >= 48 else 3)), float) / 255
    rgba = np.zeros((size, size, 4), np.uint8)
    t = mask if tone is None else mask * tone
    rgba[..., :3] = (t * 255)[..., None].astype(np.uint8)
    rgba[..., 3] = (np.maximum(mask, outline * 0.85) * opacity * 255).astype(np.uint8)
    return Image.fromarray(rgba, "RGBA")


def draw(size, paint, ss=4):
    s = size * ss
    dim, bright = Image.new("L", (s, s), 0), Image.new("L", (s, s), 0)
    dd, bd = ImageDraw.Draw(dim), ImageDraw.Draw(bright)
    dd.canvas, bd.canvas = dim, bright
    paint(dd, bd, s)
    down = lambda m: np.asarray(m.resize((size, size), Image.LANCZOS), float) / 255
    d, b = down(dim), down(bright)
    mask = np.clip(np.maximum(d, b), 0, 1)
    tone = np.where(mask > 0, np.clip((0.42 * d + b) / np.maximum(mask, 1e-6), 0, 1), 0)
    return outlined(mask, tone)


def cube(s):
    m, o, w = s * 0.14, s * 0.2, s * 0.52
    front = [(m, s - m - w), (m + w, s - m - w), (m + w, s - m), (m, s - m)]
    back = [(x + o, y - o) for x, y in front]
    return front, back


def cube_lines(d, s, width):
    front, back = cube(s)
    for i in range(4):
        d.line([front[i], front[(i + 1) % 4]], fill=255, width=width)
        d.line([back[i], back[(i + 1) % 4]], fill=255, width=width)
        d.line([front[i], back[i]], fill=255, width=width)


def selection_mode(kind):
    def paint(dim, bright, s):
        w = max(2, s // 28)
        front, back = cube(s)
        if kind == "object":
            bright.polygon(front, fill=255)
            bright.polygon([front[0], back[0], back[1], front[1]], fill=255)
            bright.polygon([front[1], back[1], back[2], front[2]], fill=255)
            dim.line(front + [front[0]], fill=0, width=w)
            return
        cube_lines(dim, s, w)
        if kind == "vertex":
            r = s * 0.075
            for x, y in front + back:
                bright.ellipse([x - r, y - r, x + r, y + r], fill=255)
        elif kind == "edge":
            bright.line([front[0], front[1]], fill=255, width=w * 4)
            bright.line([front[1], back[1]], fill=255, width=w * 4)
        elif kind == "face":
            bright.polygon(front, fill=255)
    return paint


def boolean(kind):
    def paint(dim, bright, s):
        r, cy = s * 0.3, s / 2
        a, b = (s * 0.36, cy), (s * 0.64, cy)
        box = lambda c: [c[0] - r, c[1] - r, c[0] + r, c[1] + r]
        w = max(2, s // 28)
        fa, fb = Image.new("L", (s, s), 0), Image.new("L", (s, s), 0)
        ImageDraw.Draw(fa).ellipse(box(a), fill=255)
        ImageDraw.Draw(fb).ellipse(box(b), fill=255)
        A, B = np.asarray(fa) > 0, np.asarray(fb) > 0
        result = {"union": A | B, "subtract": A & ~B, "intersect": A & B}[kind]
        bright.canvas.paste(Image.fromarray((result * 255).astype(np.uint8), "L"))
        dim.ellipse(box(a), outline=255, width=w)
        dim.ellipse(box(b), outline=255, width=w)
    return paint


# Viewport layouts (ViewportTools.Options.cs): the views as rectangles in a frame, x0, y0, x1, y1 in quarters.
LAYOUTS = {
    "split_single": [(0, 0, 4, 4)],
    "split_two_horizontal": [(0, 0, 2, 4), (2, 0, 4, 4)],
    "split_two_vertical": [(0, 0, 4, 2), (0, 2, 4, 4)],
    "split_two_right_one_left": [(0, 0, 2, 4), (2, 0, 4, 2), (2, 2, 4, 4)],
    "split_two_left_one_right": [(0, 0, 2, 2), (0, 2, 2, 4), (2, 0, 4, 4)],
    "split_two_bottom_one_top": [(0, 0, 4, 2), (0, 2, 2, 4), (2, 2, 4, 4)],
    "split_two_top_one_bottom": [(0, 0, 2, 2), (2, 0, 4, 2), (0, 2, 4, 4)],
    "split_four_way": [(0, 0, 2, 2), (2, 0, 4, 2), (0, 2, 2, 4), (2, 2, 4, 4)],
}


def layout(cells):
    def paint(dim, bright, s):
        m, q, w = s * 0.1, s * 0.8 / 4, max(2, s // 24)
        for x0, y0, x1, y1 in cells:
            bright.rectangle([m + x0 * q, m + y0 * q, m + x1 * q, m + y1 * q], outline=255, width=w)
    return paint


def dropdown_corner(dim, bright, s):
    bright.polygon([(s * 0.95, s * 0.45), (s * 0.95, s * 0.95), (s * 0.45, s * 0.95)], fill=255)


DRAWN = {
    "meshtools/sub-tools/object_selection.png": selection_mode("object"),
    "meshtools/sub-tools/vertex_tool.png": selection_mode("vertex"),
    "meshtools/sub-tools/edge_tool.png": selection_mode("edge"),
    "meshtools/sub-tools/face_tool.png": selection_mode("face"),
    "meshtools/boolean/union.png": boolean("union"),
    "meshtools/boolean/subtract.png": boolean("subtract"),
    "meshtools/boolean/intersect.png": boolean("intersect"),
    **{f"qcontrols/{name}.png": layout(cells) for name, cells in LAYOUTS.items()},
    "common/dropdown_menu_diagonal.png": dropdown_corner,
}


def transparent_checker():
    img = np.zeros((16, 16, 3), np.uint8)
    for y in range(16):
        for x in range(16):
            img[y, x] = 204 if ((x // 8) + (y // 8)) % 2 else 153
    return img


def glyph_build(glyph_image, spec, size):
    name, degrees, opacity = (spec, 0, 1.0) if isinstance(spec, str) else spec
    def build(path):
        img = glyph_image(G[name], size)
        if degrees:
            img = img.rotate(degrees)
        if opacity < 1.0:
            a = np.asarray(img).copy()
            a[..., 3] = (a[..., 3] * opacity).astype(np.uint8)
            img = Image.fromarray(a, "RGBA")
        img.save(path, optimize=True)
    return build


def drawn_build(paint, size):
    def build(path):
        draw(size, paint).save(path, optimize=True)
    return build


def assets(glyph_image):
    out = {f"tools/images/{rel}": glyph_build(glyph_image, spec, size_of(rel)) for rel, spec in GLYPHS.items()}
    out.update({f"tools/images/{rel}": drawn_build(paint, size_of(rel)) for rel, paint in DRAWN.items()})
    return out


def terrain_brush(kind, size=256):
    y, x = np.mgrid[0:size, 0:size]
    r = np.hypot(x - (size - 1) / 2, y - (size - 1) / 2) / (size / 2)
    rng = np.random.default_rng({"brush1": 1, "brush2": 2, "brush3": 3}.get(kind, 0))
    if kind.startswith("circle"):
        hardness = {"circle_soft": 0.0, "circle": 0.5, "circle_hard": 0.9}[kind]
        v = np.clip((1 - r) / max(1e-6, 1 - hardness), 0, 1)
        v = v * v * (3 - 2 * v)
    elif kind == "hill":
        v = np.clip(np.cos(np.minimum(r, 1) * np.pi) * 0.5 + 0.5, 0, 1)
    else:
        noise = np.zeros((size, size))
        for cells, weight in ((8, 0.5), (16, 0.3), (32, 0.2)):
            n = rng.random((cells + 1, cells + 1))
            noise += weight * np.asarray(Image.fromarray((n * 255).astype(np.uint8), "L").resize((size, size), Image.BICUBIC), float) / 255
        base = np.clip(1 - r, 0, 1)
        v = np.clip(base * (0.4 + noise * 1.2) - 0.1, 0, 1)
        v = np.where(r >= 1, 0, v)
    return (v * 255).astype(np.uint8)[..., None]


TERRAIN_BRUSHES = {
    "1_circle": "circle_soft", "2_circle": "circle", "3_circle": "circle_hard",
    "4_brush1": "brush1", "5_brush2": "brush2", "6_brush3": "brush3", "7_hill": "hill",
}
