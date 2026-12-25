namespace OpenLogix.App;

/// <summary>Small modal editor for a program's page title (shown in print headers).</summary>
public sealed class ProgramTitleForm : Form
{
    public string Title { get; private set; } = "";

    public ProgramTitleForm(string currentTitle)
    {
        Text = "Program Title";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 112);
        Font = new Font("Segoe UI", 9F);

        var lbl = new Label { Text = "Page title (used in print headers):", Left = 16, Top = 14, AutoSize = true };
        var box = new TextBox { Left = 16, Top = 40, Width = 388, Text = currentTitle };

        var ok = new Button { Text = "OK", Left = 220, Top = 74, Width = 85, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 315, Top = 74, Width = 85, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Title = box.Text.Trim();

        Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }
}