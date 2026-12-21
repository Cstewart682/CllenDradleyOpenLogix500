using OpenLogix.Core.Instructions;

namespace OpenLogix.App;

/// <summary>
/// Instruction picker: choose an executable instruction and fill its operands.
/// Also used in "edit" mode (prefilled with an existing instruction's operands).
/// </summary>
public sealed class InstructionPickerForm : Form
{
    public InstructionDef? Chosen { get; private set; }
    public string[] Operands { get; private set; } = Array.Empty<string>();

    private readonly List<InstructionDef> _defs = new();
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Left,
        Width = 330,
        IntegralHeight = false,
        Font = new Font("Segoe UI", 9F),
    };

    private readonly Label _desc = new()
    {
        AutoSize = true,
        MaximumSize = new Size(300, 0),
        ForeColor = Color.FromArgb(0, 51, 128),
        Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
    };

    private readonly FlowLayoutPanel _operandRows = new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoSize = true,
        Top = 60,
        Left = 16,
        Width = 320,
    };

    private readonly Label _error = new()
    {
        AutoSize = true,
        ForeColor = Color.Firebrick,
        Visible = false,
    };

    private readonly List<(OperandDef Def, TextBox Box)> _rows = new();
    private readonly ToolTip _tip = new();
    private readonly string[]? _prefillOperands;

    public InstructionPickerForm()
    {
        BuildShell();
    }

    /// <summary>Edit mode: preselect <paramref name="existing"/> and prefill its operands.</summary>
    public InstructionPickerForm(InstructionDef existing, string[] currentOperands)
    {
        _prefillOperands = currentOperands;
        BuildShell();
        int idx = _defs.FindIndex(d => ReferenceEquals(d, existing));
        if (idx < 0)
            idx = _defs.FindIndex(d => d.Mnemonic == existing.Mnemonic);
        if (idx >= 0)
            _list.SelectedIndex = idx;
    }

    private void BuildShell()
    {
        Text = _prefillOperands is null ? "Insert Instruction" : "Edit Instruction";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(680, 430);
        MinimumSize = new Size(680, 430);
        Font = new Font("Segoe UI", 9F);

        // Left: instruction list (executable only, grouped by category).
        var all = InstructionCatalog.All.Where(d => d.Executable)
            .OrderBy(d => d.Category, StringComparer.Ordinal)
            .ThenBy(d => d.Mnemonic, StringComparer.Ordinal)
            .ToList();
        string? lastCategory = null;
        foreach (var def in all)
        {
            if (def.Category != lastCategory)
            {
                _list.Items.Add($"── {def.Category} ──");
                lastCategory = def.Category;
            }
            _defs.Add(def);
            _list.Items.Add($"    {def.Mnemonic,-4}  {def.Name}");
        }
        _list.SelectedIndexChanged += (_, _) => OnListSelected();

        // Right: details.
        var right = new Panel { Left = 336, Top = 0, Width = 344, Height = ClientSize.Height };
        _desc.Left = 0;
        _desc.Top = 8;
        _operandRows.Top = 44;
        right.Controls.Add(_desc);
        right.Controls.Add(_operandRows);
        Controls.Add(right);

        // Bottom bar.
        var ok = new Button { Text = "OK", Left = 420, Top = 392, Width = 90, DialogResult = DialogResult.None };
        var cancel = new Button { Text = "Cancel", Left = 520, Top = 392, Width = 90, DialogResult = DialogResult.Cancel };
        _error.Left = 16;
        _error.Top = 398;
        ok.Click += OnOk;
        Controls.AddRange(new Control[] { _list, ok, cancel, _error });
        AcceptButton = ok;
        CancelButton = cancel;
    }

    /// <summary>Map the list selection to a def index, skipping interleaved category header rows.</summary>
    private int ResolveSelectedDefIndex()
    {
        if (_list.SelectedIndex < 0) return -1;
        for (int i = 0, di = 0; i < _list.Items.Count; i++)
        {
            if (_list.Items[i] is string s && s.StartsWith("──"))
                continue; // category header — not a selectable def
            if (i == _list.SelectedIndex)
                return di < _defs.Count ? di : -1;
            di++;
        }
        return -1;
    }

    private void OnListSelected()
    {
        _error.Visible = false;
        int defIndex = ResolveSelectedDefIndex();
        if (defIndex < 0) return;

        var def = _defs[defIndex];
        _desc.Text = $"{def.Mnemonic} — {def.Name}";
        BuildOperandRows(def);
    }

    private void BuildOperandRows(InstructionDef def)
    {
        _operandRows.Controls.Clear();
        _rows.Clear();

        if (def.Operands.Count == 0)
        {
            _operandRows.Controls.Add(new Label { Text = "(no operands)", AutoSize = true, ForeColor = SystemColors.GrayText });
            return;
        }

        for (int i = 0; i < def.Operands.Count; i++)
        {
            var op = def.Operands[i];
            var row = new Panel { Width = 320, Height = 30, Margin = new Padding(0, 2, 0, 2) };

            var lbl = new Label
            {
                Text = $"{i + 1}. {op.Name}",
                Left = 0,
                Top = 5,
                Width = 120,
                AutoSize = false,
                ForeColor = SystemColors.ControlText,
            };
            _tip.SetToolTip(lbl, Hint(op.Kind));

            var box = new TextBox { Left = 126, Top = 2, Width = 190, Text = Prefill(op, i) };

            row.Controls.Add(lbl);
            row.Controls.Add(box);
            _operandRows.Controls.Add(row);
            _rows.Add((op, box));
        }
    }

    private string Prefill(OperandDef op, int i)
    {
        if (_prefillOperands is not null && i < _prefillOperands.Length)
            return _prefillOperands[i];
        if (op.DefaultValue is not null)
            return op.DefaultValue;
        return op.Kind switch
        {
            OperandKind.TimeBase => ".01",
            OperandKind.Constant => "1",
            OperandKind.TimerElement => "T4:0",
            OperandKind.CounterElement => "C5:0",
            OperandKind.BitAddress => "B3:0/0",
            OperandKind.WordAddress => "N7:0",
            OperandKind.WordAddressOrConstant => "N7:0",
            OperandKind.FileAddress => "#N7:0",
            OperandKind.LabelOrFileNumber => "0",
            OperandKind.Mask => "0xFF",
            OperandKind.StringFileElement => "ST14:0",
            _ => "",
        };
    }

    private void OnOk(object? sender, EventArgs e)
    {
        _error.Visible = false;

        int defIndex = ResolveSelectedDefIndex();
        if (defIndex < 0)
        {
            _error.Text = "Select an instruction from the list.";
            _error.Visible = true;
            return;
        }
        var def = _defs[defIndex];

        foreach (var (op, box) in _rows)
        {
            if (op.Required && string.IsNullOrWhiteSpace(box.Text))
            {
                _error.Text = $"Operand '{op.Name}' is required.";
                _error.Visible = true;
                box.Focus();
                return;
            }
        }

        Chosen = def;
        Operands = _rows.Select(r => r.Box.Text.Trim()).ToArray();
        DialogResult = DialogResult.OK;
        Close();
    }

    private static string Hint(OperandKind k) => k switch
    {
        OperandKind.BitAddress => "Bit address — e.g. I:0/0, B3:1/4, N7:2.3",
        OperandKind.WordAddress => "Word address — e.g. N7:10, B3:2, T4:7.ACC",
        OperandKind.WordAddressOrConstant => "Word address or constant — e.g. N7:10 or 2500",
        OperandKind.FileAddress => "File address — e.g. #N7:0, #B3:5",
        OperandKind.Constant => "Integer constant (e.g. 100). Presets up to 32767.",
        OperandKind.Mask => "16-bit mask — e.g. 0xFF00 or 65280",
        OperandKind.TimerElement => "Timer element — e.g. T4:7",
        OperandKind.CounterElement => "Counter element — e.g. C5:2",
        OperandKind.TimeBase => "Time base in seconds — e.g. .01, .1, 1.0",
        OperandKind.LabelOrFileNumber => "JMP/LBL: label number; JSR/SBR: subroutine number",
        OperandKind.StringFileElement => "Data file element — e.g. ST14:0",
        OperandKind.Text => "Free text",
        _ => "",
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _list.Dispose();
        }
        base.Dispose(disposing);
    }
}