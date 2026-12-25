namespace OpenLogix.App;

/// <summary>Read-only reference of the editor's keyboard shortcuts (View → Keyboard Shortcuts…).</summary>
public sealed class ShortcutsForm : Form
{
    private static readonly (string Key, string Action)[] Shortcuts =
    {
        ("Ctrl+N", "New project"),
        ("Ctrl+O", "Open project / .RSS"),
        ("Ctrl+S", "Save project"),
        ("Ctrl+Shift+S", "Save project as…"),
        ("Ctrl+P", "Print preview of the current program"),
        ("Ctrl+Z", "Undo"),
        ("Ctrl+Y", "Redo"),
        ("Ctrl+F", "Find / replace"),
        ("Ctrl+D", "Duplicate selected rung"),
        ("Delete", "Delete selected element / rung"),
        ("Ctrl+G", "Go to rung or data file"),
        ("Ctrl+M", "Show / hide the data monitor"),
        ("F2", "Go online"),
        ("F3", "Stop scanning"),
        ("F4", "Reset fault"),
        ("Ctrl+wheel", "Zoom the ladder canvas"),
    };

    public ShortcutsForm()
    {
        Text = "Keyboard Shortcuts";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(460, 480);
        Font = new Font("Segoe UI", 9F);

        var grid = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
        };
        grid.Columns.Add("Key", 110);
        grid.Columns.Add("Action", 320);
        foreach (var (key, action) in Shortcuts)
        {
            var row = new ListViewItem(key);
            row.SubItems.Add(action);
            grid.Items.Add(row);
        }

        var close = new Button { Text = "Close", Dock = DockStyle.Bottom, Height = 34 };
        close.Click += (_, _) => Close();

        Controls.Add(grid);
        Controls.Add(close);
        AcceptButton = close;
        CancelButton = close;
    }
}