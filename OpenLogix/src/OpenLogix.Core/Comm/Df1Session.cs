using System;
using System.Collections.Generic;
using System.IO.Ports;

namespace OpenLogix.Core.Comm;

/// <summary>A byte-oriented communication link: a real serial port or an in-process
/// simulation. Implemented by <see cref="SerialTransport"/> and <see cref="SimulatedTransport"/>.</summary>
public interface ICommTransport : IDisposable
{
    string Description { get; }
    bool IsOpen { get; }
    void Open();
    void Close();
    /// <summary>Reads up to <paramref name="count"/> bytes, waiting at most
    /// <paramref name="timeoutMs"/>; returns the byte count read (0 on timeout).</summary>
    int Read(byte[] buffer, int offset, int count, int timeoutMs);
    void Write(byte[] data);
}

/// <summary>Real serial link over System.IO.Ports (RS-232/CFC port, or a USB programming
/// port that enumerates as a serial device).</summary>
public sealed class SerialTransport : ICommTransport
{
    private readonly SerialPort _port;
    private readonly DriverConfig _config;

    public SerialTransport(DriverConfig config)
    {
        _config = config;
        _port = new SerialPort(config.PortName)
        {
            BaudRate = config.BaudRate,
            Parity = ToParity(config.Parity),
            DataBits = 8,
            StopBits = ToStopBits(config.StopBits),
            ReadTimeout = config.ResponseTimeoutMs,
            WriteTimeout = config.ResponseTimeoutMs,
        };
    }

    private static StopBits ToStopBits(double s) => s switch
    {
        1.0 => StopBits.One,
        1.5 => StopBits.OnePointFive,
        2.0 => StopBits.Two,
        _ => throw new ArgumentOutOfRangeException(nameof(s)),
    };

    private static Parity ToParity(CommParity p) => p switch
    {
        CommParity.None => Parity.None,
        CommParity.Odd => Parity.Odd,
        CommParity.Even => Parity.Even,
        CommParity.Mark => Parity.Mark,
        CommParity.Space => Parity.Space,
        _ => throw new ArgumentOutOfRangeException(nameof(p)),
    };

    public string Description => _config.Describe();
    public bool IsOpen => _port.IsOpen;
    public void Open() => _port.Open();
    public void Close() { if (_port.IsOpen) _port.Close(); }
    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        _port.ReadTimeout = timeoutMs;
        try { return _port.Read(buffer, offset, count); }
        catch (TimeoutException) { return 0; }
    }
    public void Write(byte[] data) => _port.Write(data, 0, data.Length);
    public void Dispose() => _port.Dispose();
}

/// <summary>A DF1 application-layer message packet (RM516 ch. 6): DST SRC CMD FNC STS TNS then
/// command-specific fields. <see cref="Data"/> holds everything after the TNS bytes, minus any
/// EXT STS byte the caller may peel off via <see cref="PayloadWithoutExtSts"/>.</summary>
public readonly record struct Df1Packet(
    byte Dst, byte Src, byte Cmd, byte Fnc, byte Sts, ushort Tns, byte[] Data)
{
    /// <summary>True when STS indicates an extended status byte follows (RM516 ch. 6-5).</summary>
    public bool HasExtSts => Sts == 0xF0;
    public byte ExtSts => HasExtSts && Data.Length > 0 ? Data[0] : (byte)0;
    /// <summary>Command payload with the EXT STS byte removed (STS == 0xF0 case).</summary>
    public byte[] PayloadWithoutExtSts =>
        HasExtSts ? Data[1..] : Data;
}

/// <summary>A single DF1 frame as parsed off the wire: the application packet inside DLE STX /
/// DLE ETX.</summary>
public readonly record struct ParsedFrame(byte Dst, byte Src, byte Cmd, byte Fnc, byte Sts, ushort Tns, byte[] Data);

/// <summary>
/// DF1 full-duplex frame build/parse per publication 1770-RM516: DLE STX, DLE-double-stuffed
/// packet bytes, DLE ETX, then the check field (CRC-16 low byte first, or a single BCC byte).
/// CRC coverage is the packet bytes plus the ETX byte; BCC coverage is the packet bytes only
/// (ch. 5-4/5-6). The check field itself is never stuffed.
/// </summary>
public static class Df1FrameCodec
{
    /// <summary>Wraps an application packet into a wire frame for the configured check type.</summary>
    public static byte[] BuildFrame(Df1WireProfile p, DriverConfig cfg, byte[] packet)
    {
        var wire = new List<byte>(packet.Length + 8) { p.Dle, p.Stx };
        foreach (byte b in packet)
        {
            wire.Add(b);
            if (b == p.Dle) wire.Add(p.Dle);   // double-stuff (RM516 5-4/5-5)
        }
        wire.Add(p.Dle);
        wire.Add(p.Etx);

        byte checkLo;
        byte? checkHi = null;
        if (cfg.ErrorCheck == Df1ErrorCheck.Crc)
        {
            var cov = new byte[packet.Length + 1];
            Array.Copy(packet, 0, cov, 0, packet.Length);
            cov[^1] = p.Etx;                   // CRC covers data + ETX (RM516 5-6)
            ushort crc = p.Crc().Compute(cov);
            checkLo = (byte)(crc & 0xFF);      // low byte first (RM516 5-6 step 6)
            checkHi = (byte)(crc >> 8);
        }
        else
        {
            int sum = 0;
            foreach (byte b in packet) sum += b;          // BCC excludes ETX (RM516 5-4)
            checkLo = (byte)((0x100 - (sum & 0xFF)) & 0xFF);   // 2's complement
        }

        wire.Add(checkLo);
        if (checkHi is byte h) wire.Add(h);
        return wire.ToArray();
    }

    /// <summary>Builds a frame from DST/SRC/CMD/FNC/STS/TNS plus command fields.</summary>
    public static byte[] BuildFrame(Df1WireProfile p, DriverConfig cfg, byte dst, byte src,
        byte cmd, byte fnc, byte sts, ushort tns, byte[] commandFields)
    {
        var packet = new List<byte>(16 + commandFields.Length)
        {
            dst, src, cmd, fnc, sts, (byte)(tns & 0xFF), (byte)(tns >> 8),
        };
        packet.AddRange(commandFields);
        return BuildFrame(p, cfg, packet.ToArray());
    }

    /// <summary>Parses one frame starting at <paramref name="start"/>; on success returns true
    /// and reports the consumed length. Validates the check field and un-stuffs DLE pairs.</summary>
    public static bool TryParseFrame(Df1WireProfile p, DriverConfig cfg, byte[] buf, int len,
        int start, out ParsedFrame frame, out int consumed)
    {
        frame = default;
        consumed = 0;
        int i = start;
        if (i + 1 >= len || buf[i] != p.Dle || buf[i + 1] != p.Stx) return false;
        i += 2;

        var logical = new List<byte>(len - i);
        bool closed = false;
        while (i < len)
        {
            byte b = buf[i];
            if (b != p.Dle) { logical.Add(b); i++; continue; }
            if (i + 1 >= len) return false;
            byte next = buf[i + 1];
            if (next == p.Dle) { logical.Add(p.Dle); i += 2; continue; }
            if (next == p.Etx) { closed = true; i += 2; break; }
            return false;   // unexpected control symbol inside the frame
        }
        if (!closed) return false;

        int checkLen = cfg.ErrorCheck == Df1ErrorCheck.Crc ? 2 : 1;
        if (i + checkLen > len) return false;
        if (cfg.ErrorCheck == Df1ErrorCheck.Crc)
        {
            var cov = new byte[logical.Count + 1];
            Array.Copy(logical.ToArray(), 0, cov, 0, logical.Count);
            cov[^1] = p.Etx;
            ushort expect = p.Crc().Compute(cov);
            if (buf[i] != (byte)(expect & 0xFF) || buf[i + 1] != (byte)(expect >> 8)) return false;
            i += 2;
        }
        else
        {
            int sum = 0;
            foreach (byte b in logical) sum += b;
            if (buf[i] != (byte)((0x100 - (sum & 0xFF)) & 0xFF)) return false;
            i += 1;
        }

        consumed = i - start;
        if (logical.Count < 7) return false;
        frame = new ParsedFrame(logical[1], logical[0], logical[2], logical[3], logical[4],
            (ushort)(logical[5] | (logical[6] << 8)), logical[7..].ToArray());
        return true;
    }

    /// <summary>Locates the next DLE STX at or after <paramref name="start"/>.</summary>
    public static int FindFrameStart(byte[] buf, int len, int start, byte dle, byte stx)
    {
        for (int i = start; i + 1 < len; i++)
            if (buf[i] == dle && buf[i + 1] == stx) return i;
        return -1;
    }
}

/// <summary>
/// An in-process MicroLogix stand-in: word memory plus DF1 full-duplex frame handling per the
/// wire profile and the RM516 typed-logical commands. Lets the whole session stack be debugged
/// without hardware; conformance to a real processor still awaits the first capture session.
/// </summary>
public sealed class Df1SimulatedPlc
{
    private readonly Df1WireProfile _profile;
    private readonly Dictionary<(int File, int Element), short> _words = new();

    public Df1SimulatedPlc(Df1WireProfile profile) { _profile = profile; }

    public void Seed(int file, int element, short[] values)
    {
        for (int i = 0; i < values.Length; i++) _words[(file, element + i)] = values[i];
    }

    /// <summary>One RM516 address field: a byte, or 0xFF + 16-bit little-endian above 254.</summary>
    private static bool TryReadAddressField(byte[] buf, ref int at, out int value)
    {
        value = 0;
        if (at >= buf.Length) return false;
        byte first = buf[at]; at++;
        if (first != 0xFF) { value = first; return true; }
        if (at + 2 > buf.Length) return false;
        value = buf[at] | (buf[at + 1] << 8);
        at += 2;
        return true;
    }

    public short[] Read(int file, int element, int count)
    {
        var v = new short[count];
        for (int i = 0; i < count; i++)
            if (!_words.TryGetValue((file, element + i), out short w))
                throw new CommException($"simulated PLC has no word at file {file}:{element + i}");
            else v[i] = w;
        return v;
    }

    public void Write(int file, int element, short[] values)
    {
        for (int i = 0; i < values.Length; i++) _words[(file, element + i)] = values[i];
    }

    /// <summary>Processes one inbound frame; returns DLE ACK followed by the reply frame, or a
    /// bare DLE NAK when the frame is malformed or the command is unsupported.</summary>
    public byte[] OnFrame(byte[] frame, DriverConfig cfg)
    {
        if (!Df1FrameCodec.TryParseFrame(_profile, cfg, frame, frame.Length, 0, out var pf, out _))
            return new byte[] { _profile.Dle, _profile.Nak };
        if (pf.Cmd != _profile.CmdTypedLogicalRead && pf.Cmd != _profile.CmdTypedLogicalWrite)
            return new byte[] { _profile.Dle, _profile.Nak };

        // Typed-logical address fields: FileNo FileType EleNo S/EleNo SizeLo SizeHi (+data).
        // Address fields are one byte, or 0xFF + 16-bit LE above 254 (RM516 7-17/7-18).
        byte[] d = pf.Data;
        if (d.Length < 6) return new byte[] { _profile.Dle, _profile.Nak };
        int at = 0;
        if (!TryReadAddressField(d, ref at, out int fileNo)) return new byte[] { _profile.Dle, _profile.Nak };
        if (at >= d.Length) return new byte[] { _profile.Dle, _profile.Nak };
        at++;                                         // file type, unused by the simulator
        if (!TryReadAddressField(d, ref at, out int element)) return new byte[] { _profile.Dle, _profile.Nak };
        if (!TryReadAddressField(d, ref at, out int subElement)) return new byte[] { _profile.Dle, _profile.Nak };
        if (at + 2 > d.Length) return new byte[] { _profile.Dle, _profile.Nak };
        int size = d[at] | (d[at + 1] << 8);
        int dataAt = at + 2;
        if (subElement != 0) return new byte[] { _profile.Dle, _profile.Nak };   // word-only model

        byte[] replyFields;
        if (pf.Cmd == _profile.CmdTypedLogicalRead && pf.Fnc == _profile.FncTypedLogicalRead)
        {
            if (size % 2 != 0 || size == 0) return new byte[] { _profile.Dle, _profile.Nak };
            try
            {
                short[] values = Read(fileNo, element, size / 2);
                replyFields = new byte[values.Length * 2];
                for (int i = 0; i < values.Length; i++)
                {
                    replyFields[i * 2] = (byte)(values[i] & 0xFF);
                    replyFields[i * 2 + 1] = (byte)((values[i] >> 8) & 0xFF);
                }
            }
            catch (CommException) { return new byte[] { _profile.Dle, _profile.Nak }; }
        }
        else // protected typed logical write
        {
            if (d.Length < dataAt + size) return new byte[] { _profile.Dle, _profile.Nak };
            if (size % 2 != 0) return new byte[] { _profile.Dle, _profile.Nak };
            var values = new short[size / 2];
            for (int i = 0; i < values.Length; i++)
                values[i] = (short)(d[dataAt + i * 2] | (d[dataAt + i * 2 + 1] << 8));
            Write(fileNo, element, values);
            replyFields = Array.Empty<byte>();
        }

        var packet = new List<byte>(8 + replyFields.Length)
        {
            pf.Src, pf.Dst,                       // reply interchanges DST/SRC (RM516 6-4)
            (byte)(pf.Cmd | _profile.ReplyFlag),  // reply flag (RM516 6-5)
            pf.Fnc, 0,                            // STS = 0 on success
            (byte)(pf.Tns & 0xFF), (byte)(pf.Tns >> 8),
        };
        packet.AddRange(replyFields);
        var outFrame = Df1FrameCodec.BuildFrame(_profile, cfg, packet.ToArray());
        var result = new byte[outFrame.Length + 2];
        result[0] = _profile.Dle;
        result[1] = _profile.Ack;                 // link-layer ACK precedes the reply frame
        Array.Copy(outFrame, 0, result, 2, outFrame.Length);
        return result;
    }
}

/// <summary>Loopback transport: writes are handed to a <see cref="Df1SimulatedPlc"/> and the
/// response is queued for the next read. Used by the smoke suite and the app's simulator mode.</summary>
public sealed class SimulatedTransport : ICommTransport
{
    private readonly Df1SimulatedPlc _plc;
    private readonly DriverConfig _config;
    private readonly Queue<byte> _rx = new();
    private readonly object _gate = new();
    private bool _open;

    public SimulatedTransport(DriverConfig config, Df1SimulatedPlc? plc = null)
    {
        _config = config;
        _plc = plc ?? new Df1SimulatedPlc(Df1WireProfile.TestProfile());
    }

    public Df1SimulatedPlc Plc => _plc;
    public string Description => "simulated link (" + _config.Describe() + ")";
    public bool IsOpen => _open;
    public void Open() => _open = true;
    public void Close() => _open = false;

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        lock (_gate)
        {
            while (_rx.Count == 0)
            {
                if (_open == false) return 0;
                if (DateTime.UtcNow >= deadline) return 0;
                Monitor.Wait(_gate, 10);
            }
            int n = Math.Min(count, _rx.Count);
            for (int i = 0; i < n; i++) buffer[offset + i] = _rx.Dequeue();
            return n;
        }
    }

    public void Write(byte[] data)
    {
        byte[] response = _plc.OnFrame(data, _config);
        lock (_gate)
        {
            foreach (byte b in response) _rx.Enqueue(b);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Clears any queued response — models "the request was rejected, nothing is
    /// pending", so a retry produces a single fresh response (as on a real link).</summary>
    public void DiscardPending()
    {
        lock (_gate) _rx.Clear();
    }

    public void Dispose() => _open = false;
}

/// <summary>Raised for link-level failures (NAK exhaustion, timeouts, bad frames).</summary>
public sealed class CommException(string message) : Exception(message);

/// <summary>
/// A DF1 session: full-duplex framing with DLE stuffing, CRC/BCC checks, DLE ACK/NAK retry and
/// timeout handling over an <see cref="ICommTransport"/>, with RM516 protected typed logical
/// read/write on top.
/// </summary>
public sealed class Df1Session : IDisposable
{
    private readonly Df1WireProfile _profile;
    private readonly DriverConfig _config;
    private readonly ICommTransport _transport;
    private ushort _tns;
    private bool _usedUnverifiedOverride;

    public Df1Session(Df1WireProfile profile, DriverConfig config, ICommTransport transport)
    {
        _profile = profile;
        _config = config;
        _transport = transport;
    }

    public bool IsConnected => _transport.IsOpen;
    public string Description => _usedUnverifiedOverride
        ? _transport.Description + " [UNVERIFIED PROFILE]"
        : _transport.Description;
    public Df1SimulatedPlc? SimulatedPlc => (_transport as SimulatedTransport)?.Plc;

    /// <summary>Opens the link. Transports other than the simulation require a verified wire
    /// profile unless the caller explicitly accepts the unverified override; the session then
    /// labels itself "[UNVERIFIED PROFILE]" everywhere it is reported.</summary>
    public void Connect(bool allowUnverified = false)
    {
        if (_transport is not SimulatedTransport && !_profile.Verified)
        {
            if (!allowUnverified)
                throw new NotSupportedException(
                    "The DF1 wire profile is not verified, so real-port sessions are gated off. " +
                    "Use simulator mode, or tick the override in the driver dialog to attempt an " +
                    "unverified link (the status bar will flag the session).");
            _usedUnverifiedOverride = true;
        }
        _transport.Open();
    }

    public void Disconnect() => _transport.Close();

    /// <summary>Reads <paramref name="count"/> words via protected typed logical read (RM516
    /// 7-17, CMD 0F FNC A2). File type is integer (0x89); sub-element 0.</summary>
    public short[] ReadWords(int file, int element, int count)
    {
        var fields = new List<byte>();
        AppendAddressField(fields, file);
        fields.Add(PlcFileType.Integer);
        AppendAddressField(fields, element);
        AppendAddressField(fields, 0);
        fields.Add((byte)((count * 2) & 0xFF));
        fields.Add((byte)((count * 2) >> 8));
        Df1Packet reply = Exchange(_profile.CmdTypedLogicalRead, _profile.FncTypedLogicalRead, fields.ToArray());
        byte[] data = reply.PayloadWithoutExtSts;
        if (data.Length < count * 2)
            throw new CommException($"short read response: {data.Length} bytes for {count} word(s)");
        var values = new short[count];
        for (int i = 0; i < count; i++)
            values[i] = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
        return values;
    }

    /// <summary>Writes words via protected typed logical write (RM516 7-18, CMD 0F FNC AA).</summary>
    public void WriteWords(int file, int element, short[] values)
    {
        var fields = new List<byte>();
        AppendAddressField(fields, file);
        fields.Add(PlcFileType.Integer);
        AppendAddressField(fields, element);
        AppendAddressField(fields, 0);
        fields.Add((byte)((values.Length * 2) & 0xFF));
        fields.Add((byte)((values.Length * 2) >> 8));
        for (int i = 0; i < values.Length; i++)
        {
            fields.Add((byte)(values[i] & 0xFF));
            fields.Add((byte)((values[i] >> 8) & 0xFF));
        }
        Exchange(_profile.CmdTypedLogicalWrite, _profile.FncTypedLogicalWrite, fields.ToArray());
    }

    /// <summary>RM516 7-17/7-18 address field: one byte for 0-254; 0xFF followed by the value
    /// as a 16-bit little-endian pair for higher addresses (file, element and sub-element all
    /// use this encoding; the byte-size field is always two bytes).</summary>
    private static void AppendAddressField(List<byte> b, int value)
    {
        if (value <= 254) { b.Add((byte)value); return; }
        b.Add(0xFF);
        b.Add((byte)value);
        b.Add((byte)(value >> 8));
    }

    /// <summary>Sends one command packet: DLE ACK then reply frame, retrying on NAK or timeout
    /// up to MaxDf1Retries.</summary>
    private Df1Packet Exchange(byte cmd, byte fnc, byte[] commandFields)
    {
        if (!_transport.IsOpen) throw new InvalidOperationException("session is not connected");
        ushort tns = _tns++;
        byte[] request = Df1FrameCodec.BuildFrame(
            _profile, _config, _config.StationAddress, _config.MasterAddress, cmd, fnc, 0, tns, commandFields);

        var buf = new byte[512];
        for (int attempt = 0; attempt <= _config.MaxDf1Retries; attempt++)
        {
            _transport.Write(request);
            int n = _transport.Read(buf, 0, buf.Length, _config.ResponseTimeoutMs);
            if (n == 0) continue;                                   // timeout -> retry
            if (n >= 2 && buf[0] == _profile.Dle && buf[1] == _profile.Nak) continue;   // NAK -> retry
            if (!(n >= 2 && buf[0] == _profile.Dle && buf[1] == _profile.Ack)) continue; // garbage -> retry

            // After the link ACK the reply frame follows (same read or a subsequent one).
            int have = n - 2;
            while (true)
            {
                if (Df1FrameCodec.TryParseFrame(_profile, _config, buf, n, 2, out var frame, out _))
                {
                    if (frame.Src != _config.StationAddress) break;   // wrong node -> retry exchange
                    if ((frame.Cmd & _profile.ReplyFlag) == 0) break; // not a reply -> retry
                    if (frame.Sts == 0xF0)
                        throw new CommException(
                            $"PLC reported error status 0x{(frame.Data.Length > 0 ? frame.Data[0] : 0):X2}");
                    return new Df1Packet(frame.Dst, frame.Src, frame.Cmd, frame.Fnc, frame.Sts, frame.Tns, frame.Data);
                }
                int extra = _transport.Read(buf, have, buf.Length - have, _config.ResponseTimeoutMs);
                if (extra == 0) break;                               // reply never came -> retry
                have += extra;
                n = 2 + have;
            }
        }
        throw new CommException(
            $"no valid response after {_config.MaxDf1Retries + 1} attempt(s) (cmd 0x{cmd:X2} fnc 0x{fnc:X2})");
    }

    public void Dispose() => _transport.Dispose();
}