# STATE-005.md — OpenLogix Project State Snapshot #5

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