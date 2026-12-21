using System;
using System.Collections.Generic;
using System.Net.Sockets;

namespace OpenLogix.Core.Comm;

/// <summary>EtherNet/IP connection parameters. Port 44818 is the IANA-registered EtherNet/IP
/// port (public knowledge; the corpus white paper ENET-WP001 is conceptual only).</summary>
public sealed class CipDriverConfig
{
    public string HostName { get; set; } = "192.168.1.10";
    public int Port { get; set; } = 44818;
    public int TimeoutMs { get; set; } = 2000;

    public string Describe() => $"{HostName}:{Port}";
}

/// <summary>
/// EtherNet/IP encapsulation layer: the 24-byte TCP header and command codes that wrap CIP
/// messages on port 44818. PROVENANCE: public EtherNet/IP specification knowledge (stable,
/// widely published); the workspace corpus (ENET-WP001 white paper) is conceptual only. The
/// CIP *message* layer above this (SendRRData item layout, path encoding, service codes) is
/// deliberately NOT implemented here: recalling those constants is not reliable enough to
/// call them accurate, so they await the ODVA CIP specification or a hardware capture
/// (STATE-011). What lives here is fully testable end-to-end over real TCP loopback.
/// </summary>
public static class CipEncapsulation
{
    public const int HeaderSize = 24;

    // Command codes: ODVA "EtherNet/IP Adaptation of CIP" Vol 2, Table 2-4.2 (workspace copy:
    // ref\protocols\cip-vol2-eip-v1.0.pdf, text at ref-extract\cip-vol2-v1.0.txt lines 514-556).
    // An earlier draft recalled SendRRData as 0x0064 from memory; the spec says 0x006F and the
    // libplctag test suite independently uses 0x006F — the memory was wrong, the spec wins.
    public const ushort Nop = 0x0000;
    public const ushort ListServices = 0x0004;
    public const ushort ListIdentity = 0x0063;
    public const ushort ListInterfaces = 0x0064;
    public const ushort RegisterSession = 0x0065;
    public const ushort UnRegisterSession = 0x0066;
    public const ushort SendRRData = 0x006F;
    public const ushort SendUnitData = 0x0070;

    // Common Packet Format item IDs: Vol 2 Table 2-7.3 (text lines 1112-1148).
    public const ushort NullAddressItem = 0x0000;    // UCMM: no encapsulation routing
    public const ushort ConnectedAddressItem = 0x00A1;
    public const ushort ConnectedDataItem = 0x00B1;
    public const ushort UnconnectedDataItem = 0x00B2;

    /// <summary>Builds a 24-byte encapsulation header + payload.</summary>
    public static byte[] Build(ushort command, uint session, uint status, byte[] payload)
    {
        var buf = new byte[HeaderSize + payload.Length];
        WriteU16(buf, 0, command);
        WriteU16(buf, 2, (ushort)payload.Length);
        WriteU32(buf, 4, session);
        WriteU32(buf, 8, status);
        // sender context (8 bytes) and options (4 bytes) stay zero.
        Buffer.BlockCopy(payload, 0, buf, HeaderSize, payload.Length);
        return buf;
    }

    public static bool TryParseHeader(byte[] buf, int len, out ushort command, out ushort length,
        out uint session, out uint status)
    {
        command = 0; length = 0; session = 0; status = 0;
        if (len < HeaderSize) return false;
        command = ReadU16(buf, 0);
        length = ReadU16(buf, 2);
        session = ReadU32(buf, 4);
        status = ReadU32(buf, 8);
        return true;
    }

    public static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
    public static void WriteU32(byte[] b, int o, uint v)
    {
        b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
    }
    public static ushort ReadU16(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
    public static uint ReadU32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
}

/// <summary>EtherNet/IP transport: a TCP connection to the adapter's port 44818 socket.</summary>
public sealed class TcpTransport : ICommTransport
{
    private readonly TcpClient _client;
    private NetworkStream _stream;
    private readonly CipDriverConfig _config;

    public TcpTransport(CipDriverConfig config)
    {
        _config = config;
        _client = new TcpClient();
        _stream = null!;
    }

    public string Description => "EtherNet/IP " + _config.Describe();
    public bool IsOpen => _client.Connected;

    public void Open()
    {
        _client.Connect(_config.HostName, _config.Port);
        _stream = _client.GetStream();
        _stream.ReadTimeout = _config.TimeoutMs;
        _stream.WriteTimeout = _config.TimeoutMs;
    }

    public void Close()
    {
        try { _stream?.Dispose(); } catch { /* best effort */ }
        _client.Close();
    }

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        _stream.ReadTimeout = timeoutMs;
        try { return _stream.Read(buffer, offset, count); }
        catch { return 0; }
    }

    public void Write(byte[] data) => _stream.Write(data, 0, data.Length);

    public void Dispose() { Close(); _client.Dispose(); }
}

/// <summary>Common Packet Format (Vol 2 section 2-7): item count, address item, data item.
/// For unconnected (UCMM) CIP messages the address item is the null address item (type 0x0000,
/// length 0) and the data item carries the CIP message with type 0x00B2.</summary>
public static class CipCpf
{
    /// <summary>Builds the SendRRData command-specific payload: interface handle 0, timeout 0,
    /// then the common packet format wrapping one unconnected CIP message.</summary>
    public static byte[] BuildUnconnected(byte[] cipMessage)
    {
        // interface handle (4) + timeout (2) + item count (2) + null address item (4)
        // + unconnected data item header (4) + message.
        var buf = new byte[6 + 2 + 4 + 4 + cipMessage.Length];
        // interface handle (UDINT, 0 for CIP) + timeout (UINT, 0 = CIP owns the timeout)
        CipEncapsulation.WriteU32(buf, 0, 0);
        CipEncapsulation.WriteU16(buf, 4, 0);
        int i = 6;
        CipEncapsulation.WriteU16(buf, i, 2); i += 2;                             // item count
        CipEncapsulation.WriteU16(buf, i, CipEncapsulation.NullAddressItem); i += 2;
        CipEncapsulation.WriteU16(buf, i, 0); i += 2;                             // null address item
        CipEncapsulation.WriteU16(buf, i, CipEncapsulation.UnconnectedDataItem); i += 2;
        CipEncapsulation.WriteU16(buf, i, (ushort)cipMessage.Length); i += 2;
        Buffer.BlockCopy(cipMessage, 0, buf, i, cipMessage.Length);
        return buf;
    }

    /// <summary>Parses the SendRRData payload back to the encapsulated CIP message.
    /// Returns false on malformed input or a non-unconnected data item.</summary>
    public static bool TryParseUnconnected(byte[] payload, int len, out byte[] cipMessage)
    {
        cipMessage = Array.Empty<byte>();
        if (len < 10) return false;
        int i = 6;                                   // past interface handle + timeout
        if (i + 2 > len) return false;
        ushort itemCount = CipEncapsulation.ReadU16(payload, i); i += 2;
        if (itemCount < 2) return false;
        if (i + 4 > len) return false;
        ushort addressType = CipEncapsulation.ReadU16(payload, i);
        ushort addressLen = CipEncapsulation.ReadU16(payload, i + 2);
        i += 4 + addressLen;
        if (addressType != CipEncapsulation.NullAddressItem) return false;
        if (i + 4 > len) return false;
        ushort dataType = CipEncapsulation.ReadU16(payload, i);
        ushort dataLen = CipEncapsulation.ReadU16(payload, i + 2);
        if (dataType != CipEncapsulation.UnconnectedDataItem) return false;
        if (i + 4 + dataLen > len) return false;
        cipMessage = new byte[dataLen];
        Buffer.BlockCopy(payload, i + 4, cipMessage, 0, dataLen);
        return true;
    }
}

/// <summary>
/// PCCC embedded in CIP — the command set the SLC 500 / MicroLogix / PLC-5 family understands
/// over EtherNet/IP (and over a DH+ bridge). PROVENANCE: ODVA Vol 2 for the encapsulation and
/// CPF layers; the CIP "Execute PCCC" wrapper (service 0x4B, request path 20 67 24 01, 7-byte
/// requester ID) and the SLC command layout (transfer size in bytes, then file, file type,
/// element, sub-element; address fields are one byte, or 0xFF followed by a 16-bit little-endian
/// value when over 254) are cross-verified between the libplctag release source
/// (src/libplctag/protocols/ab/pccc.c structs and pccc_write_prefix) and libplctag's own
/// simulator (src/tools/ab_server/pccc.c), which agree byte for byte. Function codes 0xA2/0xAA
/// match the DF1 typed-logical read/write of RM516 — the same PCCC commands, new transport.
/// </summary>
public static class CipPccc
{
    public const byte ExecutePccc = 0x4B;
    public const byte ExecutePcccReply = 0xCB;      // service | 0x80
    public const byte PcccTypedCmd = 0x0F;
    public const byte PcccStatusOk = 0x00;
    public const byte PcccStatusExtended = 0xF0;
    public const byte PcccTypedRead = 0xA2;
    public const byte PcccTypedWrite = 0xAA;
    public const byte FileTypeInteger = 0x89;       // RM516 typed-logical file type for integer files

    // Requester identity echoed by the target; values from libplctag (vendor 0xF33D, serial "!PCE").
    public const ushort RequesterVendorId = 0xF33D;
    public const uint RequesterSerial = 0x21504345;

    /// <summary>CIP request path for the Execute PCCC service: 2 words, class 0x67 instance 1.</summary>
    private static readonly byte[] PcccPath = { 0x20, 0x67, 0x24, 0x01 };

    public static byte[] BuildReadRequest(ushort tns, byte file, ushort element, ushort byteCount)
    {
        var b = new List<byte>();
        AppendPrefix(b);
        b.Add(PcccTypedCmd); b.Add(PcccStatusOk);
        b.Add((byte)tns); b.Add((byte)(tns >> 8));
        b.Add(PcccTypedRead);
        b.Add((byte)byteCount);
        AppendAddress(b, file); AppendAddress(b, FileTypeInteger);
        AppendAddress(b, element); AppendAddress(b, 0);
        return b.ToArray();
    }

    public static byte[] BuildWriteRequest(ushort tns, byte file, ushort element, byte[] data)
    {
        var b = new List<byte>();
        AppendPrefix(b);
        b.Add(PcccTypedCmd); b.Add(PcccStatusOk);
        b.Add((byte)tns); b.Add((byte)(tns >> 8));
        b.Add(PcccTypedWrite);
        b.Add((byte)data.Length);
        AppendAddress(b, file); AppendAddress(b, FileTypeInteger);
        AppendAddress(b, element); AppendAddress(b, 0);
        b.AddRange(data);
        return b.ToArray();
    }

    private static void AppendPrefix(List<byte> b)
    {
        b.Add(ExecutePccc);
        b.Add(2);                                    // request path size, in 16-bit words
        b.AddRange(PcccPath);
        b.Add(7);                                    // requester ID size, counting its own byte
        b.AddRange(BitConverter.GetBytes(RequesterVendorId));   // little-endian on every runtime
        b.AddRange(BitConverter.GetBytes(RequesterSerial));
    }

    /// <summary>PCCC address field: one byte, or 0xFF + 16-bit little-endian above 254.</summary>
    private static void AppendAddress(List<byte> b, int value)
    {
        if (value <= 254) { b.Add((byte)value); return; }
        b.Add(0xFF); b.Add((byte)value); b.Add((byte)(value >> 8));
    }

    /// <summary>Validates the CIP reply prefix and the echoed requester ID, then returns the
    /// PCCC reply header fields and payload. extendedStatus is the byte after TNS when the PCCC
    /// status is 0xF0.</summary>
    public static bool TryParseReply(byte[] cipReply, out byte pcccStatus, out ushort tns,
        out byte extendedStatus, out byte[] data)
    {
        pcccStatus = 0; tns = 0; extendedStatus = 0; data = Array.Empty<byte>();
        // CIP reply prefix: service|0x80, reserved, general status, status size (words),
        // then the echoed requester ID (7 bytes: size, vendor, serial).
        if (cipReply.Length < 4 + 7 + 4) return false;
        if (cipReply[0] != ExecutePcccReply) return false;
        if (cipReply[2] != 0) return false;                       // general status must be success
        if (cipReply[3] != 0) return false;                       // extra status words not handled
        if (cipReply[4] != 7) return false;
        int i = 4 + 7;
        if (i + 4 > cipReply.Length) return false;
        pcccStatus = cipReply[i];
        tns = (ushort)(cipReply[i + 2] | (cipReply[i + 3] << 8));
        i += 4;
        if (pcccStatus == PcccStatusExtended)
        {
            if (i >= cipReply.Length) return false;
            extendedStatus = cipReply[i]; i++;
        }
        data = new byte[cipReply.Length - i];
        Buffer.BlockCopy(cipReply, i, data, 0, data.Length);
        return true;
    }
}