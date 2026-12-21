namespace OpenLogix.Core.Comm;

/// <summary>Serial parity options. The RSLinx RS-232 DF1 driver offers None/Odd/Even
/// (rslinx.chm 173136 "Configure an RS-232 DF1 driver"); Mark/Space exist in the enum for
/// completeness of the underlying SerialPort mapping but are not offered in the dialog.</summary>
public enum CommParity { None, Odd, Even, Mark, Space }

/// <summary>DF1 error checking: BCC or CRC. Corpus: rslinx.chm 173136 — "Match the Error
/// Checking setting (BCC or CRC) of the DF1 device you are connected to."</summary>
public enum Df1ErrorCheck { Bcc, Crc }

/// <summary>
/// Serial DF1 driver parameters, mirroring the configuration surface of RSLinx's
/// AB_DF1.DRV / "Configure an RS-232 DF1 driver" dialog (rslinx.chm 172672 + 173136):
/// Comm Ports, Device Type (node), Baud Rate, Parity (None/Odd/Even), Stop Bits (1/1.5/2),
/// Station Number, Error Checking (BCC or CRC), Protocol (Full Duplex or Half Duplex).
/// </summary>
public sealed class DriverConfig
{
    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 19200;
    public CommParity Parity { get; set; } = CommParity.None;

    /// <summary>Stop bits: 1, 1.5 or 2. "Basic DF1 protocol generally uses 1" (chm 173136).</summary>
    public double StopBits { get; set; } = 1.0;

    /// <summary>BCC or CRC, matched to the DF1 device (chm 173136).</summary>
    public Df1ErrorCheck ErrorCheck { get; set; } = Df1ErrorCheck.Crc;

    /// <summary>DF1 retry budget before the session gives up (RSLinx exposes MaxDF1Retries).</summary>
    public int MaxDf1Retries { get; set; } = 2;

    /// <summary>Node address of the PLC on the DF1 network (station number).</summary>
    public byte StationAddress { get; set; } = 0;

    /// <summary>Source address used by the master side of the link.</summary>
    public byte MasterAddress { get; set; } = 0;

    /// <summary>True = Full Duplex, false = Half Duplex (chm 173136: Protocol Full/Half Duplex).</summary>
    public bool FullDuplex { get; set; } = true;

    /// <summary>Response timeout per attempt, milliseconds.</summary>
    public int ResponseTimeoutMs { get; set; } = 1000;

    public static readonly int[] CommonBaudRates = { 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200 };

    public string Describe() =>
        $"{PortName} @{BaudRate} {Parity} {StopBits:0.#} stop {(ErrorCheck == Df1ErrorCheck.Crc ? "CRC" : "BCC")} " +
        $"node {StationAddress} {(FullDuplex ? "full" : "half")}-duplex";
}