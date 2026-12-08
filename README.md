# f&rtbox

A game engine and editor made from Facepunch's MIT-licensed [s&box](https://github.com/Facepunch/sbox-public) C# source, running on open components instead of Valve's Source 2. Existing s&box projects open in its editor, can be edited and played there, and export to standalone builds that carry nothing proprietary. It is not a replacement for s&box as the place to author a game. It is not affiliated with Facepunch or Valve.

## What it is made of

- s&box's C# engine and editor (scenes, networking, UI, audio mixer, the Qt editor), kept as close to upstream's as possible so its updates keep merging in.
- Borealis, Facepunch's MIT renderer on Vulkan, with shaders compiled from source by Slang.
- Box3D for physics, SDL3 for windows, input and audio output, Qt 6 for the editor, ufbx and open image decoders for importing, and an animation graph evaluator of our own.
- Steam, through the Steamworks redistributable, as a networking API only: P2P lobbies and dedicated servers.

Assets load from their source files: FBX and OBJ, PNG and TGA, text `.vmdl` and `.vmat`, JSON scenes and prefabs.

## What it leaves out

- The s&box platform: no main menu, game or package browser, cloud assets, accounts, publishing, stats or achievements. A client runs only the game it is given, with a pause menu of ours (resume, settings, quit) on Escape; a game that wants a main menu or a server browser brings its own.
- Mounts of other games' content.
- ActionGraph. Projects that use it open, with their graphs kept and inert.
- Valve's closed native tools: Hammer, the Material Editor and ModelDoc. A map (`.vmap`) can't be opened, edited or played; Convert to Scene turns its source into a scene. Materials and models are edited as their text files; opening one in the editor says its tool is unavailable.
- s&box's lighting bakes, which are compiled: envmap probes and indirect light volumes are baked again in the editor and saved as source textures. A baked lightmap isn't saved.
- What s&box does through closed libraries: FSR3 and DLSS upscaling, video playback and recording, and the web panel.
- Facepunch's art, such as the citizen model and its clothing. The effect textures Facepunch ships outside the MIT source are generated stand-ins.
- The sounds a game brings itself, such as footsteps, impacts, water, explosions and ambience: upstream's core events for them play nothing. The core sounds are the editor's own and the interface sounds of Kenney's CC0 Interface Sounds and UI Audio packs.
- Linux, beyond a headless dedicated server (`SboxBuild linux-server`).

## Build and run

On Windows with the .NET 10 SDK, Python 3 and a GPU with Vulkan 1.3:

```
Setup.bat
game\frtbox-dev.exe -project <path to a project's .sbproj>
game\frtbox.exe +game <path to a project's .sbproj>
game\frtbox-server.exe +game <path to a project's .sbproj>
```

`frtbox-dev` is the editor, `frtbox` the game client and `frtbox-server` the dedicated server. An export can leave out the pause menu and settings (in by default) and carry the developer console and dev tools (left out by default). After the first setup, `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build` rebuilds and `-- test --no-build` runs the tests.

## Rules

- Clean room. Work only from the MIT source, public documentation and observed behaviour. Never decompile, disassemble or copy from Valve's or Facepunch's closed binaries.
- Nothing proprietary in the repo or in what it builds: no Valve or Facepunch code, binaries or assets beyond the MIT source. The one exception is the Steamworks redistributable. Art and binary data are recorded in `game/thirdpartylegalnotices/asset_provenance.json`.
- Project assets load from source files only. Valve's compiled `_c` files are never read.
- No dependency on Facepunch's online services.

`AGENTS.md` holds the working conventions.

## Licence

MIT, as `LICENSE.md` says, with Facepunch's copyright notice and ours. The licences of the libraries it uses are in `game/thirdpartylegalnotices`.
