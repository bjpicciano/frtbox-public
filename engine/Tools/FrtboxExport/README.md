# Standalone export

A project exports from the editor (File › Export Game) or headlessly with `frtbox-cli --project <game.sbproj> --call standalone_export '{"targetDirectory": "<new folder>"}'` (add `--startup-timeout 600 --request-timeout 3600` for a large project; `"dedicatedServer": true` exports the game's dedicated server instead). Both run upstream's `StandaloneExporter`, which ends by running this tool, `frtbox-export prepare <folder>` (`--server` for a dedicated server), in a process of its own.

With the project's Only Export Referenced Assets, what code loads only by path is the project's to list under Resource Files: the Exported Content page warns about it, and the editor log names what is left out.

An exported game checks itself without a person: `-test-standalone` quits after the game loads (`-headless` for no window), and `-test-standalone-frames <n>` runs n frames of its scene once loaded, saves a screenshot of the next in the game's `screenshots` folder and quits.
