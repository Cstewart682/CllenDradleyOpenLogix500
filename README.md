# OpenLogix

**An open, offline-friendly editor and simulator for Allen-Bradley MicroLogix / SLC 500 ladder logic —
a working alternative to RSLogix 500 / RSLogix Micro.**

Open a real Rockwell `.RSS` project, edit the ladder and data tables, watch your logic scan in the
built-in simulator, and save it in an open format. No licence, no dongle, no Rockwell account.

> **Status: beta.** The editor, simulator and file I/O are solid and tested. The PLC communication
> drivers are built and unit-tested against a simulated PLC and published protocol specs, but have
> **not yet been run against real hardware.** See *Honest limitations* below.

---

## What you can do today

**Work with real files**
- Open MicroLogix `.RSS` projects (programs, rungs, branches, data tables, timer definitions).
- CPU catalog covering MicroLogix 1000–1500 **and the SLC 500 series** (5/01 1K/4K, 5/02–5/05),
  with per-model addressing capabilities and program-file limits.
- Save in the open `.olx` format, and export a byte-faithful `.RSS` backup.
- One-click **Backup Project** (timestamped `.olx` + matching `.RSS`).

**Edit ladder logic**
- Insert / edit / delete instructions and operands, with a searchable instruction picker.
- Build parallel branches (BST / NXB / BND), add / delete / move rungs, add rung comments.
- **Undo / Redo** (Ctrl+Z / Ctrl+Y) — every edit is recorded, including right-click edits.
- **Ladder zoom** (Ctrl+wheel, the `Zoom +/−` toolbar buttons, or View → Zoom), 40%–300%.
- **Copy / Cut / Paste rungs** and **copy / paste individual instructions**.
- **Find / Replace** (Ctrl+F) across instructions, operands and comments, a **Cross-Reference**
  report, **Go To** a rung or data table, and **Verify Project** (offline checks: unknown files,
  out-of-range elements, bad labels, missing subroutines).
- **Symbol / description database** (View → Symbol Table…): name addresses like `N7:2` or `B3:0/4`;
  the data monitor and cross-reference show descriptions, and the table exports / imports as ASCII.
- **Radix display** (Dec / Hex / Bin) in the data monitor — display and editing follow the selected
  radix, with range-checked input.
- **Logic Trace** (View → Logic Trace…): record and watch rung continuity scan by scan.
- **Print preview** (Ctrl+P) of the current program with a project/processor/page-title header,
  and editable **program page titles** (Edit → Program Title…).
- **Quick keys** — Ctrl+G (go to), Ctrl+M (monitor), Ctrl+D (duplicate rung) — and a
  **Keyboard Shortcuts** reference (View → Keyboard Shortcuts…).
- **Indexed** (`#N7:2`, offset from S:24) and **indirect** (`B3:[N7:1]/[N7:12]`) addressing,
  evaluated by the scan engine exactly as the help pages describe.

**Organize the project**
- A modeless **Project Organizer** tree (programs → rungs, data files) that jumps to any rung or table.
- **Add / rename / delete program files** (the main file is protected), **create / delete / resize
  data tables**, **ASCII export / import** of a table, and a **Project Statistics** report.

**Watch it run**
- A built-in scan engine simulates the controller: branches, MCR zones, JMP/LBL, JSR/SBR/RET,
  timers, counters, one-shots and the documented math semantics.
- Live monitoring colours true rungs and shows scan count / scan time / faults in the status bar.
- A data-table monitor with live status bits for timers/counters and a decoded float column.

**Talk to a PLC (beta, untested on hardware)**
- A DF1 serial driver (the RSLinx-equivalent link) and an EtherNet/IP (CIP) transport, verified
  against the published Rockwell/ODVA specs and a simulated PLC.

---

## Getting started

You need the **.NET 8 SDK**.

```powershell
dotnet build OpenLogix.sln                 # builds clean
dotnet run --project OpenLogix/src/OpenLogix.App     # launch the editor
dotnet run --project OpenLogix/src/OpenLogix.Smoke   # run the 282 self-tests (no hardware needed)
```

Then **File → Open…** and pick a `.RSS` or `.olx` file.

Handy dev-only modes (Debug builds): `--demo` loads a built-in sample project online;
`--shot <file> out.png` renders a screenshot for automated checks.

---

## How it was built (and why you can trust the file format)

This is not a guess at the `.RSS` format. The binary layout and the instruction/opcode table were
**reverse-engineered from the RSLogix Micro install** and cross-checked against a real Rockwell
sample project: a round-trip (import → export) of an untouched project is byte-identical, and edited
rungs re-serialise through the same record vocabulary. Instruction semantics follow the RSLogix Micro
help pages. Communication drivers follow the published **DF1 (1770-RM516)** and **EtherNet/IP / CIP
(ODVA)** specifications, cross-checked byte-for-byte against the open-source `libplctag`
implementation. Where a fact couldn't be sourced, the code says so instead of guessing — see the
living `STATE.md` log in the repository for the full provenance trail.

---

## Honest limitations (beta scope)

- **`.RSS` export does not write data-table edits yet.** The data-table stream is copied from the
  source file; re-check tables in RSLogix after transferring. Structural edits (adding/deleting or
  renumbering rungs) are refused with a clear message rather than silently corrupting the file.
- **The PLC drivers have never run on real hardware.** They are verified against a simulated PLC and
  the published specs; the first hardware session will confirm the remaining unknowns (listed in
  `Df1WireProfile` / `CipProtocol`).
- **DH-485 and ControlNet are not built** (the native link specs aren't publicly available); the
  MicroLogix RS-232 / DF1 and EtherNet/IP paths are covered.
- **Some add-on instructions import but don't execute** (they render as `OP_nn` boxes and are skipped
  with a warning).
- Not yet implemented vs. RSLogix Micro: I/O configuration, force tables, trends, printable reports,
  a symbols/database editor, and project compare.

---

## Repository layout

| Path | What's inside |
|---|---|
| `OpenLogix/src/OpenLogix.Core` | Data model, scan engine, ladder model, RSS import/export, comm drivers, CPU catalog, editing services |
| `OpenLogix/src/OpenLogix.App` | The WinForms editor (ladder canvas, data monitor, organizer, dialogs) |
| `OpenLogix/src/OpenLogix.Smoke` | 282 self-tests, no hardware required |
| `OpenLogix/src/OpenLogix.RssProbe` | CLI diagnostics for import/export/scan |
| `STATE.md` | Living state log: decoded facts, dead ends, next steps |

*OpenLogix is an independent project and is not affiliated with or endorsed by Rockwell Automation.
"MicroLogix", "SLC 500" and "RSLogix" are trademarks of their respective owners.*