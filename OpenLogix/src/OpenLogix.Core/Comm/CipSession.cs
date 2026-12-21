using System;
using System.Collections.Generic;

namespace OpenLogix.Core.Comm;

/// <summary>
/// EtherNet/IP session for the SLC-family data tables (SLC 500, MicroLogix, PLC-5 over a DH+
/// bridge): RegisterSession, then unconnected SendRRData carrying CIP "Execute PCCC" with the
/// same PCCC function codes the DF1 serial link uses (typed logical read 0xA2 / write 0xAA).
/// PROVENANCE: ODVA Vol 2 (encapsulation, CPF, RegisterSession) plus the libplctag release
/// source and its simulator, which agree byte for byte on the Execute PCCC wrapper and the SLC
/// command layout. Never run against hardware yet; the first capture session confirms it.
/// </summary>
public sealed class CipSession : IDisposable
{
    private readonly CipDriverConfig _config;
    private readonly ICommTransport _transport;
    private readonly byte[] _senderContext = { 0x4F, 0x4C, 0x58, 0x00, 0x00, 0x00, 0x00, 0x00 };
    private uint _sessionHandle;
    private ushort _tns;

    public CipSession(CipDriverConfig config, ICommTransport transport)
    {
        _config = config;
        _transport = transport;
    }

    public bool IsConnected => _transport.IsOpen && _sessionHandle != 0;
    public string Description => _config.Describe();

    /// <summary>Opens the link and registers an encapsulation session. The spec-verified profile
    /// connects without an override; the parameter exists so an unverified variant can be gated
    /// the same way the DF1 session gates itself.</summary>
    public void Connect(bool allowUnverified = false)
    {
        if (!CipProtocol.Verified && !allowUnverified)
            throw new NotSupportedException(
                "EtherNet/IP wire profile is not verified for this build; refusing a real link.");
        _transport.Open();
        RegisterSession();
    }

    private void RegisterSession()
    {
        // Request data: protocol version 1 (UINT) + session options 0 (UINT). Vol 2 Table 2-5.7.
        byte[] request = CipEncapsulation.Build(CipEncapsulation.RegisterSession, 0, 0,
            new byte[] { 1, 0, 0, 0 });
        _transport.Write(request);
        byte[] reply = ReadEncapsulated(out ushort command, out _, out uint session, out uint status);
        if (command != CipEncapsulation.RegisterSession)
            throw new CommException($"expected RegisterSession reply, got command 0x{command:X4}.");
        if (status != 0)
            throw new CommException($"target refused the session with encapsulation status 0x{status:X8}.");
        _sessionHandle = session;
    }

    /// <summary>Reads <paramref name="count"/> integer words from data file <paramref name="file"/>
    /// starting at <paramref name="element"/> (word address), as SLC/MicroLogix see it.</summary>
    public short[] ReadWords(byte file, ushort element, ushort count)
    {
        byte[] request = CipPccc.BuildReadRequest((ushort)(++_tns), file, element, (ushort)(count * 2));
        byte[] reply = Exchange(request);
        if (!CipPccc.TryParseReply(reply, out byte pcccStatus, out ushort tns, out byte extendedStatus, out byte[] data))
            throw new CommException("malformed Execute PCCC reply.");
        if (pcccStatus == CipPccc.PcccStatusExtended)
            throw new CommException($"PLC reported extended PCCC status 0x{extendedStatus:X2}.");
        if (tns != _tns)
            throw new CommException($"reply TNS {tns} does not match request TNS {_tns}.");
        if (data.Length < count * 2)
            throw new CommException($"short read: {data.Length} of {count * 2} bytes.");
        var values = new short[count];
        for (int i = 0; i < count; i++)
            values[i] = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
        return values;
    }

    /// <summary>Writes <paramref name="values"/> to data file <paramref name="file"/> at
    /// <paramref name="element"/> (word address).</summary>
    public void WriteWords(byte file, ushort element, short[] values)
    {
        var data = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            data[i * 2] = (byte)(values[i] & 0xFF);
            data[i * 2 + 1] = (byte)((values[i] >> 8) & 0xFF);
        }
        byte[] request = CipPccc.BuildWriteRequest((ushort)(++_tns), file, element, data);
        byte[] reply = Exchange(request);
        if (!CipPccc.TryParseReply(reply, out byte pcccStatus, out ushort tns, out byte extendedStatus, out _))
            throw new CommException("malformed Execute PCCC reply.");
        if (pcccStatus == CipPccc.PcccStatusExtended)
            throw new CommException($"PLC reported extended PCCC status 0x{extendedStatus:X2}.");
        if (tns != _tns)
            throw new CommException($"reply TNS {tns} does not match request TNS {_tns}.");
    }

    private byte[] Exchange(byte[] cipMessage)
    {
        byte[] payload = CipCpf.BuildUnconnected(cipMessage);
        _transport.Write(CipEncapsulation.Build(CipEncapsulation.SendRRData, _sessionHandle, 0, payload));
        byte[] reply = ReadEncapsulated(out ushort command, out _, out _, out uint status);
        if (command != CipEncapsulation.SendRRData)
            throw new CommException($"expected SendRRData reply, got command 0x{command:X4}.");
        if (status != 0)
            throw new CommException($"encapsulation status 0x{status:X8} in reply.");
        if (!CipCpf.TryParseUnconnected(reply, reply.Length, out byte[] cipReply))
            throw new CommException("reply does not carry an unconnected CIP message.");
        return cipReply;
    }

    /// <summary>Reads one full encapsulation frame: 24-byte header, then its payload.
    /// Returns the payload; the header fields come back through the out parameters.</summary>
    private byte[] ReadEncapsulated(out ushort command, out ushort length, out uint session, out uint status)
    {
        var header = new byte[CipEncapsulation.HeaderSize];
        int filled = 0;
        while (filled < header.Length)
        {
            int n = _transport.Read(header, filled, header.Length - filled, _config.TimeoutMs);
            if (n <= 0) throw new CommException("timed out waiting for the encapsulation header.");
            filled += n;
        }
        if (!CipEncapsulation.TryParseHeader(header, header.Length, out command, out length, out session, out status))
            throw new CommException("malformed encapsulation header.");
        var payload = new byte[length];
        filled = 0;
        while (filled < length)
        {
            int n = _transport.Read(payload, filled, length - filled, _config.TimeoutMs);
            if (n <= 0) throw new CommException("timed out waiting for the encapsulation payload.");
            filled += n;
        }
        return payload;
    }

    public void Dispose() => _transport.Dispose();
}

/// <summary>Provenance gate for the EtherNet/IP layer. Verified against the ODVA Vol 2 text in
/// the workspace corpus; the CIP/PCCC wrapper is cross-verified against two independent
/// open-source implementations. Still never run against hardware — the first capture session is
/// the confirmation step, listed in <see cref="PendingHardwareConfirmation"/>.</summary>
public static class CipProtocol
{
    public static bool Verified { get; } = true;

    public static IReadOnlyList<string> PendingHardwareConfirmation { get; } = new[]
    {
        "RegisterSession reply session handle and status behaviour on a real adapter.",
        "Exact CIP general status codes the MicroLogix adapter returns for file/size errors.",
        "Whether the MicroLogix adapter accepts unconnected SendRRData directly (vs requiring a connection).",
    };
}

/// <summary>In-process EtherNet/IP target: a word store plus the encapsulation/PCCC server side,
/// mirroring what libplctag's ab_server implements for the SLC family.</summary>
public sealed class CipSimulatedPlc
{
    private readonly Dictionary<(byte file, ushort element), short[]> _files = new();
    private readonly List<byte[]> _outgoing = new();
    private uint _sessionHandle;

    public void Seed(byte file, ushort element, short[] values) => _files[(file, element)] = (short[])values.Clone();

    /// <summary>Handles one encapsulation frame written by a session; queues the reply frame.</summary>
    public void OnFrame(byte[] frame)
    {
        if (!CipEncapsulation.TryParseHeader(frame, frame.Length, out ushort command, out ushort length, out _, out _))
            return;
        if (frame.Length < CipEncapsulation.HeaderSize + length) return;
        var payload = new byte[length];
        Buffer.BlockCopy(frame, CipEncapsulation.HeaderSize, payload, 0, length);

        if (command == CipEncapsulation.RegisterSession)
        {
            _sessionHandle = 0x12345678;
            _outgoing.Add(CipEncapsulation.Build(CipEncapsulation.RegisterSession, _sessionHandle, 0,
                new byte[] { 1, 0, 0, 0 }));
            return;
        }
        if (command != CipEncapsulation.SendRRData) return;

        if (!CipCpf.TryParseUnconnected(payload, payload.Length, out byte[] cip)) return;
        byte[] reply = HandleCip(cip);
        _outgoing.Add(CipEncapsulation.Build(CipEncapsulation.SendRRData, _sessionHandle, 0,
            CipCpf.BuildUnconnected(reply)));
    }

    private byte[] HandleCip(byte[] cip)
    {
        // CIP request: service 0x4B, path size, path, requester ID, PCCC header, SLC header, data.
        if (cip.Length < 13 + 5) return CipErrorReply(0x05);
        byte service = cip[0];
        if (service != CipPccc.ExecutePccc) return CipErrorReply(0x05);
        int i = 1 + 1 + 4;                       // service, path size, path
        int requesterSize = cip[i]; i++;
        if (requesterSize != 7 || i + 6 > cip.Length) return CipErrorReply(0x05);
        i += 6;                                  // vendor + serial echoed back verbatim
        var requester = new byte[7];
        Buffer.BlockCopy(cip, 1 + 1 + 4, requester, 0, 7);

        byte cmd = cip[i]; byte sts = cip[i + 1];
        ushort tns = (ushort)(cip[i + 2] | (cip[i + 3] << 8));
        byte fnc = cip[i + 4]; i += 5;
        if (cmd != CipPccc.PcccTypedCmd || sts != CipPccc.PcccStatusOk) return CipErrorReply(0x05);

        // SLC header: transfer size in bytes, then file, file type, element, sub-element.
        if (i >= cip.Length) return CipErrorReply(0x05);
        int transferSize = cip[i]; i++;
        if (!TryReadAddress(cip, ref i, out int file)) return CipErrorReply(0x05);
        if (!TryReadAddress(cip, ref i, out int fileType)) return CipErrorReply(0x05);
        if (!TryReadAddress(cip, ref i, out int element)) return CipErrorReply(0x05);
        if (!TryReadAddress(cip, ref i, out int subElement)) return CipErrorReply(0x05);
        if (fileType != CipPccc.FileTypeInteger || subElement != 0) return CipErrorReply(0x05);
        if (!_files.TryGetValue(((byte)file, (ushort)element), out short[]? store)) return CipErrorReply(0x05);

        byte pcccStatus = CipPccc.PcccStatusOk;
        byte[] data = Array.Empty<byte>();
        if (fnc == CipPccc.PcccTypedRead)
        {
            if (transferSize <= 0 || transferSize > store.Length * 2) return CipErrorReply(0x05);
            data = new byte[transferSize];
            Buffer.BlockCopy(ToBytes(store), 0, data, 0, transferSize);
        }
        else if (fnc == CipPccc.PcccTypedWrite)
        {
            if (transferSize <= 0 || i + transferSize > cip.Length || transferSize > store.Length * 2)
                return CipErrorReply(0x05);
            var written = new byte[transferSize];
            Buffer.BlockCopy(cip, i, written, 0, transferSize);
            for (int k = 0; k < written.Length; k++)
            {
                int word = k / 2, shift = 8 * (k % 2);
                ushort cur = (ushort)(store[word] & 0xFFFF);
                cur = (ushort)((cur & ~(0xFF << shift)) | ((written[k] & 0xFF) << shift));
                store[word] = (short)cur;
            }
        }
        else return CipErrorReply(0x05);

        // Reply: CIP prefix, echoed requester, PCCC header (cmd|0x80, status, TNS LE), data.
        var reply = new List<byte>();
        reply.Add(CipPccc.ExecutePcccReply); reply.Add(0); reply.Add(0); reply.Add(0);
        reply.AddRange(requester);
        reply.Add((byte)(CipPccc.PcccTypedCmd | 0x80)); reply.Add(pcccStatus);
        reply.Add((byte)tns); reply.Add((byte)(tns >> 8));
        reply.AddRange(data);
        return reply.ToArray();
    }

    private static byte[] CipErrorReply(byte generalStatus)
    {
        return new byte[] { CipPccc.ExecutePcccReply, 0, generalStatus, 0, 7, 0x3D, 0xF3,
            0x45, 0x43, 0x50, 0x21, 0x8F, CipPccc.PcccStatusExtended, 0, 0, 0x11 };
    }

    private static bool TryReadAddress(byte[] buf, ref int i, out int value)
    {
        value = 0;
        if (i >= buf.Length) return false;
        byte first = buf[i]; i++;
        if (first != 0xFF) { value = first; return true; }
        if (i + 2 > buf.Length) return false;
        value = buf[i] | (buf[i + 1] << 8); i += 2;
        return true;
    }

    private static byte[] ToBytes(short[] values)
    {
        var b = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            b[i * 2] = (byte)(values[i] & 0xFF);
            b[i * 2 + 1] = (byte)((values[i] >> 8) & 0xFF);
        }
        return b;
    }

    /// <summary>Takes the next queued reply frame; returns false when empty (timeout).</summary>
    public bool TryTakeFrame(out byte[] frame)
    {
        if (_outgoing.Count == 0) { frame = Array.Empty<byte>(); return false; }
        frame = _outgoing[0];
        _outgoing.RemoveAt(0);
        return true;
    }
}

/// <summary>In-process transport pairing a <see cref="CipSession"/> with a
/// <see cref="CipSimulatedPlc"/>; same contract as the real TCP transport.</summary>
public sealed class CipLoopbackTransport : ICommTransport
{
    private readonly CipSimulatedPlc _plc;
    private readonly Queue<byte[]> _frames = new();
    private bool _open;

    public CipLoopbackTransport(CipSimulatedPlc plc) { _plc = plc; }

    public string Description => "EtherNet/IP simulated (in-process)";
    public bool IsOpen => _open;

    public void Open() => _open = true;
    public void Close() => _open = false;

    public void Write(byte[] data)
    {
        var frame = new byte[data.Length];
        Buffer.BlockCopy(data, 0, frame, 0, data.Length);
        _plc.OnFrame(frame);
    }

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        while (true)
        {
            if (_frames.Count == 0 && _plc.TryTakeFrame(out byte[] next) && next.Length > 0)
                _frames.Enqueue(next);
            if (_frames.Count == 0) return 0;
            byte[] head = _frames.Peek();
            int n = Math.Min(count, head.Length);
            Buffer.BlockCopy(head, 0, buffer, offset, n);
            _frames.Dequeue();
            if (head.Length > n) _frames.Enqueue(head[n..]);
            return n;
        }
    }

    public void Dispose() => _open = false;
}