using System.Globalization;
using OpenLogix.Core;

namespace OpenLogix.App;

/// <summary>
/// Data file monitor/editor: file selector + one grid row per element, with live status
/// bits for timer/counter files. Word cells are editable while online or offline
/// (offline edits let you force inputs; online edits persist until the scan overwrites them).
/// </summary>
public sealed class DataMonitorControl : UserControl
{
    private const int ColEl = 0;
    private const int ColStatus = 1;
    private const int ColW0 = 2;
    private const int ColFloat = 5;   // read-only decoded float view, F files only
    private const int ColDesc = 6;    // symbol/description database lookup

    private readonly ComboBox _fileBox = new()
    {
        Left = 52,
        Top = 5,
        Width = 150,
        DropDownStyle = ComboBoxStyle.DropDownList,
    };

    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
        EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
        BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.None,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
        Font = new Font("Segoe UI", 9F),
    };

    private readonly Panel _topBar = new() { Dock = DockStyle.Top, Height = 32 };

    private readonly ComboBox _radixBox = new() { DropDownStyle = ComboBoxStyle.DropDownList };

    private WordRadix SelectedRadix => (WordRadix)_radixBox.SelectedIndex;

    private Project? _project;
    private DataFile? _currentFile;
    private bool _suppress;
    private bool _editing;

    /// <summary>Raised when the user commits a valid word edit.</summary>
    public event EventHandler? DataEdited;

    /// <summary>Raised with a message when an edit is rejected (invalid value).</summary>
    public event EventHandler<string>? EditFailed;

    public DataMonitorControl()
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "El",
            Width = 50,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Status",
            Width = 130,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { ForeColor = Color.FromArgb(0, 130, 0) },
        });
        for (int w = 0; w < 3; w++)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = $"Word {w}",
                Width = 90,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight },
            });
        }
        // Decoded-float view for F files (w1<<16 | w0, lo-word first — verified against
        // the sample's F244: 0x42700000/0x43A00000 = 60.0/320.0). Read-only; the raw
        // Word 0/Word 1 cells remain the editing surface.
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Float",
            Width = 90,
            ReadOnly = true,
            Visible = false,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, ForeColor = Color.FromArgb(0, 100, 160) },
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Description",
            Width = 170,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { ForeColor = Color.FromArgb(90, 90, 90) },
        });

        _grid.CellBeginEdit += (_, _) => _editing = true;
        _grid.CellEndEdit += OnCellEndEdit;
        _fileBox.SelectedIndexChanged += (_, _) => BuildRows();

        var lbl = new Label { Text = "File:", Left = 8, Top = 8, AutoSize = true };
        _topBar.Controls.Add(lbl);
        _topBar.Controls.Add(_fileBox);

        var lblRadix = new Label { Text = "Radix:", Left = 218, Top = 8, AutoSize = true };
        _topBar.Controls.Add(lblRadix);
        _radixBox.Left = 262;
        _radixBox.Top = 5;
        _radixBox.Width = 70;
        foreach (var r in new[] { "Dec", "Hex", "Bin" }) _radixBox.Items.Add(r);
        _radixBox.SelectedIndex = 0;
        _radixBox.SelectedIndexChanged += (_, _) => BuildRows();   // re-render values in the new radix
        _topBar.Controls.Add(_radixBox);

        // Fill control first so edge-docked controls lay out around it.
        Controls.Add(_grid);
        Controls.Add(_topBar);
    }

    public void SetProject(Project? project)
    {
        _project = project;
        PopulateFiles();
    }

    /// <summary>Selects the named file in the combo box (no-op if it is not present).</summary>
    public void SelectFile(string name)
    {
        int idx = _fileBox.Items.IndexOf(name);
        if (idx >= 0) _fileBox.SelectedIndex = idx;
    }

    private void PopulateFiles()
    {
        _suppress = true;
        _fileBox.Items.Clear();
        if (_project is not null)
        {
            foreach (var f in _project.Data.Files.OrderBy(f => f.Name, FileNameComparer.Instance))
                _fileBox.Items.Add(f.Name);
        }
        _fileBox.SelectedIndex = _fileBox.Items.Count > 0 ? 0 : -1;
        _suppress = false;
        BuildRows();
    }

    private void BuildRows()
    {
        _suppress = true;
        _grid.Rows.Clear();
        _currentFile = _project?.Data.FindFile(_fileBox.SelectedItem?.ToString() ?? "");

        // Show as many word columns as the selected file uses: 1 for plain words,
        // 2 for F files (32-bit float), 3 for T/C files (control, preset, accumulated).
        // The decoded-float column appears for F files only.
        int wpe = _currentFile?.WordsPerElement ?? 1;
        _grid.Columns[ColW0 + 1].Visible = wpe >= 2;
        _grid.Columns[ColW0 + 2].Visible = wpe >= 3;
        _grid.Columns[ColFloat].Visible = wpe >= 2 && _currentFile?.Type == "F";

        if (_currentFile is not null)
        {
            for (int el = 0; el < _currentFile.ElementCount; el++)
            {
                int idx = _grid.Rows.Add(el.ToString(), "", "", "", "", "", "");
                _grid.Rows[idx].Tag = (_currentFile, el);
            }
        }
        _suppress = false;
        RefreshValues();
    }

    /// <summary>Refresh word + status cells from the model (skipped mid-edit).</summary>
    public void RefreshValues()
    {
        if (_suppress || _editing || _currentFile is null) return;

        for (int r = 0; r < _grid.Rows.Count; r++)
        {
            if (_grid.Rows[r].Tag is not (DataFile file, int elem)) continue;
            for (int w = 0; w < 3; w++)
                _grid.Rows[r].Cells[ColW0 + w].Value =
                    w < file.WordsPerElement ? Radix.Format(file.GetWord(elem, w), SelectedRadix) : "";
            _grid.Rows[r].Cells[ColStatus].Value = StatusText(file, elem);
            _grid.Rows[r].Cells[ColDesc].Value = _project?.Symbols.Describe($"{file.Name}:{elem}") ?? "";
            if (_grid.Columns[ColFloat].Visible)
            {
                // F-file elements are IEEE-754 floats, lo-word first (see column setup).
                uint w0 = (uint)file.GetWord(elem, 0) & 0xFFFF;
                uint w1 = (uint)file.GetWord(elem, 1) & 0xFFFF;
                float v = BitConverter.ToSingle(BitConverter.GetBytes((w1 << 16) | w0), 0);
                _grid.Rows[r].Cells[ColFloat].Value = v.ToString("G7", CultureInfo.CurrentCulture);
            }
        }
    }

    private static string StatusText(DataFile file, int elem)
    {
        if (file.Type is not ("T" or "C")) return "";
        int cw = file.GetWord(elem, 0);
        var flags = new List<string>();
        void Check(int bit, string name) { if ((cw & (1 << bit)) != 0) flags.Add(name); }

        if (file.Type == "T")
        {
            Check(15, "EN"); Check(14, "TT"); Check(13, "DN");
        }
        else
        {
            Check(15, "CU"); Check(14, "CD"); Check(13, "DN"); Check(12, "OV"); Check(11, "UN");
        }
        return string.Join(" ", flags);
    }

    private void OnCellEndEdit(object? sender, DataGridViewCellEventArgs e)
    {
        _editing = false;
        if (_suppress || e.RowIndex < 0 || e.ColumnIndex < ColW0) return;
        if (_grid.Rows[e.RowIndex].Tag is not (DataFile file, int elem)) return;

        int offset = e.ColumnIndex - ColW0;
        if (offset >= file.WordsPerElement) return;

        var cell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
        string text = cell.Value?.ToString()?.Trim() ?? "";
        int previous = file.GetWord(elem, offset);

        if (!Radix.TryParse(text, SelectedRadix, out int value))
        {
            cell.Value = previous.ToString();
            EditFailed?.Invoke(this, SelectedRadix switch
            {
                WordRadix.Hex => $"Invalid value “{text}” — enter up to four hex digits (0000..FFFF).",
                WordRadix.Bin => $"Invalid value “{text}” — enter up to sixteen 0/1 digits.",
                _ => $"Invalid value “{text}” — enter an integer from -32768 to 65535.",
            });
            return;
        }

        if (value != previous)
        {
            file.SetWord(elem, offset, value);
            DataEdited?.Invoke(this, EventArgs.Empty);
        }
        _grid.Invalidate();
    }

    /// <summary>Natural-order comparison so N7 sorts before N104.</summary>
    private sealed class FileNameComparer : IComparer<string>
    {
        public static readonly FileNameComparer Instance = new();

        public int Compare(string? a, string? b)
        {
            if (a is null || b is null) return Comparer<string>.Default.Compare(a, b);
            int ia = 0, ib = 0;
            while (ia < a.Length && ib < b.Length)
            {
                if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
                {
                    long na = 0, nb = 0;
                    while (ia < a.Length && char.IsDigit(a[ia])) na = na * 10 + (a[ia++] - '0');
                    while (ib < b.Length && char.IsDigit(b[ib])) nb = nb * 10 + (b[ib++] - '0');
                    if (na != nb) return na.CompareTo(nb);
                }
                else
                {
                    if (a[ia] != b[ib]) return a[ia].CompareTo(b[ib]);
                    ia++;
                    ib++;
                }
            }
            return (a.Length - ia).CompareTo(b.Length - ib);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _grid.Dispose();
            _fileBox.Dispose();
        }
        base.Dispose(disposing);
    }
}