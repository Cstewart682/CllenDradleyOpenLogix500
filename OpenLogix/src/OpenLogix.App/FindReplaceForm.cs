using OpenLogix.Core.Editing;
using OpenLogix.Core.Ladder;

namespace OpenLogix.App;

/// <summary>
/// Find / Replace dialog for ladder text (RSLogix Micro "Find/Replace", help 199566 / 212254).
/// Searches instruction mnemonics, operands and comments across the loaded programs. The results
/// list is the navigation surface: double-click (or Enter) on a result to jump to it; Replace and
/// Replace All edit operands in place and re-run the search.
/// </summary>
public sealed class FindReplaceForm : Form
{
    private readonly IReadOnlyList<LadderProgram> _programs;
    private readonly List<SearchMatch> _matches = new();
    private int _cursor = -1;

    private readonly TextBox _findBox = new() { Left = 96, Top = 12, Width = 250 };
    private readonly ComboBox _scopeBox = new() { Left = 356, Top = 11, Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _replaceBox = new() { Left = 96, Top = 44, Width = 250 };
    private readonly ListView _results = new()
    {
        Left = 12, Top = 80, Width = 494, Height = 210,
        View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
    };
    private readonly Label _status = new() { Left = 12, Top = 296, Width = 494, AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly Button _findNext = new() { Text = "Find Next", Left = 250, Top = 322, Width = 90 };
    private readonly Button _replace = new() { Text = "Replace", Left = 346, Top = 322, Width = 80 };
    private readonly Button _replaceAll = new() { Text = "Replace All", Left = 432, Top = 322, Width = 90 };

    /// <summary>The match the user chose to navigate to; set when the dialog is accepted with OK.</summary>
    public SearchMatch? ChosenMatch { get; private set; }

    public FindReplaceForm(IReadOnlyList<LadderProgram> programs, string? initialText)
    {
        _programs = programs;
        Text = "Find / Replace";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(518, 358);
        Font = new Font("Segoe UI", 9F);

        Controls.Add(new Label { Text = "Find what:", Left = 12, Top = 15, AutoSize = true });
        Controls.Add(_findBox);
        Controls.Add(new Label { Text = "Search in:", Left = 356, Top = 15, AutoSize = true });
        _scopeBox.Items.AddRange(new object[] { "Everything", "Instructions", "Operands", "Comments" });
        _scopeBox.SelectedIndex = 0;
        Controls.Add(_scopeBox);
        Controls.Add(new Label { Text = "Replace with:", Left = 12, Top = 47, AutoSize = true });
        Controls.Add(_replaceBox);

        _results.Columns.Add("Location", 150);
        _results.Columns.Add("Field", 110);
        _results.Columns.Add("Text", 220);
        _results.DoubleClick += (_, _) => ChooseCurrent();
        Controls.Add(_results);
        Controls.Add(_status);
        Controls.Add(_findNext);
        Controls.Add(_replace);
        Controls.Add(_replaceAll);

        var close = new Button { Text = "Close", Left = 12, Top = 322, Width = 90, DialogResult = DialogResult.Cancel };
        Controls.Add(close);
        CancelButton = close;

        _findNext.Click += (_, _) => FindNext();
        _replace.Click += (_, _) => ReplaceCurrent();
        _replaceAll.Click += (_, _) => ReplaceAll();

        if (!string.IsNullOrEmpty(initialText))
        {
            _findBox.Text = initialText;
            _findBox.Select(_findBox.Text.Length, 0);
        }
        AcceptButton = _findNext;
    }

    private SearchScope Scope => _scopeBox.SelectedIndex switch
    {
        1 => SearchScope.Instructions,
        2 => SearchScope.Operands,
        3 => SearchScope.Comments,
        _ => SearchScope.All,
    };

    private void FindNext()
    {
        string text = _findBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _status.Text = "Type something to find.";
            return;
        }

        _matches.Clear();
        _matches.AddRange(LadderSearch.Find(_programs, text, Scope));
        _cursor = -1;

        if (_matches.Count == 0)
        {
            _results.Items.Clear();
            _status.Text = $"No matches for \"{text}\".";
            return;
        }

        // Advance to the next match, wrapping to the first.
        _cursor = (_cursor + 1) % _matches.Count;
        PopulateResults();
        _status.Text = $"Match {_cursor + 1} of {_matches.Count} for \"{text}\" — double-click to go there.";
    }

    private void PopulateResults()
    {
        _results.BeginUpdate();
        _results.Items.Clear();
        for (int i = 0; i < _matches.Count; i++)
        {
            var m = _matches[i];
            string location = m.RungIndex >= 0 ? $"{m.ProgramName}  rung {m.RungNumber}" : m.ProgramName;
            var item = new ListViewItem(location) { Tag = m };
            item.SubItems.Add(FieldName(m.Field));
            item.SubItems.Add(m.MatchedText);
            _results.Items.Add(item);
        }
        _results.EndUpdate();
        if (_cursor >= 0 && _cursor < _results.Items.Count)
        {
            _results.Items[_cursor].Selected = true;
            _results.Items[_cursor].EnsureVisible();
        }
    }

    private static string FieldName(SearchField f) => f switch
    {
        SearchField.Mnemonic => "Instruction",
        SearchField.Operand => "Operand",
        SearchField.RungComment => "Rung comment",
        SearchField.ProgramComment => "Program comment",
        _ => f.ToString(),
    };

    private void ChooseCurrent()
    {
        if (_results.SelectedItems.Count == 0) return;
        ChosenMatch = _results.SelectedItems[0].Tag as SearchMatch;
        if (ChosenMatch is not null)
        {
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    private void ReplaceCurrent()
    {
        if (_cursor < 0 || _cursor >= _matches.Count)
        {
            _status.Text = "Run a find first, then select a match to replace.";
            return;
        }
        var m = _matches[_cursor];
        string newText = _replaceBox.Text;
        int changed = 0;
        if (m.Field == SearchField.Operand && m.ElementIndex >= 0)
        {
            var program = _programs.FirstOrDefault(p => p.Name == m.ProgramName);
            if (program is not null && m.RungIndex >= 0 && m.RungIndex < program.Rungs.Count)
            {
                var rung = program.Rungs[m.RungIndex];
                if (m.ElementIndex < rung.Elements.Count && rung.Elements[m.ElementIndex].Instruction is { } inst)
                {
                    for (int o = 0; o < inst.Operands.Count; o++)
                    {
                        if (inst.Operands[o].Contains(m.MatchedText, StringComparison.OrdinalIgnoreCase))
                        {
                            inst.Operands[o] = inst.Operands[o].Replace(m.MatchedText, newText, StringComparison.OrdinalIgnoreCase);
                            changed++;
                        }
                    }
                }
            }
        }

        if (changed == 0)
        {
            _status.Text = "Only operand matches can be replaced here; re-run Find for the next one.";
            return;
        }

        // Re-run the search so the list reflects the change, then step past this position.
        string text = _findBox.Text;
        _matches.Clear();
        _matches.AddRange(LadderSearch.Find(_programs, text, Scope));
        _cursor = Math.Min(_cursor, Math.Max(0, _matches.Count - 1));
        PopulateResults();
        _status.Text = changed == 1 ? "Replaced 1 operand." : $"Replaced {changed} operands.";
    }

    private void ReplaceAll()
    {
        string text = _findBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _status.Text = "Type something to find first.";
            return;
        }
        int n = LadderSearch.ReplaceOperands(_programs, text, _replaceBox.Text);
        _status.Text = n == 0
            ? "No operand matches to replace."
            : $"Replaced {n} operand(s). Run Find Next to re-scan.";
        _matches.Clear();
        _cursor = -1;
        _results.Items.Clear();
    }
}