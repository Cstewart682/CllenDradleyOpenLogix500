using OpenLogix.Core.Execution;

namespace OpenLogix.App;

/// <summary>
/// Live logic-trace window (the RSLogix "Logic Trace" idea): lists recorded rung
/// evaluations — scan, program, rung, true/false — from the scanner's trace log.
/// The "Enable tracing" checkbox toggles <see cref="Scanner.TraceEnabled"/>; the
/// list refreshes on a timer and shows the most recent window of entries.
/// </summary>
public sealed class LogicTraceForm : Form
{
    private const int DisplayWindow = 500;

    private readonly Func<Scanner?> _scannerProvider;
    private readonly CheckBox _enableBox = new() { Text = "Enable tracing", AutoSize = true };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        GridLines = true,
        HideSelection = false,
        Font = new Font("Segoe UI", 9F),
    };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private int _lastCount;

    public LogicTraceForm(Func<Scanner?> scannerProvider)
    {
        _scannerProvider = scannerProvider;
        Text = "Logic Trace";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(560, 360);
        ClientSize = new Size(640, 420);
        Font = new Font("Segoe UI", 9F);

        _list.Columns.Add("Scan", 70);
        _list.Columns.Add("Program", 110);
        _list.Columns.Add("Rung", 60);
        _list.Columns.Add("State", 70);

        var clear = new Button { Text = "Clear", Width = 90 };
        clear.Click += (_, _) => { _scannerProvider()?.ClearTrace(); _list.Items.Clear(); _lastCount = 0; };

        var close = new Button { Text = "Close", Width = 90, DialogResult = DialogResult.Cancel };

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(8, 6, 8, 0) };
        top.Controls.Add(_enableBox);
        top.Controls.Add(clear);
        top.Controls.Add(close);

        Controls.Add(_list);
        Controls.Add(top);
        AcceptButton = close;
        CancelButton = close;

        _enableBox.CheckedChanged += (_, _) =>
        {
            if (_scannerProvider() is { } s) s.TraceEnabled = _enableBox.Checked;
        };
        _timer.Tick += (_, _) => RefreshTrace();
        _timer.Start();
        RefreshTrace();
    }

    private void RefreshTrace()
    {
        var s = _scannerProvider();

        // Keep the checkbox in step with the scanner (the toggle handler is idempotent).
        bool enabled = s?.TraceEnabled ?? false;
        if (_enableBox.Checked != enabled) _enableBox.Checked = enabled;

        if (s is null) return;
        int total = s.TraceLog.Count;
        if (total == _lastCount) return;   // no new entries — leave the list untouched
        _lastCount = total;

        _list.BeginUpdate();
        _list.Items.Clear();
        for (int i = Math.Max(0, total - DisplayWindow); i < total; i++)
        {
            var e = s.TraceLog[i];
            var row = new ListViewItem(e.Scan.ToString());
            row.SubItems.Add(e.Program);
            row.SubItems.Add(e.Rung.ToString());
            row.SubItems.Add(e.True ? "TRUE" : "false");
            row.ForeColor = e.True ? Color.FromArgb(0, 130, 0) : SystemColors.GrayText;
            _list.Items.Add(row);
        }
        _list.EndUpdate();
        if (_list.Items.Count > 0)
        {
            var last = _list.Items[_list.Items.Count - 1];
            last.EnsureVisible();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _timer.Dispose();
        base.OnFormClosed(e);
    }
}