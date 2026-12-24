# STATE-018 — Program management: add / rename / delete (continuation of STATE-017 §3 item 2)

"Continue" session. Implemented **program-file management** (the RSLogix project-tree add/rename/
delete program capability), the next gap after ASCII exchange.

Verification: build **0W/0E**; smoke **219 / 219** (+8 program-management checks); app launches
cleanly (`--demo` screenshot).

---

## 1. What was coded

**Core**
- `LadderProgram.Name` changed from `init` to `set` so a subroutine can be renamed.
- `Project.AddProgram(name)` / `RenameProgram(p, name)` / `RemoveProgram(p)` with validation:
  - names must be non-empty and unique;
  - `LAD2` / `LADDER` / `MAIN` are reserved (a project has a single main), so they can't be used for
    a *new* file or a rename target;
  - the main file can't be renamed or deleted; a project always keeps ≥1 program.
- `IsMain` stays name-derived (LAD2/LADDER/MAIN); since those names are reserved for the single main,
  renaming/deleting can never create a second main.

**App — `ProjectOrganizerForm`**
- Toolbar gains **New Program**; right-click on a program node gains **Add / Rename / Delete Program…**,
  gated by selection (rename/delete disabled for the main file or the last program).
- `TextPromptForm` (single-line name prompt) for add/rename.
- Raises the existing `Changed` event so the form stays in sync.

**App — `MainForm.OnOrganizerChanged`**
- Now also repopulates the program combo, re-shows the current program on the canvas and resets the
  per-program undo history, so program add/rename/delete is reflected live.

## 2. Verification
- 8 new smoke checks (one-main default, add subroutine, duplicate refused, reserved name refused,
  rename, main-rename refused, delete subroutine, main-delete refused). Suite 219/219.
- Two build errors caught & fixed: `ValidateProgramName` made non-static (it reads `Programs`), and a
  missing `using OpenLogix.Core.Ladder;` in the organizer.

## 3. Still missing / deferred (carried from STATE-017 §3)
1. I/O configuration + force tables — hardware-gated.
2. Print/reports, symbols/database editor, project compare, branch comments, tabbed instruction toolbar.
3. ASCII exchange for multi-word (timer/counter) files.

## 4. Notes
- `.olx` persistence already serializes all programs, so added/renamed programs survive a save/reload.
  `.RSS` export iterates `project.Programs`, so a new subroutine exports as an extra program file.
- Renaming the *main* file is deliberately refused (RSLogix Micro also treats LAD2 as the fixed main).