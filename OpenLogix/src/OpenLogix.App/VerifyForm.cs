using OpenLogix.Core.Verification;

namespace OpenLogix.App;

/// <summary>
/// Modal results window for <see cref="ProgramVerifier"/>. Double-click (or Enter) on a row
/// returns it as <see cref="ChosenIssue"/> so the caller can navigate to the rung.
/// </summary>
public sealed class VerifyForm : Form
{
    public VerifyIssue? ChosenIssue { get; private set; }

    public VerifyForm(IReadOnlyList<VerifyIssue> issues)
    {
        Text = issues.Count == 0
            ? "Verify Project — no issues found"
            : $"Verify Project — {issues.Count} issue(s)";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(640, 360);
        ClientSize = new Size(760, 420);
        Font = new Font("Segoe UI", 9F);

        var grid = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
        };
        grid.Columns.Add("Level", 80);
        grid.Columns.Add("Program", 110);
        grid.Columns.Add("Rung", 60);
        grid.Columns.Add("Finding", 480);

        foreach (var i in issues)
        {
            var row = new ListViewItem(i.Severity == VerifySeverity.Error ? "Error" : "Warning");
            row.SubItems.Add(i.Program);
            row.SubItems.Add(i.RungNumber.ToString());
            row.SubItems.Add(i.Message);
            if (i.Severity == VerifySeverity.Error) row.ForeColor = Color.Firebrick;
            else row.ForeColor = Color.DarkOrange;
            grid.Items.Add(row);
        }

        var ok = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 90 };
        var nav = new Button { Text = "Go To…", DialogResult = DialogResult.OK, Width = 90 };
        nav.Click += (_, _) =>
        {
            if (grid.SelectedItems.Count > 0)
            {
                var idx = grid.Items.IndexOf(grid.SelectedItems[0]);
                if (idx >= 0 && idx < issues.Count) ChosenIssue = issues[idx];
            }
        };

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 6, 8, 6) };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(nav);

        Controls.Add(grid);
        Controls.Add(buttons);
        grid.DoubleClick += (_, _) => nav.PerformClick();
        AcceptButton = nav;
        CancelButton = ok;

        if (issues.Count == 0)
        {
            var allClear = new Label
            {
                Text = "Verification passed — no unknown files, out-of-range elements, bad labels or missing subroutines.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.SeaGreen,
            };
            Controls.Add(allClear);
        }
    }
}