# Frtbox.Backend.Tools

The managed backend for the editor's tool binding sets (`assetsystem`, `hammer`, `modeldoc`, `animgraph` in `engine/backends.json`). `tools.def` itself is our Qt glue (`engine/Native/qtglue`), but for its mesh file reader and writer (`MeshFiles/`), which read and write OBJ and FBX and not DMX.

## Running the editor by hand

For a person at the machine, in real windows (never for agents or tests, which use automation). Build first: `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj -- build`, which installs the Qt glue too. Then, from the repo root in Git Bash:

```
cd game && FRTBOX_NO_USER_STATE=1 ./frtbox-dev.exe -project "<path to the project's .sbproj>"
```

`-project` opens that project in the editor; without it `frtbox-dev` starts the project launcher instead. Steam stays off unless `FRTBOX_STEAM=1`. Without `FRTBOX_NO_USER_STATE=1` the editor writes under the user's account: the user-level environment variable `FRTBOX_ENGINE`, the `.sbproj` file association in `HKCU\Software\Classes` (never over s&box's), the taskbar jump list's recent projects, and profiler captures and exception reports in `%LOCALAPPDATA%\frtbox`. The editor writes into the project folder as s&box's does (saved scenes and assets, its `.sbox` folder), so open a copy of a project whose working tree matters; its IDE files sit beside s&box's editor's under names of their own (`<ident>.frtbox.slnx`, `<name>.frtbox.csproj`), so neither editor rewrites the other's. It logs to `game/logs/frtbox-dev.log`.

## Automation mode

`FRTBOX_EDITOR_AUTOMATION=1` is for tests and scripted runs on a desktop someone is using: no editor window reaches the desktop or takes focus, every window and dialog shown is logged by the Qt glue (`[automation] window shown: '<title>' (<class>) [modal]: <label text>`) instead of waiting for a click, the OS cursor is never moved or read and the OS key state never read, and the splash screen isn't opened. By default Qt runs on its offscreen platform, with a 1920x1080 screen, and views are painted from pixels. With `QT_QPA_PLATFORM=windows` it runs on the desktop's own, as a person's editor does, in real native windows that the Qt glue's quiet desktop keeps off the monitors, out of the taskbar and never activated (`engine/Native/qtglue/README.md`); input there is posted to the windows' queues (`engine/Tests/Frtbox.Test.Editor`, category `NativeDesktop`). Drive such an editor through its MCP pipe (`engine/Sandbox.Tools/Mcp/README.md`; `engine/Tests/Frtbox.Test.Editor` does) and set `FRTBOX_NO_USER_STATE=1` beside it.
