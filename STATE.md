# OpenLogix — Living State Log

> Single living document consolidating the former per-state logs (STATE-001 … STATE-023).
> New entries append a `## STATE-NNN — title` section at the bottom; do not recreate individual files.

## STATE-001 — OpenLogix project state

**Date:** 2026-12-18 (America/Winnipeg) · **Session:** be06abaf · **Numbering:** this is state snapshot #1. New sessions must read the highest-numbered `STATE-*.md` first, and write the next one when due (see §9 protocol).

---

## 1. Project goal

Build **OpenLogix** — an RSLogix 500-style PLC programming tool for **MicroLogix** targets, written as a **C#/.NET Windows desktop app** (WinForms). Scope agreed with user: offline ladder editor + project file save/load + **scan-cycle simulator** (watch logic execute). Hardware comms (DF1 serial/Ethernet to a real PLC) are a **later phase**, out of scope for v1.

The user's stated ambition is "functionally identical to RSLogix 500"; agreed reality: a faithful working subset — same ladder concepts, same instruction set, same `.RSS` file structure so reference files can be read, plus online monitoring and scanning.

## 2. Environment / toolchain (important gotchas)

- **Workspace:** `D:\Strata\Workspace` (deliberately moved off C: — C: had only ~3.6 GB free; D: has ~786 GB). Do not move project files back to C:.
- **.NET SDK 8.0.428** installed at **`D:\dotnet`** (user-level `DOTNET_ROOT=D:\dotnet` is set, but the **user PATH does NOT include `D:\dotnet`**, and `C:\Program Files\dotnet\dotnet.exe` is a runtime-only host without an SDK). In every fresh shell, do:
  ```powershell
  $env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"
  ```
  before `dotnet build/run`.
- Shell is Windows PowerShell (no `uname`/`grep`/`wc`; use `Get-ChildItem`, `Select-String`, `Measure-Object`; `Join-String` does NOT exist in this PowerShell).
- Execution policy previously blocked scripts; installer script needed `-ExecutionPolicy Bypass`.

## 3. Repository layout

```
D:\Strata\Workspace\
├─ OpenLogix\                    ← the product
│  ├─ OpenLogix.sln              (4 projects, all build clean as of this snapshot)
│  ├─ src\OpenLogix.Core\        net8.0 class library
│  │  ├─ DataModel.cs, Project.cs, ProcessorType.cs, Class1.cs(stub)
│  │  ├─ Addressing\Address.cs
│  │  ├─ Execution\Scanner.cs (~960 lines, scan engine), Execution\ExpressionParser.cs
│  │  ├─ Instructions\InstructionCatalog.cs (79 defs), InstructionDef.cs
│  │  ├─ Ladder\Ladder.cs
│  │  └─ Persistence\ProjectStore.cs   (native project format ".olx")
│  ├─ src\OpenLogix.App\         net8.0-windows WinForms
│  │  └─ MainForm.cs, LadderCanvas.cs, DataMonitorControl.cs,
│  │     InstructionPickerForm.cs, NewProjectForm.cs, Program.cs
│  ├─ src\OpenLogix.Smoke\       test harness (console app, hand-rolled asserts)
│  ├─ src\OpenLogix.RssProbe\    dev tool: .RSS (OLE2) inspector
│  ├─ rss-raw\                   fully-inflated .bin dump of every stream of the
│  │                             sample .RSS + manifest.txt (analysis fuel)
│  ├─ rss-dump.txt, rss-walk.txt, ref-api.txt   (older probe outputs)
│  └─ demo-shot.png, demo-shot2.png             (UI screenshots from earlier)
├─ ref\                          ← RSLogix Micro v12.00.01 DVD contents, extracted
│  ├─ msi\program files\Rockwell Software\RSLogix Micro English\
│  │  ├─ Help\SLCINST\*.htm      (~2,600 extracted help pages — instruction
│  │  │                           reference; use for semantics when unsure)
│  │  ├─ Samples\DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS  (66,048 B)
│  │  │                           ← THE reference .RSS file (MicroLogix 1100
│  │  │                           drive-control sample, ladder + data files)
│  │  └─ System32\ (mfc71.dll etc.), RSLGX_CT.dll, RSLGX_DB.DLL
│  └─ rss_dump\                  stream dump tree (PROGRAM FILES, DATA FILES, …)
├─ RSLogix_Micro\                original DVD drop
├─ tools\rssexplore\             earlier OLE2 exploration tool (OpenMcdf-based)
├─ .tools\dotnet-install.ps1
└─ ladder-decode.txt, ladder-run.log, strings-*.txt   ← latest .RSS decode work
```

## 4. What works (verified this snapshot)

- **Solution builds clean**: `dotnet build` 0 errors (App, Core, Smoke, RssProbe).
- **Smoke suite: 135 passed, 0 failed** (`dotnet run --project src\OpenLogix.Smoke` from `OpenLogix\`). Covers: project round-trip through `.olx`, comments/name/processor survive, negative counter accum, timer preset/accum, ladder execution on load (rung 0 + branch rungs), garbage/unknown-instruction/OOB-index/duplicate-name rejection.
- **Instruction catalog: 79 defs** (executable set includes XIC XIO OTE OTL OTU OSR OSF ONS MOV MVM AND OR XOR NOT EQU NEQ LES LEQ GRT GEQ MEQ LIM ABS ADD SUB MUL DIV DDV NEG CPT SCL SCP SWP GCD TON TOF RTO RES CTU CTD JMP LBL MCR JSR SBR RET SUS TND END REF INT STS STD STE UID UIF SVC COP CPW FLL FBC DDT BSL BSR FFL FFU LFL LFU DCD ENC SQO SQC SQL; others recognized-but-not-executed: PID MSG RCP PTO PWM etc. — check `InstructionCatalog.cs` for the `executable` flags).
- **ProcessorType**: MicroLogix 1000/1100/1200/1400/1500 with per-model memory sizes, I/O image words, default data files.
- **Scan engine** (Scanner.cs): series/parallel evaluation, branches, timers/counters, one-shots, jumps, MCR, subroutines; `ExecuteProgram` uses a while-loop checking `jumpTarget` at the TOP of each pass so a JMP on the last rung is honored.

## 5. Critical semantic decisions (do not regress these)

These were bugfixes landed 2026-12-18; smoke suite guards them:

1. **DataModel words are stored UNSIGNED** (`value & 0xFFFF` in `SetWord`). Consumers apply signed-16 interpretation: `Scanner.ResolveWord`/`ResolveToken` sign-extend via `unchecked((short)GetWord(addr))`; `DataFile.CounterAccum` sign-extends (CTD counts into negatives); `TimerAccum` stays unsigned. This makes MVM/MEQ bit-mask ops round-trip (MVM result 0xAAFF) while ABS/NEG/arithmetic see signed values.
2. **One-shot (ONS/OSR) contact-form instructions must be evaluated every scan even when their series rung state is false**, so `OneShotRisingContact` can reset edge memory.
3. **JMP on last rung** honored via the top-of-pass `jumpTarget` check (see §4).

## 6. .RSS format reverse-engineering — STATUS: in progress (this is the active frontier)

Reference file: the 66 KB sample .RSS above. Established facts:

- **.RSS = OLE2 compound file** (read with OpenMcdf — used by RssProbe and tools\rssexplore). NOT plain text.
- Named streams include: `PROGRAM FILES`, `DATA FILES`, `MEM DATABASE`, `COMPILER`, `PROCESSOR`, `WORKSPACE`, `VERSION`, `IO CONFIGURATION`, `CHANNEL CONFIGURATION`, `RCP HOLDER`, `RECIPE FILES`, `REPORT OPTIONS`, `TRENDS`, `GRAPIC FILES`, `Extensional DATA FILES`, `CUSTOM DATA MONITORS`, `DATALOGGING CONFIGURATION`, plus an `apc\The VBA Project\...` tree (VBA macros — ignore for v1).
- Some stream payloads are **zlib-compressed**; RssProbe's `TryInflate` handles it. `RssProbe --raw <file.RSS> <outdir>` writes every stream fully inflated as `<STREAM>__ObjectData.bin` + `manifest.txt` → current copies in `OpenLogix\rss-raw\`.
- **PROGRAM FILES stream** (~40 KB) is MFC-serialized ladder. Class hierarchy seen in strings: `FF FF 80 00 [u16 len] [name]` → `CProgHolder`, `CLadFile`, `CRung`, `CBranchLeg`, `CIns`. Record framing for an instruction: `WORD count + count×(len-prefixed string operand) + WORD flag + WORD opcode`.
- **Confirmed opcodes** (from decode of sample): `0x39`=XIC, `0x2F`=OTE, `0x32`=EQU, `0x33`=NEQ, `0x34`=GRT, `0x35`=GEQ, `0x36`=LES, `0x37`=LEQ, `0x0C`=END, branch/leg markers `0x00`–`0x05` (`0x00/0x01`=MARK_00/01, `0x02/0x03`=BST/BND?, `0x04/0x05`=LEG_START/LEG_END — 333 each).
- **Unresolved opcodes** (counts from `ladder-decode.txt`, 1,367 records total): `0x31`(57), `0x1C`(52), `0x3A`(32), `0x30`(31), `0x27`(26), `0x22`(24), `0x21`(12), `0x29`(11), `0x09`(9), `0x9C`(8), `0x15`(7), `0x2A`(7), `0x14`(2), `0x3B`(2), `0x16`(2), `0x3F`(2), `0x23`, `0xA7`, `0x13` (1 each). Likely candidates: 0x31/0x30/0x3A = OTL/OTU/OSR family or comparisons; must be confirmed against the sample's actual rungs, not guessed.
- **DATA FILES stream** strings: classes `CDataHolder`, `CDataFile`, `CSlcMDataFile`; data types `OUTPUT, INPUT, STATUS, BINARY, TIMER, COUNTER, CONTROL, INTEGER, FLOAT`.
- **Open questions (settle with code, not speculation):** meaning of the `0B 80` record prefix; trailing bytes between instructions; what operand `U:100` means; the `B245`/`B246` address-like tokens; whether MEM DATABASE (40 KB dump) holds the address-table/initial values needed for round-trip.
- Tools to keep using: `RssProbe` (`--raw`, `--api` modes) and ad-hoc hex/string dumps; outputs land in `OpenLogix\rss-raw\`, workspace-root `ladder-decode.txt`, `strings-*.txt`.

## 7. Roadmap / next steps

1. **Finish PROGRAM FILES decode** (active task at snapshot time): resolve the ~19 unknown opcodes by cross-referencing the sample ladder rungs with the Help pages (`ref\msi\...\Help\SLCINST\`), then decode the full ladder of the sample.
2. **Build the .RSS importer** in Core (read PROGRAM FILES + DATA FILES + MEM DATABASE into the Project model). Round-trip goal: open sample → equivalent ladder in OpenLogix.
3. Keep `.olx` as the native format; `.RSS` is import-only for v1 (export later if desired — writing valid OLE2+MFC serialization is hard and not required).
4. UI polish / data monitor / instruction picker already exist; wire the importer into MainForm "Open".
5. Later phases (not started, agreed): RSLogix-style online monitoring UX refinement; DF1 hardware comms.

## 8. Working agreements with the user (process, not code)

- **STATE.md protocol (NEW, set 2026-12-18):** write a sequentially numbered state snapshot (`STATE-001.md`, `STATE-002.md`, …) in `D:\Strata\Workspace` **once every ~100,000 tokens generated**. Do **not** interrupt an in-flight task to write one — do it at a convenient pause between steps. Each snapshot must contain everything needed to resume in a fresh chat.
- **Performance lesson from this session:** earlier turns fell into a reasoning repetition loop because binary-format questions were being hand-decoded from truncated hex dumps instead of being settled by writing/running parser code, and because context compaction kept dropping byte-level detail. Rules adopted: (a) settle format questions with code that reads real bytes, (b) one concrete verifiable step per turn, (c) ground claims in files on disk, re-read rather than recall after any compaction.
- Approval policy was changed by the user from "ask" to "never" — proceed without confirmation prompts for routine operations.

## 9. How to resume in a fresh session

1. Read this file (or the highest `STATE-*.md`).
2. `Set-Location D:\Strata\Workspace\OpenLogix`; set `$env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"`.
3. Verify baseline: `dotnet build` (expect 0 errors) and `dotnet run --project src\OpenLogix.Smoke` (expect **135 passed, 0 failed**).
4. Continue with §7 step 1 using `OpenLogix\rss-raw\PROGRAM_FILES__ObjectData.bin` and `ladder-decode.txt`; sample .RSS path in §3.
5. When ~100k tokens have been generated since the last snapshot, write `STATE-002.md` at the next natural pause.

## STATE-002.md — OpenLogix Project State Snapshot #2 (rev. B)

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

## STATE-003.md — OpenLogix Project State Snapshot #3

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

## STATE-004.md — OpenLogix Project State Snapshot #4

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

## STATE-005.md — OpenLogix Project State Snapshot #5

**Date:** 2026-12-19T21:55 local (Winnipeg)  
**Predecessor:** STATE-004.md (workspace root)  
**Purpose:** Handoff state — **v2 branch reconstruction is done and verified** (STATE-004 next-step #1),
imported projects now **round-trip through .olx**, and the **opcode mapping has been refined
against the bundled RSLogix Micro Help** (next-step #2, partially).

---

## 1. Environment (unchanged)

- Workspace `D:\Strata\Workspace`; solution root `D:\Strata\Workspace\OpenLogix`.
- .NET SDK `D:\dotnet` — set `$env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"` in every shell.
- Windows PowerShell 5.1 only (no grep/wc/uname). Gotchas hit again this session: no `??` operator;
  `New-Object ArrayList` fails; inside method-call parens wrap `"...{0}" -f $a,$b` in its own parens
  (commas split arguments); run scripts with `& script.ps1`.
- Approval policy: "never". State protocol: STATE-NNN.md every ~100k tokens at natural pauses.
- Sample .RSS (the only one): `ref\msi\program files\Rockwell Software\RSLogix Micro English\Samples\DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS` (MicroLogix 1100 + PowerFlex 4 Class).

---

## 2. Milestone: v2 Branch Reconstruction (done)

### 2.1 File format (decoded, confirmed by NN cross-check)

Ladder rung structure records inside PROGRAM_FILES:

- **0x02 / 0x03** = CBranch open/close (a parallel-branch group). **0x04 / 0x05** = CBranchLeg
  open/close (one parallel leg). Branches **nest inside legs** (max depth 3 in the sample).
  Counts in the sample: 0x02×80, 0x03×80, 0x04×333, 0x05×333.
- **RUNGHDR NN field** = *top-level* element count + 2 (the MARK_00/MARK_01 wrappers); a branch
  group counts as **one** element no matter how large; the program-END pseudo-rung carries its END
  record (+1). This held for **34/34 rungs** after the fixes in §2.3 — an independent structural
  verification of the reconstruction.
- **0x09** = unknown, imported as instruction `OP_09` (9 occurrences). flag=1, cnt=0, no hidden
  operands; always the last element of a leg or directly after the outermost BND — probably a
  structural leg/rung terminator, identity unresolved.
- **0x09-era assumption dropped:** the old `SkippedStructuralOps` set is gone; 0x09 now imports.

### 2.2 Implementation (`src\OpenLogix.Core\Rss\RssImporter.cs`)

- `BranchCtx` nested class collects legs per open branch; at the closing 0x03 it flattens to the
  editor's token model: **BST, leg0, then each further leg prefixed by NXB, then BND**. Flattened
  tokens of a nested branch land inside the enclosing leg, and `LadderCanvas.ParseRung` already
  rebuilds the branch tree from them (no canvas changes needed).
- `EmitElement` routes elements into the current leg when branches are open; `ResetBranchState`
  runs at every program/rung boundary (PROGNAME, MARK_00/01, END) with orphan warnings.
- `RssImportReport` gained `Branches`, `BranchLegs`, `MaxBranchDepth`; import summary dialog and
  `RssProbe --import` show branch stats + a sample rung.
- Probe helper `RssProbe --roundtrip <file.RSS>` (new mode): import → `ProjectStore.Save` → reload
  → compare per-program element digests (roles/mnemonics/operands) and per-file geometry +
  non-zero words. Prints PASS/FAIL per check.

### 2.3 Bugs the NN check exposed (all fixed)

1. NN comparison used the *flattened* element count → now `CountTopLevelElements` (depth-aware:
   instructions inside legs don't count; a BST…BND group counts once).
2. END handler set `programEnded` *after* `CloseRung()` → the END wrapper's +1 was missing.
3. `ProjectStore.FromXml` rejected **F files** ("type F requires 1 word/element") → floats are
   32-bit: expected wpe is now `T/C→3, F→2, else→1`.
4. `ProjectStore.FromXml` rejected **synthetic OP_Nx instructions** (not in the catalog) → new
   shared `Instructions\SyntheticInstructions.cs` (OP_Nx pattern → non-executable def, cached by
   mnemonic:operandCount). Importer and ProjectStore both use it; genuinely unknown mnemonics
   (e.g. "XYZ") are still rejected (smoke test pins this).
5. Importer created the **Q0 placeholder bit-addressable**; convention is I/O/B/S only → fixed
   (Q0:1 operands still parse; `#` is stripped by `Address.TryParse`).

### 2.4 Verification (all re-run at end of session)

- Import: 1,367 records, 5 programs, 30 rungs, **467 instructions** (458 + 9 OP_09), 236 units,
  34 structural skips (RUNGHDR only), **80 branch groups / 333 legs / max depth 3**,
  **NN 34/34**, no orphan/unbalanced warnings.
- Round-trip: **ROUNDTRIP OK** — 5 programs, all element digests identical, 24 data files with
  identical geometry and non-zero words (incl. F244 2 w/e, T238 preset 32767).
- Smoke suite: **135/135**. Build: 0 warnings / 0 errors. App launches and stays responsive
  (process check; no desktop click-through possible — see §5.1).
- Example reconstructed rung (USER PRGRM #2): `XIC(I:0.0/6) [BST] OTL(B3:0/1) [NXB] OTU(B3:0/8) [BND]`.

---

## 3. Opcode Refinement vs Help (partially done)

### 3.1 Help access

`ref\msi\...\Help\{MICROINSET,RSMicro,SLCINST,RSLX500}` — pages are numeric .htm; **MICROINSET**
is the MicroLogix instruction reference (1,936 titled pages tree-wide). `keywords.csv` indexes
titles but *not* mnemonics; the reliable index is the `<title>` tag. Key page ids:
XIC 201079, XIO 201080, OTE 201081, OTL 201082, OTU 201083, MOV 201069, MVM 201070,
EQU 200996, NEQ 200997, LES 200998, LEQ 200999, GRT 201000, GEQ 201001, MEQ 201002,
LIM 201003, COP 201029, FLL 201030, TON 201094, TOF 201095, RTO 201096, Function Files 201105.

### 3.2 Changes to `RssImporter.OpcodeMnemonics` (comments cite page ids)

- **Promoted (probable, shape-verified):** `0x21 → FLL` ([const | #dst | len] — FLL p201030:
  source is a constant), `0x22 → COP` ([#src | #dst | len] — COP p201029: `#` required on both).
  The scanner executes both: `#` is stripped by `Address.TryParse`; unparseable operands (e.g.
  indirect `#B246:[N247:54]`) skip gracefully; float sources (0.0) warn and fill 0. Both are in
  `UnverifiedMnemonics` and the import warning now says FLL/COP **execute in v1 — review before
  trusting scan results**.
- **Not promoted — LIM (0x27):** Help table + data flow say the record stores **(Test, Low, High)**
  (the test operand is the value the preceding instruction just computed), but scanner/catalog read
  **(Low, Test, High)** — promoting would silently mis-evaluate. Left verbatim with a full comment.
- **Shapes verified, assignment still inferred:** comparators (2 word operands, order = record
  order, supported by MOV's verified src-then-dst order), XIO, OTL, OTU (single bit operands;
  0x30/0x31 adjacency + instruction-tree order is the only assignment evidence).
- **OP_A7 corroborated** as the timer definition record (TON p201094: address, time base, preset;
  preset field == T238.PRE == 32767). Open: Help says MicroLogix bases are 0.01 s / 1 s but the
  record says 0.001 (add-on scaling?); 4th field (17) undecoded (TON/TOF/RTO type?).
- **No Help coverage** for the PowerFlex add-on opcodes (OP_13/14/15/16/23/29/2A/3B/3F/9C, OP_09)
  or the U/Q/MG/ST function files — they are add-on-registered and undocumented in this Help set.
  Function Files page (201105) covers only HSC/PTO/PWM/STI/EII/DAT/TPI/MMI/BHI/CS/ES.

---

## 4. GUI Polish (STATE-004 #3, done except click-through)

- `DataMonitorControl.BuildRows`: word columns now follow the selected file's `WordsPerElement`
  (was: only T/C showed Word 1/2). **F244's second float word is now visible/editable.**
- MainForm already refreshes the monitor after import (`SetProject` → `_dataMonitor.SetProject`).
- Float *interpretation* column deliberately not added: word order for 32-bit values is not
  verified (STATE-004 notes F244:0 word0 = low word of 60.0 = 0x42700000, but that's one weak
  data point). Raw words remain ground truth.

---

## 5. Open Items / Known Gaps

1. **GUI click-through still not performed** (no desktop automation; app launch + responsive
   process check is the ceiling). Import path verified via probe instead.
2. **Opcode assignments** for comparators / OTL / OTU / XIO / FLL / COP remain *inferred*
   (shapes verified). OP_09 identity unknown. LIM blocked on operand-order evidence.
   OP_13/14/23/29/2A/3B/3F/9C unknown (add-on family).
3. **U/Q/MG element sizes are placeholders** (U0=256, Q0=16, MG243=1 w/el; true sizes 25/42 for
   MG/ST per DATA_FILES F1 but structured records import zeroed).
4. **T237 (SCAN TIMER)** still not imported (no size in slot record).
5. **Float display** in the data monitor (needs word-order verification first).
6. `rDvi e #…` (NODE DESCR) records remain undecoded — not needed for import.
7. Leftover analysis artifacts in the solution root: `branch-analysis.ps1`, `branch-tree.ps1`
   (broken/abandoned — superseded by the C# implementation), `branch-listing.txt` (1,415 lines,
   still useful as a raw record reference), `rss-raw\` (inflated stream dumps).

---

## 6. Next Steps (in order of importance)

1. **More opcode ground truth.** One sample .RSS is the ceiling. If another .RSS (or a real
   RSLogix session) becomes available: verify comparator order, OTL/OTU/XIO assignment, LIM
   record order, OP_09, and the add-on family (0x13/14/15/16/23/29/2A/3B/3F/9C).
2. **Float support pass:** verify 32-bit word order from data, then consider a float-decoded
   column for F files and float-aware FLL/FAL handling in the scanner.
3. **Scanner review of promoted FLL/COP** once opcode assignments are confirmed (they execute
   today with graceful skips).
4. **GUI:** if desktop UI automation ever becomes available, click through Open → import →
   canvas → data monitor → save.
5. **STATE-006** at the next checkpoint.

## STATE-006 — Opcode ground truth RESOLVED

Supersedes STATE-005.md. Read this first in a new session. Environment notes there still apply
(Windows/PowerShell 5.1; `$env:DOTNET_ROOT='D:\dotnet'; $env:PATH="D:\dotnet;$env:PATH"` for every
shell; solution root `D:\Strata\Workspace\OpenLogix`; sample .RSS under
`D:\Strata\Workspace\ref\msi\program files\Rockwell Software\RSLogix Micro English\Samples\`).

## 1. The big one: .RSS opcode table decoded (STATE-005 §6 item 1 — done)

`RSLGX500.dll` (RSLogix Micro install tree) contains the authoritative instruction-name table:

- **Location**: file offset `0x5C3270`.
- **Format**: length-prefixed UTF-16 entries — `u16 charCount` followed by `charCount` UTF-16 chars.
  Three `u16 0` "empty slots" are interleaved padding; they consume NO opcode.
- **Mapping rule**: `opcode = (index among non-empty entries) + 0x0E`.
- **Range**: `0x0E..0xA7` = 154 names, RTO … RCP. Entries after 0xA7 (" ", "New Rung", "Branch")
  are UI strings, NOT opcodes. A second block of variant names (RTO/TON/TOF/TOD/FRD/IIM/IOM/REF/
  SVC/MSG/SOR×3/BND/FAL/FSC/CPT/CMP/JSR/SBR/RET …) sits at 0x52..0x77 — unused by the sample,
  unresolved, harmless.
- **Anchors verified against the sample** (independent rung-context/shape evidence):
  MOV=0x1C, OTE=0x2F, OTL=0x30, OTU=0x31, EQU..LEQ=0x32..0x37 (table order
  `EQU NEQ GRT GEQ LES LEQ` — differs from the Help-tree order), **MEQ=0x38** (fills the old 0x38
  gap between LEQ and XIC), XIC=0x39, XIO=0x3A.

### Promotions in `RssImporter.OpcodeMnemonics` (all table-verified + in catalog + scanner-implemented)

| Opcode | Mnemonic | Sample evidence |
|--------|----------|-----------------|
| 0x13 | **RES** | `RES(T238:0)` — follows `MOV(T238:0.ACC, …)`: read-accumulator-then-reset idiom |
| 0x23 | **AND** | absent from sample; mapping table-verified, shape untested |
| 0x27 | **ADD** | `ADD(N247:53, 47, N247:54)`, `ADD(1, N241:6, N241:6)` (increment) |
| 0x29 | **MUL** | `MUL(B246:0, 5, N247:53)` — MUL→ADD scaling chain with 0x27 |
| 0x2A | **DIV** | six records writing `F244:0..F244:5` |
| 0x3F | **LIM** | `LIM(17, N241:0, N241:5)` — Test = constant 17 (Help allows) |

**Correction of earlier guess**: OP_27 was speculated to be LIM — it is **ADD**. The real LIM is
0x3F. The "3 operands [addr, const, addr]" was MUL(srcA, const, mid) → ADD(mid, const, dest).

`UnverifiedMnemonics` is now **empty** (every mapped mnemonic is table-verified); the warning
mechanism stays for future mappings. Import now warns only about `OP_09 (9)`.

### Kept verbatim (OP_Nx) with documented reasons

- **0x14 = CLR** — not in the MicroLogix catalog; promoting would make ProjectStore reject files.
- **0x15/0x16/0x3B = JSR/JMP/LBL slots** — sample operands (U:100/U:240/U:241, Q0:1) contradict
  the label/file-number signature: PowerFlex add-on instructions reusing base-table slots.
- **0x9C = BTR** — not in the MicroLogix catalog; `[MG243:3, empty, B246:50]` fits block-read.
- **0xA7 = RCP slot** — the serializer uses it for the timer-definition record
  `[T238:0, 0.001, 32767, 17]` (preset matches T238.PRE); stays special-cased as `OpTimerDef`.
- **0x09** — below the table start (0x0E) → structural; appears 9× at branch ends
  (`[BND] OP_09() [NXB]`). Decode still open.

## 2. LIM operand-order bug fixed (found via the table)

Help p201003 documents LIM parameters as **(Test, Low Limit, High Limit)**, and .RSS records store
operands in Help order (MOV precedent: 52/52 records, non-constant destination second). The scanner
previously read `(Low, Test, High)` — a latent bug affecting every LIM, imported or hand-built.

- `Scanner.cs` EvaluateCondition: now `test=op0, lo=op1, hi=op2`.
- `InstructionCatalog.cs` LIM `extra` labels reordered to Test/Low/High.
- Smoke test updated: `LIM(N7:23=15 test, N7:22=10 low, N7:24=20 high)` → in-range; second scan
  sets test=25 → out-of-range.

## 3. Also this session

- `SyntheticInstructions.cs`: fixed CS8602 nullable warning (local `mn = mnemonic ?? ""`).
  Build is back to **0 warnings / 0 errors**.

## 4. Verification (all green)

- Build 0W/0E; **smoke 135/135**.
- Import probe: 467 instructions; RES/MUL/ADD/DIV/LIM render in rungs; only verbatim warning
  `OP_09 (9)`; no unverified-mnemonic warning.
- `--roundtrip`: **ROUNDTRIP OK** (5 programs, per-rung element digests identical, data geometry
  and non-zero words identical).

## 5. F244 float question — RESOLVED: real floats, lo-word first

(An earlier same-day note here said "probably a word array" — retracted; see below.)

`--datadump` (new probe mode: import + dump data-file words with both float decodes) shows F244's
six elements as clean IEEE-754 floats with the **lo-word-first** layout `(w1<<16)|w0`:

```
F244:0 [0000 4270] = 60.0      F244:3 [0000 0000] = 0.0
F244:1 [0000 4270] = 60.0      F244:4 [0000 0000] = 0.0
F244:2 [0000 0000] = 0.0       F244:5 [0000 43A0] = 320.0
```

0x42700000 = 60.0 and 0x43A00000 = 320.0 exactly; hi-first decoding gives denormalized garbage
(~2.4E-41), so lo-first is confirmed. STATE-004's original float hypothesis was right. These look
like drive parameters (60 Hz base / 320 Hz max?).

**Concrete operand evidence (from `--exec` initial data):** the .RSS data section is
self-consistent with float math on F operands: B245:10=600 and B245:1=10 → 600/10 = 60 = F244:0's
float 60.0; B245:13=320 and B245:4=1 → 320 = F244:5's float 320.0; and B246:3=600 = 60.0 × 10 =
`MUL(F244:0, B245:1, B246:3)` reading F244:0 as a float (a raw word-0 read would give 0 × 10 = 0).
So DIV stores its quotient as a 32-bit float in F destinations and MUL reads F sources as floats.
Exact conversion rules (integer arithmetic + float store vs full float math) still need the DIV/MUL
Help pages and a real project.

**Scanner float gap — RESOLVED as "no float math exists".** The Help settles it: MicroLogix math is
integer-only. DIV (p201041) / MUL (p201040) / ADD (p201038) / SUB (p201039) / DDV (p201042) describe
16-bit integer operations with a 32-bit **math register** S:13/S:14 and no float variant anywhere.
F files are float *data* containers (the add-on's own OP_15-class instructions do any float math
internally — undecoded); the sample's DIV/F244 value relations are the add-on's parameter seeding,
not DIV float semantics. The scanner's raw-word handling of F operands in math is therefore correct
per documentation.

**Scanner math aligned to Help (shipped this pass):** math register S:13/S:14 written by MUL (full
32-bit product), DIV (unrounded quotient + remainder), DDV (dividend read from S:13/S:14, new
quotient/remainder written back); DIV rounds half-away-from-zero (p201041; negative-remainder
behavior undocumented — choice commented in code); positive overflow clamps dest to 32767 and sets
S:0/1, or keeps the truncated low 16 bits when S:2/14 is set (p201040/41); ADD/SUB overflow sets
S:0/1. **DDV is a 2-operand instruction** (Help icon: Source, Dest) — the catalog and scanner were
wrong with 3 operands and a next-word remainder; fixed. Not modeled (documented): the S:5/0 trap
bit + major error 0020 on ADD/SUB overflow, and the ADD/SUB destination value on overflow (wrap
kept). Smoke: 142 tests (7 new math-semantics tests).

**Display shipped:** `DataMonitorControl` now shows a read-only **Float** column for F files
(decoded lo-first, G7 format, blue); raw Word 0/Word 1 cells remain the editing surface.

## 6. Next steps (by importance)

1. ~~Float-support pass~~ **DONE** (§5): lo-first floats confirmed, Float column shipped.
2. ~~Scanner review + GUI click-through~~ **DONE** — `--exec` (new probe mode): 3 scans, **no
   faults** (divisors B245:1/2/3/4 = 10/100/10/1 — no divide-by-zero possible from initial data);
   the MUL→ADD scaling chain executed correctly (N247:10=5 = 1×5, N247:17=52 = 5+47); the DIV/F244
   rungs stay gated offline so F244 is untouched. `--shot` (new App dev mode) captured
   `shot-float.png`: the imported ladder renders (OP_15 add-on boxes, OTU coil, offline status
   bar) and the data monitor shows F244 with the new Float column = 60/60/0/0/…/320.
3. ~~Scanner float semantics~~ **DONE** — Help says integer-only math (see §5); math register,
   rounding, overflow bits and the 2-operand DDV now implemented per p201038–201042. Remaining
   micro-gap: S:5/0 trap + major 0020 not modeled.
4. **Extend opcode map** as evidence allows: TON/TOF/RTO/CTU/CTD (0x0E..0x12) and MEQ (0x38) are
   table-verified but record shapes unverified (no sample occurrences) — verify against a real
   project before promoting. A second sample .RSS would help.
5. **OP_09 — investigated, identity still open, constraints established.** Structural vocabulary
   decoded from the sample's PROGRAM FILES stream (branch-analysis.ps1 + branch-listing.txt):
   `07 80 09 80 | u16 NN` = rung header with NN = top-level element count + 2 (MARK_00/01
   wrappers); 0x00/0x01 = rung header/end markers; 0x02/0x03 = branch-group open/close (80 pairs,
   balanced); 0x04/0x05 = branch-leg open/close (333 pairs, balanced); 0x0C = END. 0x09 (9
   occurrences) is a zero-operand element seen only at branch-leg transitions (alone in a leg, or
   after a nested branch close). **It is counted as a rung element by RSLogix's own NN**: a first
   attempt to skip it as structural broke the NN cross-check on DRIVE CTRL rung #7 (NN=4 → 2
   top-level elements, one of which was the 0x09) — so it is imported verbatim as OP_09 and the
   NN check passes on all 34 rungs. Identity remains unknown (junction/terminator-element
   candidate); the editor shows an OP_09 box. The NN check proved itself as an integrity validator.
   A side fix shipped: empty branch legs no longer emit degenerate NXB stubs in ToTokens.
6. Write STATE-007 at the next natural pause.

## 7. Dead ends (do not repeat)

- `RSLGX_DB.DLL` 28-byte palette table = UI metadata (f10 = family id, f12 = runtime-filled
  pointer slot, f20 ≠ opcode); name pool @0x01B190 = UI search index (no opcode correspondence).
- The `2F 00 30 00 … 37 00` byte run appears in MFC/msvcr* too — it is a compiler-generated
  identity-u16 array, not an opcode table.
- Decoding the RSLGX500.dll name table at a misaligned offset (or splitting on U+0003) produces
  garbage ("Q.O...SQC" artifacts); parse with explicit length prefixes from 0x5C3270.
- PowerShell 5.1: no `??`; `[Math]::Min` takes 2 args; `[Math]::Floor` returns double (cast for
  `{0:X6}`); naive per-byte binary loops are unusably slow — use Latin-1 `String.IndexOf` or
  explicit length-prefixed parsing.

## 8. Tools

- `RssProbe --datadump <file.RSS> [type-prefix]` — imports and dumps data-file words (all
  elements for files < 32 elements, else non-zero only), with both float decodes per 2-word
  element. This is the tool that settled the F244 question; reuse it for any data-value question.
- `RssProbe --exec <file.RSS> [scans]` — headless scan check: runs the Scanner on an imported
  project, prints per-scan state/fault/time and the resulting data (F files decoded). Use before
  claiming any imported project "scans cleanly".
- `OpenLogix.exe --shot <file.RSS|.olx> <out.png> [datafile] [--online]` (DEBUG) — captures a PNG
  of a real project window, optionally selecting a data file and going online. Pairs with
  read_image for automated visual checks (the `--demo --shot=` pattern extended to real files).

## STATE-007 — OpenLogix session snapshot

Supersedes STATE-006. Read STATE-006 first for the decoded-format corpus (opcode table,
structural vocabulary, math semantics, float layout, dead ends); this file records the
.RSS-export push that followed the user's pivot request.

## 1. User pivot (2026-12-20)

- "Make .rss files exportable from the program for backup and transfer of plc programs to
  real world controllers. And we also need to finish dealing with the unknown opcodes etc.
  I can give you a PLC to connect with later when we are ready to write the drivers."
- Therefore: **.RSS export = top priority**, unknown-opcode handling = second, **PLC driver
  deferred** until hardware is provided. The earlier beta-tier answer (Tier 1 ~85%, Tier 2
  +.RSS export, Tier 3 +online) still frames the productization plan.

## 2. .RSS export — shipped (v0, template-patch design)

Architecture (see `src\OpenLogix.Core\Rss\RssExporter.cs` header doc):
- The original .RSS is the **container template**: `File.Copy` then patch only the
  PROGRAM FILES ObjectData stream. All other streams (VBA project, PROCESSOR, COMPILER,
  MEM_DATABASE, DATA_FILES, RCP_HOLDER, ~38 total — see rss-raw\manifest.txt) copy verbatim.
- Per-rung byte spans recorded at import (`RssImportReport.RungSpans`, [RUNGHDR offset,
  MARK_01 record end); the first rung of the first program has **no RUNGHDR/MARK_00** in the
  sample, so its span falls back to the rung-open offset and re-serializes without header).
- Change detection: per-rung import-time digest (`RungShapes`, SHA-256 of the canonical
  serialization incl. header-shape flag). Digest equal → span bytes copied verbatim (this is
  what preserves unknown-opcode records, layout/trailer bytes and OP_09 exactly). Digest
  differs → rung re-serialized from the model and spliced (reverse span order).
- Re-serialization vocabulary (inverse of the importer): RUNGHDR `07 80 09 80 | u16 NN`
  (NN = top-level count + 2; 6 bytes, no trailer); MARK_00/01 and structural records
  `0B 80 | 00 00 | 00 00 | u16 op` (8 bytes, flag 0); instructions `0B 80 | u16 cnt |
  (u8 len + ascii)* | u16 flag=1 | u16 op`; branch tokens BST→0x02, leg pairs 0x04…0x05
  (Nxb separates legs, no record of its own), BND→0x03; 0x09 omitted (identity unknown).
- Stream header layout decoded from the sample: `[u32 2][u32 16][u32 compressedLen]
  [u32 inflatedLen]` then zlib magic `78 9C`. The exporter rewrites the two length u32s
  (offsets 8 and 12) to match what it writes.

OpenMcdf 3.0 persistence facts (isolated with probe mode `--cfupd`, five variants):
- `RootStorage.Open(path, FileMode.Open, StorageModeFlags.None)` + `SetLength` + `Write`
  **persists immediately**; do NOT call Commit (throws "Cannot commit non-transacted storage").
- `StorageModeFlags.Transacted` + Commit **silently drops stream writes** (stored stream ends
  up 0 bytes). Delete+CreateStream never persists content in either mode.
- After reading a stream, `Seek(0, SeekOrigin.Begin)` before SetLength/Write (ReadAll leaves
  the position at end).

Verification (probe `--export`, re-imports the result):
- Untouched project: 30 rungs verbatim, body 40686→40686, **re-imported body byte-identical**.
- Touched project (`--touch MAIN:2`): 29 verbatim + 1 re-serialized, body 40686→40675,
  re-imports clean with 467 instructions (same count, edited operand present).
- Regressions: build 0W/0E, smoke 142/142, ROUNDTRIP OK, app launches and closes clean.

App wiring: `File → Export .RSS Backup…` (MainForm.ExportRss). The export context is captured
at import time into `Project.RssExportContext` and is **session-only** (not persisted in .olx
in v0): exporting from a reloaded .olx shows an explanatory message instead.

## 3. Unknown opcodes — status

- Preserved on **both** export paths: untouched rungs copy verbatim; edited rungs re-emit
  OP_nn records via mnemonic→opcode round-trip (`RssExporter.OpcodeOf`, parses `OP_xx` names).
- OP_09 remains an unknown zero-operand element at branch-leg transitions that RSLogix's
  rung-header NN counts (STATE-006 §6.5); imported verbatim, re-serialized only if its rung
  is edited (then omitted — known v0 gap, unverified).
- Promotion of table-verified names (TON/TOF/RTO/CTU/CTD/MEQ) to executable still blocked:
  no second sample .RSS exists anywhere in the ref tree (recursive glob, STATE-006).
  Add-on instructions (PowerFlex OP_15-class) have no documented semantics to implement.

## 4. RSLogix runtime oracle — NOT usable on this machine

- `ref\msi\...\RSLogix Micro English\Rs500.exe` launches but shows a modal dialog
  **"The product is not correctly installed! Please reinstall it to repair the problem."**
  (screenshot: shot-rs500-untouched.png). The MSI tree is uninstalled; keystrokes sent to it
  (SendKeys ^o / ENTER) just dismiss the dialog and end the process.
- Consequence: export compatibility cannot be validated against real RSLogix here. Our
  verification is structural (re-import + NN cross-check + byte-identical template patch).
  **User-side verification step**: open an exported .RSS in a working RSLogix Micro before
  transferring to a controller. If RSLogix rejects re-serialized rungs, the fallback is
  verbatim-only export (refuse edited rungs) — span map already supports it.

## 5. Next steps (priority order)

1. User-side RSLogix verification of `export-test-untouched.rss` / `export-test-touched.rss`
   (in the solution root); feed back any RSLogix complaints.
2. v1 export hardening if needed: persist export context in .olx; DATA FILES writer so data
   edits transfer; 0x09 re-emission rules for edited branch rungs.
3. PLC drivers when the user provides the hardware (DF1 serial/Ethernet link, online mode).
4. Opcode-map extension — blocked on a second sample .RSS (STATE-006 §6.4).
5. Beta productization leftovers: packaging script, user docs (README done this session).

## 6. Tools added/changed this session

- `RssProbe --export <in.RSS> <out.rss> [--touch PROG:n]...` — export + re-import verify.
- `RssProbe --exportdiff <file.RSS>` — per-rung span map, gaps, stream head hex.
- `RssProbe --cfupd <file.RSS>` — OpenMcdf persistence variant matrix (keep: documents §2).
- `RssProbe --cfapi` — prints OpenMcdf 3.0 public API surface (XML docs are sparse).
- Importer now reports `RungSpans`, `RungShapes`, `ProgramStreamBody`; `OpcodeMnemonics`
  is internal (exporter inverts it).
- Probe gotchas re-confirmed: top-level statements share one scope — unique local names
  across modes (`outPath`, `root` collided twice this session; renamed).

## 7. Continuation 2026-12-20 evening (same session, after STATE-007 was first written)

User constraint added: **nothing is ever written to C:** — all extraction/saving stays in
`D:\Strata\Workspace`. (One pwsh stdout spill to %TEMP% was the harness's own truncation
file; keep command output small to avoid triggering it.)

### 7.1 Opcode name table re-verified by anchored walk (promotion unblocked for 6 names)

- Naive re-decode at 0x5C3270 misfired (hit a 27k-char UI-string blob). Correct method: find
  UTF-16 "RTO" preceded by u16 cc=3 (2 candidates), forward-walk entries (skip u16-0 slots),
  accept only walks reproducing anchors MOV=0x1C, OTE=0x2F, XIC=0x39, MEQ=0x38, RES=0x13.
  Exactly one candidate (start 0x5C3270) passes.
- Result: **0x0E RTO, 0x0F TON, 0x10 TOF, 0x11 CTU, 0x12 CTD** (and 0x17 TOD — not in the
  MicroLogix catalog, stays unmapped). MEQ=0x38 confirmed by the same walk.
- Promoted in `RssImporter.OpcodeMnemonics`: the five + MEQ. All are in InstructionCatalog and
  Scanner (timer/counter/masked-compare cases). Operand record shapes remain untested against
  real records (sample has none) → added to `UnverifiedMnemonics`, whose import warning was
  reworded to cover "table-verified name, shape unconfirmed" as well as the old
  "opcode inferred" flavor.

### 7.2 Export hardening

- **Structural guards** in `RssExporter.Export`: a template rung missing from the live project
  (deleted) or span starts out of rung order (moved/renumbered) now throw NotSupportedException
  with an explanatory message — prevents silent corruption (deleted rungs resurrecting from
  copied bytes; moved rungs landing at source positions).
- **`RssExporter.ResolveContext(project)`** (Core, testable): session context if present, else
  re-import `Project.RssTemplatePath` and match template rungs by (program name, rung number);
  null when template unknown/missing; throws on unmatched rungs. MainForm.ExportRss calls it.
- **Template path persisted**: importer sets `Project.RssTemplatePath = rssPath`; ProjectStore
  writes/reads an optional `<RssTemplate path="…"/>` element (no format-version bump: unknown
  elements are ignored by older builds).
- **Probe `--exportguard <in.RSS> <out.olx> <out.rss>`** verifies the chain end-to-end:
  import → save .olx → reload → TEMPLATE PATH OK → RESOLVE OK (30/30 spans) → RELOADED EXPORT
  OK (30 verbatim) → delete a rung → GUARD OK (refused).
- Regression after all of it: build 0W/0E, smoke 142/142, ROUNDTRIP OK, --export VERIFY OK.

### 7.3 DATA FILES writer — deliberately deferred

Writing data edits into the DATA FILES stream needs its unknown per-file checksum/field bytes
(like PROGRAM FILES' inter-rung u32 gap) verified against real RSLogix; this machine's RSLogix
cannot run (§4). A half-correct writer is worse than the honest v0 warning, so the exporter
keeps copying the source DATA FILES stream and the README says so. Revisit when the user can
run RSLogix or provides a controller.

## STATE-008 — RSLinx/FTLinx corpus surveyed; communications design started

Supersedes STATE-007 (read it first for the .RSS export architecture and opcode state).

## 1. User direction (2026-12-20 evening)

- "Ive added more files to the RSLogix500 folder in your workspace, specifically FTLinx and
  RSLinx. RSLinx is the software we use to facilitate connections between PLC hardware and
  RSLogix in real life and our software needs the equivalent functionality."
- Standing constraint: **nothing is ever written to C:**; all extraction/saving stays under
  `D:\Strata\Workspace`.
- User will loop back on outstanding requests (RSLogix verification of exported .RSS files,
  PLC hardware for drivers).

## 2. What arrived (`D:\Strata\Workspace\RSLogix_Micro\`)

| Item | What it is | Usable now? |
|------|-----------|-------------|
| `FTLinx\` | Split DVD archives only: `17.00.00/6.60.00-FTServices-A-DVD.part1.exe` (2 GB) + `.part2.rar` | No — needs rar tooling; parked |
| `RSLinx_Classic\` | `4.60.00/4.70.00-RSLinxLite-A-DVD.exe` (1.9/2.0 GB installer images) | No — too big; the Lite MSI below is the actionable part |
| `12.00.01-RSLogix_Micro-DVD\4.00.00-RSLinxClassic-Lite\` | **RSLinx Classic Lite 4.00**: `ENU\RSLinx.msi` (12.4 MB), `Docs\RSLinxClassicGRG.pdf` (1.8 MB), `ReleaseNotes\rslinx.chm` + `rslinxrn.chm`, security htm | Yes — extracted |
| `12.00.01-RSLogix_Micro-DVD\12.00.00-RSLogixMicro\` | Nested copy of the same DVD tree (duplicate) | Redundant |
| `RSLogix_Micro\RSLogix_Micro\12.00.01-…` | Duplicate of the DVD tree | Redundant |
| `ABDrives\`, `FTServices\`, `FTActivation\` | Empty at top level (checked) | Nothing yet |
| `Backup_and_Restore.zip` (482 MB) | Unexamined — likely RSLogix backup/restore utilities | Later (backup feature) |

## 3. RSLinx Classic Lite extracted (admin extract, no install)

`msiexec /a ENU\RSLinx.msi /qb TARGETDIR=D:\Strata\Workspace\ref-extract\rslinx-lite` → exit 0,
507 files. Architecture read off the binaries:

- **Engine**: `RSLINX.EXE` (2.7 MB) + `ENGINE.DLL` (1.2 MB) + `LINXCOMM.DLL`, `UTIL.DLL`.
  Drivers register into the engine via `Engine_RegisterDriver` / ASA ports (internal bus).
- **DF1 serial driver**: `AB_DF1.DRV` (324 KB) — "Allen-Bradley RS-232 DF1 devices".
  Classes `CDriverABDF1`, `CDeviceABDF1`, `CDF1Packet`, `CDF1PerfSource`; the protocol layer is
  **`CProtocolPCCC`** (`OnCommand@CProtocolPCCC`) — PCCC commands over DF1 framing.
  Configuration surface (strings/registry `Software\Rockwell Software\RSLinx\Drivers\AB_DF1`):
  `SerialDevice`, `BaudRate`, `Parity`, `ErrorCheck`, `MaxDF1Retries`, `Port%d`, `RNAPort`,
  plus DCB serial flags (EofChar/EvtChar/ErrorChar, fOutX/fInX, fRtsControl, fTXContinueOnXoff).
  Build stamp: `RSLinx\4-0-39-0\Code\drivers\ab_df1`.
- **Other transports**: `CIPMSG.DLL` + `CIP_*.dll` (EtherNet/IP/CIP messaging), network config
  DLLs `ENetCnfg/CNetCnfg/DNetCnfg/SdnCnfg.dll` (RSNWPATCHV10/V11), DeviceNet stack
  (`DNETHTN.DLL`, `DNEXPSRV.EXE`…), DH-485 kernel driver (`Drivers\PKTX\DH485.SYS/CAT/INF`),
  `rsserial.sys`, USB adapter drivers (2080-USBADAPTER, PKTX).
- **EDS device database**: `EDS\*.cab` (PowerFlex Hardware, EtherNetIP, DeviceNet Base, 1336
  drives, 1734 Modules…) + `RSEds.dll` — device description database for browsing/identification.
- **OPC/DDE stack**: `OPCTools`, `RSOPCCon.dll`, `OpcNetApi*.dll` — RSLinx's external API surface.
- **Backup**: `BACKUP.EXE` + `BACKUPBODY.DLL` + `BACKUPCMD.EXE` (processor backup utility).

## 4. Docs status

- Release-notes CHMs decompiled to `ref-extract\chm-rslinx\` and `ref-extract\chm-rslinxrn\`.
  `application_notes.htm` confirms the driver ecosystem: DF1 + DF1 Polling Master + DF1 Slave
  drivers, EtherNet/IP, DeviceNet, ControlNet, 1784-PCMK, 1756-ENET/RSLinx gateways, SmartGuard.
- `Docs\RSLinxClassicGRG.pdf`: 170 Flate streams inflate fine, but body text is font-encoded —
  only the install-CLI syntax came out (`ref-extract\grg-text.txt`). Design-level reading of the
  GRG is deferred; if it becomes needed, ask the user to paste/excerpt sections.

## 5. Equivalent functionality — design outline for OpenLogix

RSLinx's role between RSLogix and the PLC reduces to four responsibilities; the equivalents:

1. **Driver configuration** — a named driver definition (transport + link parameters). First
   driver: **DF1 over serial** (RS-232/CFC), parameters mirroring AB_DF1: port, baud, parity,
   error check (BCC/CRC), retries. Persisted in OpenLogix settings (same role as RSLinx's
   registry driver keys). Later: DF1 Ethernet, EtherNet/IP (CIP).
2. **Framing/protocol** — DF1 point-to-point and full-duplex frame handling (STX/DST/SRC/CMD/
   data/CRC-16, ENQ/ACK/NAK flow) in `OpenLogix.Core.Comm`, with a **PCCC command layer** on
   top (read/write PLC memory by file+address; program control run/idle; fault reset). PCCC
   command codes and DF1 CRC details to be pinned from the public DF1/PCCC spec or binary
   analysis of AB_DF1.DRV when the driver is written.
3. **Topic/connection profile** — RSLinx "topic" = named endpoint (driver + node/address/path).
   OpenLogix equivalent: a connection profile (driver instance + PLC station address + path)
   that online operations address. No OPC/DDE needed; our consumer is the app itself.
4. **Sessions for online operations** — Go Online / Stop / Reset Fault (already in the UI as
   simulator stubs) bind to a comm session; project upload/download rides the same pipe and
   lands on the existing .RSS import/export pair (STATE-007) — RSLinx is the pipe, RSLogix the
   client; we are both.

Device browsing/EDS-style identification and network discovery are v2+ (point-to-point
MicroLogix links don't need them). FTLinx (FactoryTalk Linx) is the newer lineage of the same
role; its archives here are split-installers only — revisit if the user points at EtherNet/IP
hardware that prefers the modern driver.

## 6. Open questions for the user (loop-back list)

1. Which MicroLogix model and which physical link? (RS-232/CFC serial DF1? EtherNet/IP on a
   1400? USB programming port?) — decides which driver gets written first.
2. RSLogix verification of `export-test-untouched.rss` / `export-test-touched.rss` (STATE-007
   §4/§5) — still outstanding.
3. `Backup_and_Restore.zip` (482 MB) — examine when backup/restore feature work starts?

## 7. Next steps

1. On answer (1): implement `OpenLogix.Core.Comm` — DF1 framing + PCCC read/write + serial
   transport; bind the existing Online menu items; offline test harness with a loopback/
   simulated DF1 responder so it is testable without hardware.
2. Keep .RSS export work as-is until user feedback lands.
3. Examine `Backup_and_Restore.zip` contents (list only) when convenient.

## STATE-009 — DF1 serial driver layer built and debugged (wire profile gated)

Supersedes STATE-008 (read it first for the RSLinx/FTLinx corpus survey).

## 1. User direction (2026-12-20 late evening)

- "Begin with RS-232/CFC serial DF1 on a Micrologix 1400 and build all drivers for which the
  required information is accurately represented within the files you have. Do this work until
  it is complete and debugged, backup and restore features are also required and they shall
  follow."
- Standing constraint: nothing is ever written to C:; extraction/saving stays in the workspace.

## 2. Corpus verdict on wire-level accuracy (STATE-008 §2 re-confirmed)

- No readable DF1/PCCC wire specification exists anywhere in the files: the RSLinx help pages
  are behavior-level (DF1 FD/HD channels, DLE-NAK retries, link error codes 0x05-0x0B),
  `RSLinxClassicGRG.pdf`'s body is font-encoded (only install-CLI syntax extractable), the
  DVDs' Docs folders are localized install help, and FTLinx is split installer archives only.
- `AB_DF1.DRV` contains **no standard CRC-16 table** (probe `--crcscan` over polynomials
  0xA001/0xB001/0x8005/0x840D found none) — the CRC is bitwise or non-standard, so its
  parameters cannot be read off the binary either.
- Consequence, per the user's own accuracy rule: the wire constants (CRC parameters, frame
  field order/CRC coverage, PCCC command codes and data layouts, DLE escape rules) are NOT
  invented silently. They live in `Df1WireProfile` with per-fact provenance comments and a
  `Verified` gate: non-simulated transports refuse to connect until a verified profile exists.
  Simulator sessions run ungated so the stack is fully testable now.

## 3. What was built (`OpenLogix.Core.Comm` + app wiring)

- `DriverConfig` — serial DF1 parameters mirroring AB_DF1.DRV's surface (SerialDevice→PortName,
  BaudRate, Parity, ErrorCheck→bool, MaxDf1Retries) plus station/master address, FD/HD mode,
  response timeout. Deliberately not auto-persisted (workspace-only constraint).
- `Df1WireProfile` — wire constants + `Verified` flag + `TestProfile()` (synthetic constants for
  tests) + `UnverifiedFacts` list; `Crc16` bitwise engine with selectable parameters.
- `Df1FrameCodec` — STX DST SRC CMD payload CRC-lo CRC-hi build/parse (CRC over DST..payload).
- `Df1SimulatedPlc` — word memory + frame handling per profile (NAK on malformed/unsupported).
- `ICommTransport` + `SerialTransport` (System.IO.Ports **8.0.0** — 11.x requires net10+) +
  `SimulatedTransport` (loopback to the simulated PLC; `DiscardPending()` models "rejected
  request, nothing pending").
- `Df1Session` — connect gate (non-simulated transport + unverified profile → NotSupportedException
  with explanation), read/write words, retry on NAK/timeout/bad-frame up to MaxDf1Retries,
  bare-ACK success path, wrong-node and short-response handling.
- App: Online menu gains "Configure DF1 Driver…" and "Connect to PLC…"; `CommConfigForm`
  (simulator vs real port, port list, baud, parity, error check, retries, station address,
  FD/HD, timeout); status bar shows "PLC link: …"; ResetFault on a connected session explains
  that program-control commands await a verified profile.

## 4. Tests (smoke 142 → 150)

CRC-16/ARC check vector; frame round-trip; corrupted-CRC rejection; simulated read/write;
NAK-retry-then-succeed; timeout exhaustion at MaxDf1Retries+1 attempts; unverified-profile
gate refusal. Regression: build 0W/0E, ROUNDTRIP OK, --export VERIFY OK, --exportguard OK,
app launches and closes clean.

Debug lessons from this stack (keep):
1. A simulated NAK must discard the pending response — on a real link a NAK means the request
   was rejected and nothing is queued; otherwise the retry reads two concatenated frames and
   the frame parser (no length field!) rejects them.
2. `System.IO.Ports` 11.x warns/fails on net8 TFMs — pin 8.0.0; plain `net8.0` (smoke/probe)
   throws PlatformNotSupportedException when constructing SerialPort, so tests use a stub
   transport; the App is net8.0-windows and constructs it for real.
3. Gate tests should target the abstraction ("not simulated"), not the concrete SerialTransport.

## 5. Outstanding wire facts (all in `Df1WireProfile.UnverifiedFacts`)

CRC polynomial/initial; frame field order + CRC coverage; PCCC read/write/program-control
command codes; PCCC request/response data layouts; DLE escape rules. Resolution paths, in
preference order: (a) the DF1/PCCC protocol specification document dropped into the workspace
like the other corpora; (b) a capture session against the user's real PLC with RSLogix
alongside; (c) careful capture through RSLinx's own driver on the user's machine.

## 6. Next steps

1. Backup/restore feature (user: required, follows drivers). NOTE: `Backup_and_Restore.zip`
   (482 MB) contains WinPE_amd64.iso + BackupImage.bat/RestoreImageUEFI.bat — OS-level imaging,
   not PLC program backup; confirm intent with the user before building against it. The PLC
   program backup/restore story is the .RSS import/export pair (STATE-007) once drivers exist.
2. Verify the wire profile (path §5) then remove the gate; first hardware session with the
   user's ML1400 over RS-232/CFC.
3. Other transports (DF1 Ethernet, EtherNet/IP/CIP) only once their specs/docs exist in the
   corpus — per the user's accuracy rule they stay unbuilt meanwhile.
4. Still outstanding from STATE-007: user-side RSLogix verification of exported .RSS files.

## STATE-010 — backup/restore resolved, corpus wire facts mined, driver finished to gated-complete

Supersedes STATE-009 (read it first for the DF1 driver stack design and debug lessons).

## 1. User direction (2026-12-20, ~21:30 local)

- Backup/restore: "I intended whatever function the Backup and restore files for rslogix would
  have served in relation to Rslogix, if these files are unimportant then dont bother."
- "I do not have a DF1/PCCC protocol document."
- "Do not stop until all of this is complete you must work unsupervised until my return in
  the morning." (persisted as session goal goal-86dd47ad)

## 2. Backup_and_Restore.zip verdict: OS imaging, not important → not built

Extracted `BackupImage.bat` / `RestoreImageUEFI.bat` (ref-extract\backup-restore\): WinPE
scripts that capture/restore a whole drive to a `.wim` image from Windows PE (syntax
`BackupImage <Image_File.wim> [<Drive letter> <name> <description>]`, UEFI restore variant,
Italian-origin comments). In relation to RSLogix they served workstation deployment/restore —
making a machine bootable with RSLogix installed — not backup of projects or PLC programs.
Per the user's rule ("if these files are unimportant then dont bother"), no OS-imaging feature
was built. The software-relevant backup/restore story is:

- **Project backup** (built): File → Backup Project… writes a timestamped `.olx` copy and,
  when the session carries its source `.RSS` template, a matching `.RSS` export in one step.
- **Project restore** (existing): File → Open… on either format.
- **PLC-side upload/download** (gated): rides the DF1 session once the wire profile is
  verified; the PCCC program-transfer command codes are still unknown (see §4).

## 3. New corpus evidence mined this session

- **rslinx.chm 173136 "Configure an RS-232 DF1 driver"** gives the driver's configuration
  surface verbatim: Comm Ports; Device Type (Channel 0 for NP5/SLC 5/03, 5/04 front port);
  Baud Rate; **Parity None/Odd/Even**; **Stop Bits 1/1.5/2** ("Basic DF1 protocol generally
  uses 1"); Station Number; **Error Checking BCC or CRC**; **Protocol Full Duplex or Half
  Duplex**; Auto-Configure (detects settings; retries in program mode); modem dialer.
  → DriverConfig/CommConfigForm now mirror exactly this surface; SerialTransport maps stop
  bits; the codec implements BCC (XOR over DST..payload) alongside CRC.
- **Immediate scan of the comm binaries** (4-byte little-endian patterns, AB_DF1.DRV 331 KB,
  ENGINE.DLL 1.28 MB, emu500x.dll, emu5x.dll):
  - AB_DF1.DRV: `0x0000A001` ×2, `0x00008005` ×1 — the reflected form of 0x8005 appearing
    twice in the DF1 driver itself. A random 4-byte match in 331 KB is ~1e-4 likely, so this
    is almost certainly the driver's real CRC polynomial (CRC-16/ARC family). Zero hits for
    0x840D/0x1021/0xB001.
  - ENGINE.DLL: 0x8005 ×3, 0xB001 ×1 (generic engine, weaker signal). emu*.dll: none.
  → `Df1WireProfile.CrcPolynomial` moved 0x840D → **0x8005** with provenance comment. The
    CRC **initial value** is not recoverable from immediates and stays a flagged guess; the
    Verified gate therefore remains.

## 4. What changed in code

- `DriverConfig`: StopBits (1/1.5/2), `Df1ErrorCheck { Bcc, Crc }` replaces the bool, parity
  dialog set None/Odd/Even, Describe() updated.
- `Df1FrameCodec.Checksum(p, cfg, body)`: CRC per profile or BCC XOR over the same span;
  parse always validates the trailing check (BCC or CRC per config).
- `Df1Session.Connect(bool allowUnverified = false)`: real transports require a verified
  profile or the explicit override; an overridden session labels itself "[UNVERIFIED PROFILE]"
  in Description (status bar and dialogs show it).
- `SerialTransport`: stop-bits mapping from config.
- `CommConfigForm`: full chm-173136 surface + simulator/real modes + override checkbox.
- `MainForm`: File → Backup Project… (one-step .olx + .RSS bundle); ConnectToPlc passes the
  override; status bar link label (STATE-009).
- Smoke +4 (154 total): BCC frame round-trip, CRC parser rejects BCC frame, simulated session
  in BCC mode, override connects and labels unverified.

## 5. Verification status

- Build 0 warnings / 0 errors; smoke 154/154; ROUNDTRIP OK; --export VERIFY OK; --exportguard
  OK; app launches and closes clean.
- Wire profile still `Verified = false`: polynomial is corpus-evidenced (weakly), initial
  value, frame coverage and PCCC command codes remain unverified. The gate now has a deliberate
  user-override path instead of a dead end, so hardware sessions become possible the moment
  the user accepts the risk (or the profile gets verified by capture).

## 6. Remaining work (needs the user or hardware)

1. Wire-profile verification: capture session against the ML1400 (or any DF1 device) with
   RSLogix alongside; or the DF1 spec document if it ever surfaces. Until then real links run
   only under the explicit override.
2. PCCC program upload/download (PLC-side backup/restore) after profile verification.
3. Other transports (DF1 Ethernet, EtherNet/IP) only when specs exist in the corpus.
4. User-side RSLogix verification of exported .RSS files (STATE-007 loop-back).

## STATE-011 — DF1 wire profile verified against RM516; EtherNet/IP transport layer built

Supersedes STATE-010 (read it first for the driver-stack design and the backup/restore verdict).

## 1. User input (2026-12-21 morning)

- Two documents added to the workspace: `1770-rm516_-en-p.pdf` (2 MB) and
  `enet-wp001_-en-p.pdf` (322 KB).
- "If these do not hold the information you need you have my explicit permission to build all
  of the drivers & associated software from other sources of knowledge."

## 2. Document verdicts

- **1770-RM516 = "Reference Manual: DF1 Protocol and Command Set" (Allen-Bradley, Oct 1996)** —
  the missing wire specification. Extracted to `ref-extract\rm516.txt` (251 pages, 366 KB) with
  pypdf 7.4.2 installed into `D:\Strata\Workspace\pylibs` (pip cache and TEMP redirected into
  the workspace; nothing touched C:).
- **ENET-WP001 = IEEE/EFTA 2001 EtherNet/IP white paper** (Paul Brooks, Rockwell) — conceptual
  only (services, objects, producer/consumer model). Zero hits for port 44818, "encapsulation",
  "SendRRData". Extracted to `ref-extract\enet-wp001.txt`. It does NOT supply CIP wire facts.

## 3. Wire facts verified from RM516 (page refs into rm516.txt line numbers noted where useful)

- FD frame: `DLE STX (10 02) … DLE ETX (10 03) … check field` (ch. 5 fig 5-3).
- DLE double-stuffing: data 0x10 transmits as `DLE DLE`; only one DLE counts toward the check;
  the check byte itself is never stuffed (ch. 5-4/5-5, "double-stuffing").
- CRC-16: reflected bitwise procedure; register cleared at frame start (init 0); byte XORed into
  low 8 bits; 8 right shifts inserting 0s; XOR constant `1010 0000 0000 0001b = 0xA001` on each
  shifted-out 1; transmitted low byte first (ch. 5-6). Cross-confirmed by STATE-010's immediate
  scan finding 0xA001 twice inside AB_DF1.DRV.
- CRC coverage: link-layer data bytes **plus the ETX byte**, DLEs excluded (ch. 5-6).
- BCC: 2's complement of the mod-256 sum of the bytes **between** DLE STX and DLE ETX (ch. 5-4).
  Worked example in the manual: data `08 09 06 00 02 04 03` → wire `10 02 … 10 03 E0` — now a
  byte-for-byte smoke test.
- Packet: `DST SRC CMD FNC STS TNS(lo,hi)` then command fields; replies interchange DST/SRC and
  set CMD bit 7 (`| 0x40`); STS=0 in commands and on successful replies; EXT STS only when
  STS=0xF0; TNS low byte first, unique 16-bit counter (ch. 6-2..6-8).
- Commands (ch. 7 tables): protected typed logical read **0F/A2** and write **0F/AA** (SLC 500
  family — MicroLogix's instruction family; address fields FileNo/FileType/EleNo/S-EleNo + byte
  size; file types 84h status … 89h integer …), echo 06/00, change mode 0F/3A, enter/exit
  download mode 07/04, 07/05, enable/disable PLC scanning 07/03/07/00.
- SLC 500 family interprets ADDR as a word address by default (S:2/8 = 0) — matches
  ReadWords(file, element, count) semantics (7-38/7-39).

## 4. Code changes

- `Df1WireProfile`: constants now RM516-sourced with page provenance; `Verified = true`;
  `PendingHardwareConfirmation` lists the three residual risks (address/size field byte order,
  ACK-then-reply sequencing, MicroLogix deviations from SLC 500). CRC constant stored as the
  reflected 0xA001 because the engine is the manual's right-shift form (normal form 0x8005).
- `Df1Session.cs` rewritten onto the verified wire: FD codec with DLE stuffing and consumed-length
  reporting; CRC/BCC check per config; packet record with EXT STS handling; session TNS counter;
  Exchange = write frame → expect DLE ACK → reply frame (extra reads until parsed) → retry on
  DLE NAK/timeout/bad frame up to MaxDf1Retries; ReadWords/WriteWords via 0F/A2, 0F/AA.
- `Df1SimulatedPlc`: speaks the verified wire (ACK + reply frame; NAK on malformed/unsupported).
- `CipComm.cs` (new): EtherNet/IP **encapsulation layer + TCP transport** — 24-byte header
  (command/length/session/status/sender-context/options), command codes Nop 0x0000, ListServices
  0x0004, ListIdentity 0x0063, SendRRData 0x0064, SendUnitData 0x0065 (public EtherNet/IP spec
  knowledge; session-management codes intentionally absent until the ODVA spec confirms them);
  `TcpTransport : ICommTransport` over TcpClient; `CipDriverConfig` (host, port 44818, timeout).
- Smoke +8 (162 total): RM516 BCC worked example byte-for-byte; profile CRC == ARC vector;
  DLE double-stuffing present and round-tripping; CRC tamper rejection; BCC/CRC cross-rejection;
  gate behaviour (verified connects clean, synthetic-unverified refuses, override labels);
  CIP header round-trip; short-buffer rejection; real loopback-TCP transport round-trip.
- MainForm ResetFault message updated (program-control codes exist in profile, untested on HW).

## 5. EtherNet/IP decision (permission applied conservatively)

The user's permission allows building from other knowledge, but the CIP *message* layer
(SendRRData item layout, path encoding, service codes) cannot be recalled reliably enough to
count as accurately represented — fabricating it would recreate exactly what the gate doctrine
exists to prevent. What is built: the encapsulation + TCP transport (stable public facts), fully
tested over real loopback TCP. What awaits the ODVA CIP specification or a hardware capture: the
message layer on top. DH-485 / DeviceNet / ControlNet remain deferred: link-layer token protocols
with no spec in the corpus and no presence on the MicroLogix serial path.

## 6. Verification status

Build 0W/0E; smoke 162/162; ROUNDTRIP OK; --export VERIFY OK; --exportguard OK; app launches.
Packaged zip rebuilt with updated README + TEST_GUIDE.

## 7. Next steps

1. First hardware session: capture/verify the three pending facts, then flip nothing — they are
   risks, not gates (profile already Verified; the dialog override remains for real ports).
2. CIP message layer when the ODVA spec document or a capture exists.
3. User-side RSLogix verification of exported .RSS files (loop-back from STATE-007).

## STATE-012 — protocol research sweep; EtherNet/IP CIP message layer built

Supersedes STATE-011. User request (2026-12-21): "deep research and scour the web for resources
on all of the outstanding communications protocols so we can build them."

## 1. Resources obtained (all under `D:\Strata\Workspace\ref\protocols\`, nothing on C:)

| File | What it is | Use |
|---|---|---|
| `cip-vol1-v3.3.txt` | ODVA CIP Networks Library Vol 1 (CIP common), OCR text | service/path reference |
| `cip-vol2-eip-v1.18.txt`, `cip-vol2-eip-v1.0.pdf` (+ extracted `ref-extract\cip-vol2-v1.0.txt`) | ODVA Vol 2 EtherNet/IP Adaptation of CIP | **authoritative** encapsulation/CPF/RegisterSession tables |
| `cip-vol3-devicenet.txt` | ODVA Vol 3 DeviceNet adaptation, OCR text | DeviceNet feasibility |
| `eip-dev-guide.pdf/.txt` | ODVA PUB00213 EtherNet/IP Developers Guide | practical cross-check |
| `libplctag.zip` (release branch) | open-source C client, MPL-2.0 | **cross-verification oracle** for CIP/PCCC bytes |
| `pylogix.zip` (master) | open-source Python client | path-segment cross-check (Logix tags) |
| `odva-controlnet-overview.pdf` | ODVA PUB00200 ControlNet technology overview | ControlNet feasibility only |

Source URLs: archive.org item `ovda_cip_docs` (metadata API listing), github.com/libplctag
(default branch `release`), github.com/dmroeder/pylogix, odva.org publications uploads.
Blocked (403 bot protection): literature.rockwellautomation.com DH-485 manuals (1770-UM018,
1785-UM055), manuals.plus and Schneider mirrors. Full ODVA ControlNet specification is
subscription-only (odva.org specifications page); archive.org has no item for it.

## 2. Key verified facts (with provenance)

- **Encapsulation commands (Vol 2 Table 2-4.2):** NOP 0x0000, ListServices 0x0004, ListIdentity
  0x0063, ListInterfaces 0x0064, RegisterSession 0x0065, UnRegisterSession 0x0066,
  **SendRRData 0x006F**, SendUnitData 0x0070. The previous draft's recalled SendRRData=0x0064 /
  SendUnitData=0x0065 were wrong; libplctag's test suite independently uses 0x006F. Fixed.
- **CPF (Vol 2 section 2-7):** item count, address item, data item; item = type u16 + length u16;
  null address 0x0000 len 0 for UCMM; unconnected data item 0x00B2; connected 0x00A1/0x00B1;
  Sockaddr 0x8000/0x8001. SendRRData payload = interface handle u32 (0 for CIP) + timeout u16
  (0 = CIP owns timeout) + CPF (Vol 2 Table 2-5.13).
- **RegisterSession (Vol 2 Table 2-5.7/2-5.8):** request data = protocol version u16 (=1) +
  options u16 (=0); reply same shape; session handle from header; failure status 0x0069.
- **PCCC over CIP (libplctag pccc.c + its ab_server, byte-for-byte agreement):** CIP service
  **0x4B Execute PCCC**, request path 2 words `20 67 24 01`, requester ID 7 bytes (size, vendor
  u16 LE, serial u32 LE; libplctag uses 0xF33D / 0x21504345), then PCCC header (cmd 0x0F, sts 0,
  TNS u16 LE, fnc), then SLC command: transfer size **in bytes** (u8), then file, file type,
  element, sub-element — each address field one byte, or 0xFF + u16 LE above 254. Function codes
  0xA2 read / 0xAA write (masked write 0xAB) — identical to the DF1 typed-logical codes of RM516.
  Reply: CIP prefix (0xCB, reserved, general status, status size), echoed requester, PCCC header
  (cmd|0x80, sts, TNS LE), optional extended status byte when sts=0xF0, then data.
- **DH-485:** RM516 (already in workspace) defines the DF1 message layer over DH-485 plus link
  behaviour (token rotation, 32 nodes, addresses 0-31, DH485 EXT STS codes ch. 8-5); interface
  modules (1770-KF3 class) offload token passing to hardware, so a host driver speaks DF1. The
  native RS-485 frame-level spec is not obtainable from this machine (blocked mirrors).
- **DeviceNet / ControlNet:** Vol 3 text in hand for DeviceNet adaptation; ControlNet full spec
  subscription-only. Both are link-layer-heavy and absent from the MicroLogix RS-232 path;
  deferred with reasons recorded (STATE-011 §5, unchanged).

## 3. Code changes

- `CipComm.cs`: command constants corrected to the spec table; CPF builder/parser
  (`CipCpf.BuildUnconnected` / `TryParseUnconnected`); `CipPccc` request builders and reply
  parser with provenance comments; encapsulation read/write helpers made public.
- `CipSession.cs` (new): `CipSession` (RegisterSession on Connect; ReadWords/WriteWords via
  unconnected SendRRData + Execute PCCC; TNS matching; CommException on bad status/TNS/short
  data), `CipProtocol` (Verified=true with pending-hardware list), `CipSimulatedPlc` (word store
  + encapsulation/PCCC server side mirroring libplctag's ab_server), `CipLoopbackTransport`.
- Smoke +9 (171 total): command-code pinning, CPF round-trip, exact Execute PCCC read-request
  byte layout, wide-address encoding, session register/read/write/read over loopback, unknown
  file raises CommException, provenance gate data.

## 4. Verification

Build 0W/0E; smoke **171/171**; ROUNDTRIP OK; --export VERIFY OK; --exportguard OK; app and
packaged exe launch clean; zip rebuilt with updated README/TEST_GUIDE.

## 5. Next steps

1. First hardware sessions: DF1 capture (STATE-011 §7) and, if an EtherNet/IP adapter exists,
   a CIP capture to confirm the three `CipProtocol.PendingHardwareConfirmation` items.
2. DeviceNet/ControlNet only if a specification becomes obtainable or hardware demands them.

## STATE-013 — CPU catalog for every RSLogix-500-era controller; DF1 wide-address fix

Supersedes STATE-012. User request (2026-12-21): "we'll need drivers and associated code for
every PLC that was compatible with RSLogix500 including all of the micrologix and SLC500 CPU's."

## 1. Scope decision

RSLogix 500 / RSLogix Micro programmed the SLC 500 family and the MicroLogix family (PLC-5 is
RSLogix 5, out of scope; the SLC 505 is included with an explicit unsourced note). The drivers
(DF1 serial, CIP-over-EtherNet/IP) are family-generic already — typed-logical file/element
access — so "drivers for every CPU" means: a catalog of the CPUs with their sourced wire facts,
per-family limits the drivers can enforce, and the address-encoding rule every family shares.

## 2. New code

- `src\OpenLogix.Core\Comm\PlcCatalog.cs` (new):
  - `PlcModel` / `PlcFamily` / `PlcCatalog.Models` — 11 entries: SLC 500, 5/01, 5/02, 5/03,
    5/04, 505, MicroLogix 1000, 1100, 1200, 1400, 1500. Per entry: catalog numbers, typed-logical
    read/write DATA limits (null where no source states one), channel-0 DH-485 flag, notes.
  - `PlcFileType` — file-type codes 0x84..0x8F per RM516 7-17 (status, bit, timer, counter,
    control, integer, float, output/input-logical-by-slot, string, ASCII, BCD); 0x80-0x83
    reserved, anything else invalid.
  - `IdentifyFamilyFromProductName` — libplctag identification table (ab_common.c 239-245):
    1747-L → SLC family; 1761-/1762-/1763-/1764-/1766- → MicroLogix; 1761-NET-ENI is an
    interface module, not a PLC.
- `Df1Session.cs` — **bug fix**: typed-logical address fields now follow RM516 7-17/7-18 exactly:
  file/element/sub-element are one byte for 0-254, or 0xFF + 16-bit little-endian above 254;
  byte-size stays two bytes. Previously all fields were one byte, so files/elements above 254
  would have been silently truncated on the wire. The simulated PLC parses the same encoding
  (its word-store key widened from byte to int file number).

## 3. Sourced facts (RM516, workspace copy; line refs in STATE-012 §2)

- Typed-logical read DATA (7-17, lines 4148-4155): SLC 5/01-5/02 = 82 bytes; SLC 5/03-5/04 =
  236 bytes without internet protocol (DF1), 225 with. SLC 500 listed as supported with no
  stated limit → catalog keeps null rather than guessing.
- Typed-logical write DATA (7-18, lines 4196-4204): 82 bytes for 5/01-5/02; 234 without IP for
  5/03-5/04.
- File/element/sub-element expansion rule (lines 4117-4147): FF + LE u16 above 254.
- File-type codes (lines 4125-4137).
- Channel-0 DH-485: SLC 5/03, 5/04 (line 1435), MicroLogix 1000 series C or later (line 5850).
- MicroLogix 1000 catalog numbers (lines 9947-9952).
- Identification prefixes (libplctag ab_common.c 239-245).

## 4. Known gaps (recorded, not guessed)

- SLC 505: RSLogix 500-programmed per product history but no workspace source; entry carries
  null limits and an explicit pending note.
- MicroLogix 1100/1200/1400/1500 postdate RM516 (1996); libplctag maps their prefixes to the
  same SLC command vtable, which is the wire fact recorded. No per-family DATA limits asserted.
- MicroLogix 1000: RM516 states tag-based protected typed file limits (248/241) but does not
  list the family for typed logical; catalog asserts none.
- Native DH-485 link layer and full ControlNet spec remain unobtainable here (STATE-012 §1).

## 5. Verification

Build 0W/0E; smoke **179/179** (8 new: catalog coverage, RM516 limits, file-type table,
identification prefixes, wide file/element round-trips, wide write); ROUNDTRIP OK; zip rebuilt
(62.8 MB); packaged exe launches and responds.

## STATE-014 — Editor productivity suite: undo/redo, find/replace, clipboard, cross-reference, Go To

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

## STATE-015 — Deeper gap pass: project organizer, statistics, data-file management, instruction clipboard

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

## STATE-016 — Ladder zoom (continuation of STATE-015 §4 item 1)

"Keep going" session. Implemented the top deferred GUI item from STATE-015: **ladder zoom**.

Verification: build **0W/0E**; smoke **206/206** (unchanged — Core-only); runtime screenshots at
100% and 150% (`--demo --shot=… [--zoom=N]`) confirm the ladder scales and the status label tracks.

---

## 1. What was coded

**`LadderCanvas`**
- `_zoom` field (clamped 0.4–3.0) + public `Zoom` property.
- `OnPaint`: `g.ScaleTransform(_zoom, _zoom)` after the scroll translate — all geometry scales.
- `Relayout`: `AutoScrollMinSize` is now the *scaled* on-screen content size.
- `OnMouseDown`: device point → logical point now divides by `_zoom` (hit-testing stays correct).
- `ScrollRungIntoView`: scroll target and max are scaled by `_zoom`.
- `ZoomIn / ZoomOut / ZoomReset / SetZoom`, a `ZoomChanged` event, and `OnMouseWheel`
  (Ctrl+wheel zooms, RSLogix convention; plain wheel leaves scrolling to the scrollbars).

**`MainForm`**
- Toolbar: `Zoom −`, `Zoom +`, `100%` buttons.
- View → Zoom submenu (In / Out / Actual Size).
- Status-bar `%` label (`_lblZoom`) updated via `ZoomChanged`.
- `DevSetZoom(float)` dev hook for the capture harness.

**`Program.cs`**
- The `--demo --shot=` capture now accepts an optional `--zoom=N` so zoomed rendering can be
  checked visually (dev-only, `#if DEBUG`).

## 2. Why the coordinate math is consistent
Paint scales logical→device by `_zoom`; scroll extent is logical×`_zoom`; hit-testing converts
device→logical by ÷`_zoom`; scroll-into-view multiplies the logical rung Y by `_zoom`. The four
mappings are exact inverses, so selection, scrolling and painting agree at any zoom.

## 3. Still missing / deferred (carried from STATE-015 §4)
1. I/O configuration + force tables — hardware-gated.
2. Program add / delete / rename — needs `LadderProgram.Name` settable + RSS re-export guard.
3. Print/reports, ASCII import/export of data tables, symbols/database editor, project compare,
   branch comments, tabbed instruction toolbar.

## 4. Notes
- Zoom is view-only state; it is not persisted with the project (same as RSLogix, which resets it
  per session).
- The `--zoom` flag is dev-only and gated behind `#if DEBUG`, so it never ships in a release build.

## STATE-017 — ASCII data-table exchange (continuation of STATE-016 §3 item 3)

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

## STATE-018 — Program management: add / rename / delete (continuation of STATE-017 §3 item 2)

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

## STATE-019 — Deep reference audit: complete gap inventory + prioritized coding roadmap

Audit method: walked all 704 lines of the RSLogix Micro 12 help TOC
(`ref\help_toc_RSMicro.txt`) area-by-area and cross-checked each against the actual code
(`ProcessorType.cs`, `Scanner.cs`, `Addressing\`, `DataMonitorControl`, the editing layer, the
STATE-001…018 chain). Verified in code this session: the CPU catalog contains **only MicroLogix
1000–1500** (no SLC entries), `Addressing\` has **no indexed/indirect support**, and there is **no
symbols / page-title / instruction-comment / radix** code anywhere in `src`.

Status key: **D** done · **P** partial · **M** missing · **N/A** out of scope for this tool.

---

## 1. Complete inventory vs the reference

### Project & file management
| Reference feature (help id) | Status |
|---|---|
| Project tree / organizer (215084) · statistics (199776) · program add/rename/delete (199339/215096/199340) | D (015/018) |
| Save / save-as / open / backup project (199338/199782) | D |
| General project information, editable (199332) | P (stats are read-only) |
| Change processor type on a project (199787) | P (catalog done; no change flow) |
| Hide program file (199717) | M |
| Project compare (199331) | M |
| Auto-backup / recovery / compressed backups (199642/199559/204107) | M |
| SLC library import/export (199346/199347) | M |
| Start-up / owner protection (199831/199762) | M (niche) |
| Export to Logix Designer (345189) · VBA (199615) | N/A |

### Ladder editor
| Reference feature | Status |
|---|---|
| Rungs: insert/append/delete/move, branches (199622/199630/212023/199367) | D |
| Instructions + operands, searchable picker (215006) | D |
| Rung comments (199406) · undo/redo (199830/32) · zoom (199299) · cut/copy/paste (199818/19) | D |
| Find/Replace (199566) · cross-ref (199661) · Go To (199716/223) · Goto data table | D |
| Copy rungs between programs (199368) | D (global clipboard) |
| **Indexed addressing (199356)** | **M** |
| **Indirect addressing (199357)** | **M** |
| **Symbols & descriptions (199405/199364) + picker (212021) + drag-from-file (212015)** | **M** |
| Database editor: groups, ASCII/native db import-export, description search (213782 family) | M |
| Page titles (215554) · instruction comments (199403/199694) | M |
| Verify results / program verify (213006 family) | M |
| Logic trace (199732) · single step (199380) | M |
| Quick keys / key mapping (199353/212043) · wildcard search (199570) · quick search (199567) | M |
| Adjust rung offset (199355) | M (niche) |
| Quick print / print view (199606/199825) | M |
| Online edit / edit zones / edit protection (199371/199378) | M (hardware) |

### Data tables & monitoring
| Reference feature | Status |
|---|---|
| Create/delete/resize tables (199541) · ASCII exchange (open format) · monitor page (199542) | D (015/017) |
| Data table monitor w/ status bits + float decode | D |
| Radix switching dec/hex/bin/float/BCD (204425) | M |
| Bit toggle in data file (210708) | P (word edit only) |
| Data file properties incl. protection/labels (199657) | P (size only) |
| Multi-word (T/C) ASCII exchange | M |
| Compare data tables (199587) | M |
| Binary import/export (199877) | M |
| Trends (199579) · histograms (214836) · data log queue (199537) | M |
| Custom graphical/data monitors (209065/214838) · multipoint (214837) · recipe (199581) | M |

### Controllers & channels
| Reference feature | Status |
|---|---|
| MicroLogix 1000–1500 catalog (214367) | D |
| **SLC 5/01–5/05 CPUs (199528 family)** | **M** (stated goal gap) |
| DF1 serial driver (full/half duplex wire layer) | D (untested on HW) |
| EtherNet/IP CIP transport (199417/199422) | D (untested on HW) |
| Channel configuration UI (213002 family) | P (driver params only) |
| I/O configuration: chassis/modules, embedded I/O, power-supply loading (199419/214358/215023/215067) | M (modelable offline) |
| Force tables (215217/199549) | M (hardware-gated) |
| Who Active / system comms (199483/199481) | P (link dialog only) |
| MSG instruction (199746) · routing/pass-thru (199759) | M |
| HSC/PTO/PWM/RTC/BHI/DAT… function files (199531 family) | M |
| Modbus RTU (199453/199753) · DNP3 (199452 family) · DH-485 (199680) | M |
| Controller properties (199411) · S2 status view (199781) · clear memory (199650) · EEPROM (209999/210000) | M |
| Clear processor fault (199551) · Reset Fault | D |
| Passwords / security (213012) | M (niche) |

### Reports
| Cross-Reference (199661) | D |
| Print ladder / reports / report options (199604/199594 family) | M |
| Memory usage report (199823) | P (stats only) |
| Address/symbol report (199634) · instruction-comment report (199728) | M (need symbols/comments) |
| Compare reports (214165 family) | M |

### UI / UX
| Toolbar + status strip | D |
| Drag-and-drop instruction toolbar / palette (199291/199667) · colors/fonts (199302/3) · address display options (199294) | M |
| Window arrange / ActiveX / FactoryTalk / embedded web / source-control utility | N/A |

---

## 2. Prioritized next steps (coding roadmap)

**Tier 1 — language & platform correctness (offline, unit-testable):**
1. **Indexed + indirect addressing** — parse `N7[R6:0]`-style operands and evaluate them in the
   scanner; every address consumer (verify, xref, editor) depends on this.
2. **SLC 500 CPU catalog entries** (5/01, 5/03, 5/04, 5/05) — closes the stated
   "all RSLogix-500-compatible PLCs" goal; memory sizes + default tables.
3. **Symbols & description database** — symbol editor, groups, address/symbol picker, ASCII
   import/export; unlocks symbol search, drag-from-file, symbol reports.
4. **Verify results** — offline validation: unknown data files, out-of-range elements, unpaired
   JMP/LBL, duplicate labels; surface a results window.

**Tier 2 — editor & data depth (offline):**
5. Radix switching + bit-level editing + float/BCD views in the data monitor.
6. Page titles + instruction comments (feeds the database + reports).
7. Logic trace + single-step execution mode in the simulator.
8. Print / print-view (ladder, cross-ref, memory usage).
9. Wildcard + quick search; quick keys.
10. **Drag-and-drop instruction toolbar** (199291/199667): the RSLogix tabbed instruction toolbar
    at the top of the editor — click/drag an instruction onto a rung to place it, with the
    customization dialog for which buttons appear. User-requested 2026-12-24.

**Tier 3 — analysis & monitoring (offline):**
11. Project compare (ladder + tables). 12. Trends/histograms over monitored words.
13. Data log queue. 14. Memory-usage report.
15. I/O configuration model (chassis/module editor + report) — buildable offline now, applied on
    hardware later.

**Tier 4 — online / hardware-gated:**
16. Force tables. 17. Channel-configuration UI (DF1 params, Ethernet/IP, Modbus).
18. MSG instruction. 19. HSC/PTO/PWM/RTC function files. 20. Who Active node browser.
21. Passwords/protection. 22. Clear-memory / EEPROM flows.

**Tier 5 — niche / deferred:** hide program file, adjust rung offset, SLC library files,
device codes, CDM/CGM custom monitors, multipoint & recipe monitors, auto/compressed backups,
edit zones, DH-485 (spec not public), DNP3, source-control utility.

---

## 3. Notes
- Tier 1 items 1–4 are pure logic with no hardware dependency and are directly unit-testable in the
  smoke suite — they are the recommended starting point.
- The SLC catalog entry needs per-model memory sizes and default tables sourced from the MicroLogix
  help pages / install, not guessed; gate with provenance comments per the standing rule.
- I/O configuration (Tier 3 #15) is modelable offline but its *value* (mapping modules to I/O image
  words) only pays off with the hardware session; hence Tier 3, not Tier 1.
- The drag-and-drop instruction toolbar (#10) is queued per the user's 2026-12-24 note; it is
  offline and self-contained, so it slots into Tier 2 once Tier 1 lands.

## STATE-020 — Indexed + indirect addressing (Tier 1 item 1)

First Tier-1 item from the STATE-019 roadmap. Both features were sourced from the extracted
RSLogix Micro help (found under `ref\msi\...\Help\RSMicro\` and `...\RSLX500\`), not guessed:

- **Indexed** (help 199356): '#' prefix before the file type (`#N7:2`); the offset lives in status
  word **S:24** and may be negative.
- **Indirect** (help 199357): bracketed substitute addresses — `B3:[N7:1]` takes the element number
  from N7:1; `B3:0/[N7:12]` takes the bit from N7:12; combined form `B3:[N7:1]/[N7:12]`.

## What was coded

**Core — `Addressing\Address.cs`**
- '#' is now semantic (`IsIndexed`), not stripped-and-ignored as before.
- New grammar accepts `[substitute]` tokens in the element and bit positions; substitutes must be
  plain word addresses (no nested '#'/bits, no I/O slot-word combos).
- New properties `IsIndexed`, `ElementSub`, `BitSub` (wrapped in the new reference class
  `AddressSub` — a struct cannot hold `Address?` fields: CS0523 layout cycle).
- `ToString()` reproduces `#` and brackets; equality/hash include the new state.

**Core — `DataModel.cs`**
- New `Resolve(Address)` runs at the top of `GetWord/SetWord/GetBit/SetBit`: substitutes are read
  from their source words, the signed S:24 offset is added for '#', out-of-range indirect bits and
  elements raise clear exceptions. Plain addresses pass through untouched, so nothing else changed.

**Core — `ProcessorType.cs`**
- Status file default size 16 → **26** so S:24 exists (sourced from help 199356).
- New capability flags `SupportsIndexed` (all models) / `SupportsIndirect` (help 199357:
  MicroLogix 1100+; the 1000 is `false`) for the upcoming verify step.

## Verification
- Build 0W/0E; smoke **230/230** (+12): parse/round-trip of '#', element/bit substitutes, indexed
  read/write, negative offset, indirect element/bit/combined, out-of-range throw, and a scan-level
  OTE driving an indirect address.
- Two smoke-setup bugs found and fixed during the pass (wrong element/bit prepared), not model bugs.
- App launches cleanly (`--demo` screenshot).

## Notes / next
- The extracted help corpus also contains the **RSLX500** help tree — the sourcing path for the
  SLC 500 catalog entries (Tier 1 item 2).
- Remaining Tier 1: SLC catalog, symbols/database, verify results. Then Tier 2 (radix, page titles,
  logic trace, print, quick keys, and the user-requested drag-and-drop instruction toolbar, #10).

## STATE-021 — SLC 500 CPU catalog + program-file caps (Tier 1 item 2)

Second Tier-1 item from STATE-019. The catalog now covers the SLC 500 series alongside the
MicroLogix family.

## Sourcing (extracted RSLogix help, `ref\msi\...\Help\RSLX500\`)
- **Model families**: help 199635 names the SLC 5/01 in 1K and 4K variants plus 5/02–5/04; the
  status pages name the 5/05. Catalog entries added for all of them.
- **Indexed / indirect availability**: 199356 (indexed: 5/02+) and 199357 (indirect: 5/03 OS302+).
  Encoded as per-model flags; the smoke suite asserts them.
- **Program-file limits**: 199327 — SLC and ML1200/1500 allow 256 program files, ML1000 allows 16
  (main ladder is file 2, subroutines 3–255). Encoded as `ProcessorType.MaxProgramFiles` and
  enforced in `Project.AddProgram` with a clear message.
- **Memory sizes**: only the 5/01 1K/4K figures are stated in the help (199635). The 5/02–5/05
  sizes are **not** in the extracted corpus; they are series-consistent estimates and are flagged
  with `// estimate — not stated in extracted help; verify` comments so a later install/hardware
  pass can confirm or correct them.

## What was coded
- `ProcessorType.cs`: enum renamed `MicroLogixModel` → `ProcessorModel` (member names unchanged, so
  existing `.olx` files still parse); SLC 501_1K/4K, 502, 503, 504, 505 entries; `MaxProgramFiles`;
  capability flags per model; `All` and `ByModel` extended.
- `ProjectStore.cs`: `Enum.TryParse<ProcessorModel>`.
- `Project.AddProgram`: enforces the per-model program-file cap.
- `Project.cs`/`ProcessorType.cs` doc comments carry the help-page provenance.

## Verification
- Build 0W/0E; smoke **236/236** (+6: catalog listing, per-model capability flags, cap enforcement).

## Notes / next
- The UI still creates new projects as MicroLogix 1200; a processor-picker dialog is the natural
  next step to surface the full catalog (not yet coded).
- Remaining Tier 1: symbols/database editor, verify results. Tier 2 follows (radix, page titles,
  logic trace, print, quick keys, drag-and-drop instruction toolbar #10).

## STATE-022 — Verify Project (offline checks) + processor picker surfaced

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

## STATE-023 — Symbol / description database (Tier 1 item 3, final)

Last Tier-1 item from STATE-019. The project now carries a symbol database: addresses mapped to
free-text descriptions, the RSLogix data-table "Description" idea.

## What was coded

**Core — `SymbolStore.cs` (new)**
- `SymbolEntry` (validated address + description) and `SymbolStore` with `Describe`, `Set`,
  `Remove`, `Load` and a `Changed` event.
- Addresses canonicalise through `Address.ToString()`, so `" n7:2 "` and `"N7:2"` are the same
  entry; bit addresses (`B3:0/4`) and qualifiers (`T4:0.ACC`) are accepted. Empty description
  deletes the entry; non-parsing addresses are rejected by `Set`.

**Core — `Project.cs` / `ProjectStore.cs`**
- `Project.Symbols` property; `.olx` now writes `<Symbols><Symbol addr="…">desc</Symbol>…</Symbols>`
  and tolerantly loads it (missing element = pre-symbols file; invalid addresses skipped).

**App**
- `SymbolsForm` (View → **Symbol Table…**): read-only entry list + add/update/delete panel with
  address validation feedback; edits apply live to the store; caller marks the project dirty.
- `DataMonitorControl`: new trailing **Description** column filled from the store for each element
  (`{file}:{element}`); refreshed after the form closes and on file switch.

## Verification
- Build 0W/0E; smoke **258/258** (+11: set/normalise/update, bit address, reject non-address,
  delete-by-empty, save/load round-trip, deleted-stays-deleted, Changed event).
- One build fix during the pass: `DataGridViewColumnCollection.Add` 3-arg overload doesn't exist
  (CS1501) → 2-arg (name, header).
- App launches cleanly (`--demo` screenshot shows the new Description column).

## Notes / next
- **Tier 1 is complete**: indexed/indirect (020), SLC catalog (021), verify results (022),
  symbols DB (023).
- Tier 2 next: radix display, page titles, logic trace, print, quick keys, and the user-noted
  drag-and-drop instruction toolbar (#10).

## STATE-024 — Living STATE.md + radix display (Tier 2 start)

- Consolidated STATE-001..023 into this living document (commit 4635cb9); per-state files removed.
  New entries append here — do not recreate individual STATE-NNN.md files.
- Core `Radix` helper: dec/hex/bin formatting (hex zero-padded, bin 16-bit) and parsing under the
  monitor's -32768..65535 range rule; one test-caught bug fixed (binary digits parsed as decimal).
- Data monitor: Radix combo (Dec/Hex/Bin) drives both display and edit parsing, with radix-specific
  rejection messages.
- Smoke 269/269 (+11). Build 0W/0E; app launches clean (`--demo` screenshot).
- Tier 2 next: page titles, logic trace, print, quick keys, drag-and-drop toolbar (#10, user hold).

## STATE-025 — Logic trace (Tier 2)

- Core `Scanner`: `TraceEnabled` toggle + capped (20k) `TraceLog` of `TraceEntry(Scan, Program, Rung, True)`
  recorded right after each rung evaluates; amortised trim (drop oldest half at capacity). `ClearTrace` added.
- App: `LogicTraceForm` (View -> Logic Trace...): enable checkbox bound to the scanner, live list
  (last 500 entries, auto-scroll), Clear button; follows the current scanner via a provider func
  because GoOnline recreates the Scanner.
- Smoke 273/273 (+4: false rung, true rung, disable stops, clear). Build 0W/0E after renaming the
  form's `Refresh` to `RefreshTrace` (CS0114 hides Control.Refresh).
- Tier 2 remaining: page titles, print, quick keys, drag-and-drop toolbar (#10, user hold).

## STATE-026 — Print preview + program page titles (Tier 2)

- Core: `LadderProgram.Title` (page title; persisted in .olx as a `title` attribute, tolerant
  load for old files) + `ProgramText` helper (rung blocks with BST/NXB/BND tokens, comments,
  operands; header lines with project/processor/title/timestamp).
- App: File -> Print Preview... (Ctrl+P) renders the current program via `PrintDocument` +
  `PrintPreviewDialog` (monospace, paginated); Edit -> Program Title... edits the title.
- Smoke 277/277 (+4: text dump incl. branch tokens, header with/without title, title round-trip).
  Two build warnings fixed (nullable `e.Graphics` guard; role tokens print as editor BST/NXB/BND).
- Tier 2 remaining: quick keys, drag-and-drop toolbar (#10, user hold).

## STATE-027 — Quick keys + shortcuts reference (Tier 2 complete)

- New shortcuts wired through existing menu items: Ctrl+G (Go To), Ctrl+M (data monitor toggle),
  Ctrl+D (duplicate rung = copy + paste, reuses `CopySelectedRung`/`PasteRungs` so undo works).
  Ctrl+D added to the TextBoxBase guard in `ProcessCmdKey` so cell editing keeps the key.
- View -> Keyboard Shortcuts... lists every binding (file/edit/view/online/zoom) in a read-only
  reference form; list mirrors the menu `ShortcutKeys` exactly.
- Existing keys unchanged: Ctrl+N/O/S/Shift+S/P/Z/Y/F, Delete, F2/F3/F4, Ctrl+wheel zoom.
- Smoke 277/277 (no Core change; regression run). Build 0W/0E; app launches clean.
- Tier 2 done except the drag-and-drop instruction toolbar (#10, user hold). Tier 3 candidates:
  SLC .RSS import, hardware DF1 bring-up, symbols in cross-reference, etc.

## STATE-028 — Symbols integrated (cross-reference + ASCII exchange)

- `AsciiSymbols` (Core): open `<address> <description>` text format mirroring `AsciiDataFile`
  (`#` comments/blank lines skipped; first-whitespace split keeps inner spaces in the description;
  invalid addresses raise `FormatException` with line number). Round-trips clean.
- Cross-Reference report gained a Description column (optional `SymbolStore` passed from MainForm);
  Symbol Table form gained Export.../Import... buttons using the new helper.
- Smoke 282/282 (+5: import applies, round-trip, comment handling, inner spaces, invalid-address throw).
  Build 0W/0E; app launches clean.
- Next candidates: SLC .RSS import (needs a sample file to verify against), DF1 bring-up, or the
  drag-and-drop toolbar (#10, user hold).
