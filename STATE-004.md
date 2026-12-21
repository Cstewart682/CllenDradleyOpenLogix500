# STATE-004.md — OpenLogix Project State Snapshot #4

**Date:** 2026-12-19T19:48 local (Winnipeg)  
**Predecessor:** STATE-003.md (workspace root)  
**Purpose:** Handoff state — the `.RSS` importer now also **parses the DATA_FILES stream and populates the DataModel** (STATE-003 next-step #1 is done).

---

## 1. Environment (unchanged)

- Workspace `D:\Strata\Workspace`; solution root `D:\Strata\Workspace\OpenLogix`.
- .NET SDK `D:\dotnet` — set `$env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"` in every shell.
- Windows PowerShell only (no grep/wc/uname); `.ps1` needs `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force`.
- Approval policy: "never". State protocol: STATE-NNN.md every ~100k tokens at natural pauses.
- Sample .RSS: `ref\msi\program files\Rockwell Software\RSLogix Micro English\Samples\DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS` (MicroLogix 1100 + PowerFlex 4 Class).

---

## 2. Milestone: DATA FILES Stream → DataModel

The importer now reads the **DATA FILES** stream (the .RSS's second zlib payload) and creates the
add-on data tables (N241, B245, MG243, …) that the ladder references but the processor's default
table set does not include.

### 2.1 Verification (probe `--import`, sample .RSS)

- Ladder side unchanged: 1,367 records, 5 programs, 30 rungs, 458 instructions, 236 units, 869 structural.
- **10 add-on files parsed with sizes:** T238=1, B239=32, B240=5, N241=7, ST242=17, MG243=8,
  F244=6, B245=226, B246=132, N247=55.
- **Seeds verified against ladder operands:**
  - N241:0 = 17 (ladder `MOV(N241:1, N241:0)`, `N241:0 | 17`) ✓
  - B245 stored words `[1,10,100,10,1,262,7,132,…]` match `MOV(10,B245:1) MOV(100,B245:2)
    MOV(10,B245:3) MOV(1,B245:4) EQU(B245:7,132)` ✓
  - F244:0 word0 = 0 (low word of 60.0 = 0x42700000) ✓
  - N247:0 = 0 (`OP_14(N247:0, 0)`) ✓
- **Timer preset** T238:0 = 32767 seeded from the ladder's `OP_A7(T238:0, 0.001, 32767, 17)` record ✓.
- **U0** (256 el) and **Q0** (16 el) add-on placeholders created (no definition in any stream).
- **SCAN TIMER (T237)** reports "declares no size; not imported" (0x0A slot records carry no size field).
- Build: 0 warnings / 0 errors. App launches (pid 14960, "New Project").

---

## 3. DATA_FILES Record Format (decoded)

The stream is an MFC serialization. Layout:

- **Class decls:** `FF FF 80 00 | u16 len | name` — `CDataHolder` @0x00, `CDataFile` @0x12.
- **Type catalog:** 9 built-in names, each `u8 len | name` — OUTPUT, INPUT, STATUS, BINARY,
  TIMER, COUNTER, CONTROL, INTEGER, FLOAT.
- **236 standard-slot records (ID 0x0A):** `03 80 0A 00 | 00×12 | FF FF | u16 counter | 00 | [0A "SCAN TIMER"]`.
  Counters 9..254, 236 unique, **missing exactly {238,239,240,241,242,243,244,245,246,247}** —
  i.e. the 10 add-on-registered numbers. One named slot: SCAN TIMER, counter 0xED=237.
- **10 add-on file records** (IDs 03,04,07,0E,13,08,03,03,03,07), each:
  `03 80 | u16 id | 00×6 | u16 F0 (element count) | u16 F1 (words/elem) | 00 00 | FF FF | values… | u16 num | 00 | u8 len | TYPE NAME | 00×5`.
  - **F0 = element count** (proven: N241 F0=7 = N241:0..6; N247 F0=55 = N247:0..54;
    MG243 F0=8 = MG243:0..7; F244 F0=6 = F244:0..5).
  - **F1 = words per element** (1 for N/B; 2 for F; 3 for T; 25 for MG; 42 for ST).
  - **Value region** = bytes after `FF FF` up to the trailing `u16 num`.
- **Tail records (IDs 0x11–0x27)** @0x2829+: metadata (INT_MAX bounds, 2008 dates, file refs).
- **Tail:** `FF FF 80 00 0D 00 "CSlcMDataFile"` + two records with "M0"/"M1".
- **16 `rDvi e #…` records** (NODE DESCR body): undecoded add-on description blobs; not needed for import.
- **`Extensional_DATA_FILES`** (13,034 B) is a **mirror** of DATA_FILES (same catalog, same types,
  `CSlcMDataFile` tail) — no U/Q/MG definitions. DATA_FILES is sufficient; no U/Q/MG type
  definitions exist in any stream (they are add-on-registered opaque types — confirmed, stop searching).

### 3.1 Type name → file letter (verified against ladder operands)

| Type name | Letter | File | Type name | Letter | File |
|-----------|--------|------|-----------|--------|------|
| NODE TIMER | T | T238 | DC MSGS | MG | MG243 |
| NODE STS | B | B239 | DC FLOATS | F | F244 |
| NODE CTRL | B | B240 | DC STATUS | B | B245 |
| NODE MISC | N | N241 | DC CMMNDS | B | B246 |
| NODE DESCR | ST | ST242 | DC MISC | N | N247 |
| SCAN TIMER | T | T237 | | | |

**U:100 / U:239 / U:240 / U:241** parse as *numberless file U* (number 0, elements 100/239/240/241)
→ file key **U0**. These are *not* the same as B239/N241/B240 (U is a separate add-on namespace;
the ladder uses both B239 and U:239). **Q0:1** → file key **Q0**.

---

## 4. Code Changes

| File | Change |
|------|--------|
| `OpenLogix.Core\Rss\RssDataFiles.cs` | **New.** `RssDataFiles.Parse(body)` → `RssDataFileDef` list. Scans for the `[u16 num][00][u8 len][name][00×5]` tail, walks back to the `03 80` record, distinguishes 0x0A slot vs add-on record by ID, extracts F0/F1, and seeds initial words only when the value-region length matches `F0×F1×2` (floats `F0×4`, packed 2 words/el). Timers and unmapped names are never seeded. |
| `OpenLogix.Core\Rss\RssImporter.cs` | `Import` opens the OLE2 root once and reads **both** streams. New `ApplyDataFiles` (creates tables via `DataModel.GetOrCreateFile`, seeds words, adds U0/Q0 placeholders, applies timer presets from op 0xA7). New `FinalizeReferenceWarnings` (reports still-missing tables). `RssImportReport` gains `ImportedDataFiles` + internal mutable lists + `TimerDefs`. `FindStream` generalized (was `FindProgramFilesStream`). |
| `OpenLogix.RssProbe\Program.cs` | `--import` prints the imported data files + the full table list (name, elements, words, word0). |
| `OpenLogix.App\MainForm.cs` | `ShowImportSummary` lists the data tables created from the DATA_FILES stream. |

`DataModel.GetOrCreateFile(type, number, elementCount, wordsPerElement, bitAddressable)` was the
existing hook — no DataModel changes needed. `Address` already accepts 1-letter types (U, Q) and ST;
**MG (2-letter) does not parse** — MG243 operands stay display-only (acceptable for v1).

---

## 5. Seeding Policy (deliberate)

Seed a table's initial words **only** when the value-region length exactly equals the declared
`F0×F1×2` (or `F0×4` for floats). This length check validates alignment. Structured records
(MG243 messages, ST242 descriptions) deliberately **fail** the check and import **zeroed** —
safer than a misaligned guess. Timers import zeroed; their **preset** comes from the ladder's
op 0xA7 record instead. Files whose value region decodes cleanly and are *not* yet ladder-verified
(B239, B240, B245, B246, N247, N241, F244) are seeded; B245/N241/F244 are additionally
ladder-verified (see §2.1).

---

## 6. Open Items / Known Gaps

1. **GUI Open-dialog click test not performed.** The browser tooling controls web pages only;
   it cannot click a WinForms dialog. The import path is fully verified via `RssProbe --import`
   and the app launches; the dialog is a thin wrapper around the tested `RssImporter.Import`.
2. **Opcode refinement** still pending (STATE-003 #2). `OP_0F/14/15/21/22/23/27/29/3B/3F/9C/A7`
   and the inferred comparator mnemonics (EQU/NEQ/GRT/GEQ/LES/LEQ/OTL/OTU/XIO) are unverified.
3. **U/Q/MG element sizes are placeholders** (U0=256, Q0=16, MG243=1 word/el). True sizes are
   add-on-registered and absent from every stream.
4. **MG243 / ST242 / T237 import zeroed** (structured / no-size). MG operands are display-only
   (Address rejects 2-letter MG).
5. **v2 branch reconstruction** (STATE-003 #3) still ahead.
6. `rDvi e #…` records (NODE DESCR) remain undecoded — not needed for import.

---

## 7. Next Steps

1. **v2 branch reconstruction** — reconstruct branch/rung structure from the skipped
   structural records (0x02–0x05) if the GUI needs branch display.
2. **Opcode refinement** — grep the Help pages (numeric .htm) for the unknown opcodes; confirm
   the inferred comparator set.
3. **GUI polish** — data monitor view for the imported tables; verify the Open dialog end-to-end
   if desktop UI automation becomes available.
4. **STATE-005** at the next checkpoint.