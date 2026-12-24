# STATE-017 — ASCII data-table exchange (continuation of STATE-016 §3 item 3)

"Continue" session. Implemented **ASCII export / import of a data table** (the RSLogix
export/import-data-table idea, help 199541 family), the next offline-testable gap.

Verification: build **0W/0E**; smoke **211 / 211** (+5 ASCII checks).

---

## 1. What was coded

**Core — `OpenLogix.Core\AsciiDataFile.cs` (new)**
- `Export(DataFile)` → documented plain text. Word files emit `NAME:elem value`; bit-addressable
  files emit `NAME:elem/bit 0|1`; `#` comments and blank lines are ignored.
- `Import(DataFile, text)` → applies assignments, returns the count; throws `FormatException` with a
  line number on a malformed line; refuses bit addresses on non-bit files and out-of-range elements.
- **Provenance:** this is an *open, self-documented* format, explicitly **not** a byte-claim of the
  legacy RSLogix ASCII layout (which could not be verified against the install). Round-trip is exact:
  `Import(Export(f)) == f`.
- Multi-word files (timers/counters, 3 words/element) raise `NotSupportedException` for now.

**App — `ProjectOrganizerForm`**
- Toolbar + right-click gain **Export ASCII…** / **Import ASCII…** (Save/Open dialogs). Import raises
  `Changed` so the data monitor refreshes; failures surface as a message, not a crash.

## 2. Verification
- 5 new smoke checks: word round-trip, bit round-trip (32 lines), comment/blank skipping, bad-value
  rejection, timer refusal. Suite 211/211.

## 3. Still missing / deferred (carried from STATE-016 §3)
1. I/O configuration + force tables — hardware-gated.
2. Program add / delete / rename — needs `LadderProgram.Name` settable + RSS re-export guard.
3. Print/reports, symbols/database editor, project compare, branch comments, tabbed instruction
   toolbar.
4. ASCII exchange for multi-word (timer/counter) files.

## 4. Notes
- ASCII exchange is intentionally word/bit oriented and single-word-per-element; extending to
  timers/counters needs qualifier-aware addresses (`.PRE`/`.ACC`) in the import grammar.