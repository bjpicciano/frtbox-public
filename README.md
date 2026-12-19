# f&rtbox

A game engine and editor made from Facepunch's MIT-licensed [s&box](https://github.com/Facepunch/sbox-public) C# source, running on open components instead of Valve's Source 2. Existing s&box projects open in its editor, can be edited and played there, and export to standalone builds that carry nothing proprietary, apart from Steam's library in a game that uses Steam. It is not a replacement for s&box as the place to author a game, and a game authored in s&box stays subject to [s&box's terms](https://facepunch.com/legal/tos) on distributing it, whichever engine exports it. It is not affiliated with Facepunch or Valve.

## Build it

You need Windows, the [.NET 11 SDK](https://dotnet.microsoft.com/download), Python 3 and a GPU with Vulkan 1.3.

```
Setup.bat
game\frtbox-dev.exe -project <path to your game's .sbproj>
```

`Setup.bat` downloads the dependencies and builds the engine. The second line opens your game in the editor.

## What it is made of

- s&box's C# engine and editor (scenes, networking, UI, audio mixer, the Qt editor), kept as close to upstream's as possible so its updates keep merging in.
- Borealis, Facepunch's MIT renderer on Vulkan, with shaders compiled from source by Slang.
- Box3D for physics, SDL3 for windows, input and audio output, Qt 6 for the editor, ufbx and open image decoders for importing, and an animation graph evaluator of our own.
- Steam, through the Steamworks redistributable, for P2P lobbies, dedicated servers and a game's Steam inventory.

Assets load from their source files, such as FBX and OBJ, PNG and TGA, text `.vmdl` and `.vmat`, JSON scenes and prefabs.

## What it adds

- A pause menu in exports: resume, the game's own buttons, settings, quit. An export can leave it out.
- An export option to carry the developer console and dev tools.
- Dedicated server exports.
- Exports without Steam for a game with no App ID.
- Export from the command line: `frtbox-cli --project <game.sbproj> --call standalone_export '{"targetDirectory":"<folder>"}'`.
- `FrtboxAudit build <folder>` checks an export for anything proprietary.
- An export stops on a shader that doesn't compile, and leaves out the developer's own key binds and console settings.
- Saving keeps scene and prefab properties this build doesn't know, so a project can go back to s&box.
- It sits beside a s&box install and opens the same project folders without touching s&box's files or settings.
- It works offline: no sign-in, analytics or crash uploads.
- It runs unattended: off-screen, silent, user settings untouched (`FRTBOX_EDITOR_AUTOMATION`, `FRTBOX_WINDOW`, `FRTBOX_AUDIO_DEVICE`, `FRTBOX_NO_USER_STATE`).

## What it improves

- An RPC to one connection looks it up instead of testing every connection.
- `net_share_pings 0` stops a host sending every player's ping to every player.
- A navmesh generated at load is kept for the next run.
- `FRTBOX_PHYSICS_WORKERS` and `FRTBOX_IMPORT_THREADS` set the thread counts.

## What it leaves out

- The s&box platform: no main menu, game or package browser, cloud assets, accounts, publishing, stats, achievements or cloud database. A client runs only the game it is given, with a pause menu of ours (resume, settings, quit) on Escape; a game that wants a main menu or a server browser brings its own.
- Mounts of other games' content.
- ActionGraph. Projects that use it open, with their graphs kept and inert.
- Valve's closed native tools: Hammer and ModelDoc. A map (`.vmap`) can't be opened, edited or played; Convert to Scene turns its source into a scene. Models are edited as their text files; opening one in the editor says its tool is unavailable, because upstream's managed ModelDoc builds its preview of an edit from a compiled model. Movie Maker and AnimGraph are upstream's as they are and aren't tested here.
- s&box's lighting bakes, which are compiled: envmap probes, indirect light volumes and lightmaps baked in s&box are baked again in the editor and saved as source textures. A lightmap's irradiance is saved as uncompressed half floats. A terrain's collision bake, also compiled, isn't made: a terrain collides from its heightmap.
- What s&box does through closed libraries: FSR3 and DLSS upscaling, video playback and recording, the web panel and VR headsets (`-vr` finds none, and a game runs flat).
- Facepunch's art, such as the citizen model and its clothing. The effect textures Facepunch ships outside the MIT source are generated stand-ins.
- The sounds a game brings itself, such as footsteps, impacts, water, explosions and ambience: upstream's core events for them play nothing. The core sounds are the editor's own and the interface sounds of Kenney's CC0 Interface Sounds and UI Audio packs.
- s&box's run-time sandbox. s&box runs game code on its own build of .NET, which keeps code that passed the access check from corrupting the engine's memory; f&rtbox runs on the stock runtime, where it can. An exported game runs only the code it shipped with and leaves a server whose code differs; a client started from a project's source (`+game` with its `.sbproj`, or by the editor) runs what the server sends, so join only servers you trust.
- s&box's run-time sandbox. s&box runs game code on its own build of .NET, which keeps code that passed the access check from corrupting the engine's memory; f&rtbox runs on the stock runtime, where it can. An exported game runs only the code it shipped with and leaves a server whose code differs; a client started from a project's source (`+game` with its `.sbproj`, or by the editor) runs what the server sends, so join only servers you trust.
- Linux, beyond a headless dedicated server (`SboxBuild linux-server`).

## Other commands

- `game\frtbox.exe +game <path to a game's .sbproj>` runs the game without the editor.
- `game\frtbox-server.exe +game <path to a game's .sbproj>` runs a dedicated server.
- `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build` rebuilds after a change, and `-- test --no-build` runs the tests.

## Rules

- Clean room. Work only from the MIT source, public documentation and observed behaviour. Never decompile, disassemble or copy from Valve's or Facepunch's closed binaries.
- Nothing proprietary in the repo or in what it builds: no Valve or Facepunch code, binaries or assets beyond the MIT source. The one exception is the Steamworks redistributable, which the build fetches and an export carries only for a game with a Steam App ID; distributing it takes your own Steamworks agreement with Valve. Art and binary data are recorded in `game/thirdpartylegalnotices/asset_provenance.json`.
- Project assets load from source files only. Valve's compiled `_c` files are never read.
- No dependency on Facepunch's online services.

`AGENTS.md` holds the working conventions.

## Licence

MIT, as `LICENSE.md` says, with Facepunch's copyright notice and ours. The licences of the libraries it uses are in `game/thirdpartylegalnotices`.
