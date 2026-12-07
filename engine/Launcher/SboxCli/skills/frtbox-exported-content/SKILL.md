---
name: frtbox-exported-content
description: Check that a f&rtbox project's exported content rules include all required content and flag unexpectedly large assets.
---

# Check exported content

Make sure everything the game needs is included in its standalone export. Inspect scenes, code paths and dynamic resource
loads; don't assume an unreferenced asset is unused. Flag unusually large assets and their
dependencies for review, even when referenced, rather than removing needed content.

Use `frtbox-cli --skill frtbox-cli` to connect to the project's existing editor and discover
`export_preview`. Pass supplied `resources` and `publishUsedAssetsOnly` explicitly: unsaved
UI edits aren't read automatically. Read the baseline and proposed preview reports to compare
added/removed files and size changes.

Resource Files uses ordered wildcards: `!` excludes and the last match wins. Configured scenes,
Resources folders and required dependencies still ship. Exact code paths are recommendations,
not automatic includes. Preserve intentional exclusions and flag conflicts with required content.

Show proposed changes, uncertain cases and large costs. Wait for confirmation and ask the user
to close Project Settings before saving; its stale values could overwrite your changes. Keep
the editor open for previews. Then update only the agreed `Resources` and `PublishUsedAssetsOnly`
fields in the `.sbproj`, preserving other settings. Re-read the file before editing and verify
the saved settings with another preview. Don't export or delete assets.

An export also chooses whether the player gets the pause menu and the developer console; those
are `standalone_export` arguments, not content rules.
