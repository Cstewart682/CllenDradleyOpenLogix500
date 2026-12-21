# STATE-009 — DF1 serial driver layer built and debugged (wire profile gated)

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