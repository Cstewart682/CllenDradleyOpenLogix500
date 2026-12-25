using System.IO;
using OpenLogix.Core;

namespace OpenLogix.App;

/// <summary>
/// Symbol / description database editor: a read-only list of entries plus an add/update/delete
/// panel. Entries apply live to <see cref="SymbolStore"/> (the caller marks the project dirty).
/// </summary>
public sealed class SymbolsForm : Form
{
    private readonly SymbolStore _store;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Segoe UI", 9F),
    };
    private readonly TextBox _addrBox = new() { Width = 140 };
    private readonly TextBox _descBox = new() { Width = 320 };

    public SymbolsForm(SymbolStore store)
    {
        _store = store;
        Text = "Symbol Table";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(560, 420);
        ClientSize = new Size(680, 480);
        Font = new Font("Segoe UI", 9F);

        _grid.Columns.Add("Address", "Address");
        _grid.Columns.Add("Description", "Description");
        _grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Cells[0].Value is string addr)
            {
                _addrBox.Text = addr;
                _descBox.Text = _grid.Rows[e.RowIndex].Cells[1].Value?.ToString() ?? "";
            }
        };

        var listPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 12, 12, 0) };
        listPanel.Controls.Add(_grid);

        var editPanel = new Panel { Dock = DockStyle.Bottom, Height = 96, Padding = new Padding(12) };
        var lblAddr = new Label { Text = "Address:", Left = 12, Top = 15, AutoSize = true };
        _addrBox.Left = 80; _addrBox.Top = 12;
        var lblDesc = new Label { Text = "Description:", Left = 12, Top = 47, AutoSize = true };
        _descBox.Left = 80; _descBox.Top = 44;

        var addBtn = new Button { Text = "Add / Update", Left = 430, Top = 11, Width = 110 };
        addBtn.Click += (_, _) =>
        {
            if (_store.Set(_addrBox.Text, _descBox.Text))
            {
                Reload();
                _addrBox.Clear(); _descBox.Clear();
            }
            else
                MessageBox.Show(this, $"'{_addrBox.Text}' is not a valid address (e.g. N7:2, B3:0/4, T4:0.ACC).",
                    "Symbol Table", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        var delBtn = new Button { Text = "Delete", Left = 430, Top = 43, Width = 110 };
        delBtn.Click += (_, _) => { _store.Remove(_addrBox.Text); Reload(); };

        var exportBtn = new Button { Text = "Export…", Left = 550, Top = 11, Width = 110 };
        exportBtn.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Export Symbol Table",
                Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = "symbols.txt",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(dlg.FileName, AsciiSymbols.Export(_store));
        };
        var importBtn = new Button { Text = "Import…", Left = 550, Top = 43, Width = 110 };
        importBtn.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Import Symbol Table",
                Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                int n = AsciiSymbols.Import(_store, File.ReadAllText(dlg.FileName));
                Reload();
                MessageBox.Show(this, $"Imported {n} symbol(s).", "Symbol Table",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (FormatException ex)
            {
                MessageBox.Show(this, ex.Message, "Symbol Table", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        editPanel.Controls.AddRange(new Control[] { lblAddr, _addrBox, lblDesc, _descBox, addBtn, delBtn, exportBtn, importBtn });

        var close = new Button { Text = "Close", Dock = DockStyle.Bottom, Height = 34 };
        close.Click += (_, _) => Close();

        Controls.Add(listPanel);
        Controls.Add(editPanel);
        Controls.Add(close);
        AcceptButton = addBtn;

        _store.Changed += (_, _) => BeginInvoke(Reload);
        Reload();
    }

    private void Reload()
    {
        _grid.Rows.Clear();
        foreach (var e in _store.Entries)
            _grid.Rows.Add(e.Address, e.Description);
    }
}