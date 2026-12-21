# STATE-002.md — OpenLogix Project State Snapshot #2 (rev. B)

**Date:** 2026-12-18T20:20 local (Winnipeg) — rev. B supersedes the 19:30 draft  
**Predecessor:** STATE-001.md (workspace root)  
**Purpose:** Full handoff state for continuing in a new chat session.

---

## 1. Project Overview

**OpenLogix** is a Windows desktop application (C# / .NET) for editing Allen-Bradley SLC 500 family PLC programs. The `.RSS` format is the target import/export format.

- **Workspace:** `D:\Strata\Workspace`
- **Solution root:** `D:\Strata\Workspace\OpenLogix`
- **.NET SDK:** `D:\dotnet` — every shell must set:
  ```powershell
  $env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"
  ```
- **Shell:** Windows PowerShell (no `grep`/`wc`/`uname`; use `Get-ChildItem`, `Select-String`, `Measure-Object`). `.ps1` scripts need `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force`.
- **Approval policy:** "never" — proceed without confirmation prompts for routine operations.
- **State protocol:** Write `STATE-NNN.md` roughly every ~100k tokens at a natural pause.

**Sample project:** `DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS` — an **RSLogix Micro** project for a **MicroLogix 1100** controlling a **PowerFlex 4 Class** DC drive. (Not generic SLC 500 — see §7.5.)

---

## 2. Immediate Goal

Opcode census is **complete and verified** (1,367/1,367 records, 34 opcodes). Mystery file types U/Q/MG are **resolved as add-on-registered types** (§7.5). The frontier is now: **build the `.RSS` importer in OpenLogix.Core** (walk logic is proven; see §4, §9).

---

## 3. Key Files

| Path | Role |
|------|------|
| `OpenLogix\rss-raw\PROGRAM_FILES__ObjectData.bin` | 40,686 bytes — inflated PROGRAM FILES stream; **primary analysis input** |
| `OpenLogix\rss-raw\manifest.txt` | 39 streams with sizes + compression status |
| `OpenLogix\rss-raw\MEM_DATABASE__ObjectData.bin` | 144,493 bytes — symbol/tag DB only (e.g. "Node #3 Status Word"); no compiled logic; no U:/Q0/MG symbols |
| `OpenLogix\rss-raw\DATA_FILES__ObjectData.bin` | 11,410 bytes — data type catalog + (unparsed) file instances; §7.3 |
| `OpenLogix\rss-raw\COMPILER__ObjectData.bin` | 119,535 bytes — near-binary compile metadata; §7.4 |
| `OpenLogix\rss-raw\RCP_HOLDER__ObjectData.bin` | 8,504 bytes — recipes (CRCPHolder/CRCPFile/CRCPData; N255:0/32/64/…/192) |
| `OpenLogix\src\OpenLogix.RssProbe\Program.cs` | Probe tool, `--scan` mode → `scan-out.txt` |
| `scan-out.txt` (workspace **root**) | 187 KB — record+trail context + opcode fingerprints |
| `OpenLogix\map-walker.ps1` | Structural walker — **fixed this session** (accepts len==0 operands; complete knownOps) |
| `map-out.txt` (workspace **root**) | 3,026 lines — **full-stream walk, 1,367/1,367 records** |
| `ladder-decode.txt` (workspace root) | 1,414 lines — prior decode pass |
| `ref\msi\...\RSLogix Micro English\Help\` | RSMicro (706 topics), SLCINST (464), MICROINSET (251), RSLX500 — all numeric-named .htm; grep contents, index via `<title>` |

---

## 4. Confirmed Binary Structure (PROGRAM_FILES stream)

### 4.1 Class declarations (stream head)

```
FF FF 80 | u8 00 | u16 len | name | 00
```

Six classes: `CProgHolder` @0x00, `CLadFile` @0x13, `CRung` @0x5E, `CBranchLeg` @0x69, `CIns` @0x7B, `CBranch` @0x0A86 (lazy — appears mid-stream). DATA_FILES stream has its own: `CDataHolder`, `CDataFile`, `CSlcMDataFile`.

### 4.2 Five ladder programs (CORRECTED — previously believed to be 2)

Each program = name record + rungs + terminator. Name records: `03 80 | u16 A | 01 00 | "NAME"` (A ≠ string length; treat as ID).

| Program | Name @ | END @ (op 0x0C) | Trailing MARK_01 @ |
|---------|--------|------------------|--------------------|
| MAIN | 0x49 | 0x1C0 | 0x1CF |
| USER PRGRM | 0x9DC | 0x24D5 | 0x24E4 |
| PVC CTRL | 0x304E | 0x53F7 | 0x5406 |
| NODE CTRL | 0x541E | 0x5AF9 | 0x5B08 |
| DRIVE CTRL | 0x5B20 | 0x9EC7 | 0x9ED6 |

**Program body pattern:**
```
[name record] [leading rung — NO RUNGHDR, NO MARK_00] 
[RUNGHDR MARK_00 instructions… MARK_01] × N
[MARK_00 + END + MARK_01]   ← program terminator (pseudo-rung)
```
- First rung of MAIN (@0x8F–0xC7) starts directly with XIC — no header. Verify whether other programs share this.
- Every program ends `END` (op 0x0C) followed by exactly one trailing MARK_01 (op 0x01).
- op-0x00 count = 34, op-0x01 count = 35 (30 rung-ends + 5 trailing; 4 rungs appear to lack a MARK_01 — resolve during importer walk).

### 4.3 CIns records (core encoding)

```
0B 80 | u16 cnt | [u8 len + ASCII]×cnt | u16 flag | u16 op | trail
```
- `cnt` = operand count (0–6). Each operand: `u8 length` + ASCII, **no null**. **len==0 is legal** (op 0x9C records have an empty middle operand — the parser MUST accept it; this was a bug).
- `flag=1` → real instruction; `flag=0` → structural/no-operand record.
- **Trail:** 11–16 variable bytes after each record; re-encodes operand data (e.g. `U:100` trail contains `00 02 64 00`, 0x64=100). Redundant — **skip for import**.
- Total gap/trail bytes ≈ 15,218 of 40,686.

### 4.4 RUNGHDR

`07 80 | 09 80 | u16 NN | 00 00` (6 bytes) before each headed rung. 34 total. **NN ∈ {3,4,5,6}** observed. **NN is NOT the rung's record count** (disproved: NN=6 rung spans 71 records). Possibly branch/leg count — unresolved, non-blocking.

### 4.5 Structural records (flag=0, cnt=0)

| Op | Count | Role |
|----|-------|------|
| 0x00 | 34 | Rung start (MARK_00) — confirmed |
| 0x01 | 35 | Rung end (MARK_01) — confirmed |
| 0x02 | 80 | Structural pair with 0x03 — branch/leg family (hypothesis; appears only in complex programs) |
| 0x03 | 80 | ditto |
| 0x04 | 333 | Wraps individual instructions in complex programs (hypothesis: leg start) |
| 0x05 | 333 | Wrapper close (hypothesis: leg end) |
| 0x0C | 5 | END — confirmed |

0x02–0x05 appear **only** in the complex programs (PVC/NODE/DRIVE CTRL), interleaved with flag=1 records (e.g. `04 ins 05 04 ins 05 …`). Harmless to skip in v1; needed for branch reconstruction in v2.

### 4.6 op 0x09 (flag=1, cnt=0, 9×)

Unknown. Appears near ends of complex rungs, just before MARK_01. Possibly a rung-level marker (comment/label/MCR?). Non-blocking.

### 4.7 UNIT records = empty rung slots (CONFIRMED this session)

`03 80 | u16 NN | 00…00 | u32 counter` (21 bytes). **236 total**, in three clusters: 1 @0x34 (between class decls and MAIN name), **97 @0x1E7–0x9C7** (after MAIN's END), **138 @0x24FC–0x3039** (after USER PRGRM's END). None after the last three programs. Counter = rung-slot index (dense run counts 3…99). Interpretation: unused slots in CLadFile's rung array. **Skip for import.**

### 4.8 Other markers

- `09 80` standalone: 367 occurrences ≈ 333 (leg markers?) + 34 (inside RUNGHDRs) — arithmetic fits, semantics unverified.
- `03 80` total in stream: 241 = 236 units + 5 name records.

---

## 5. Opcode Map (34 opcodes — exact census, walker-verified)

| Op | Cnt | Flag | Operand fingerprint | ID | Confidence |
|----|-----|------|---------------------|----|------------|
| 0x00 | 34 | 0 | — | Rung start | confirmed |
| 0x01 | 35 | 0 | — | Rung end | confirmed |
| 0x02 | 80 | 0 | — | Structural (branch family) | hypothesized |
| 0x03 | 80 | 0 | — | Structural | hypothesized |
| 0x04 | 333 | 0 | — | Instruction wrapper (leg start?) | hypothesized |
| 0x05 | 333 | 0 | — | Wrapper close (leg end?) | hypothesized |
| 0x09 | 9 | 1 | — | Unknown (near rung end) | open |
| 0x0C | 5 | 1 | — | END | confirmed |
| 0x13 | 1 | 1 | `T238:0` | Timer (TON/TOF/RTO?) | likely |
| 0x14 | 2 | 1 | `N241:6\|17`, `N247:0\|0` | MOV-like (addr\|val) | likely |
| 0x15 | 7 | 1 | `U:100`, `U:239`, `U:240`, `U:241` | Op on U file (add-on type) | open |
| 0x16 | 2 | 1 | `Q0:1` | Op on Q file | open |
| 0x1C | 52 | 1 | 4 ops `[val\|val\|addr\|binval]`, e.g. `[10\|10\|B245:1\|0000000000001010]`, `[247\|247\|MG243:0.NOD\|1]` | MOV family w/ computed operands | likely MOV |
| 0x21 | 12 | 1 | `[0\|#B239:0\|31]` | Indirect addressing | open |
| 0x22 | 24 | 1 | `[#N247:41\|#B245:[N247:37]\|6]` | All-indirect (COP candidate?) | open |
| 0x23 | 1 | 1 | `[B246:2\|0000h\|-64\|-64\|B246:2\|0000h]` | Complex math | open |
| 0x27 | 26 | 1 | 6 ops, 3 pairs, e.g. `[1\|1\|N241:0\|17\|N241:0\|17]` | CPT-like compute family | open |
| 0x29 | 11 | 1 | 6 ops, mixed int/float, MG243 refs | Compute family | open |
| 0x2A | 7 | 1 | 6 ops, binary/float pairs | Compute family | open |
| 0x2F | 10 | 1 | bit addresses | OTE | confirmed |
| 0x30 | 31 | 1 | bit addresses | XIO | likely |
| 0x31 | 57 | 1 | bit addresses | OTL | likely |
| 0x32 | 49 | 1 | 4 ops `[A\|valA\|B\|valB]` | CMP family | likely |
| 0x33 | 22 | 1 | 4 ops, same shape | CMP variant | likely |
| 0x34–0x37 | 2 each | 1 | 4 ops | CMP variants (GE/GT/LE/LT?) | likely |
| 0x39 | 91 | 1 | bit addresses | XIC | confirmed |
| 0x3A | 32 | 1 | bit addresses | OTU | likely |
| 0x3B | 2 | 1 | `Q0:1` | Same family as 0x16 | open |
| 0x3F | 2 | 1 | 6 ops `[17\|17\|N241:0\|17\|N241:5\|0]` | Compute family (w/ 0x27/0x29/0x2A) | open |
| 0x9C | 8 | 1 | `[MG243:x\|(empty)\|B246:50]` | MG-file op, drive-control related | open |
| 0xA7 | 1 | 1 | `[T238:0\|0.001\|32767\|17]` | Timer definition record (not an instruction) | likely |

Import rule for unresolved ops: emit `OP_0xNN` with operands verbatim. Never guess a name in UI.

---

## 6. Operand Formats Observed

- Standard: `file:element[/bit]` — `I:0.0/5`, `B246:1/0`, `T238:0`
- Indirect: `#file:elem` — `#B239:0`, `#N247:41`, `#ST242:1`
- **Nested indirect:** `B245:[N247:19]`, `B245:[N247:14]/0` (element index taken from another file)
- **Named bits:** `MG243:7/DN` (done bit), `MG243:0.NOD`
- **Bracket suffix:** `B240:2/[B246:0]` (seen on op 0x3A)
- Values: decimal (`17`), binary strings (`0000000000001010`), hex (`0000h`), float (`0.001`), negatives (`-64`)
- **Empty operand:** len==0 (op 0x9C middle operand) — parser must accept

---

## 7. Other Streams

### 7.1 MEM_DATABASE (144,493 B)
Symbol/tag database (human-readable names like "Node #3 Status Word"). Contains no compiled logic and **no** U:/Q0/MG symbols (those are raw addresses, not tags).

### 7.2 DATA_FILES / Extensional_DATA_FILES (11,410 / 13,034 B)
Classes `CDataHolder`, `CDataFile`, `CSlcMDataFile`. Type catalog (u16 len + name + `03 80 counter` unit per type): OUTPUT, INPUT, STATUS, BINARY, TIMER, COUNTER, CONTROL, INTEGER, FLOAT, SCAN TIMER, NODE TIMER, NODE STS, NODE CTRL, NODE MISC, NODE DESCR, DC MSGS, DC FLOATS, DC STATUS, DC CMMNDS, DC MISC. 267 `03 80` markers; **file instance records (N241, B245, MG243…) not yet located** — needs proper parse, not string grep.

### 7.3 RCP_HOLDER (8,504 B)
Recipes: `CRCPHolder`/`CRCPFile`/`CRCPData`; elements `N255:0/32/64/96/128/160/192`.

### 7.4 COMPILER (119,535 B)
Near-binary; only 19 strings: `CompilerInterface`, `DRV_CTRL`, then repeated `rDvi e #` + counter (the same `rDvi e #` header also appears in DATA_FILES). Probably per-instruction compile metadata. **Do not chase for import.**

### 7.5 U / Q / MG file types — RESOLVED (as opaque add-on types)
Byte-grep of **all 39 streams**: `U:100`, `Q0:1`, `MG243` occur **only** as operand strings inside PROGRAM_FILES. Not in MEM_DATABASE, DATA_FILES, Help (MicroLogix function files are BHI/CS0/CS1/CS2/DAT/ES/ES1/MMI/TPI only), or COMPILER. **Conclusion:** file types registered by the PF4CLASS add-on (custom PowerFlex 4 drive-control support; the "DC" types in Extensional_DATA_FILES are its documented data files). Importer treats file-type letters as opaque strings; no validation against them. **Stop searching for definitions.**

### 7.6 VBA project
The .RSS embeds a VBA project (`apc__The_VBA_Project__*` streams, incl. `RSLogix_500_Project` VBA, ~3.5 KB total). Not analyzed; likely irrelevant to import.

---

## 8. Dead Ends / Do Not Repeat

- **Hand-decoding hex dumps** — error-prone; use code that reads real bytes.
- **MEM_DATABASE** has no compiled logic and no U/Q/MG symbols.
- **`rss-raw` is under `OpenLogix\`** — use absolute paths. `scan-out.txt`/`map-out.txt`/`ladder-decode.txt` are at workspace **root**.
- **"Two-section" model of PROGRAM_FILES is wrong** — there are **5 programs** (corrected this session).
- **NN ≠ rung record count** (disproved; NN=6 rung spans 71 records).
- **U/Q/MG are not defined anywhere in the file or Help** — add-on types; importer treats them as opaque. Don't search further.
- **`rDvi e #` strings** (DATA_FILES + COMPILER) are an undecoded record header — don't chase.
- **DATA_FILES** resists string-grep — file instances need a real parse (type+number binary records).
- **Help pages** are numeric-named .htm — grep contents; index via `<title>` tags.
- **PowerShell execution policy** blocks scripts — `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force` first.
- **Trail bytes** — skip for import (redundant re-encoding).
- **21-byte units** — empty rung slots; skip.

---

## 9. Next Steps (in order)

1. **Build the `.RSS` importer in OpenLogix.Core** (v1, import-only):
   - OLE2 open → zlib-inflate PROGRAM_FILES stream (walker logic from `map-walker.ps1` is proven: 1,367/1,367).
   - Walk: class decls → 5 name records → per program: optional leading headerless rung, headed rungs (RUNGHDR+MARK_00…MARK_01), terminator (MARK_00+END+MARK_01).
   - Skip: trails, 21-byte units, 0x02/0x03/0x04/0x05 wrappers (v1), op 0x09 (record but ignore).
   - Emit program/rung/instruction tree; operands as verbatim strings; unresolved ops as `OP_0xNN`.
   - **Validation targets:** 1,367 records, 34 opcodes, 5 programs, 34 RUNGHDRs, 5 ENDs, 236 units skipped.
   - Open details to resolve during walk: leading-rung pattern in programs 2–5; the 4 rungs lacking MARK_01; exact 02/03/04/05 semantics (v2).
2. **Parse DATA_FILES file instances** (type+number records) → project file map for address validation/UI.
3. **Wire importer into MainForm's Open**; test against the sample .RSS end-to-end.
4. **v2:** branch reconstruction (0x02/0x03/0x04/0x05 + CBranch class), opcode ID refinement (Help SLCINST grep), OLE2 re-serialization for export.
5. **Write STATE-003.md** at next checkpoint.

---

## 10. Tooling Status

- **`OpenLogix\map-walker.ps1`**: working, full-stream. Parses all 1,367 records (fixed len==0 operands + complete knownOps this session). Output → `map-out.txt` (3,026 lines: 1,367 REC, 1,377 GAP, 236 UNIT, 34 RUNGHDR, 6 CLASS, 5 MARK03).
- **`RssProbe --scan`**: working → `scan-out.txt` (187 KB).
- **`dotnet build src\OpenLogix.RssProbe`**: 0 errors, 0 warnings.

---

## 11. Constraints Reminders

- Workspace `D:\Strata\Workspace` (not C:). .NET SDK `D:\dotnet` (set env vars every shell).
- Windows PowerShell only. Approval policy "never".
- State protocol: `STATE-NNN.md` every ~100k tokens at natural pause.

---

**End of STATE-002.md (rev. B)**