# STATE-014 — Editor productivity suite: undo/redo, find/replace, clipboard, cross-reference, Go To

Supersedes STATE-013. User request (2026-12-24): "Read up on the state of this project, there are
features of the reference software and GUI missing from our software. Find the priority tasks and
begin coding. Push updates to Github upon significant progress and write a human friendly readme
on the github page when doing so."

## 1. Gap analysis (reference = RSLogix Micro 12 help corpus, `ref\help_toc_RSMicro.txt`)

The comm/driver layer and scan engine were already at parity or ahead of the beta; everything
missing was in the *editor* UX. Priority set for this pass — all offline-testable, no wire-spec
risk, and the features a user notices first when comparing against RSLogix Micro:

| RSLogix Micro help | Feature | Before | Now |
|---|---|---|---|
| 199830 / 199832 | Undo / Redo | absent | yes — Ctrl+Z / Ctrl+Y |
| 199566 / 212254 | Find / Replace | absent | yes — Ctrl+F |
| 199818 / 199819 | Cut / Copy ladder objects | absent | yes — rung-level clipboard |
| 199661 | Cross-Reference report | absent | yes |
| 199716 / 215223 | Go To rung / data table | absent | yes |

Deliberately deferred (larger or higher-risk): ladder zoom, I/O configuration, controller/channel
dialogs, force tables, custom data monitors, trends, print/report generation, project tree. Logged
as next candidates in §6.

## 2. New code — Core (`OpenLogix.Core\Editing\`, new namespace)

- `LadderSnapshot.cs` — deep, by-value capture of a program's editable structure (rungs, branch
  tokens, instructions + operands, comments). `Restore` mutates the live object graph **in place**
  (the rung/element lists keep their identity) so the scan engine's per-scan element walk and the
  editor's index-based selection stay consistent. `Signature()` is a cheap structural hash used to
  skip recording no-op edits.
- `LadderUndoManager.cs` — bounded (100-deep) undo/redo stacks driven by capture/restore delegates.
- `LadderSearch.cs` — case-insensitive search over mnemonics / operands / comments, plus operand
  replace-all.
- `CrossReference.cs` — address→usage map; a regex extracts address-like operands
  (`N7:10`, `B3:0/1`, `T4:7.ACC`, `#N7:0`).
- `LadderClipboard.cs` — rung clipboard; copy and paste are deep clones so pasted rungs stay
  independent of their source.

## 3. New code — App

- `LadderCanvas.cs` — an `Undo` hook: every structural edit snapshots before and records after
  (`BeginEdit` / `RecordUndoIfNeeded`), so menu, toolbar **and** right-click edits are all undoable,
  while dialog cancellations never pollute the history. Added `CaptureLadderSnapshot`,
  `RestoreLadderSnapshot`, `CopySelectedRung` / `CutSelectedRung` / `PasteRungs`, `NavigateTo`
  (scrolls the target rung into view), `HasRungSelection`, `CurrentProgram`,
  `GetSelectedOperandText`, and Copy/Cut/Paste right-click menu entries.
- `FindReplaceForm.cs`, `CrossReferenceForm.cs`, `GoToForm.cs` — new dialogs; their result lists
  double-click to navigate the editor to the hit.
- `MainForm.cs` — Edit menu gains Undo/Redo/Cut/Copy/Paste/Find; View gains Cross-Reference and
  Go To; toolbar gains Undo/Redo/Find. `ProcessCmdKey` keeps Ctrl+Z/Y/F from being stolen from an
  active text box. Undo history is scoped to one program file (reset on program switch / load).

## 4. Build fix (SHA-256 repo vs .NET SDK)

The workspace git repo is SHA-256 (to match the GitHub remote). The .NET 8 SDK's bundled libgit2
only reads SHA-1 and failed every build with "Unsupported repository extension 'objectformat'".
Added `OpenLogix\Directory.Build.props` setting `EnableSourceControlManagerQueries=false` (the
SourceLink / source-control-manager step only embeds the git revision into the build). The repo
stays SHA-256 and the solution builds.

## 5. Verification

- Build **0 warnings / 0 errors** (full solution).
- Smoke **198/198** (19 new: snapshot capture + in-place restore, signature sensitivity,
  undo/redo round-trip, search by mnemonic/operand/comment/absence, operand replace, cross-ref
  extraction, clipboard clone independence, clipboard clear).
- Runtime: `--demo --shot` renders the editor with the new toolbar (Undo/Redo correctly disabled
  until an edit exists); screenshot confirmed the layout is intact.

## 6. Next candidates (recorded, not built)

- Ladder zoom (Ctrl+scroll) — interacts with the AutoScroll paint pipeline; needs care.
- Instruction-level (not just rung-level) clipboard and rung paste-with-renumber.
- Project tree / organizer window; data-file create / delete / properties.
- I/O configuration and force tables — gated on verifying the comm layer on hardware first.
- Print / report generation; ladder zoom toolbar icons.