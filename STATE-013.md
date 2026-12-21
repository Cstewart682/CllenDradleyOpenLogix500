# STATE-013 — CPU catalog for every RSLogix-500-era controller; DF1 wide-address fix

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