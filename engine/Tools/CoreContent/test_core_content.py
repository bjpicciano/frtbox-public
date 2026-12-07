import importlib.util, json, os, re, subprocess, sys, unittest, wave
import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import generate, kenney_sounds  # noqa: E402
from corecontent import decals, effects, exr, provenance, skies, sounds  # noqa: E402

CORE = generate.CORE
REPO = generate.REPO


def has(module):
    return importlib.util.find_spec(module) is not None


def core(rel):
    return os.path.join(CORE, rel)


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def obj_objects(rel):
    blocks, name = {}, None
    for line in read(core(rel)).splitlines():
        if line.startswith("o "):
            name = line[2:].strip()
            blocks[name] = []
        elif line.startswith("v "):
            blocks[name].append([float(x) for x in line.split()[1:4]])
    return {k: np.array(v) for k, v in blocks.items()}


def engine_space(v):
    return np.stack([v[:, 2], v[:, 0], v[:, 1]], axis=1)


class Images(unittest.TestCase):
    paths = [p for p in generate.ASSETS if p.endswith((".tga", ".png"))]

    def test_dimensions_and_modes(self):
        for rel in self.paths:
            if rel in effects.SHEETS:  # a flipbook is as many frames wide and high as its .vtex says
                continue
            with self.subTest(rel):
                img = Image.open(core(rel))
                img.load()
                w, h = img.size
                self.assertEqual(w, h)
                self.assertEqual(w & (w - 1), 0, "power of two")
                self.assertIn(img.mode, ("RGB", "RGBA", "L"))
                if rel.endswith(".tga"):
                    self.assertIn(img.mode, ("RGB", "RGBA"), "TGA is written as colour")

    def test_flat_defaults(self):
        expect = {"default_color": 204, "default": 255, "default_ao": 255, "default_mask": 255, "default_trans": 255, "default_detailmask": 255,
                  "default_rough": 128, "default_black_mask": 0, "default_metal": 0, "default_gloss": 0, "default_blend": 0, "default_height": 128}
        for name, value in expect.items():
            with self.subTest(name):
                a = np.asarray(Image.open(core(f"materials/default/{name}.tga")))
                self.assertTrue((a == value).all())

    def test_flat_normal_is_unit_and_points_out(self):
        a = np.asarray(Image.open(core("materials/default/default_normal.tga")), float)
        n = a / 255 * 2 - 1
        self.assertTrue(np.allclose(np.linalg.norm(n, axis=-1), 1, atol=0.01))
        self.assertTrue((n[..., 2] > 0.99).all())

    def test_reflectivity_matches_its_name(self):
        for pct in (30, 50):
            a = np.asarray(Image.open(core(f"materials/dev/reflectivity_{pct}_color.tga")), float) / 255
            centre_free = a[16:64, 16:64, 0]  # away from the label and border
            lin = np.where(centre_free <= 0.04045, centre_free / 12.92, ((centre_free + 0.055) / 1.055) ** 2.4)
            self.assertAlmostEqual(float(lin.mean()), pct / 100, delta=0.01)

    def test_dev_floor_has_four_major_cells_of_four(self):
        # Measured on sbox-scenestaging's terrain floor: a major line every quarter of a face, a fainter one every sixteenth.
        a = np.asarray(Image.open(core("textures/dev/simple/floor_simple_128_color.tga")), float)[..., 0]
        size = a.shape[0]
        row = a[size // 32]  # through the middle of the first row of fine cells
        base = float(np.median(row))
        lit = row > base + 4
        starts = [x for x in range(size) if lit[x] and (x == 0 or not lit[x - 1])]
        self.assertEqual(len(starts), 17, f"a line at each sixteenth and at both edges ({starts})")
        majors = [x for x in starts if row[x] > base + (row.max() - base) * 0.75]
        self.assertEqual(majors, [0, size // 4 - 3, size // 2 - 3, 3 * size // 4 - 3, size - 3], "majors at the edges and every quarter")

    def test_gizmos_have_transparency(self):
        for rel in self.paths:
            if rel.startswith("materials/gizmo/"):
                with self.subTest(rel):
                    a = np.asarray(Image.open(core(rel)))
                    self.assertEqual(a.shape[2], 4)
                    self.assertEqual(a[0, 0, 3], 0, "corner is transparent")
                    self.assertGreater((a[..., 3] > 128).mean(), 0.03, "the glyph is drawn")


@unittest.skipUnless(has("OpenEXR"), "OpenEXR not installed")
class Skies(unittest.TestCase):
    def load(self, rel):
        import OpenEXR
        with OpenEXR.File(core(rel)) as f:
            ch = f.parts[0].channels
            if "RGB" in ch:
                return ch["RGB"].pixels.astype(np.float32)
            return np.stack([ch[c].pixels for c in "RGB"], axis=-1).astype(np.float32)

    def test_panoramas(self):
        for rel in [p for p in generate.ASSETS if p.endswith(".exr") and p not in effects.SHEETS]:
            with self.subTest(rel):
                rgb = self.load(rel)
                h, w, c = rgb.shape
                self.assertEqual((w, c), (2 * h, 3), "2:1 equirectangular RGB")
                self.assertTrue(np.isfinite(rgb).all())
                self.assertGreaterEqual(rgb.min(), 0)
                if "black" not in rel:
                    up, down = rgb[: h // 8].mean(), rgb[-h // 8:].mean()
                    self.assertGreater(up, down, "the sky is brighter than the ground")

    def test_layout_turns_right_toward_minus_y(self):
        # An asymmetric marker written and read back through the EXR files catches a mirrored or flipped panorama.
        import tempfile
        d = skies.directions(64)
        np.testing.assert_allclose(d[16, 32], (1, 0, 0), atol=0.1)    # centre column looks forward
        np.testing.assert_allclose(d[16, 48], (0, -1, 0), atol=0.1)   # three quarters across: right
        np.testing.assert_allclose(d[16, 16], (0, 1, 0), atol=0.1)    # one quarter across: left
        self.assertGreater(d[0, 0, 2], 0.99)                          # top row: up
        marker = skies.add_sun(skies.black(256), skies.directions(256), skies.sun_dir(30, -90), np.array([100.0, 0, 0]), (0, 0, 0), 0)
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "marker.exr")
            exr.write(path, marker)
            import OpenEXR
            with OpenEXR.File(path) as f:
                ch = f.parts[0].channels
                red = ch["RGB"].pixels[..., 0] if "RGB" in ch else ch["R"].pixels
        y, x = np.unravel_index(np.argmax(red), red.shape)
        self.assertGreater(x, 256 * 0.6, "a marker to the right (-Y) lands right of centre")
        self.assertLess(y, 128 / 2, "and above the horizon")

    def test_shipped_suns_sit_where_their_azimuth_says(self):
        rgb = self.load("materials/skybox/skybox_day_01.exr")  # sun at azimuth +35, toward +Y (left)
        y, x = np.unravel_index(np.argmax(rgb[..., 0]), rgb.shape[:2])
        self.assertLess(x, rgb.shape[1] / 2)

    def test_sun_skies_are_hdr(self):
        for rel in ("materials/skybox/skybox_day_01.exr", "materials/skybox/skybox_sunrise_01.exr"):
            with self.subTest(rel):
                rgb = self.load(rel)
                self.assertGreater(rgb.max(), 50, "a sun disk far brighter than the sky")
                self.assertLess(np.median(rgb), 2)


@unittest.skipUnless(has("trimesh"), "trimesh not installed")
class Meshes(unittest.TestCase):
    def parts(self, rel):
        import trimesh
        scene = trimesh.load(core(rel), process=False, split_object=True, group_material=False, force="scene")
        return scene.geometry

    def test_parts_are_closed_with_outward_normals_and_unit_uvs(self):
        for rel in ("models/frtbox/mannequin/mannequin.obj", *generate.HELPERS):
            for name, g in self.parts(rel).items():
                with self.subTest(f"{rel}:{name}"):
                    normals = np.asarray(g.vertex_normals)
                    self.assertTrue(np.allclose(np.linalg.norm(normals, axis=1), 1, atol=1e-3))
                    # Every part is convex, so each vertex normal points away from the part's centre.
                    self.assertTrue((np.einsum("ij,ij->i", normals, g.vertices - g.vertices.mean(axis=0)) > 0).all())
                    uv = np.asarray(g.visual.uv)
                    self.assertTrue(((uv >= 0) & (uv <= 1)).all())
                    welded = g.copy()
                    welded.merge_vertices(merge_tex=True, merge_norm=True)
                    self.assertTrue(welded.is_watertight, "closed")
                    self.assertTrue(welded.is_winding_consistent)
                    self.assertGreater(welded.volume, 0, "faces wind outward")

    def bounds(self, rel):
        v = np.concatenate([engine_space(np.asarray(g.vertices)) for g in self.parts(rel).values()])
        return v.min(axis=0), v.max(axis=0)

    def test_mannequin_stands_72_units_facing_x(self):
        lo, hi = self.bounds("models/frtbox/mannequin/mannequin.obj")
        self.assertAlmostEqual(lo[2], 0, places=2)
        self.assertAlmostEqual(hi[2], 71.5, places=2)
        self.assertAlmostEqual(hi[1], -lo[1], places=2, msg="symmetric left to right")
        visor = engine_space(obj_objects("models/frtbox/mannequin/mannequin.obj")["visor"])
        self.assertGreater(visor[:, 0].min(), 0, "the visor is on the +X side")

    def test_error_model_size(self):
        lo, hi = self.bounds("models/dev/dmx/mesh/error_mesh.obj")
        np.testing.assert_allclose(lo, (-4, -6, 0), atol=1e-3)
        np.testing.assert_allclose(hi, (4, 6, 48), atol=1e-3)

    def test_player_start_stands_68_units_facing_x(self):
        rel = "models/editor/dmx/playerstart_mesh.obj"
        lo, hi = self.bounds(rel)
        self.assertAlmostEqual(lo[2], 0, places=2)
        self.assertAlmostEqual(hi[2], 68, places=2)
        visor = engine_space(obj_objects(rel)["visor"])
        self.assertGreater(visor[:, 0].min(), 0, "the visor is on the +X side")
        self.assertGreater(engine_space(obj_objects(rel)["arrow_head"])[:, 0].max(), hi[1], "the arrow points along +X")

    def test_spawn_point_is_the_player_start_in_centimetres_under_its_filtered_name(self):
        # spawnpoint.vmdl imports at 0.3937 and only the node named "spawnpoint"
        spawn = read(core("models/editor/spawnpoint.obj"))
        self.assertEqual({"spawnpoint"}, set(re.findall(r"^o (\S+)", spawn, re.M)))
        vertices = lambda text: np.array([[float(c) for c in line.split()[1:]] for line in text.splitlines() if line.startswith("v ")])
        np.testing.assert_allclose(vertices(spawn), vertices(read(core("models/editor/dmx/playerstart_mesh.obj"))) * 2.54, atol=0.01)

    def test_helpers_stand_beside_the_mesh_files_core_models_name(self):
        named = {}
        for dirpath, _, files in os.walk(core("models")):
            for f in files:
                if f.endswith(".vmdl"):
                    for ref in re.findall(r'filename = "([^"]+)"', read(os.path.join(dirpath, f))):
                        named.setdefault(os.path.splitext(ref.replace("\\", "/"))[0] + ".obj", []).append(f)
        for rel in generate.HELPERS:
            with self.subTest(rel):
                self.assertIn(rel, named, "an .obj the importer loads in place of a mesh file a core .vmdl names")
                for material in set(re.findall(r"^usemtl (\S+)", read(core(rel)), re.M)):
                    self.assertTrue(os.path.exists(core(material + ".vmat")), material)

    def test_materials_match_the_vmdl_remaps(self):
        obj, vmdl = "models/frtbox/mannequin/mannequin.obj", "models/frtbox/mannequin/mannequin.vmdl"
        used = set(re.findall(r"^usemtl (\S+)", read(core(obj)), re.M))
        remapped = set(re.findall(r'from = "([^"]+)\.vmat"', read(core(vmdl))))
        self.assertEqual(used, remapped, vmdl)


class Sounds(unittest.TestCase):
    def test_wavs(self):
        for rel in [p for p in generate.ASSETS if p.endswith(".wav")]:
            with self.subTest(rel), wave.open(core(rel)) as w:
                rate = w.getframerate()
                self.assertEqual((w.getnchannels(), w.getsampwidth()), (1, 2))
                self.assertEqual(rate, sounds.RATE)
                frames = np.frombuffer(w.readframes(w.getnframes()), "<i2").astype(int)
                self.assertLess(len(frames) / rate, 5.0)
                peak = np.abs(frames).max()
                self.assertTrue(1000 < peak < 32767, "audible, not clipped")
                self.assertLess(abs(frames[0]), 200, "starts without a click")
                tail, before = np.abs(frames[-rate // 500:]).max(), np.abs(frames[-rate // 100:-rate // 500]).max()
                self.assertLess(abs(frames[-1]), 50, "ends without a click")
                self.assertLessEqual(tail, before * 0.5, "the last 2 ms fade out")


@unittest.skipUnless(has("fontTools"), "fontTools not installed")
class Fonts(unittest.TestCase):
    def test_manifest_files_parse_with_expected_families(self):
        from fontTools.ttLib import TTFont
        manifest = json.loads(read(os.path.join(HERE, "fonts.json")))
        for src in manifest["Sources"]:
            self.assertTrue(os.path.exists(os.path.join(REPO, "game", "thirdpartylegalnotices", "licenses", src["LicenseFile"])), src["LicenseFile"])
            for f in src["Files"]:
                name = f.get("Name") or os.path.basename(f["Member"])
                with self.subTest(name):
                    with TTFont(core("fonts/" + name), lazy=True) as t:
                        family = t["name"].getDebugName(16) or t["name"].getDebugName(1)
                    self.assertTrue(family.startswith(src["Family"]), family)

    def test_material_symbols_is_the_variable_font(self):
        from fontTools.ttLib import TTFont
        with TTFont(core("fonts/MaterialSymbolsOutlined-Regular.ttf"), lazy=True) as t:
            self.assertEqual({a.axisTag for a in t["fvar"].axes}, {"FILL", "GRAD", "opsz", "wght"})


def glob_regex(pattern):
    out, i, depth = "^", 0, 0
    while i < len(pattern):
        c = pattern[i]
        if pattern.startswith("**/", i):
            out += "(?:.*/)?"; i += 3; continue
        if pattern.startswith("**", i):
            out += ".*"; i += 2; continue
        out += {"*": "[^/]*", "?": "[^/]", "{": "(?:", "}": ")", ",": "|" if depth else ","}.get(c, re.escape(c))
        depth += {"{": 1, "}": -1}.get(c, 0)
        i += 1
    return re.compile(out + "$", re.I)


class Provenance(unittest.TestCase):

    def our_files(self):
        files = [f"game/core/{rel}" for rel in generate.ASSETS] + kenney_sounds.files()
        for src in json.loads(read(os.path.join(HERE, "fonts.json")))["Sources"]:
            files += [f"game/core/fonts/{f.get('Name') or os.path.basename(f['Member'])}" for f in src["Files"]]
        return files

    def test_each_file_has_exactly_one_entry(self):
        entries = provenance.load()["Assets"]
        regexes = [glob_regex(e["Path"]) for e in entries]
        for f in self.our_files():
            with self.subTest(f):
                self.assertEqual(sum(1 for r in regexes if r.match(f)), 1)

    def test_entries_name_exact_existing_files(self):
        ours = set(self.our_files())
        for e in provenance.load()["Assets"]:
            if "engine/Tools/CoreContent/" not in e["Origin"]:
                continue
            with self.subTest(e["Path"]):
                self.assertIn(e["Path"], ours, "an exact path of a file the scripts write")
                self.assertTrue(os.path.exists(os.path.join(REPO, e["Path"])))

    def test_generator_entries_are_current(self):
        self.assertTrue(provenance.is_current(generate.OWNER, generate.provenance_entries()))


class Descriptors(unittest.TestCase):
    TEXT = (".sound", ".vtex", ".vmat", ".vmdl", ".prefab", ".surface", ".decal", ".scene", ".sndscape", ".json", ".txt", ".rect", ".vcfg")
    MEDIA = re.compile(r'"([^"\r\n<>|*?]+\.(?:png|tga|jpg|jpeg|exr|hdr|psd|bmp|gif|tif|pfm|obj|wav|mp3|ogg|flac|vsnd))(?:_c)?"', re.I)
    SOUND = (".vsnd", ".wav", ".mp3", ".ogg", ".flac")

    # The descriptors whose media stays out, and why.
    ABSENT = {
        ("materials/editor/",): "sprites of Hammer's entities, and Hammer maps are left out",
        tuple(f"sounds/{d}/" for d in ("footsteps", "impacts", "water", "effects", "ambience")): "footsteps, impacts, water, explosions, fire and ambience, which a game brings itself",
        ("materials/models/editor/",): "skins of the editor helper models, whose stand-in meshes use materials/dev/primary_*",
        tuple(f"textures/dev/{n}.vtex" for n in ("ggx_integrate_brdf_lut_schlick", "blue_noise_256", "ltc_mat", "ltc_amp")): "tables the engine computes (LookupTextures)",
        tuple(f"textures/dev/{n}.vtex" for n in ("albedo_chart", "ao_proxy_lut", "ao_proxy_lut_selfshadow", "ggx_integrate_brdf_lut", "normalsfittingtexture", "reflectivity_scale")): "charts and tables nothing loads",
    }

    def test_media_core_descriptors_name_exists(self):
        files = [os.path.relpath(os.path.join(d, f), CORE).replace(os.sep, "/") for d, _, names in os.walk(CORE) for f in names]
        have = {f.lower() for f in files}
        missing, excused = [], set()
        for rel in files:
            if not rel.lower().endswith(self.TEXT):
                continue
            with open(core(rel), encoding="utf-8-sig", errors="replace") as f:
                text = f.read()
            for ref in self.MEDIA.findall(text):
                ref = os.path.normpath(ref.replace("\\\\", "/").replace("\\", "/")).replace(os.sep, "/").lstrip("/").lower()
                names = [ref[:-5] + e for e in self.SOUND] if ref.endswith(".vsnd") else [ref]
                names += [os.path.dirname(rel).lower() + "/" + n for n in names]  # a .vtex names its image beside itself
                if not have.intersection(names):
                    why = next((k for k in self.ABSENT if rel.lower().startswith(k)), None)
                    excused.add(why) if why else missing.append(f"{rel} -> {ref}")
        self.assertEqual(missing, [])
        self.assertEqual(excused, set(self.ABSENT), "an entry of ABSENT that excuses nothing")

    def test_arrow_stands_32_units_on_the_origin_as_arrow_vmdl_imports_it(self):
        vmdl = read(core("models/arrow.vmdl"))
        number = r"(-?[\d.]+)"
        tx, ty, tz = (float(c) for c in re.search(rf"import_translation = \[ {number}, {number}, {number} \]", vmdl).groups())
        self.assertEqual(re.search(rf"import_rotation = \[ {number}, {number}, {number} \]", vmdl).groups(), ("90.0", "0.0", "0.0"))
        scale = float(re.search(rf"import_scale = {number}", vmdl).group(1))
        v = engine_space(np.concatenate(list(obj_objects("models/editor/dmx/mesh/arrow.obj").values())))
        # Pitch 90 takes (x, y, z) to (z, y, -x); the importer then scales and translates
        shown = np.stack([v[:, 2], v[:, 1], -v[:, 0]], axis=1) * scale + (tx, ty, tz)
        np.testing.assert_allclose(shown.min(axis=0), (-4.5, -4.5, 0), atol=2e-3)
        np.testing.assert_allclose(shown.max(axis=0), (4.5, 4.5, 32), atol=2e-3)


class Decals(unittest.TestCase):
    def test_images_are_the_ones_the_descriptors_name(self):
        ours, named = set(decals.assets(generate.tex)), set()
        for dirpath, _, files in os.walk(core("decals")):
            for f in files:
                if f.endswith(".decal"):
                    refs = set(re.findall(r'"FilePath": "([^"]+)"', read(os.path.join(dirpath, f))))
                    if refs & ours:
                        self.assertLessEqual(refs, ours, f"{f} names an image that isn't drawn")
                        named |= refs
        self.assertEqual(named, ours, "an image no descriptor names")


class Determinism(unittest.TestCase):
    def test_generator_output_matches_committed_files(self):
        r = subprocess.run([sys.executable, os.path.join(HERE, "generate.py"), "--check"], capture_output=True, text=True, timeout=600)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)


if __name__ == "__main__":
    unittest.main()
