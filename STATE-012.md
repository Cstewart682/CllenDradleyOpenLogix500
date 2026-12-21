# STATE-012 — protocol research sweep; EtherNet/IP CIP message layer built

Supersedes STATE-011. User request (2026-12-21): "deep research and scour the web for resources
on all of the outstanding communications protocols so we can build them."

## 1. Resources obtained (all under `D:\Strata\Workspace\ref\protocols\`, nothing on C:)

| File | What it is | Use |
|---|---|---|
| `cip-vol1-v3.3.txt` | ODVA CIP Networks Library Vol 1 (CIP common), OCR text | service/path reference |
| `cip-vol2-eip-v1.18.txt`, `cip-vol2-eip-v1.0.pdf` (+ extracted `ref-extract\cip-vol2-v1.0.txt`) | ODVA Vol 2 EtherNet/IP Adaptation of CIP | **authoritative** encapsulation/CPF/RegisterSession tables |
| `cip-vol3-devicenet.txt` | ODVA Vol 3 DeviceNet adaptation, OCR text | DeviceNet feasibility |
| `eip-dev-guide.pdf/.txt` | ODVA PUB00213 EtherNet/IP Developers Guide | practical cross-check |
| `libplctag.zip` (release branch) | open-source C client, MPL-2.0 | **cross-verification oracle** for CIP/PCCC bytes |
| `pylogix.zip` (master) | open-source Python client | path-segment cross-check (Logix tags) |
| `odva-controlnet-overview.pdf` | ODVA PUB00200 ControlNet technology overview | ControlNet feasibility only |

Source URLs: archive.org item `ovda_cip_docs` (metadata API listing), github.com/libplctag
(default branch `release`), github.com/dmroeder/pylogix, odva.org publications uploads.
Blocked (403 bot protection): literature.rockwellautomation.com DH-485 manuals (1770-UM018,
1785-UM055), manuals.plus and Schneider mirrors. Full ODVA ControlNet specification is
subscription-only (odva.org specifications page); archive.org has no item for it.

## 2. Key verified facts (with provenance)

- **Encapsulation commands (Vol 2 Table 2-4.2):** NOP 0x0000, ListServices 0x0004, ListIdentity
  0x0063, ListInterfaces 0x0064, RegisterSession 0x0065, UnRegisterSession 0x0066,
  **SendRRData 0x006F**, SendUnitData 0x0070. The previous draft's recalled SendRRData=0x0064 /
  SendUnitData=0x0065 were wrong; libplctag's test suite independently uses 0x006F. Fixed.
- **CPF (Vol 2 section 2-7):** item count, address item, data item; item = type u16 + length u16;
  null address 0x0000 len 0 for UCMM; unconnected data item 0x00B2; connected 0x00A1/0x00B1;
  Sockaddr 0x8000/0x8001. SendRRData payload = interface handle u32 (0 for CIP) + timeout u16
  (0 = CIP owns timeout) + CPF (Vol 2 Table 2-5.13).
- **RegisterSession (Vol 2 Table 2-5.7/2-5.8):** request data = protocol version u16 (=1) +
  options u16 (=0); reply same shape; session handle from header; failure status 0x0069.
- **PCCC over CIP (libplctag pccc.c + its ab_server, byte-for-byte agreement):** CIP service
  **0x4B Execute PCCC**, request path 2 words `20 67 24 01`, requester ID 7 bytes (size, vendor
  u16 LE, serial u32 LE; libplctag uses 0xF33D / 0x21504345), then PCCC header (cmd 0x0F, sts 0,
  TNS u16 LE, fnc), then SLC command: transfer size **in bytes** (u8), then file, file type,
  element, sub-element — each address field one byte, or 0xFF + u16 LE above 254. Function codes
  0xA2 read / 0xAA write (masked write 0xAB) — identical to the DF1 typed-logical codes of RM516.
  Reply: CIP prefix (0xCB, reserved, general status, status size), echoed requester, PCCC header
  (cmd|0x80, sts, TNS LE), optional extended status byte when sts=0xF0, then data.
- **DH-485:** RM516 (already in workspace) defines the DF1 message layer over DH-485 plus link
  behaviour (token rotation, 32 nodes, addresses 0-31, DH485 EXT STS codes ch. 8-5); interface
  modules (1770-KF3 class) offload token passing to hardware, so a host driver speaks DF1. The
  native RS-485 frame-level spec is not obtainable from this machine (blocked mirrors).
- **DeviceNet / ControlNet:** Vol 3 text in hand for DeviceNet adaptation; ControlNet full spec
  subscription-only. Both are link-layer-heavy and absent from the MicroLogix RS-232 path;
  deferred with reasons recorded (STATE-011 §5, unchanged).

## 3. Code changes

- `CipComm.cs`: command constants corrected to the spec table; CPF builder/parser
  (`CipCpf.BuildUnconnected` / `TryParseUnconnected`); `CipPccc` request builders and reply
  parser with provenance comments; encapsulation read/write helpers made public.
- `CipSession.cs` (new): `CipSession` (RegisterSession on Connect; ReadWords/WriteWords via
  unconnected SendRRData + Execute PCCC; TNS matching; CommException on bad status/TNS/short
  data), `CipProtocol` (Verified=true with pending-hardware list), `CipSimulatedPlc` (word store
  + encapsulation/PCCC server side mirroring libplctag's ab_server), `CipLoopbackTransport`.
- Smoke +9 (171 total): command-code pinning, CPF round-trip, exact Execute PCCC read-request
  byte layout, wide-address encoding, session register/read/write/read over loopback, unknown
  file raises CommException, provenance gate data.

## 4. Verification

Build 0W/0E; smoke **171/171**; ROUNDTRIP OK; --export VERIFY OK; --exportguard OK; app and
packaged exe launch clean; zip rebuilt with updated README/TEST_GUIDE.

## 5. Next steps

1. First hardware sessions: DF1 capture (STATE-011 §7) and, if an EtherNet/IP adapter exists,
   a CIP capture to confirm the three `CipProtocol.PendingHardwareConfirmation` items.
2. DeviceNet/ControlNet only if a specification becomes obtainable or hardware demands them.