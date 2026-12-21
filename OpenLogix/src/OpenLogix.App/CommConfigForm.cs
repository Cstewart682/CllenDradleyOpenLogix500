using System;
using System.Drawing;
using System.IO.Ports;
using System.Windows.Forms;
using OpenLogix.Core.Comm;

namespace OpenLogix.App;

/// <summary>
/// Configuration dialog for the DF1 serial driver (the RSLinx-equivalent driver layer).
/// Mirrors RSLinx's "Configure an RS-232 DF1 driver" surface (rslinx.chm 172672/173136):
/// Comm Port, Device/Station Number, Baud Rate, Parity (None/Odd/Even), Stop Bits (1/1.5/2),
/// Error Checking (BCC or CRC), Protocol (Full/Half Duplex). Adds a simulator mode so the
/// whole session stack runs without hardware, and an explicit override for attempting a
/// real link while the wire profile is still unverified (the session then labels itself
/// "[UNVERIFIED PROFILE]").
/// </summary>
public sealed class CommConfigForm : Form
{
    private readonly RadioButton _rbSimulator = new() { Text = "Simulated link (no hardware)", Checked = true, AutoSize = true };
    private readonly RadioButton _rbReal = new() { Text = "Real serial port", AutoSize = true };
    private readonly ComboBox _cmbPort = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _cmbBaud = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _cmbParity = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _cmbStopBits = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _cmbErrorCheck = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly NumericUpDown _numRetries = new() { Minimum = 0, Maximum = 10, Value = 2, Width = 60 };
    private readonly NumericUpDown _numStation = new() { Minimum = 0, Maximum = 254, Width = 60 };
    private readonly CheckBox _chkFullDuplex = new() { Text = "Full Duplex (unchecked = Half Duplex)", AutoSize = true, Checked = true };
    private readonly NumericUpDown _numTimeout = new() { Minimum = 50, Maximum = 30000, Increment = 50, Value = 1000, Width = 80 };
    private readonly CheckBox _chkOverride = new()
    {
        Text = "Allow unverified wire profile (expert: real link may not work)",
        AutoSize = true,
    };

    public DriverConfig Config { get; private set; }
    public bool UseSimulator => _rbSimulator.Checked;
    public bool AllowUnverified => _chkOverride.Checked;
    public Df1SimulatedPlc? SimulatedPlc { get; private set; }

    public CommConfigForm(DriverConfig initial)
    {
        Config = Clone(initial);
        Text = "DF1 Driver Configuration";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(440, 400);
        Font = new Font("Segoe UI", 9F);

        var grp = new GroupBox { Text = "Link", Location = new Point(12, 12), Size = new Size(416, 340) };
        Controls.Add(grp);

        _rbSimulator.Location = new Point(16, 26);
        _rbReal.Location = new Point(16, 52);
        grp.Controls.Add(_rbSimulator);
        grp.Controls.Add(_rbReal);

        int y = 84;
        AddRow(grp, "Port:", _cmbPort, ref y);
        AddRow(grp, "Baud rate:", _cmbBaud, ref y);
        AddRow(grp, "Parity:", _cmbParity, ref y);
        AddRow(grp, "Stop bits:", _cmbStopBits, ref y);
        AddRow(grp, "Error check:", _cmbErrorCheck, ref y);
        AddRow(grp, "Max retries:", _numRetries, ref y);
        AddRow(grp, "Station address:", _numStation, ref y);
        _chkFullDuplex.Location = new Point(120, y);
        grp.Controls.Add(_chkFullDuplex);
        y += 30;
        AddRow(grp, "Timeout (ms):", _numTimeout, ref y);

        foreach (string p in SerialPort.GetPortNames()) _cmbPort.Items.Add(p);
        if (_cmbPort.Items.Count == 0) _cmbPort.Items.Add("COM1");
        foreach (int b in DriverConfig.CommonBaudRates) _cmbBaud.Items.Add(b);
        foreach (string p in new[] { "None", "Odd", "Even" }) _cmbParity.Items.Add(p);
        foreach (string s in new[] { "1", "1.5", "2" }) _cmbStopBits.Items.Add(s);
        _cmbErrorCheck.Items.AddRange(new object[] { "CRC", "BCC" });

        LoadFrom(Config);
        _rbSimulator.CheckedChanged += (_, _) => UpdatePortEnabled();
        _rbReal.CheckedChanged += (_, _) => UpdatePortEnabled();
        UpdatePortEnabled();

        _chkOverride.Location = new Point(20, 358);
        Controls.Add(_chkOverride);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(250, 368), Size = new Size(80, 26) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(338, 368), Size = new Size(80, 26) };
        ok.Click += (_, _) =>
        {
            SaveTo();
            if (UseSimulator)
                SimulatedPlc = new Df1SimulatedPlc(Df1WireProfile.TestProfile());
        };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private void UpdatePortEnabled() => _cmbPort.Enabled = _rbReal.Checked;

    private static void AddRow(Control parent, string label, Control control, ref int y)
    {
        parent.Controls.Add(new Label { Text = label, Location = new Point(20, y + 4), AutoSize = true });
        control.Location = new Point(120, y);
        parent.Controls.Add(control);
        y += 30;
    }

    private void LoadFrom(DriverConfig c)
    {
        if (!_cmbPort.Items.Contains(c.PortName)) _cmbPort.Items.Add(c.PortName);
        _cmbPort.SelectedItem = c.PortName;
        if (!_cmbBaud.Items.Contains(c.BaudRate)) _cmbBaud.Items.Add(c.BaudRate);
        _cmbBaud.SelectedItem = c.BaudRate;
        // The driver offers None/Odd/Even; fall back to None for other enum values.
        _cmbParity.SelectedItem = c.Parity is CommParity.None or CommParity.Odd or CommParity.Even
            ? c.Parity.ToString() : "None";
        _cmbStopBits.SelectedItem = c.StopBits.ToString("0.#");
        _cmbErrorCheck.SelectedItem = c.ErrorCheck == Df1ErrorCheck.Bcc ? "BCC" : "CRC";
        _numRetries.Value = Math.Min(_numRetries.Maximum, c.MaxDf1Retries);
        _numStation.Value = c.StationAddress;
        _chkFullDuplex.Checked = c.FullDuplex;
        _numTimeout.Value = Math.Min(_numTimeout.Maximum, Math.Max(_numTimeout.Minimum, c.ResponseTimeoutMs));
    }

    private void SaveTo()
    {
        Config.PortName = _cmbPort.SelectedItem?.ToString() ?? "COM1";
        Config.BaudRate = int.Parse(_cmbBaud.SelectedItem?.ToString() ?? "19200");
        Config.Parity = Enum.Parse<CommParity>(_cmbParity.SelectedItem?.ToString() ?? "None");
        Config.StopBits = double.Parse(_cmbStopBits.SelectedItem?.ToString() ?? "1");
        Config.ErrorCheck = (_cmbErrorCheck.SelectedItem?.ToString() ?? "CRC") == "BCC"
            ? Df1ErrorCheck.Bcc : Df1ErrorCheck.Crc;
        Config.MaxDf1Retries = (int)_numRetries.Value;
        Config.StationAddress = (byte)_numStation.Value;
        Config.FullDuplex = _chkFullDuplex.Checked;
        Config.ResponseTimeoutMs = (int)_numTimeout.Value;
    }

    private static DriverConfig Clone(DriverConfig c) => new()
    {
        PortName = c.PortName,
        BaudRate = c.BaudRate,
        Parity = c.Parity,
        StopBits = c.StopBits,
        ErrorCheck = c.ErrorCheck,
        MaxDf1Retries = c.MaxDf1Retries,
        StationAddress = c.StationAddress,
        MasterAddress = c.MasterAddress,
        FullDuplex = c.FullDuplex,
        ResponseTimeoutMs = c.ResponseTimeoutMs,
    };
}