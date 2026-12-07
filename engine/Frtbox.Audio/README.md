# Frtbox.Audio

What the closed native engine supplied under the C# audio mixer (`engine/Sandbox.Engine/Systems/Audio`), as a library with no engine reference. The backend binds the audio `.def` classes onto these types; the C# mixer above stays as it is.

SDL3 is the only native dependency and is loaded only when a device is opened. The build's native stage fetches it (`engine/Tools/NativeDeps`, pinned there by hash at the engine's own version in `engine/Tools/SboxBuild/Native/RemoteDeps.cs`) and stages it in `game/bin/<platform>`; `FRTBOX_SDL3` overrides the path. MP3 goes through NLayer and Opus through Concentus; Vorbis (written from the Vorbis I specification), FLAC, WAV and Ogg are our own code.

Sound files come from other people's content, so every decoder treats its input as hostile: headers are checked against what the file can hold and against fixed budgets before anything is sized from them, every loop is bounded by the data or by validated sizes, and `Read`/`Seek` never let an exception out. `engine/Tests/Frtbox.Test.Audio`'s fuzz host loads every input in a child process under time and allocation limits.

The mix never waits for decoding. `AudioMixPump`'s thread is the mixing thread; a backend that mixes on a thread of its own calls `MixThread.Enter()` on it. Never mix from SDL's audio callback. Route `AudioDiagnostics.Warning` to the engine's log, and on engine shutdown call `AudioRuntime.Shutdown( pump )`.
