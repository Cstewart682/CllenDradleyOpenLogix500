# STATE-011 — DF1 wire profile verified against RM516; EtherNet/IP transport layer built

Supersedes STATE-010 (read it first for the driver-stack design and the backup/restore verdict).

## 1. User input (2026-12-21 morning)

- Two documents added to the workspace: `1770-rm516_-en-p.pdf` (2 MB) and
  `enet-wp001_-en-p.pdf` (322 KB).
- "If these do not hold the information you need you have my explicit permission to build all
  of the drivers & associated software from other sources of knowledge."

## 2. Document verdicts

- **1770-RM516 = "Reference Manual: DF1 Protocol and Command Set" (Allen-Bradley, Oct 1996)** —
  the missing wire specification. Extracted to `ref-extract\rm516.txt` (251 pages, 366 KB) with
  pypdf 7.4.2 installed into `D:\Strata\Workspace\pylibs` (pip cache and TEMP redirected into
  the workspace; nothing touched C:).
- **ENET-WP001 = IEEE/EFTA 2001 EtherNet/IP white paper** (Paul Brooks, Rockwell) — conceptual
  only (services, objects, producer/consumer model). Zero hits for port 44818, "encapsulation",
  "SendRRData". Extracted to `ref-extract\enet-wp001.txt`. It does NOT supply CIP wire facts.

## 3. Wire facts verified from RM516 (page refs into rm516.txt line numbers noted where useful)

- FD frame: `DLE STX (10 02) … DLE ETX (10 03) … check field` (ch. 5 fig 5-3).
- DLE double-stuffing: data 0x10 transmits as `DLE DLE`; only one DLE counts toward the check;
  the check byte itself is never stuffed (ch. 5-4/5-5, "double-stuffing").
- CRC-16: reflected bitwise procedure; register cleared at frame start (init 0); byte XORed into
  low 8 bits; 8 right shifts inserting 0s; XOR constant `1010 0000 0000 0001b = 0xA001` on each
  shifted-out 1; transmitted low byte first (ch. 5-6). Cross-confirmed by STATE-010's immediate
  scan finding 0xA001 twice inside AB_DF1.DRV.
- CRC coverage: link-layer data bytes **plus the ETX byte**, DLEs excluded (ch. 5-6).
- BCC: 2's complement of the mod-256 sum of the bytes **between** DLE STX and DLE ETX (ch. 5-4).
  Worked example in the manual: data `08 09 06 00 02 04 03` → wire `10 02 … 10 03 E0` — now a
  byte-for-byte smoke test.
- Packet: `DST SRC CMD FNC STS TNS(lo,hi)` then command fields; replies interchange DST/SRC and
  set CMD bit 7 (`| 0x40`); STS=0 in commands and on successful replies; EXT STS only when
  STS=0xF0; TNS low byte first, unique 16-bit counter (ch. 6-2..6-8).
- Commands (ch. 7 tables): protected typed logical read **0F/A2** and write **0F/AA** (SLC 500
  family — MicroLogix's instruction family; address fields FileNo/FileType/EleNo/S-EleNo + byte
  size; file types 84h status … 89h integer …), echo 06/00, change mode 0F/3A, enter/exit
  download mode 07/04, 07/05, enable/disable PLC scanning 07/03/07/00.
- SLC 500 family interprets ADDR as a word address by default (S:2/8 = 0) — matches
  ReadWords(file, element, count) semantics (7-38/7-39).

## 4. Code changes

- `Df1WireProfile`: constants now RM516-sourced with page provenance; `Verified = true`;
  `PendingHardwareConfirmation` lists the three residual risks (address/size field byte order,
  ACK-then-reply sequencing, MicroLogix deviations from SLC 500). CRC constant stored as the
  reflected 0xA001 because the engine is the manual's right-shift form (normal form 0x8005).
- `Df1Session.cs` rewritten onto the verified wire: FD codec with DLE stuffing and consumed-length
  reporting; CRC/BCC check per config; packet record with EXT STS handling; session TNS counter;
  Exchange = write frame → expect DLE ACK → reply frame (extra reads until parsed) → retry on
  DLE NAK/timeout/bad frame up to MaxDf1Retries; ReadWords/WriteWords via 0F/A2, 0F/AA.
- `Df1SimulatedPlc`: speaks the verified wire (ACK + reply frame; NAK on malformed/unsupported).
- `CipComm.cs` (new): EtherNet/IP **encapsulation layer + TCP transport** — 24-byte header
  (command/length/session/status/sender-context/options), command codes Nop 0x0000, ListServices
  0x0004, ListIdentity 0x0063, SendRRData 0x0064, SendUnitData 0x0065 (public EtherNet/IP spec
  knowledge; session-management codes intentionally absent until the ODVA spec confirms them);
  `TcpTransport : ICommTransport` over TcpClient; `CipDriverConfig` (host, port 44818, timeout).
- Smoke +8 (162 total): RM516 BCC worked example byte-for-byte; profile CRC == ARC vector;
  DLE double-stuffing present and round-tripping; CRC tamper rejection; BCC/CRC cross-rejection;
  gate behaviour (verified connects clean, synthetic-unverified refuses, override labels);
  CIP header round-trip; short-buffer rejection; real loopback-TCP transport round-trip.
- MainForm ResetFault message updated (program-control codes exist in profile, untested on HW).

## 5. EtherNet/IP decision (permission applied conservatively)

The user's permission allows building from other knowledge, but the CIP *message* layer
(SendRRData item layout, path encoding, service codes) cannot be recalled reliably enough to
count as accurately represented — fabricating it would recreate exactly what the gate doctrine
exists to prevent. What is built: the encapsulation + TCP transport (stable public facts), fully
tested over real loopback TCP. What awaits the ODVA CIP specification or a hardware capture: the
message layer on top. DH-485 / DeviceNet / ControlNet remain deferred: link-layer token protocols
with no spec in the corpus and no presence on the MicroLogix serial path.

## 6. Verification status

Build 0W/0E; smoke 162/162; ROUNDTRIP OK; --export VERIFY OK; --exportguard OK; app launches.
Packaged zip rebuilt with updated README + TEST_GUIDE.

## 7. Next steps

1. First hardware session: capture/verify the three pending facts, then flip nothing — they are
   risks, not gates (profile already Verified; the dialog override remains for real ports).
2. CIP message layer when the ODVA spec document or a capture exists.
3. User-side RSLogix verification of exported .RSS files (loop-back from STATE-007).