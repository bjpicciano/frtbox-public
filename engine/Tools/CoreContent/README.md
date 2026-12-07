# Core content

Sources for f&rtbox's own content in `game/core`: default and dev textures, skies, the error model, the placeholder mannequin and props, editor sounds, decal images, gizmo sprites, terrain brushes, the particle and beam textures, light cookies and tool material images upstream's core descriptors name, and the editor's asset type icons, cursor images and tool images (`generate.py`; which glyph or drawing answers each tool image path the editor's C# and style sheets name is in `corecontent/toolicons.py`; the decals' drawings are in `corecontent/decals.py`, the effect textures' in `corecontent/effects.py`), the open-licensed fonts (`fetch_fonts.py`, pinned in `fonts.json`), and the interface sounds upstream's events name, from Kenney's CC0 Interface Sounds and UI Audio packs (`kenney_sounds.py`, each zip pinned by its hash). The files are committed; rerun the scripts only to change them. Each script also writes its files' entries in `game/thirdpartylegalnotices/asset_provenance.json`. Python 3.12 with numpy and Pillow; `fetch_fonts.py` also needs curl, and `kenney_sounds.py` needs `pip install soundfile` and the packs' zips downloaded by hand from their pages on kenney.nl, which doesn't serve a script.

```
python engine/Tools/CoreContent/fetch_fonts.py          # fonts first: gizmo sprites are rendered from Material Symbols
python engine/Tools/CoreContent/generate.py             # everything, or pass path prefixes under game/core
python engine/Tools/CoreContent/generate.py --check     # regenerate to a temp folder and compare with game/core
python engine/Tools/CoreContent/kenney_sounds.py <path to kenney_interface-sounds.zip> <path to kenney_ui-audio.zip>
python -m unittest discover -s engine/Tools/CoreContent -p "test_*.py" -v
```

`pip install trimesh OpenEXR fonttools` enables the mesh, sky and font tests, which are skipped without them. A new binary kind under `game/core` also needs its extension whitelisted in the root `.gitignore`; a new font family needs its license text in `game/thirdpartylegalnotices/licenses` and a component in `dependency_index.json`.

Conventions the importer has to match:
- The core models s&box ships only compiled (the editor helpers under `models/editor`, `models/dev/playerstart_tint.vmdl`, the error model, the arrows, the blend preview plane) keep their upstream `.vmdl`, which names a `.dmx` or `.fbx` that isn't in the MIT source: their stand-in meshes (`HELPERS` in `generate.py`, and `models/dev/plane_blend.obj`) are `.obj` files of the same name beside that path, which the importer loads in its place (`ModelSource.MeshImports`). A stand-in is drawn for the import transform and node filter its `.vmdl` gives. The helpers use the `materials/dev/primary_*` materials, the player start all white so the model's tint shows.
- OBJ files are in inches with Y up, read the way s&box reads a Y-up FBX (`engine/Frtbox.Import/Coordinates.cs` has the evidence): engine (x, y, z) = OBJ (z, x, y), so engine +X (forward) is OBJ +Z and the mannequin faces it.
- A file upstream's descriptor names is written at that path in that format (TGA, PNG, JPEG or EXR, as the `.vtex` or `.vmat` says), and a sound beside upstream's `.meta` for it, whose folder case the lowercase path in the `.sound` doesn't always share. `Descriptors.ABSENT` in `test_core_content.py` lists what stays out.
- A flipbook is one image of its `.vtex`'s `Columns` by `Rows` frames in row order (`SHEETS` in `corecontent/effects.py`). Sprites and sheets carry straight alpha.
- The editor's sounds are synthesised (`corecontent/sounds.py`), mono 16-bit WAV. Kenney's are decoded from the packs' `.ogg` to 32-bit float WAV under the `.wav` name the events and `.meta` files use.
- Skies are 2:1 equirectangular EXR (half float, linear) laid out like any panorama seen from inside: top row up, centre column forward (+X), moving right turns right (toward -Y). The cubemap `.vtex` files (`textures/cubemaps/default*.vtex`) take such a panorama as the input of a `CUBE` texture.
