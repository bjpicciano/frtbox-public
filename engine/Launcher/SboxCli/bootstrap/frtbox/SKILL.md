---
name: frtbox
description: Work with f&rtbox game projects and the f&rtbox editor. Use when the folder contains a .sbproj file that is opened with f&rtbox, or the user mentions f&rtbox.
metadata:
  frtbox-bootstrap: "1"
---

f&rtbox ships its agent instructions with the engine. From the project folder, run
`<engine>/bin/managed/frtbox-cli --skill` and follow what it prints.

`<engine>` is the f&rtbox install: the `FRTBOX_ENGINE` environment variable (on Windows a user
variable, which a shell started earlier may not have yet). If it isn't set, ask the user.
