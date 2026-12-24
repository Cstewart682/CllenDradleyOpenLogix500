# STATE-015 — Deeper gap pass: project organizer, statistics, data-file management, instruction clipboard

Session focus: "dig deeper, find the missing components, log what's missing and code them."
I re-read the RSLogix Micro 12 help table of contents (`ref\help_toc_RSMicro.txt`, 704 lines) and the
install tree, then coded the next tier of missing editor/project functionality.

Verification for this session: build **0 warnings / 0 errors**, smoke **206 / 206** (8 new checks),
and a runtime `--demo` screenshot confirming the app still launches with the new menus.

---

## 1. What was still missing (gap list vs RSLogix Micro)

Status key: **[C]** coded this session · **[P]** coded in STATE-014 · **[D]** deferred (below) · **[N/A]** out of scope for v1.

### Project & data management
| Component (help page) | Status |
|---|---|
| Project Tree / organizer (215084, 199881) | **[C]** |
| Project statistics (199776) | **[C]** |
| Create / delete / resize data tables (199541 + Data File dialog) | **[C]** |
| General project information (199332) | [D] (statistics covers the counts) |
| Add / delete / rename program files | [D] (Name is init-only; needs model change) |
| Compiler options (199653) | [N/A] (single fixed compile path) |

### Editor
| Component | Status |
|---|---|
| Undo / Redo (199830/32) | [P] |
| Find / Replace (199566) | [P] |
| Copy / Cut / Paste **rungs** (199818/19) | [P] |
| Copy / paste **individual instructions** (199819, 199368) | **[C]** |
| Cross-Reference (199661) · Go To (199716/223) | [P] |
| Ladder zoom in/out (199299/199359/199360) | [D] |
| Tabbed instruction toolbar / quick keys (199291) | [D] |
| Branch comments | [D] |
| Print / print preview of ladder | [D] |

### I/O, controller, online
| Component | Status |
|---|---|
| I/O configuration / chassis modules (214358, 199419) | [D] (hardware-gated) |
| Force I/O tables (199548…) | [D] (hardware-gated) |
| Who Active / system communications (199483, 199481) | [D] |
| Controller / channel configuration | [D] (hardware-gated) |
| Live scan monitor, status bits, fault decode | done (earlier) |

### Not applicable / future
DH-485 & ControlNet native links [N/A — specs not public]; trends & datalogging [D]; ASCII
import/export of data tables [D]; symbol/database editor [D]; project compare [D].

---

## 2. What I coded this session

**Core (`OpenLogix.Core`)**
- `DataFile.Resize(int)` — grow/shrink a data file preserving leading values, zero-filling growth;
  rejects negative sizes. (`Words` became `{ get; private set; }`.)
- `LadderClipboard` — instruction-level clipboard: `CopyInstruction`, `GetInstructionClone`,
  `HasInstruction`, `ClearInstruction` (deep clones, independent of the source).

**App (`OpenLogix.App`)**
- `ProjectOrganizerForm` (new, modeless) — TreeView of Programs→rungs and Data Files. Double-click a
  rung to navigate (switches program first) or a data file to select it in the monitor. Toolbar /
  right-click: New Data File, Delete, Resize, Refresh. Guards I/O and status files against delete.
  Raises `Changed` so the form refreshes the data monitor.
- `ProjectStatsForm` (new) — read-only report: processor, program/rung/instruction counts, data-file
  count and total data-memory words.
- `LadderCanvas` — `CopySelectedInstruction` / `PasteInstruction`, two new context-menu entries, and
  menu-state gating.
- `MainForm` — Edit menu gains Copy/Paste Instruction (gated); View menu gains Project Organizer and
  Project Statistics; organizer is created on demand, wired to navigate/refresh, and closed on new
  project load.

---

## 3. Verification
- Build 0W/0E. Smoke 206/206 (+8: resize grow/shrink/negative, model create/remove, instruction
  clipboard hold/independent/clear).
- `--demo --shot` renders the main window correctly (no startup regression).
- Two build errors caught and fixed during the pass: a `Size` property hiding `Form.Size` (renamed to
  `Elements`) and `OnClosing` → `OnFormClosing`.

---

## 4. Still missing / deferred (prioritized for next session)
1. **Ladder zoom** — headline GUI, self-contained in the canvas (scale transform + hit-test mapping).
2. **I/O configuration + force tables** — blocked on first hardware session (driver verification).
3. **Program add/delete/rename** — needs `LadderProgram.Name` settable + RSS export re-check.
4. **Print/reports**, **ASCII import/export**, **symbols/database editor**, **project compare**.

## 5. Notes
- The organizer is modeless by design so the editor stays usable; it rebuilds its own tree after each
  data-file change and the form refreshes the monitor via `Changed`.
- Data-file "type" list mirrors MicroLogix tables (B/N/R/T/C/F/ST/S/I/O); T/C use 3 words/element and
  I/O/B/S are bit-addressable, matching `DataModel.CreateForProcessor`.