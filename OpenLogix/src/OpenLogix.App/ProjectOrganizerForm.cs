using System.IO;
using OpenLogix.Core;
using OpenLogix.Core.Ladder;

namespace OpenLogix.App;

/// <summary>
/// Project organizer (RSLogix Micro "Project Tree", help 215084): a tree of the ladder programs
/// (with their rungs) and the data files. Double-click a rung or data file to jump to it; the
/// toolbar / right-click menu create, delete and resize data files. Modeless so the editor stays
/// usable while it is open.
/// </summary>
public sealed class ProjectOrganizerForm : Form
{
    private readonly Project _project;
    private readonly Action<int, int> _navigateToRung;
    private readonly Action<string> _selectDataFile;

    private readonly TreeView _tree = new()
    {
        Dock = DockStyle.Fill,
        HideSelection = false,
        ShowLines = true,
        ShowPlusMinus = true,
        ShowRootLines = true,
        Font = new Font("Segoe UI", 9F),
    };

    /// <summary>Raised when a data file is created, deleted or resized (form refreshes monitor + tree).</summary>
    public event Action? Changed;

    private readonly record struct RungTag(int Program, int Rung);
    private readonly record struct ProgramTag(int Index);

    public ProjectOrganizerForm(Project project, Action<int, int> navigateToRung, Action<string> selectDataFile)
    {
        _project = project;
        _navigateToRung = navigateToRung;
        _selectDataFile = selectDataFile;

        Text = "Project Organizer";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(430, 480);
        MinimumSize = new Size(320, 300);
        Font = new Font("Segoe UI", 9F);
        ShowInTaskbar = false;

        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
        bar.Items.Add(Btn("New Program", (_, _) => AddProgram()));
        bar.Items.Add(new ToolStripSeparator());
        bar.Items.Add(Btn("New Data File", (_, _) => CreateDataFile()));
        bar.Items.Add(Btn("Delete", (_, _) => DeleteDataFile()));
        bar.Items.Add(Btn("Resize", (_, _) => ResizeDataFile()));
        bar.Items.Add(Btn("Export ASCII", (_, _) => ExportAscii()));
        bar.Items.Add(Btn("Import ASCII", (_, _) => ImportAscii()));
        bar.Items.Add(new ToolStripSeparator());
        bar.Items.Add(Btn("Refresh", (_, _) => BuildTree()));
        Controls.Add(bar);
        Controls.Add(_tree);

        _tree.NodeMouseDoubleClick += OnDouble;
        var menu = new ContextMenuStrip();
        var miAddProg = new ToolStripMenuItem("Add Program…", null, (_, _) => AddProgram());
        var miRenameProg = new ToolStripMenuItem("Rename Program…", null, (_, _) => RenameProgram());
        var miDelProg = new ToolStripMenuItem("Delete Program", null, (_, _) => DeleteProgram());
        var miNewFile = new ToolStripMenuItem("New Data File…", null, (_, _) => CreateDataFile());
        var miDelFile = new ToolStripMenuItem("Delete Data File", null, (_, _) => DeleteDataFile());
        var miResizeFile = new ToolStripMenuItem("Resize Data File…", null, (_, _) => ResizeDataFile());
        var miExport = new ToolStripMenuItem("Export ASCII…", null, (_, _) => ExportAscii());
        var miImport = new ToolStripMenuItem("Import ASCII…", null, (_, _) => ImportAscii());
        menu.Items.AddRange(new ToolStripItem[]
        {
            miAddProg, miRenameProg, miDelProg, new ToolStripSeparator(),
            miNewFile, miDelFile, miResizeFile, new ToolStripSeparator(),
            miExport, miImport,
        });
        menu.Opening += (_, _) =>
        {
            bool isProg = _tree.SelectedNode?.Tag is ProgramTag;
            bool isFile = _tree.SelectedNode?.Tag is string;
            miRenameProg.Enabled = isProg && !IsMainSelected();
            miDelProg.Enabled = isProg && !IsMainSelected() && _project.Programs.Count > 1;
            miDelFile.Enabled = isFile;
            miResizeFile.Enabled = isFile;
            miExport.Enabled = isFile;
            miImport.Enabled = isFile;
        };
        _tree.ContextMenuStrip = menu;

        BuildTree();
    }

    private static ToolStripButton Btn(string text, EventHandler h)
    {
        var b = new ToolStripButton(text);
        b.Click += h;
        return b;
    }

    private void BuildTree()
    {
        _tree.BeginUpdate();
        _tree.Nodes.Clear();

        var programs = _tree.Nodes.Add("Programs");
        for (int p = 0; p < _project.Programs.Count; p++)
        {
            var prog = _project.Programs[p];
            var pnode = programs.Nodes.Add($"{prog.Name}  ({prog.Rungs.Count} rungs)");
            pnode.Tag = new ProgramTag(p);
            for (int r = 0; r < prog.Rungs.Count; r++)
            {
                var comment = prog.Rungs[r].Comment;
                var label = string.IsNullOrEmpty(comment)
                    ? $"Rung {prog.Rungs[r].Number}"
                    : $"Rung {prog.Rungs[r].Number} — {comment}";
                var rnode = pnode.Nodes.Add(label);
                rnode.Tag = new RungTag(p, r);
            }
        }

        var files = _tree.Nodes.Add("Data Files");
        foreach (var f in _project.Data.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var node = files.Nodes.Add($"{f.Name}  ({f.ElementCount} elem)");
            node.Tag = f.Name;
            node.ToolTipText = f.Name;
        }

        _tree.EndUpdate();
        programs.Expand();
        files.Expand();
    }

    private void OnDouble(object? s, TreeNodeMouseClickEventArgs e)
    {
        switch (e.Node?.Tag)
        {
            case RungTag rt when rt.Rung >= 0:
                _navigateToRung(rt.Program, rt.Rung);
                break;
            case string fileName:
                _selectDataFile(fileName);
                break;
        }
    }

    // ---- data file management --------------------------------------------------------------

    private DataFile? SelectedFile()
    {
        if (_tree.SelectedNode?.Tag is string name) return _project.Data.FindFile(name);
        return null;
    }

    private void CreateDataFile()
    {
        using var dlg = new DataSpecForm("New Data File", null);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool bitAddr = dlg.Type is "I" or "O" or "B" or "S";
        int wpe = dlg.Type is "T" or "C" ? 3 : 1;
        _project.Data.GetOrCreateFile(dlg.Type, dlg.Number, dlg.Elements, wpe, bitAddr);
        Changed?.Invoke();
        BuildTree();
    }

    private void DeleteDataFile()
    {
        var f = SelectedFile();
        if (f is null) { Info("Select a data file first."); return; }
        if (f.Type is "I" or "O" or "S")
        {
            Info("I/O and status files cannot be deleted.");
            return;
        }
        var r = MessageBox.Show(this, $"Delete data file {f.Name} ({f.ElementCount} elements)?",
            "OpenLogix", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _project.Data.RemoveFile(f.Name);
        Changed?.Invoke();
        BuildTree();
    }

    private void ResizeDataFile()
    {
        var f = SelectedFile();
        if (f is null) { Info("Select a data file first."); return; }
        using var dlg = new DataSpecForm("Resize Data File", f);
        dlg.Number = f.Number;
        dlg.Elements = f.ElementCount;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        f.Resize(dlg.Elements);
        Changed?.Invoke();
        BuildTree();
    }

    private void ExportAscii()
    {
        var f = SelectedFile();
        if (f is null) { Info("Select a data file first."); return; }
        try
        {
            using var sfd = new SaveFileDialog
            {
                Title = $"Export {f.Name} as ASCII",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = $"{f.Name}.txt",
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(sfd.FileName, AsciiDataFile.Export(f));
            Info($"Exported {f.Name} to\n{sfd.FileName}");
        }
        catch (Exception ex) { Info("Export failed: " + ex.Message); }
    }

    private void ImportAscii()
    {
        var f = SelectedFile();
        if (f is null) { Info("Select a data file first."); return; }
        try
        {
            using var ofd = new OpenFileDialog
            {
                Title = $"Import ASCII into {f.Name}",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            int n = AsciiDataFile.Import(f, File.ReadAllText(ofd.FileName));
            Changed?.Invoke();
            BuildTree();
            Info($"Imported {n} value(s) into {f.Name}.");
        }
        catch (Exception ex) { Info("Import failed: " + ex.Message); }
    }

    // ---- program management ------------------------------------------------------------------

    private LadderProgram? SelectedProgram()
    {
        if (_tree.SelectedNode?.Tag is ProgramTag pt && pt.Index >= 0 && pt.Index < _project.Programs.Count)
            return _project.Programs[pt.Index];
        return null;
    }

    private bool IsMainSelected()
    {
        var p = SelectedProgram();
        return p is not null && p.IsMain;
    }

    private void AddProgram()
    {
        using var dlg = new TextPromptForm("New Program", "LAD1");
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { _project.AddProgram(dlg.Value); }
        catch (Exception ex) { Info(ex.Message); return; }
        Changed?.Invoke();
        BuildTree();
    }

    private void RenameProgram()
    {
        var p = SelectedProgram();
        if (p is null) { Info("Select a program first."); return; }
        using var dlg = new TextPromptForm("Rename Program", p.Name);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { _project.RenameProgram(p, dlg.Value); }
        catch (Exception ex) { Info(ex.Message); return; }
        Changed?.Invoke();
        BuildTree();
    }

    private void DeleteProgram()
    {
        var p = SelectedProgram();
        if (p is null) { Info("Select a program first."); return; }
        var r = MessageBox.Show(this, $"Delete program '{p.Name}' ({p.Rungs.Count} rungs)?",
            "OpenLogix", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        try { _project.RemoveProgram(p); }
        catch (Exception ex) { Info(ex.Message); return; }
        Changed?.Invoke();
        BuildTree();
    }

    private void Info(string msg) =>
        MessageBox.Show(this, msg, "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>Minimal single-line name prompt.</summary>
    private sealed class TextPromptForm : Form
    {
        public string Value { get; private set; } = "";
        private readonly TextBox _box = new() { Left = 12, Top = 12, Width = 262 };

        public TextPromptForm(string title, string initial)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            ClientSize = new Size(300, 92);
            Font = new Font("Segoe UI", 9F);
            _box.Text = initial;
            var ok = new Button { Text = "OK", Left = 120, Top = 52, Width = 80, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 208, Top = 52, Width = 80, DialogResult = DialogResult.Cancel };
            Controls.Add(_box); Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK) Value = _box.Text.Trim();
            base.OnFormClosing(e);
        }
    }

    /// <summary>Small editor for a data file's type / number / size.</summary>
    private sealed class DataSpecForm : Form
    {
        public string Type { get; private set; } = "N";
        public int Number { get; set; } = 7;
        public int Elements { get; set; } = 10;

        private readonly ComboBox _type = new() { Left = 110, Top = 12, Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox _number = new() { Left = 110, Top = 44, Width = 90 };
        private readonly TextBox _size = new() { Left = 110, Top = 76, Width = 90 };

        public DataSpecForm(string title, DataFile? existing)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false;
            ClientSize = new Size(300, 140);
            Font = new Font("Segoe UI", 9F);

            _type.Items.AddRange(new object[] { "B", "N", "R", "T", "C", "F", "ST", "S", "I", "O" });
            _type.SelectedIndex = existing is null ? 1 : Math.Max(0, _type.Items.IndexOf(existing.Type));
            _number.Text = (existing?.Number ?? 7).ToString();
            _size.Text = (existing?.ElementCount ?? 10).ToString();

            Controls.Add(new Label { Text = "Type:", Left = 12, Top = 15, AutoSize = true });
            Controls.Add(_type);
            Controls.Add(new Label { Text = "Number:", Left = 12, Top = 47, AutoSize = true });
            Controls.Add(_number);
            Controls.Add(new Label { Text = "Elements:", Left = 12, Top = 79, AutoSize = true });
            Controls.Add(_size);

            var ok = new Button { Text = "OK", Left = 120, Top = 106, Width = 80, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 208, Top = 106, Width = 80, DialogResult = DialogResult.Cancel };
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK)
            {
                if (!int.TryParse(_number.Text.Trim(), out int n) || n < 0 ||
                    !int.TryParse(_size.Text.Trim(), out int s) || s < 0)
                {
                    MessageBox.Show(this, "Number and Elements must be non-negative integers.",
                        "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    e.Cancel = true;
                    return;
                }
                Type = _type.SelectedItem?.ToString() ?? "N";
                Number = n;
                Elements = s;
            }
            base.OnFormClosing(e);
        }
    }
}