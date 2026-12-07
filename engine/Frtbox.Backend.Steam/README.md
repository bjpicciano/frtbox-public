# Frtbox.Backend.Steam

The backend module for `engine/Definitions/engine/Steam`, on the Steamworks flat C API.

- **Redistributable**: `steam_api64.dll` / `libsteam_api.so` is never committed; building the module fetches the copy pinned in `deps.json` (`fetch_deps.py --install game`). A newer SDK means changing, together and from that SDK's headers: `deps.json`, the export names and the two init version lists in `Native/Api.cs`, the `Steamworks SDK` entry in `game/thirdpartylegalnotices/dependency_index.json`, and the pinned hashes of the `steamworks` entry in `engine/Tools/FrtboxAudit/rules.json`, which allows exactly these two files.
- **App id**: 480 (Spacewar), Valve's public test app, unless `SteamAppId`, `steam_appid.txt` in the game folder or `Application.AppId` (a standalone manifest's) names another. Facepunch's 590830 is never used. A standalone export takes its app id from its manifest and must not ship a `steam_appid.txt`, which would override it.
- **Who uses Steam**: Steam is off unless `FRTBOX_STEAM=1`, in the dev client, the editor, servers, tools and tests alike, so nothing signs in to the machine's Steam account unasked; an exported standalone game with an app id has it on unless `FRTBOX_STEAM=0` or `-nosteam` (which wins everywhere). Off, `steam_api64` is never loaded and every Steam-backed call answers as offline. Steam's implicit Vulkan layers (its overlay, and Fossilize, which records pipelines into Steam's install) are kept out of every process but a shipped game with Steam on. `Frtbox.Test.Client`'s `SteamTests` (`HardRule`) check both. One client API per process, and not in a process that runs the game server API: a test that needs two Steam peers starts two processes.
- **What reaches the account**: a dedicated server is a Steam game server only, never a Steam user. Outside a shipped game, rich presence carries only what lets a friend join, never what is being played, and no capture reaches the Steam screenshot library; in a shipped game a test's or tool's frames (`-test-standalone-frames`, `FRTBOX_CAPTURE`) don't either.
- **Threads**: a new entry point that threads other than the main one call (the networking thread, finalizers) must hold an `InFlight` scope, which shutdown waits for before unloading Steam.
- **Same account**: Steam refuses P2P (`ConnectP2P`) to your own SteamID, and the lobby transport ignores lobby members that are you, so two local instances on one account meet over loopback TCP (`Networking.Connect( "local" )` on `net_local_port`) or the Steam IP socket. An anonymous game server has a SteamID of its own, so a client on the same account reaches it over P2P.

## Tests

`engine/Tests/Frtbox.Test.Steam` runs its Steam tests against the machine's Steam client only when it is already running and signed in (they never start it; app 480 only), each peer in its own process, only with `FRTBOX_STEAM=1`; otherwise they are inconclusive and only the tests that need no Steam (`PolicyTests`) run, which is how `SboxBuild test` runs it. Anything a test makes visible on Steam (a lobby, a game server in the browser) has a generic name and is torn down by the test. Multiplayer without an account is `Frtbox.Test.Client`'s `MultiplayerTests` and `LocalProjectTests`, and the machine's local project tests.

The tests that need Steam (`SteamApiTests`) are opt-in, with the machine's one account, from Git Bash at the repo root after a build:

```
FRTBOX_STEAM=1 FRTBOX_ENGINE="$PWD/game" dotnet test engine/Tests/Frtbox.Test.Steam/Frtbox.Test.Steam.csproj -c Release --no-build --filter "FullyQualifiedName~SteamApiTests"
```

A hosted game joined by a second player needs a second account on a second machine (Steam refuses P2P to your own SteamID), so it is a manual check in two steps:

1. Machine A, signed in to Steam: `FRTBOX_STEAM=1 game/frtbox.exe +game <path to a game's .sbproj>`, a game that creates its own lobby (`Networking.CreateLobby`, friends only).
2. Machine B, a second account that is A's Steam friend: start the same way with its own copy of the game, then in Steam's friends list choose A, "Join Game"; B should join A's lobby over Steam P2P and spawn in A's game. Accepting an invite from A (Steam starts B with `+connect_lobby <id>` if it isn't running) should do the same.
