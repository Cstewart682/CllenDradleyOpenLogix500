# STATE-008 — RSLinx/FTLinx corpus surveyed; communications design started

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