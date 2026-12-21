# STATE-001 — OpenLogix project state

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