# STATE-022 — Verify Project (offline checks) + processor picker surfaced

Third Tier-1 push from STATE-019. Two items landed:

## 1. Processor picker (already built, now complete)
`NewProjectForm` enumerates `ProcessorType.All`, so the SLC 500 entries from STATE-021 appear in
the New Project dialog automatically — no code change needed. Full catalog is user-selectable.

## 2. Verify Project (Tier 1 item 4)
New `Core\Verification\ProgramVerifier.cs` — an offline pass over every program that mirrors the
scanner's own resolution rules so the report matches what the engine would do:

- **Labels**: duplicate LBL is an error (scanner keeps the first definition); JMP to an undefined
  label is an error.
- **Subroutines**: JSR to a missing `SBR{n}`/`LAD{n}` file is an error (same lookup the scanner uses).
- **Addresses** (catalog operand kinds drive which operands must parse): unknown data file,
  out-of-range element, and indirect *substitute* files are errors; indexed addressing on
  multi-word files (T/C, help 199356) and expansion I/O slots are warnings.
- Indexed/indirect *offsets* resolve at scan time, so the verifier checks the base file/element and
  the substitutes themselves, not the runtime-resolved target.

UI: **View → Verify Project…** opens `VerifyForm` (Error/Warning list with program + rung);
double-click or "Go To…" navigates the editor to the offending rung; the status bar summarizes the
result. Menu wired in `MainForm.ShowVerifyResults()`.

## Verification
- Build 0W/0E; smoke **247/247** (+11: clean project, unknown file, out-of-range, JMP undefined,
  paired JMP/LBL clean, duplicate label, JSR missing, JSR existing clean, indexed-on-timer warning,
  indirect substitute file, expansion slot warning).
- One build fix during the pass: `Form.MinSize` → `MinimumSize` (CS0103).
- App launches cleanly (`--demo` screenshot).

## Notes / next
- Remaining Tier 1: symbols & description database (the last Tier-1 item).
- Tier 2 unchanged (radix, page titles, logic trace, print, quick keys, drag-and-drop toolbar #10).