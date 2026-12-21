# STATE-007 — OpenLogix session snapshot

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