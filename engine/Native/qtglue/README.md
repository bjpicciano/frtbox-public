# toolframework2 (Qt glue)

The native side of `engine/Definitions/tools.def` for the editor's Qt UI, built against stock Qt 6.8 LTS and Qt-ADS 5.1.1. It is named `toolframework2` because that is the `nativedll` the def names. Qt is linked dynamically, as its LGPL licence requires: never link it statically.

## Building

`qtglue.py` does everything; pins live in `deps.json`, shared dependencies in `<deps>` (`FRTBOX_DEPS`, default `%LOCALAPPDATA%\frtbox\deps` or `~/.cache/frtbox/deps`).

- `python engine/Native/qtglue/qtglue.py deps` fetches the llvm-mingw toolchain, CMake and Ninja, the Qt archives (qtbase and qtsvg only, each checked against its SHA-256) and builds Qt-ADS from its pinned commit. The default ABI is llvm-mingw on every Windows machine; `--abi msvc` uses Qt's MSVC build where Visual Studio has the C++ toolset; Linux uses `gcc` (`linux_gcc_64`, untested).
- On Windows the library carries a version resource (`src/version.rc`) naming f&rtbox, which is how the build audit tells it from Valve's module of that name.
- `build` runs InteropGen, compiles with at most 8 jobs and installs the library, Qt-ADS and the Qt runtime into `game/bin/<platform>`, with `toolframework2.inputs`, a hash of the glue's sources and the defs it is generated from. `SboxBuild build` installs the glue whenever that hash isn't the checkout's.
- `test` builds, then runs `engine/Tests/Frtbox.QtGlue.ToolsTest` on Qt's offscreen platform. `--asan` builds and tests an AddressSanitizer configuration instead (llvm-mingw or gcc), installed beside the normal one (`game/bin/<platform>-asan`); it instruments our code only, so it can't see bad reads made inside Qt.

## Changing the generated part

InteropGen's Qt target is configured by `bindings.json`. A def body (or plain call) that uses closed engine API, Valve's Qt fork or API Qt 6 removed is replaced in `bodies.inl`, saying why; names that match nothing fail the generator. Each of `glueFunctions` (functions of stubbed classes implemented here after all) needs a body in `bodies.inl`.

## Rules and switches

- All Qt calls must come from the Qt thread. Call `frtbox_qtglue_shutdown()` on it before the runtime exits so widgets are destroyed while managed code can still take their callbacks.
- Qt's messages never go to a dialog. Loading the library turns off crash, abort and critical-error dialogs for the process unless `FRTBOX_QTGLUE_ALLOW_DIALOGS=1`.
- With `FRTBOX_QTGLUE_TRACE=<text>` in the environment, a Qt message containing the text is logged with the stack that raised it, for warnings Qt gives no context for.
