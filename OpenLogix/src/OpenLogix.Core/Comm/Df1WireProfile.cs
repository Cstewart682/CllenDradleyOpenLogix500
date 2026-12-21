using System;
using System.Collections.Generic;

namespace OpenLogix.Core.Comm;

/// <summary>
/// CRC-16, reflected bitwise form, exactly as publication 1770-RM516 (DF1 Protocol and
/// Command Set, Oct 1996) prescribes: register cleared at frame start, each byte XORed into
/// the low eight bits, then eight right shifts inserting 0s at the left, XORing with the
/// constant 1010 0000 0000 0001b (0xA001, the reflected form of polynomial
/// X^16+X^15+X^2+X^0 = 0x8005) whenever a 1 is shifted out; transmitted low byte first.
/// The same constant appears as a code immediate in RSLinx's AB_DF1.DRV (STATE-010 scan),
/// cross-confirming the manual.
/// </summary>
public sealed class Crc16
{
    private readonly ushort _poly;
    private readonly ushort _init;

    public Crc16(ushort poly, ushort init) { _poly = poly; _init = init; }

    public ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = _init;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ _poly) : (ushort)(crc >> 1);
        }
        return crc;
    }
}

/// <summary>
/// DF1 full-duplex wire constants and PCCC-style command codes.
///
/// PROVENANCE: verified against publication 1770-RM516 "DF1 Protocol and Command Set"
/// (Allen-Bradley, Oct 1996), extracted to ref-extract\rm516.txt from the user-supplied PDF:
///   - frame: DLE STX (10 02) ... DLE ETX (10 03) ... check bytes (ch. 5, fig 5-3);
///   - DLE double-stuffing: data value 10h is sent as DLE DLE, only one DLE counts toward the
///     check; the check byte itself is never stuffed (ch. 5-4/5-5);
///   - CRC-16 coverage: link-layer data bytes + the ETX byte, DLEs excluded (ch. 5-6);
///   - BCC: 2's complement of the mod-256 sum of the bytes between DLE STX and DLE ETX
///     (ch. 5-4 examples: data 08 09 06 00 02 04 03 -> BCC E0);
///   - packet: DST SRC CMD FNC STS TNS(lo,hi) then command fields (ch. 6-2..6-8); replies
///     interchange DST/SRC and set CMD bit 7 (ch. 6-4/6-5);
///   - commands used here: protected typed logical read 0F/A2 and write 0F/AA (ch. 7-17/7-18,
///     SLC 500 family — the MicroLogix instruction family), echo 06/00 (7-8), change mode
///     0F/3A (7-5), enter/exit download mode 07/04, 07/05 (7-9/7-10).
/// Remaining assumption, flagged for the first hardware session: the byte order of the
/// address/size fields inside the typed-logical packet (manual figures extract ambiguously);
/// field presence and codes are verified, intra-field ordering follows standard SLC layout.
/// </summary>
public sealed class Df1WireProfile
{
    // -- control symbols (RM516 ch. 1 glossary / ch. 4) ----------------------------------------
    public byte Stx { get; init; } = 0x02;   // RM516: DLE STX opens a frame
    public byte Etx { get; init; } = 0x03;   // RM516: DLE ETX closes the data field
    public byte Dle { get; init; } = 0x10;   // RM516: escape/control prefix
    public byte Ack { get; init; } = 0x06;   // RM516: DLE ACK
    public byte Nak { get; init; } = 0x15;   // RM516: DLE NAK
    public byte Enq { get; init; } = 0x05;   // RM516: DLE ENQ

    // -- CRC: RM516 ch. 5-6. The engine is the reflected (right-shift) form the manual describes,
    // so it takes the REFLECTED constant 1010 0000 0000 0001b = 0xA001 verbatim; the normal-form
    // polynomial X16+X15+X2+X0 is 0x8005. Init 0 ("transmitter clears a 16-bit register"). -----
    public ushort CrcPolynomial { get; init; } = 0xA001;
    public ushort CrcInitial { get; init; } = 0x0000;

    // -- command codes (RM516 ch. 7 tables; CMD/FNC pairs, reply = CMD | 0x40) -----------------
    public byte CmdTypedLogicalRead { get; init; } = 0x0F;  // FNC A2
    public byte FncTypedLogicalRead { get; init; } = 0xA2;
    public byte CmdTypedLogicalWrite { get; init; } = 0x0F; // FNC AA
    public byte FncTypedLogicalWrite { get; init; } = 0xAA;
    public byte CmdEcho { get; init; } = 0x06;              // FNC 00
    public byte FncEcho { get; init; } = 0x00;
    public byte CmdChangeMode { get; init; } = 0x0F;        // FNC 3A
    public byte FncChangeMode { get; init; } = 0x3A;
    public byte CmdEnterDownloadMode { get; init; } = 0x07; // FNC 04
    public byte FncEnterDownloadMode { get; init; } = 0x04;
    public byte CmdExitDownloadMode { get; init; } = 0x07;  // FNC 05
    public byte FncExitDownloadMode { get; init; } = 0x05;

    /// <summary>Reply CMD bit: RM516 ch. 6-5 (reply message = command code + 0x40).</summary>
    public byte ReplyFlag { get; init; } = 0x40;

    /// <summary>True: constants verified against 1770-RM516 in the workspace corpus. Real-port
    /// sessions still ask for the dialog's explicit confirmation because field-order
    /// assumptions remain until a hardware capture (STATE-011).</summary>
    public bool Verified { get; init; } = true;

    /// <summary>Test profile: same verified constants, kept for smoke-suite clarity.</summary>
    public static Df1WireProfile TestProfile() => new();

    public Crc16 Crc() => new(CrcPolynomial, CrcInitial);

    /// <summary>Facts still awaiting a hardware capture (not spec gaps, ordering/behavior risks).</summary>
    public static IReadOnlyList<string> PendingHardwareConfirmation { get; } = new[]
    {
        "Byte order of address/size fields inside the typed-logical packet (codes/fields verified; order per standard SLC layout)",
        "DLE ACK-then-reply sequencing on the real link (manual flowcharts show ACK and reply as separate symbols)",
        "MicroLogix 1400 deviations from the SLC 500 command set (manual tables cover SLC 500 family)",
    };
}