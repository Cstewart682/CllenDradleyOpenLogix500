# STATE-006 — Opcode ground truth RESOLVED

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