using OpenLogix.Core;

namespace OpenLogix.App;

/// <summary>Startup dialog: processor model + project name.</summary>
public sealed class NewProjectForm : Form
{
    public string ProjectName { get; private set; } = "Untitled";
    public ProcessorType Processor { get; private set; } = ProcessorType.ML1200;

    private readonly TextBox _nameBox = new() { Width = 260 };
    private readonly ComboBox _modelBox = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };

    public NewProjectForm()
    {
        Text = "New Project";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(400, 160);
        Font = new Font("Segoe UI", 9F);

        var lblName = new Label { Text = "Project &name:", Left = 16, Top = 22, AutoSize = true };
        _nameBox.Left = 130;
        _nameBox.Top = 19;
        _nameBox.Text = "Untitled";

        var lblModel = new Label { Text = "Processor:", Left = 16, Top = 58, AutoSize = true };
        _modelBox.Left = 130;
        _modelBox.Top = 55;
        foreach (var p in ProcessorType.All)
            _modelBox.Items.Add($"{p.Name} — {p.Description}");
        // Default to the ML1200 (middle of the family).
        for (int i = 0; i < ProcessorType.All.Count; i++)
            if (ReferenceEquals(ProcessorType.All[i], ProcessorType.ML1200))
            {
                _modelBox.SelectedIndex = i;
                break;
            }

        var lblHint = new Label
        {
            Text = "v1 simulates the base unit only (slot 0 I/O).",
            Left = 16,
            Top = 92,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
        };

        var ok = new Button { Text = "OK", Left = 130, Top = 122, Width = 90, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 230, Top = 122, Width = 90, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            ProjectName = string.IsNullOrWhiteSpace(_nameBox.Text) ? "Untitled" : _nameBox.Text.Trim();
            Processor = ProcessorType.All[_modelBox.SelectedIndex];
        };

        Controls.AddRange(new Control[] { lblName, _nameBox, lblModel, _modelBox, lblHint, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }
}