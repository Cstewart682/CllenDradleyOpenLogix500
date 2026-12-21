# STATE-010 — backup/restore resolved, corpus wire facts mined, driver finished to gated-complete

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