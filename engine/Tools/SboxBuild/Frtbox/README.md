# SboxBuild/Frtbox

Our build and test orchestration lives in this folder, not in upstream's SboxBuild files, so an upstream update doesn't conflict with it. Upstream's files call into it at a few call sites (`Program.cs`, `Steps/Build.cs`, `Steps/BuildManaged.cs`); add to this folder, not to them, and keep any new hook to a line or two at a stable point.

A test project that needs more than a plain `dotnet test` (the engine, a list of expected failures, the built client or editor) is named in `FrtboxTest.Known`; every other test project in `engine/Sandbox-Engine.slnx` runs by its exit code.
