namespace OpenLogix.App;

/// <summary>
/// Go To dialog (RSLogix Micro "Use Goto" / "Use Goto DataTable", help 199716 / 215223).
/// The user types a rung number or a data-file name; <see cref="GoToRung"/> / <see cref="GoToDataFile"/>
/// say which one was requested. An empty/invalid rung number simply cancels the rung jump.
/// </summary>
public sealed class GoToForm : Form
{
    private readonly TextBox _box = new() { Left = 12, Top = 10, Width = 250 };

    public bool GoToRung { get; private set; }
    public int RungNumber { get; private set; }
    public string DataFileName { get; private set; } = "";

    public GoToForm()
    {
        Text = "Go To";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(380, 84);
        Font = new Font("Segoe UI", 9F);

        Controls.Add(new Label { Text = "Rung number or data file:", Left = 12, Top = 44 - 30, AutoSize = true });
        Controls.Add(_box);

        var rung = new Button { Text = "Go to Rung", Left = 12, Top = 46, Width = 110 };
        var data = new Button { Text = "Go to Data File", Left = 130, Top = 46, Width = 130 };
        var cancel = new Button { Text = "Cancel", Left = 278, Top = 46, Width = 90, DialogResult = DialogResult.Cancel };
        rung.Click += (_, _) => { GoToRung = true; DialogResult = DialogResult.OK; Close(); };
        data.Click += (_, _) => { GoToRung = false; DialogResult = DialogResult.OK; Close(); };
        Controls.AddRange(new Control[] { rung, data, cancel });
        CancelButton = cancel;
        AcceptButton = rung;
    }

    /// <summary>True when the typed text is a valid rung number (1-based, as shown in the editor).</summary>
    public bool TryGetRungNumber(out int rungNumber)
    {
        rungNumber = 0;
        return GoToRung && int.TryParse(_box.Text.Trim(), out rungNumber) && rungNumber > 0;
    }

    public string GetDataFileName() => _box.Text.Trim();
}