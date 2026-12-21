# OpenLogix

An open editor and offline simulator for Allen-Bradley **MicroLogix** ladder projects.
Open a real Rockwell `.RSS` file, edit the ladder and data tables, watch it scan in the
built-in simulator, and save your work in the native `.olx` format.

Built from reverse-engineered ground truth, not guesswork: the `.RSS` binary layout and the
opcode table were decoded from the RSLogix Micro install (`RSLGX500.dll` instruction-name
table at file offset `0x5C3270`, opcode = index among non-empty entries + 0x0E), and
instruction semantics follow the RSLogix Micro help corpus (e.g. LIM p201003, DIV p201041,
MUL p201040, ADD p201038, DDV p201042).

## Build and run

Requires the .NET 8 SDK (on this machine: `D:\dotnet`; set `DOTNET_ROOT` and prepend it to
`PATH` in a fresh shell).

```powershell
dotnet build OpenLogix.sln          # 0 warnings, 0 errors
dotnet run --project src\OpenLogix.App            # the editor (WinForms)
dotnet run --project src\OpenLogix.Smoke          # 142 self-tests, no hardware needed
```

Dev-only modes (DEBUG builds):

```powershell
dotnet run --project src\OpenLogix.App -- --demo                    # built-in demo, online
dotnet run --project src\OpenLogix.App -- --shot <file> out.png [datafile] [--online]
dotnet run --project src\OpenLogix.RssProbe -- --import <file.RSS>  # import diagnostics
dotnet run --project src\OpenLogix.RssProbe -- --roundtrip <file.RSS>
dotnet run --project src\OpenLogix.RssProbe -- --exec <file.RSS> [scans]   # headless scan
dotnet run --project src\OpenLogix.RssProbe -- --datadump <file.RSS> [type]
dotnet run --project src\OpenLogix.RssProbe -- --export <in.RSS> <out.rss> [--touch PROG:n]
dotnet run --project src\OpenLogix.RssProbe -- --exportdiff <file.RSS>
```

## What works (verified against a real Rockwell sample)

- **.RSS import** of MicroLogix projects: programs, rungs, branch structures
  (BST/NXB/BND reconstructed from the 0x02/0x03 + 0x04/0x05 record pairs), instructions,
  data-file initial values, timer definitions. Round-trip through `.olx` is byte-consistent.
- **Ladder editor**: branch rendering, instruction boxes, operand editing, program selector.
- **Data monitor**: per-file element grid with live status bits for T/C files, a decoded
  **Float** column for F files (IEEE-754, lo-word first — verified against the sample's
  F244: 60.0 / 320.0), and offline value editing.
- **.RSS export (backup / transfer)** — File → Export .RSS Backup. Template-patch design:
  the original .RSS stays the container template and every stream it carries is copied
  byte-for-byte; inside the PROGRAM FILES stream, rungs you did not edit are copied verbatim
  (byte-identical, unknown-opcode records and editor layout included) and edited rungs are
  re-serialized from the model over their import-time byte spans. An untouched project
  re-imports byte-identically; edits round-trip through the record vocabulary decoded from
  the sample (RUNGHDR NN counts, 0x02/0x03/0x04/0x05 branch records, 0x0B 80 instruction
  records). The template path is stored in the `.olx`, so export keeps working after a reload
  (the exporter re-imports the template and matches rungs by program name and rung number).
  Structural edits the splice model cannot express — adding, deleting, moving or renumbering
  rungs — are refused with a clear message instead of exporting a wrong file silently.
- **Scan engine** (offline simulator): branch-stack rung evaluation, MCR zones, JMP/LBL,
  JSR/SBR/RET, TON/TOF/RTO, CTU/CTD, one-shots, and the documented math semantics —
  math register S:13/S:14, DIV rounding, overflow clamp to 32767 with S:0/1 (or truncated
  low 16 bits when S:2/14 is set), 2-operand DDV reading its dividend from the math register.
  A real imported drive-control project scans fault-free.

## Known limitations (beta scope)

- **.RSS export is v0:** data-table edits are NOT written (the DATA FILES stream is copied
  from the source file — re-check tables in RSLogix after transferring; writing it safely
  needs its unknown checksum/field bytes verified against real RSLogix, which this machine
  cannot run). Structural edits (added/deleted/moved/renumbered rungs) are refused with a
  clear message. Exported files have not been opened in RSLogix Micro on this machine — the
  local RSLogix is an uninstalled MSI tree that refuses to run ("product is not correctly
  installed") — so verify exports in RSLogix before transferring to a controller.
- **DF1 serial driver (RSLinx-equivalent), wire-verified.** The driver layer is built and
  debugged against an in-process simulated PLC and against publication 1770-RM516 "DF1 Protocol
  and Command Set", which is in the workspace corpus: full-duplex framing (DLE STX/ETX with DLE
  double-stuffing), CRC-16 (reflected constant 0xA001, init 0, low byte first, coverage = data +
  ETX) or BCC (2's complement of the sum), packet layer (DST SRC CMD FNC STS TNS), DLE ACK/NAK
  retry with timeout, and protected typed logical read/write (0F/A2, 0F/AA) for the SLC family
  MicroLogix belongs to. Configuration mirrors RSLinx's "Configure an RS-232 DF1 driver"
  surface (port, baud, parity, stop bits, error check BCC/CRC, station, duplex, retries,
  timeout) via Online → Configure DF1 Driver… / Connect to PLC…. The manual's BCC worked
  example is a byte-for-byte test. Three residual risks (address-field byte order, ACK/reply
  sequencing, MicroLogix deviations) are listed in `Df1WireProfile.PendingHardwareConfirmation`
  for the first capture session; the dialog keeps an override checkbox that labels any
  unverified session "[UNVERIFIED PROFILE]".
- **CPU catalog, every RSLogix-500-era controller.** `PlcCatalog` lists the SLC 500 family
  (SLC 500, 5/01-5/04, 505) and the MicroLogix family (1000/1100/1200/1400/1500) with the
  per-family typed-logical DATA limits, file-type codes and channel-0 DH-485 flags documented by
  RM516, plus the libplctag product-name identification prefixes. Limits are null wherever no
  source states one — the drivers enforce nothing they cannot cite. The DF1 driver encodes
  file/element/sub-element addresses per RM516 7-17/7-18 (one byte to 254, then 0xFF + 16-bit
  little-endian), which the simulated PLC mirrors.
- **EtherNet/IP, transport + CIP message layer.** Encapsulation (24-byte TCP header, command
  codes per ODVA Vol 2 Table 2-4.2 — note SendRRData is 0x006F, an earlier draft's recalled
  0x0064 was wrong and the spec caught it), RegisterSession, Common Packet Format, and the CIP
  "Execute PCCC" wrapper (service 0x4B) carrying the same typed-logical read/write function
  codes (0xA2/0xAA) the DF1 link uses — the command set the SLC 500 / MicroLogix family
  understands over EtherNet/IP. Verified against the ODVA Vol 2 text now in the workspace
  (`ref\protocols\`) and cross-checked byte-for-byte against the libplctag release source and
  its simulator; tested end-to-end over loopback TCP and an in-process simulated target.
  Never run against hardware yet; the pending confirmations are listed in `CipProtocol`.
  DH-485 and ControlNet remain unbuilt: DF1-over-DH-485 messages are covered by RM516 and the
  link layer is offloaded to interface modules, but the native RS-485 token-passing frame spec
  and the full ControlNet specification are not in reach (ODVA subscription), and neither is
  on the MicroLogix RS-232 path.
- **Project backup** (File → Backup Project…) writes a timestamped .olx copy plus, when the
  session carries its source .RSS template, a matching .RSS export in one step. (The
  `Backup_and_Restore.zip` in the reference corpus turned out to be WinPE OS-imaging scripts —
  workstation deployment, not PLC backup — so no OS-imaging feature was built.)
- **Unknown opcodes** (Rockwell add-on instructions, e.g. PowerFlex `OP_15`-class records)
  import verbatim, render as `OP_nn` boxes, and are skipped at scan time with a warning.
  Their semantics are not implemented. Table-verified names absent from the sample —
  RTO/TON/TOF/CTU/CTD (0x0E–0x12) and MEQ (0x38) — are promoted to real instructions on
  import, with a warning that their operand record shapes have not been confirmed against
  records from a real project.
- **Opcode coverage is sample-limited.** Add-on slots whose sample operands contradict the
  table name (0x15/0x16/0x3B) and names outside the MicroLogix catalog (0x14 CLR, 0x17 TOD,
  0x9C BTR) stay `OP_nn`; a second sample `.RSS` or add-on documentation would resolve them.
- **0x09** is a zero-operand element at branch-leg transitions whose identity is still unknown;
  it imports verbatim (`OP_09`) because RSLogix's own rung-header count includes it.
- Math overflow trap bits (S:5/0, major error 0020) are not modeled; ADD/SUB wrap on overflow.

## Working notes

Session state snapshots live in `D:\Strata\Workspace\STATE-NNN.md` (highest number is current);
they record decoded format facts, dead ends, and next steps. The reference corpus (RSLogix Micro
install tree, help pages, sample `.RSS`) is under `D:\Strata\Workspace\ref`.