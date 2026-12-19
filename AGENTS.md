# f&rtbox

`README.md` says what this is and what it leaves out. Read it first.

## Rules

- **Clean room.** Work only from the MIT source, public documentation and observed behaviour. Never decompile, disassemble or inspect Valve or Facepunch binaries (an s&box install, any `game/bin`), and never download from `artifacts.sbox.game`.
- **Source assets only.** Never read or write a compiled `_c` file. `Borealis.Source2` is upstream's without its readers of compiled files, which are not in the tree.
- **Nothing proprietary.** `dotnet run --project engine/Tools/FrtboxAudit -- repo` reports no violation; its rules are `rules.json` beside it. Art and binary data need an entry in `game/thirdpartylegalnotices/asset_provenance.json`. The shaders named in `engine/Tools/SboxBuild/ReplacedUpstreamPaths.cs` are ours, written clean room under upstream's names: never open upstream's text of them, in git history either.
- **No platform.** No platform menu (`game/addons/menu` is upstream's developer console, the overlays a game draws on and its settings pages, with a pause menu of ours in place of its platform UI; an export carries it compiled), browser, cloud assets, accounts or s&box branding. A client runs only the game its command line names.
- **Leave the machine alone.** Run any executable of ours with `FRTBOX_NO_USER_STATE=1`, and the editor with `FRTBOX_EDITOR_AUTOMATION=1` when no person is using it (off-screen, dialogs go to the log). Steam stays off unless `FRTBOX_STEAM=1`. A test shows no window or dialog, takes no focus and plays no sound.

## Design

- The closed native engine is replaced at the generated binding boundary: `engine/Definitions/**/*.def` describe every native call, InteropGen generates the wrappers, and C# backends fill them (`engine/backends.json`, `engine/Frtbox.Backend*`). A native function nobody implemented logs its name once and returns a default. It never crashes.
- Upstream's C# stays as upstream wrote it, so its updates keep merging. Our logic goes in the generator, a backend or a file of ours in a `Frtbox` folder of the project it belongs to; an upstream file changes only where that can't be done, by as few lines as possible.
- New projects and assemblies are `Frtbox.*`. `Sandbox.*`, `Editor.*`, `.sbproj`, `.sbox` and the asset formats keep their names, because projects depend on them.
- A gap one game exposes is fixed for every game. Nothing in the repo special-cases a game.
- What can't be supported is said plainly in `README.md`'s list of what f&rtbox leaves out, never half-built.
- The smallest change that does the job. No tool that exists only to create content.

## Build and test

- `Setup.bat` or `./Setup.sh` once. Then, with `dotnet run --project engine/Tools/SboxBuild/SboxBuild.csproj --`: `build`, `test --no-build`, and `check` (the build, the audit, the hard-rule tests and a frame on a software GPU) before sending a change.
- While working, build and test only the project you are changing. Use `build` when definitions or the project graph change.
- `engine/Tests/ExpectedFailures` lists the tests known to fail. A listed test that passes is removed from its list (`test --update-expected`).
- `check` fails while a difference from upstream's files isn't recorded; its message says where to record one that must stay, and the record is committed with the change.
- Tests are few on purpose: the hard rules, and one check per capability. Don't add a test for what another already shows.
- A pull request says what it was tested or measured on and what wasn't verified.
- `.gitignore` ignores everything and whitelists extensions. Never commit binaries, downloaded dependencies or build output.

## Writing

- Code is the truth. A comment or a document says only what code cannot: a reason, a constraint, a workflow. Neither describes what code does.
- Current state only, each fact in one place. No history, plans or reports.
- One paragraph or list item per line, no hard wrapping.

## Git

- Our own work is linear: rebase or cherry-pick, never merge. Pull requests are squash-merged into `main`.
- Upstream comes in only as a merge of the commit `strip-upstream upstream/master` prints: upstream's less every path in `RemovedUpstreamPaths` and `ReplacedUpstreamPaths`. Name upstream's commit in the merge message and resolve each conflict by taking a side; `resolve-removed` settles the removed paths. What answers upstream's changes goes in ordinary commits after the merge. Its pull request lands by fast-forwarding `main` to its head: a squash or rebase merge would drop the merge commit the next merge needs.
