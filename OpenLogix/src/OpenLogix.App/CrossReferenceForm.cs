using OpenLogix.Core.Editing;

namespace OpenLogix.App;

/// <summary>
/// Cross-Reference report (RSLogix Micro help 199661): every address-like operand used anywhere in
/// the ladder, and the program/rung/element locations that use it. Filter narrows the address list;
/// double-clicking a row jumps the ladder editor to the first location that uses the address.
/// </summary>
public sealed class CrossReferenceForm : Form
{
    private readonly IReadOnlyList<OpenLogix.Core.Ladder.LadderProgram> _programs;
    private readonly LadderCanvas _canvas;
    private readonly OpenLogix.Core.SymbolStore? _symbols;
    private readonly List<CrossRefEntry> _entries;

    private readonly TextBox _filterBox = new() { Left = 70, Top = 10, Width = 220 };
    private readonly CheckBox _filterAll = new() { Text = "Show all (ignore filter)", Left = 300, Top = 12, AutoSize = true };
    private readonly ListView _grid = new()
    {
        Left = 12, Top = 44, Width = 636, Height = 300,
        View = View.Details, FullRowSelect = true, HideSelection = false,
    };
    private readonly Label _status = new() { Left = 12, Top = 350, Width = 636, AutoSize = true, ForeColor = SystemColors.GrayText };

    /// <summary>The usage the user chose to navigate to; set when the dialog is accepted with OK.</summary>
    public CrossRefUsage? ChosenUsage { get; private set; }

    public CrossReferenceForm(IReadOnlyList<OpenLogix.Core.Ladder.LadderProgram> programs, LadderCanvas canvas,
        OpenLogix.Core.SymbolStore? symbols = null)
    {
        _programs = programs;
        _canvas = canvas;
        _symbols = symbols;
        _entries = CrossReference.Build(programs);

        Text = "Cross-Reference";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(660, 386);
        MinimumSize = new Size(560, 320);
        Font = new Font("Segoe UI", 9F);

        Controls.Add(new Label { Text = "Filter:", Left = 12, Top = 13, AutoSize = true });
        Controls.Add(_filterBox);
        Controls.Add(_filterAll);
        _filterBox.TextChanged += (_, _) => Populate();

        _grid.Columns.Add("Address", 120);
        _grid.Columns.Add("Description", 170);
        _grid.Columns.Add("Uses", 50);
        _grid.Columns.Add("Locations", 296);
        _grid.DoubleClick += (_, _) => ChooseCurrent();
        Controls.Add(_grid);
        Controls.Add(_status);

        var close = new Button { Text = "Close", Left = 560, Top = 350, Width = 88, DialogResult = DialogResult.Cancel };
        Controls.Add(close);
        CancelButton = close;

        Populate();
    }

    private void Populate()
    {
        string filter = _filterBox.Text.Trim();
        var rows = _filterAll.Checked || filter.Length == 0
            ? _entries
            : _entries.Where(e => e.Address.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        _grid.BeginUpdate();
        _grid.Items.Clear();
        foreach (var entry in rows)
        {
            var locations = string.Join(", ",
                entry.Usages.Take(6).Select(u => $"{u.ProgramName} rung {u.RungNumber}#{u.ElementIndex}"));
            if (entry.Usages.Count > 6)
                locations += $"  … (+{entry.Usages.Count - 6} more)";

            var item = new ListViewItem(entry.Address) { Tag = entry };
            item.SubItems.Add(_symbols?.Describe(entry.Address) ?? "");
            item.SubItems.Add(entry.Count.ToString());
            item.SubItems.Add(locations);
            _grid.Items.Add(item);
        }
        _grid.EndUpdate();

        _status.Text = $"{rows.Count} of {_entries.Count} address(es); {_entries.Sum(e => e.Count)} total use(s). " +
                       "Double-click a row to jump to its first use.";
    }

    private void ChooseCurrent()
    {
        if (_grid.SelectedItems.Count == 0) return;
        if (_grid.SelectedItems[0].Tag is CrossRefEntry { Usages.Count: > 0 } entry)
        {
            ChosenUsage = entry.Usages[0];
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}