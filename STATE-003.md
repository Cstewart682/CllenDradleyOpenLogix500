# STATE-003.md — OpenLogix Project State Snapshot #3

**Date:** 2026-12-19T14:45 local (Winnipeg)  
**Predecessor:** STATE-002.md (rev. B, workspace root)  
**Purpose:** Handoff state — the `.RSS` importer is **built, tested, and wired into the app**.

---

## 1. Environment (unchanged)

- Workspace `D:\Strata\Workspace`; solution root `D:\Strata\Workspace\OpenLogix`.
- .NET SDK `D:\dotnet` — set `$env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"` in every shell.
- Windows PowerShell only (no grep/wc/uname); `.ps1` needs `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force`.
- Approval policy: "never". State protocol: STATE-NNN.md every ~100k tokens at natural pauses.
- Sample .RSS: `ref\msi\program files\Rockwell Software\RSLogix Micro English\Samples\DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS` (MicroLogix 1100 + PowerFlex 4 Class).

---

## 2. Milestone: `.RSS` Importer Complete

### 2.1 What was built

| File | Change |
|------|--------|
| `OpenLogix\src\OpenLogix.Core\Rss\RssImporter.cs` | **New.** Full importer: OLE2 open (OpenMcdf) → zlib-inflate PROGRAM FILES → anchor-based walk → `Project`/`LadderProgram`/`Rung`/`Instruction` model. |
| `OpenLogix\src\OpenLogix.Core\OpenLogix.Core.csproj` | Added `OpenMcdf 3.0.0` + `NU1902` suppression. |
| `OpenLogix\src\OpenLogix.RssProbe\OpenLogix.RssProbe.csproj` | Added `ProjectReference` to Core. |
| `OpenLogix\src\OpenLogix.RssProbe\Program.cs` | New `--import <file.RSS>` mode: runs the importer, prints the report. |
| `OpenLogix\src\OpenLogix.App\MainForm.cs` | Open dialog accepts `*.RSS`; dispatches to `RssImporter`; `ShowImportSummary` message box; imported projects start unsaved (`_file=""`), saved via Save Project As (.olx). |

Solution builds clean (0 warnings, 0 errors). App startup verified (process alive, closed cleanly).

### 2.2 Validation — all targets met (sample file)

| Metric | Expected | Actual |
|--------|----------|--------|
| CIns records parsed | 1,367 | **1,367** ✓ |
| Programs | 5 | **5** ✓ (MAIN, USER PRGRM, PVC CTRL, NODE CTRL, DRIVE CTRL) |
| Rungs | 30 (= 35 MARK_01 − 5 terminators) | **30** ✓ (4/5/3/3/15 per program) |
| Instruction instances | 458 | **458** ✓ |
| 21-byte units skipped | 236 | **236** ✓ |
| Structural CIns skipped | 835 (0x02/03 ×160, 0x04/05 ×666, 0x09 ×9) | **835 + 34 RUNGHDR = 869** ✓ |

Arithmetic: 1,367 = 458 instructions + 835 structural CIns + 74 boundary markers (34 MARK_00 + 35 MARK_01 + 5 END). ✓

### 2.3 New findings this session

1. **Name-record `A` field = rung count including the END terminator** — verified on all 5 programs: MAIN 4+1=5=A, USER PRGRM 5+1=6, PVC CTRL 3+1=4, NODE CTRL 3+1=4, DRIVE CTRL 15+1=16. (Mystery from STATE-002 §4.2 resolved.)
2. **Name-record tail structure**: after the name comes `[X][00 00][A u16]` where X is a file-number byte (0x64=U:100 for USER PRGRM, 0xEF=U:239, 0xF0=U:240, 0xF1=U:241). For MAIN/PVC/NODE the name is followed by 00 padding first.
3. **Name-parse ambiguity**: "USER PRGRM" is followed by 0x64 ('d', printable) then 00 00 — byte-identical to a null-terminated "USER PRGRMd". Importer heuristic: drop a trailing lowercase letter when followed by `00 00` (RSLogix names are conventionally uppercase). Only the sample's USER PRGRM is affected; revisit if a lowercase-final name ever misparses.
4. **Op 0x1C = MOV confirmed by evidence**: in all 52 records the second pair (destination) is always an address, never a constant — impossible for comparators, decisive for MOV.
5. **Pair-shaped operand rule**: opcodes 0x1C/0x23/0x27/0x29/0x2A/0x32–0x37/0x3F store `(typed-address, resolved-value)` pairs; the importer keeps only even-indexed operands (the typed text). Result: `MOV(10, B245:1)`, `EQU(B245:1, 0)`, `OP_27(N247:10, 47, N247:17)` — editor-clean.
6. **Referenced data files** (from operands): B239, B240, B245, B246, B3, F244, I, MG243, N241, N247, Q0, S, ST242, T238, U — 12 of 15 outside the ML1100 default table set (awaiting DATA FILES import).

### 2.4 Opcode map as implemented (`RssImporter.cs`)

- **Verified:** XIC (0x39), OTE (0x2F), END (0x0C), MOV (0x1C).
- **Inferred (warned in UI):** OTL (0x30), OTU (0x31), XIO (0x3A), EQU/NEQ/GRT/GEQ/LES/LEQ (0x32–0x37).
- **Verbatim `OP_Nx`:** 0x13, 0x14, 0x15, 0x16, 0x21, 0x22 (COP-like), 0x23, 0x27 (LIM-like), 0x29, 0x2A, 0x3B, 0x3F, 0x9C, 0xA7 (timer definition — kept for data).
- **Skipped structural:** 0x00/0x01 (rung boundaries), 0x02–0x05 (branch/leg wrappers, 333+333 and 80+80 pairs — complex programs only), 0x09 (9×, unknown, near rung ends).
- Candidates for later confirmation: 0x21 ≈ FLL-like `[const|indirect|len]`; 0x22 ≈ COP `[#src|#dst|len]`; 0x27 ≈ LIM (middle pair usually constant); 0x2A writes to float file F244.

---

## 3. Remaining Open Items

1. **DATA_FILES / Extensional_DATA_FILES parse** — file instances (type+number+size for N241, B245, MG243, U, Q, ST242, F244…) → build real `DataModel` tables so imported programs can be monitored/executed. Stream resists string-grep; needs a binary parse (267 `03 80` markers; type catalog already known).
2. **Opcode identity refinement** — grep Help (`RSMicro` 706 topics, `SLCINST` 464, `MICROINSET` 251; numeric .htm filenames, index via `<title>`) for: 0x30/0x31/0x3A permutation (XIO/OTL/OTU), comparator order (0x32–0x37), 0x21/0x22/0x23/0x27/0x29/0x2A/0x3F, op 0x09, RUNGHDR NN field.
3. **v2 branch reconstruction** — 0x02/0x03 (80×80) and 0x04/0x05 (333×333) wrapper semantics; `CBranch` class; BST/NXB/BND element mapping. Currently imported as flat instruction sequences (harmless for display; wrong for branch rendering).
4. **Export / OLE2 re-serialization** — not started; importer is import-only by design.
5. **GUI test of Open dialog** — importer verified via `RssProbe --import`; the MainForm path compiles and the app starts, but the Open→import→canvas flow hasn't been clicked through.

---

## 4. Next Steps (in order)

1. Parse DATA_FILES stream → `DataModel` population for imported projects (auto-create referenced tables with sizes from the file).
2. Grep Help for opcode identities; promote verified mnemonics out of the "inferred" warning list.
3. Click-test the GUI: Open the sample .RSS, check program box, ladder canvas, data monitor.
4. v2: branch reconstruction from 0x02–0x05 + CBranch.
5. STATE-004.md at next checkpoint.

---

## 5. Tooling Status

- `RssProbe --import <file.RSS>` — **works**; prints records/programs/rungs/instructions, per-program rung previews, referenced files, warnings.
- `RssProbe --raw/--scan/--ladder/--strings/--hex/--api` — unchanged, still work.
- `OpenLogix\map-walker.ps1` + `map-out.txt` (workspace root) — reference walker (PowerShell); importer supersedes it.
- `scan-out.txt` — moved to `OpenLogix\scan-out.txt`.

---

**End of STATE-003.md**