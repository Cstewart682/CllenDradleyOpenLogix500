using OpenLogix.Core;
using OpenLogix.Core.Editing;
using OpenLogix.Core.Execution;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.App;

/// <summary>
/// Custom-drawn ladder canvas: power rails, rungs, branch structures, instruction symbols,
/// online state coloring, and in-place editing (insert/delete/move, branch tokens, comments).
/// Layout is a pure function of the rung tree; paint walks the same tree, so hit regions
/// and visuals never drift apart.
/// </summary>
public sealed class LadderCanvas : ScrollableControl
{
    // ---- geometry constants ---------------------------------------------------------------
    private const int RowH = 60;          // symbol row height
    private const int ContactW = 80;
    private const int CoilW = 80;
    private const int BoxW = 116;
    private const int TextW = 68;
    private const int Gap = 16;           // rail segment between elements
    private const int ConnW = 24;         // branch stub length (bar to leg)
    private const int LeftMargin = 52;    // rung numbers + power rail live left of this
    private const int RightMargin = 28;
    private const int TopPad = 20;
    private const int BottomPad = 28;
    private const int RungGap = 14;
    private const int TokenPad = 20;      // extra space above rungs containing branch tokens
    private const int CommentH = 20;
    private const int RailX = 34;

    // ---- colors ---------------------------------------------------------------------------
    private static readonly Color OffColor = Color.Black;
    private static readonly Color OnColor = Color.FromArgb(0, 130, 0);
    private static readonly Color OnFill = Color.FromArgb(212, 255, 212);
    private static readonly Color RungTrueFill = Color.FromArgb(240, 250, 240);
    private static readonly Color SelBorder = Color.FromArgb(0, 90, 200);
    private static readonly Color SelFill = Color.FromArgb(224, 236, 252);
    private static readonly Color BoxText = Color.FromArgb(0, 51, 128);
    private static readonly Color RailColor = Color.FromArgb(70, 70, 70);

    // ---- cached brushes/pens/fonts ----------------------------------------------------------
    private readonly Pen _railPen = new(RailColor, 1.5f);
    private readonly SolidBrush _bGray = new(Color.Gray);
    private readonly SolidBrush _bDimGray = new(Color.DimGray);
    private readonly SolidBrush _bBoxText = new(BoxText);
    private readonly SolidBrush _bSelText = new(SelBorder);
    private readonly SolidBrush _bWhite = new(Color.White);
    private readonly SolidBrush _bOnFill = new(OnFill);
    private readonly SolidBrush _bSelFill = new(SelFill);
    private readonly Font _fMnemonic = new("Segoe UI", 9F, FontStyle.Bold);
    private readonly Font _fOperand = new("Segoe UI", 7F);
    private readonly Font _fText = new("Segoe UI", 9.5F, FontStyle.Bold);
    private readonly Font _fSmall = new("Segoe UI", 8F);
    private readonly Font _fToken = new("Segoe UI", 7F);
    private readonly Font _fComment = new("Segoe UI", 8.5F, FontStyle.Italic);

    // ---- layout tree ------------------------------------------------------------------------
    private abstract class LNode;

    private sealed class LInst : LNode
    {
        public required RungElement Element { get; init; }
    }

    private sealed class LBranch : LNode
    {
        public required RungElement StartToken { get; init; }
        public readonly List<RungElement> NextTokens = new();
        public RungElement? EndToken { get; set; }
        public readonly List<List<LNode>> Legs = new();
    }

    private sealed class RungLayout
    {
        public required Rung Rung { get; init; }
        public List<LNode> Nodes { get; set; } = new();
        public int Y;
        public int Height;    // total (elements + comment)
        public int ContentH;  // element area only
    }

    private readonly record struct HitRegion(RungElement Element, Rectangle Bounds, int RungIndex);

    // ---- state --------------------------------------------------------------------------------
    private Project? _project;
    private LadderProgram? _program;
    private Scanner? _scanner;
    private readonly List<RungLayout> _layouts = new();
    private readonly List<HitRegion> _hits = new();

    /// <summary>Zoom factor applied to all ladder geometry (1.0 = 100%). Clamped to 40%–300%.</summary>
    private float _zoom = 1.0f;
    public float Zoom => _zoom;
    private int _selRung = -1;
    private int _selElem = -1;   // index into rung.Elements; -1 = rung-level selection
    private int _contentWidth = 800;
    private int _contentHeight = 400;

    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _miInsert, _miEditOp, _miComment, _miDelete;
    private readonly ToolStripMenuItem _miBst, _miNxb, _miBnd, _miAddRung, _miUp, _miDown;
    private readonly ToolStripMenuItem _miCopy, _miCut, _miPaste, _miCopyInst, _miPasteInst;

    /// <summary>Raised after any structural ladder edit (form marks the project dirty).</summary>
    public event EventHandler? ProgramEdited;

    /// <summary>
    /// Undo/redo history the form attaches to this canvas. When set, every structural edit is
    /// snapshotted before it is applied and recorded afterwards, so both the menu/toolbar and the
    /// right-click menu edits are undoable. Null disables undo recording (e.g. in headless use).
    /// </summary>
    public LadderUndoManager? Undo { get; set; }

    /// <summary>Pre-edit snapshot captured by <see cref="BeginEdit"/>; recorded in <see cref="AfterEdit"/>.</summary>
    private LadderSnapshot? _pendingBefore;

    /// <summary>True when a rung (not just an element) is currently selected — gates Copy/Cut.</summary>
    public bool HasRungSelection =>
        _program is not null && _selRung >= 0 && _selRung < _program.Rungs.Count;

    public LadderCanvas()
    {
        DoubleBuffered = true;
        BackColor = Color.White;
        AutoScroll = true;
        TabStop = true;

        _contextMenu = new ContextMenuStrip();
        _miInsert = Menu("Insert Instruction…", (_, _) => InsertInstructionAtSelection());
        _miEditOp = Menu("Edit Operand…", (_, _) => EditSelectedOperand());
        _miComment = Menu("Rung Comment…", (_, _) => EditRungComment());
        _contextMenu.Items.Add(new ToolStripSeparator());
        _miCopy = Menu("Copy Rung", (_, _) => CopySelectedRung());
        _miCut = Menu("Cut Rung", (_, _) => CutSelectedRung());
        _miPaste = Menu("Paste Rung(s)", (_, _) => PasteRungs());
        _contextMenu.Items.Add(new ToolStripSeparator());
        _miCopyInst = Menu("Copy Instruction", (_, _) => CopySelectedInstruction());
        _miPasteInst = Menu("Paste Instruction", (_, _) => PasteInstruction());
        _contextMenu.Items.Add(new ToolStripSeparator());
        _miDelete = Menu("Delete", (_, _) => DeleteSelected());
        _contextMenu.Items.Add(new ToolStripSeparator());
        Menu("Insert Branch (BST…BND)", (_, _) => InsertBranchPair());
        _miBst = Menu("Insert BST", (_, _) => InsertBranchToken(ElementRole.BranchStart));
        _miNxb = Menu("Insert NXB", (_, _) => InsertBranchToken(ElementRole.NextBranch));
        _miBnd = Menu("Insert BND", (_, _) => InsertBranchToken(ElementRole.BranchEnd));
        _contextMenu.Items.Add(new ToolStripSeparator());
        _miAddRung = Menu("Add Rung", (_, _) => AddRung());
        _miUp = Menu("Move Rung Up", (_, _) => MoveRung(-1));
        _miDown = Menu("Move Rung Down", (_, _) => MoveRung(1));
        ContextMenuStrip = _contextMenu;
        _contextMenu.Opening += (_, _) => UpdateMenuState();

        UpdateMenuState();
    }

    private ToolStripMenuItem Menu(string text, EventHandler handler)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += handler;
        _contextMenu.Items.Add(item);
        return item;
    }

    // ---- public API: model binding -----------------------------------------------------------

    public void SetProject(Project? project)
    {
        _project = project;
        ShowProgram(project?.MainProgram);
    }

    public void ShowProgram(LadderProgram? program)
    {
        _program = program;
        _selRung = -1;
        _selElem = -1;
        Relayout();
    }

    public void SetScanner(Scanner? scanner)
    {
        _scanner = scanner;
        Invalidate();
    }

    public bool TryGetSelectedInstruction(out Rung rung, out int elemIndex, out Instruction inst)
    {
        rung = null!;
        elemIndex = -1;
        inst = null!;
        if (_program is null || _selRung < 0 || _selRung >= _program.Rungs.Count) return false;
        var r = _program.Rungs[_selRung];
        if (_selElem < 0 || _selElem >= r.Elements.Count) return false;
        var el = r.Elements[_selElem];
        if (el.Instruction is null) return false;
        rung = r;
        elemIndex = _selElem;
        inst = el.Instruction;
        return true;
    }

    /// <summary>The program currently displayed (null when no project is loaded).</summary>
    public LadderProgram? CurrentProgram => _program;

    /// <summary>First operand of the selected instruction, for pre-filling Find; empty when none.</summary>
    public string GetSelectedOperandText() =>
        TryGetSelectedInstruction(out _, out _, out var inst) && inst.Operands.Count > 0
            ? inst.Operands[0] : "";

    // ---- public API: editing (also used by the form's menus/toolbar) ---------------------------

    public void InsertInstructionAtSelection()
    {
        BeginEdit();
        var rung = CurrentRung() ?? CreateRung();
        using var dlg = new InstructionPickerForm();
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen is null) return;

        var el = new RungElement(new Instruction(dlg.Chosen, dlg.Operands));
        int pos = _selElem >= 0 ? _selElem + 1 : rung.Elements.Count;
        pos = Math.Clamp(pos, 0, rung.Elements.Count);
        rung.Elements.Insert(pos, el);

        _selRung = _program?.Rungs.IndexOf(rung) ?? _selRung;
        _selElem = pos;
        AfterEdit();
    }

    public void EditSelectedOperand()
    {
        BeginEdit();
        if (!TryGetSelectedInstruction(out var rung, out var idx, out var inst)) return;
        using var dlg = new InstructionPickerForm(inst.Def, inst.Operands.ToArray());
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Chosen is not null)
        {
            rung.Elements[idx] = new RungElement(new Instruction(dlg.Chosen, dlg.Operands));
            AfterEdit();
        }
    }

    public void EditRungComment()
    {
        BeginEdit();
        var rung = CurrentRung();
        if (rung is null) return;

        using var dlg = new Form
        {
            Text = "Rung Comment",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(440, 110),
        };
        var box = new TextBox { Left = 12, Top = 12, Width = 416, Text = rung.Comment };
        var ok = new Button { Text = "OK", Left = 240, Top = 66, Width = 85, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 335, Top = 66, Width = 85, DialogResult = DialogResult.Cancel };
        dlg.Controls.AddRange(new Control[] { box, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            rung.Comment = box.Text.Trim();
            AfterEdit();
        }
    }

    public void DeleteSelected()
    {
        BeginEdit();
        if (_program is null || _selRung < 0 || _selRung >= _program.Rungs.Count) return;
        var rung = _program.Rungs[_selRung];

        if (_selElem >= 0 && _selElem < rung.Elements.Count)
        {
            rung.Elements.RemoveAt(_selElem);
            _selElem = Math.Min(_selElem, rung.Elements.Count - 1);
        }
        else if (_selElem < 0)
        {
            _program.Rungs.RemoveAt(_selRung);
            _selRung = Math.Min(_selRung, _program.Rungs.Count - 1);
        }
        AfterEdit();
    }

    public void InsertBranchPair()
    {
        BeginEdit();
        var rung = CurrentRung() ?? CreateRung();
        int pos = _selElem >= 0 ? _selElem + 1 : rung.Elements.Count;
        pos = Math.Clamp(pos, 0, rung.Elements.Count);
        rung.Elements.Insert(pos, RungElement.Bst());
        rung.Elements.Insert(pos + 1, RungElement.Bnd());
        _selRung = _program?.Rungs.IndexOf(rung) ?? _selRung;
        _selElem = pos;
        AfterEdit();
    }

    public void InsertBranchToken(ElementRole role)
    {
        BeginEdit();
        var rung = CurrentRung() ?? CreateRung();
        int pos = _selElem >= 0 ? _selElem + 1 : rung.Elements.Count;
        pos = Math.Clamp(pos, 0, rung.Elements.Count);
        var token = role switch
        {
            ElementRole.BranchStart => RungElement.Bst(),
            ElementRole.NextBranch => RungElement.Nxb(),
            _ => RungElement.Bnd(),
        };
        rung.Elements.Insert(pos, token);
        _selRung = _program?.Rungs.IndexOf(rung) ?? _selRung;
        _selElem = pos;
        AfterEdit();
    }

    public void AddRung()
    {
        BeginEdit();
        if (_program is null) return;
        var rung = CreateRung();
        _selRung = _program.Rungs.IndexOf(rung);
        _selElem = -1;
        AfterEdit();
    }

    public void MoveRung(int delta)
    {
        BeginEdit();
        if (_program is null || _selRung < 0) return;
        int j = _selRung + delta;
        if (j < 0 || j >= _program.Rungs.Count) return;
        (_program.Rungs[_selRung], _program.Rungs[j]) = (_program.Rungs[j], _program.Rungs[_selRung]);
        _selRung = j;
        AfterEdit();
    }

    public void DeleteRung()
    {
        BeginEdit();
        if (_program is null || _selRung < 0 || _selRung >= _program.Rungs.Count) return;
        _program.Rungs.RemoveAt(_selRung);
        _selRung = Math.Min(_selRung, _program.Rungs.Count - 1);
        _selElem = -1;
        AfterEdit();
    }

    // ---- undo/redo + clipboard + navigation (backed by OpenLogix.Core.Editing) -----------------

    /// <summary>Captures the editable structure of the program currently shown (for undo).</summary>
    public LadderSnapshot? CaptureLadderSnapshot() => _program is null ? null : LadderSnapshot.Capture(_program);

    /// <summary>
    /// Applies a snapshot in place and re-renders. Raises <see cref="ProgramEdited"/> so the form
    /// marks the project dirty — an undo/redo is a model change, just like a typed edit.
    /// </summary>
    public void RestoreLadderSnapshot(LadderSnapshot snapshot)
    {
        if (_program is null || !string.Equals(snapshot.ProgramName, _program.Name, StringComparison.Ordinal)) return;
        snapshot.Restore(_program);
        for (int i = 0; i < _program.Rungs.Count; i++)
            _program.Rungs[i].Number = i;
        if (_selRung >= _program.Rungs.Count) _selRung = _program.Rungs.Count - 1;
        _selElem = -1;
        Relayout();
        UpdateMenuState();
        ProgramEdited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies the selected rung (deep clone) to the editor clipboard.</summary>
    public bool CopySelectedRung()
    {
        if (_program is null || _selRung < 0 || _selRung >= _program.Rungs.Count) return false;
        LadderClipboard.Copy(_program.Rungs, _selRung, 1);
        return true;
    }

    /// <summary>Cuts the selected rung: copies it to the clipboard, then deletes it.</summary>
    public bool CutSelectedRung()
    {
        if (!CopySelectedRung()) return false;
        DeleteRung();
        return true;
    }

    /// <summary>Pastes the clipboard rungs after the selected rung (or appends). Returns the count pasted.</summary>
    public int PasteRungs()
    {
        BeginEdit();
        if (_program is null || !LadderClipboard.HasContents) return 0;
        int at = _selRung >= 0 ? _selRung + 1 : _program.Rungs.Count;
        int n = LadderClipboard.Paste(_program, at);
        if (n > 0)
        {
            _selRung = Math.Min(at, _program.Rungs.Count - 1);
            _selElem = -1;
            AfterEdit();
        }
        return n;
    }

    /// <summary>Copies the selected instruction (deep clone) to the instruction clipboard.</summary>
    public bool CopySelectedInstruction()
    {
        if (!TryGetSelectedInstruction(out _, out _, out var inst)) return false;
        LadderClipboard.CopyInstruction(inst);
        return true;
    }

    /// <summary>Inserts a clone of the clipboard instruction after the selected element. Returns true if pasted.</summary>
    public bool PasteInstruction()
    {
        BeginEdit();
        if (_program is null || !LadderClipboard.HasInstruction) return false;
        var clone = LadderClipboard.GetInstructionClone();
        if (clone is null) return false;
        var rung = CurrentRung();
        if (rung is null) { _pendingBefore = null; return false; }
        int pos = _selElem >= 0 ? _selElem + 1 : rung.Elements.Count;
        pos = Math.Clamp(pos, 0, rung.Elements.Count);
        rung.Elements.Insert(pos, new RungElement(clone));
        _selRung = _program.Rungs.IndexOf(rung);
        _selElem = pos;
        AfterEdit();
        return true;
    }

    /// <summary>Selects a rung/element and scrolls it into view (used by Find, Go To, cross-reference).</summary>
    public void NavigateTo(int rungIndex, int elemIndex = -1)
    {
        if (_program is null || rungIndex < 0 || rungIndex >= _program.Rungs.Count) return;
        _selRung = rungIndex;
        _selElem = elemIndex;
        if (elemIndex >= 0 && elemIndex >= _program.Rungs[rungIndex].Elements.Count)
            _selElem = -1;
        ScrollRungIntoView(rungIndex);
        UpdateMenuState();
        Invalidate();
    }

    private void ScrollRungIntoView(int rungIndex)
    {
        if (rungIndex < 0 || rungIndex >= _layouts.Count) return;
        var rl = _layouts[rungIndex];
        int targetY = Math.Max(0, (int)((rl.Y - RowH) * _zoom));
        int maxY = Math.Max(0, (int)(_contentHeight * _zoom) - ClientSize.Height);
        targetY = Math.Min(targetY, maxY);
        AutoScrollPosition = new Point(AutoScrollPosition.X, -targetY);
    }

    // ---- editing helpers ---------------------------------------------------------------------

    private Rung? CurrentRung()
    {
        if (_program is null || _program.Rungs.Count == 0) return null;
        if (_selRung >= 0 && _selRung < _program.Rungs.Count) return _program.Rungs[_selRung];
        return _program.Rungs[0];
    }

    private Rung CreateRung()
    {
        if (_program is null) throw new InvalidOperationException("No project loaded.");
        _program.Rungs.Add(new Rung());
        _selRung = _program.Rungs.Count - 1;
        _selElem = -1;
        return _program.Rungs[^1];
    }

    /// <summary>
    /// Captures the pre-edit snapshot at the start of a structural edit. Recorded by
    /// <see cref="AfterEdit"/> only if the edit actually changed the model, so dialog cancellations
    /// and no-op attempts never pollute the undo history.
    /// </summary>
    private void BeginEdit() => _pendingBefore = _program is null ? null : LadderSnapshot.Capture(_program);

    private void RecordUndoIfNeeded()
    {
        var before = _pendingBefore;
        _pendingBefore = null;
        if (before is null || Undo is null || _program is null) return;
        var after = LadderSnapshot.Capture(_program);
        if (before.Signature() != after.Signature())
            Undo.Record(before);
    }

    private void AfterEdit()
    {
        if (_program is not null)
            for (int i = 0; i < _program.Rungs.Count; i++)
                _program.Rungs[i].Number = i;
        RecordUndoIfNeeded();
        Relayout();
        UpdateMenuState();
        ProgramEdited?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateMenuState()
    {
        bool hasProgram = _program is not null;
        bool hasRung = hasProgram && _selRung >= 0 && _selRung < _program!.Rungs.Count;
        bool hasElem = hasRung && _selElem >= 0 && _selElem < _program!.Rungs[_selRung].Elements.Count;
        bool isInstr = hasElem && _program!.Rungs[_selRung].Elements[_selElem].Instruction is not null;

        _miInsert.Enabled = hasProgram;
        _miEditOp.Enabled = isInstr;
        _miComment.Enabled = hasRung || hasProgram;
        _miCopy.Enabled = hasRung;
        _miCut.Enabled = hasRung;
        _miPaste.Enabled = hasProgram && LadderClipboard.HasContents;
        _miCopyInst.Enabled = isInstr;
        _miPasteInst.Enabled = hasProgram && LadderClipboard.HasInstruction;
        _miDelete.Enabled = hasElem || hasRung;
        _miBst.Enabled = hasProgram;
        _miNxb.Enabled = hasProgram;
        _miBnd.Enabled = hasProgram;
        _miAddRung.Enabled = hasProgram;
        _miUp.Enabled = hasRung && _selRung > 0;
        _miDown.Enabled = hasRung && _selRung < _program!.Rungs.Count - 1;
    }

    // ---- layout ------------------------------------------------------------------------------

    private static List<LNode> ParseRung(Rung rung)
    {
        var root = new List<LNode>();
        var frames = new Stack<List<LNode>>();   // flows paused by an open branch
        var branches = new Stack<LBranch>();     // open branch groups
        var current = root;

        foreach (var el in rung.Elements)
        {
            switch (el.Role)
            {
                case ElementRole.BranchStart:
                    var b = new LBranch { StartToken = el };
                    current.Add(b);
                    frames.Push(current);
                    branches.Push(b);
                    var leg0 = new List<LNode>();
                    b.Legs.Add(leg0);
                    current = leg0;
                    break;

                case ElementRole.NextBranch:
                    if (branches.Count > 0)
                    {
                        var br = branches.Peek();
                        br.NextTokens.Add(el);
                        var leg = new List<LNode>();
                        br.Legs.Add(leg);
                        current = leg;
                    }
                    // stray NXB outside any branch: token is ignored visually
                    break;

                case ElementRole.BranchEnd:
                    if (branches.Count > 0)
                    {
                        branches.Peek().EndToken = el;
                        branches.Pop();
                        if (frames.Count > 0) current = frames.Pop();
                    }
                    break;

                default:
                    if (el.Instruction is not null)
                        current.Add(new LInst { Element = el });
                    break;
            }
        }
        return root;
    }

    private static int SymbolWidth(InstructionDef def) => def.Mnemonic switch
    {
        "XIC" or "XIO" => ContactW,
        "OTE" or "OTL" or "OTU" => CoilW,
        "JMP" or "LBL" or "JSR" or "SBR" or "RET" or "END" or "SUS" or "TND" or "REF" or "MCR" => TextW,
        _ => BoxW,
    };

    private static bool IsTextInstruction(string mnemonic) => mnemonic
        is "JMP" or "LBL" or "JSR" or "SBR" or "RET" or "END" or "SUS" or "TND" or "REF" or "MCR";

    private static int NodeWidth(LNode n) => n switch
    {
        LInst i => SymbolWidth(i.Element.Instruction!.Def),
        LBranch b => 2 * ConnW + (b.Legs.Count > 0 ? b.Legs.Max(MeasureWidth) : 0),
        _ => 0,
    };

    private static int MeasureWidth(List<LNode> nodes) =>
        nodes.Count == 0 ? 0 : nodes.Sum(NodeWidth) + Gap * (nodes.Count - 1);

    private static int NodeHeight(LNode n) => n switch
    {
        LBranch b => Math.Max(RowH, b.Legs.Sum(l => Math.Max(RowH, MeasureHeight(l)))),
        _ => RowH,
    };

    private static int MeasureHeight(List<LNode> nodes) =>
        nodes.Count == 0 ? RowH : nodes.Max(NodeHeight);

    private void Relayout()
    {
        _layouts.Clear();
        _hits.Clear();
        int y = TopPad;
        int maxW = 0;

        if (_program is not null)
        {
            foreach (var rung in _program.Rungs)
            {
                var nodes = ParseRung(rung);
                int contentH = Math.Max(RowH, MeasureHeight(nodes));
                bool hasComment = !string.IsNullOrEmpty(rung.Comment);
                int h = contentH + (hasComment ? CommentH : 0);
                int w = LeftMargin + MeasureWidth(nodes) + RightMargin;

                // Branch-token labels sit above the rung; reserve space for them so they
                // never collide with the previous rung's comment.
                bool hasTokens = rung.Elements.Any(e => e.IsBranchToken);
                if (hasTokens) y += TokenPad;

                _layouts.Add(new RungLayout { Rung = rung, Nodes = nodes, Y = y, Height = h, ContentH = contentH });
                y += h + RungGap;
                maxW = Math.Max(maxW, w);
            }
        }

        _contentWidth = Math.Max(maxW + 24, 720);
        _contentHeight = Math.Max(y + BottomPad, 200);
        // The scroll extent is the on-screen (scaled) size of the logical content.
        AutoScrollMinSize = new Size((int)(_contentWidth * _zoom), (int)(_contentHeight * _zoom));
        Invalidate();
    }

    // ---- painting ------------------------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
        g.ScaleTransform(_zoom, _zoom);
        _hits.Clear();

        if (_program is null)
        {
            g.DrawString("No program loaded.", _fSmall, _bGray, LeftMargin, TopPad);
            return;
        }
        if (_layouts.Count == 0)
        {
            g.DrawString("Empty program — right-click and choose “Add Rung”.", _fSmall, _bGray, LeftMargin, TopPad);
            return;
        }

        bool online = _scanner is not null;
        int railRight = _contentWidth - 18;
        var first = _layouts[0];
        var last = _layouts[^1];
        int firstCY = first.Y + first.ContentH / 2;
        int lastCY = last.Y + last.ContentH / 2;

        // Power rails.
        g.DrawLine(_railPen, RailX, firstCY, RailX, lastCY);
        g.DrawLine(_railPen, railRight, firstCY, railRight, lastCY);

        for (int i = 0; i < _layouts.Count; i++)
            DrawRung(g, _layouts[i], i, railRight, online);
    }

    private void DrawRung(Graphics g, RungLayout rl, int rungIndex, int railRight, bool online)
    {
        int cy = rl.Y + rl.ContentH / 2;
        bool rungSelected = _selRung == rungIndex && _selElem < 0;
        bool hasComment = !string.IsNullOrEmpty(rl.Rung.Comment);

        // Highlight true rungs and the selected rung.
        if (online && rl.Rung.RungTrue)
        {
            using var b = new SolidBrush(RungTrueFill);
            g.FillRectangle(b, RailX, rl.Y + 2, railRight - RailX, rl.ContentH - 4);
        }
        if (rungSelected)
        {
            using var p = new Pen(SelBorder, 1.5f);
            g.DrawRectangle(p, RailX - 3, rl.Y - 1, railRight - RailX + 6, (hasComment ? rl.ContentH : rl.Height) + 2);
        }

        // Rung number.
        g.DrawString(rl.Rung.Number.ToString(), _fSmall, _bGray, 6, cy - 7);

        // Left stub, elements, right stub.
        DrawRailSeg(g, RailX, cy, LeftMargin - RailX);
        int endX = DrawNodes(g, rl.Nodes, LeftMargin, cy, rungIndex);
        DrawRailSeg(g, endX, cy, railRight - endX);

        // Comment below the elements.
        if (hasComment)
            g.DrawString(rl.Rung.Comment, _fComment, _bGray, LeftMargin, rl.Y + rl.ContentH + 2);
    }

    private void DrawRailSeg(Graphics g, int x, int cy, int width)
    {
        if (width > 0)
            g.DrawLine(_railPen, x, cy, x + width, cy);
    }

    /// <summary>Draws a node list left-to-right; returns the x of the last drawn symbol's right edge.</summary>
    private int DrawNodes(Graphics g, List<LNode> nodes, int x, int cy, int rungIndex)
    {
        if (nodes.Count == 0) return x;

        for (int i = 0; i < nodes.Count; i++)
        {
            switch (nodes[i])
            {
                case LInst inst:
                    var def = inst.Element.Instruction!.Def;
                    int w = SymbolWidth(def);
                    var cell = new Rectangle(x, cy - RowH / 2, w, RowH);
                    DrawInstruction(g, inst.Element, def, cell);
                    _hits.Add(new HitRegion(inst.Element, cell, rungIndex));
                    if (i < nodes.Count - 1)
                        DrawRailSeg(g, x + w, cy, Gap);
                    x += w + Gap;
                    break;

                case LBranch b:
                    x = DrawBranch(g, b, x, cy, rungIndex) + Gap;
                    break;
            }
        }
        return x - Gap;
    }

    private int DrawBranch(Graphics g, LBranch b, int x, int cy, int rungIndex)
    {
        int legCount = b.Legs.Count;
        if (legCount == 0) return x;

        var legW = b.Legs.Select(MeasureWidth).ToList();
        var legH = b.Legs.Select(l => Math.Max(RowH, MeasureHeight(l))).ToList();
        int groupH = legH.Sum();
        int maxLegW = legW.Max();
        int top = cy - groupH / 2;
        int leftBar = x;
        int legX = x + ConnW;
        int rightBar = legX + maxLegW + ConnW;

        // Legs.
        int legY = top;
        int firstCY = 0, lastCY = 0;
        for (int i = 0; i < legCount; i++)
        {
            int legCY = legY + legH[i] / 2;
            if (i == 0) firstCY = legCY;
            lastCY = legCY;

            int endX = DrawNodes(g, b.Legs[i], legX, legCY, rungIndex);
            DrawRailSeg(g, leftBar, legCY, ConnW);          // bar -> leg
            DrawRailSeg(g, endX, legCY, rightBar - endX);   // leg -> bar
            legY += legH[i];
        }

        // Vertical bars spanning the outer legs.
        using (var p = new Pen(OffColor, 1.5f))
        {
            g.DrawLine(p, leftBar, firstCY, leftBar, lastCY);
            g.DrawLine(p, rightBar, firstCY, rightBar, lastCY);
        }

        // Token labels: small, gray, hit-testable anchors for BST/NXB/BND.
        DrawTokenLabel(g, b.StartToken, leftBar - 12, top - 15, rungIndex);
        for (int i = 1; i < legCount && i - 1 < b.NextTokens.Count; i++)
        {
            int legTop = top + legH.Take(i).Sum();
            DrawTokenLabel(g, b.NextTokens[i - 1], rightBar - 12, legTop - 15, rungIndex);
        }
        if (b.EndToken is not null)
            DrawTokenLabel(g, b.EndToken, rightBar - 12, lastCY + 4, rungIndex);

        return rightBar;
    }

    private void DrawTokenLabel(Graphics g, RungElement token, int x, int y, int rungIndex)
    {
        string text = token.Role switch
        {
            ElementRole.BranchStart => "BST",
            ElementRole.NextBranch => "NXB",
            _ => "BND",
        };
        bool selected = IsSelected(token);
        var sz = g.MeasureString(text, _fToken);
        var rect = new Rectangle(x - 2, y - 1, (int)sz.Width + 4, (int)sz.Height + 2);

        if (selected)
        {
            g.FillRectangle(_bSelFill, rect);
            using var p = new Pen(SelBorder);
            g.DrawRectangle(p, rect);
        }
        g.DrawString(text, _fToken, selected ? _bSelText : _bGray, x, y);
        _hits.Add(new HitRegion(token, rect, rungIndex));
    }

    private bool IsSelected(RungElement el)
    {
        if (_selRung < 0 || _selElem < 0 || _program is null) return false;
        if (_selRung >= _program.Rungs.Count) return false;
        var rung = _program.Rungs[_selRung];
        return _selElem < rung.Elements.Count && ReferenceEquals(rung.Elements[_selElem], el);
    }

    // ---- instruction symbols --------------------------------------------------------------------

    private void DrawInstruction(Graphics g, RungElement el, InstructionDef def, Rectangle cell)
    {
        bool on = _scanner is not null && _scanner.ElementStates.TryGetValue(el, out var st) && st;
        Color line = _scanner is null ? OffColor : (on ? OnColor : OffColor);

        if (IsSelected(el))
        {
            g.FillRectangle(_bSelFill, cell);
            using var p = new Pen(SelBorder, 1.5f);
            g.DrawRectangle(p, cell.X - 1, cell.Y - 1, cell.Width + 2, cell.Height + 2);
        }

        switch (def.Mnemonic)
        {
            case "XIC": DrawContact(g, cell, line, on, false); break;
            case "XIO": DrawContact(g, cell, line, on, true); break;
            case "OTE": DrawCoil(g, cell, line, on, null); break;
            case "OTL": DrawCoil(g, cell, line, on, "L"); break;
            case "OTU": DrawCoil(g, cell, line, on, "U"); break;
            default:
                if (IsTextInstruction(def.Mnemonic))
                    DrawTextInstruction(g, el.Instruction!, def, cell);
                else
                    DrawBoxInstruction(g, el.Instruction!, def, cell, line, on);
                break;
        }
    }

    private static void DrawContact(Graphics g, Rectangle cell, Color line, bool on, bool slash)
    {
        int cy = cell.Y + cell.Height / 2;
        int x1 = cell.X + 18, x2 = cell.Right - 18;
        int half = 14;
        using var pen = new Pen(line, 2f);

        if (on)
        {
            using var b = new SolidBrush(OnFill);
            g.FillRectangle(b, x1 + 1, cy - half, x2 - x1 - 1, half * 2);
        }
        g.DrawLine(pen, cell.X, cy, x1, cy);
        g.DrawLine(pen, x2, cy, cell.Right, cy);
        g.DrawLine(pen, x1, cy - half, x1, cy + half);
        g.DrawLine(pen, x2, cy - half, x2, cy + half);
        if (slash)
            g.DrawLine(pen, x1, cy + half, x2, cy - half);
    }

    private void DrawCoil(Graphics g, Rectangle cell, Color line, bool on, string? letter)
    {
        int cy = cell.Y + cell.Height / 2;
        const int r = 13;
        int cx = cell.X + cell.Width / 2;
        using var pen = new Pen(line, 2f);

        g.DrawLine(pen, cell.X, cy, cx - r, cy);
        g.DrawLine(pen, cx + r, cy, cell.Right, cy);
        if (on)
            g.FillEllipse(_bOnFill, cx - r, cy - r, 2 * r, 2 * r);
        g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);

        if (letter is not null)
        {
            var sz = g.MeasureString(letter, _fMnemonic);
            g.DrawString(letter, _fMnemonic, on ? new SolidBrush(OnColor) : _bBoxText,
                cx - sz.Width / 2, cy - sz.Height / 2);
        }
    }

    private void DrawBoxInstruction(Graphics g, Instruction inst, InstructionDef def, Rectangle cell, Color line, bool on)
    {
        var rect = new Rectangle(cell.X + 3, cell.Y + 3, cell.Width - 6, RowH - 6);
        g.FillRectangle(on ? _bOnFill : _bWhite, rect);
        using (var p = new Pen(line, 1.5f))
            g.DrawRectangle(p, rect);

        var ms = g.MeasureString(def.Mnemonic, _fMnemonic);
        g.DrawString(def.Mnemonic, _fMnemonic, _bBoxText,
            rect.X + (rect.Width - ms.Width) / 2, rect.Y + 1);

        int oy = rect.Y + 1 + (int)ms.Height;
        int step = (int)_fOperand.GetHeight(g);
        int count = Math.Min(3, inst.Operands.Count);
        for (int i = 0; i < count; i++)
        {
            string t = Truncate(g, inst.Operands[i], rect.Width - 6, _fOperand);
            var os = g.MeasureString(t, _fOperand);
            g.DrawString(t, _fOperand, _bDimGray, rect.X + (rect.Width - os.Width) / 2, oy);
            oy += step;
        }
    }

    private void DrawTextInstruction(Graphics g, Instruction inst, InstructionDef def, Rectangle cell)
    {
        var ms = g.MeasureString(def.Mnemonic, _fText);
        g.DrawString(def.Mnemonic, _fText, _bBoxText,
            cell.X + (cell.Width - ms.Width) / 2, cell.Y + 6);

        if (inst.Operands.Count > 0)
        {
            string t = string.Join(", ", inst.Operands.Take(2));
            var os = g.MeasureString(t, _fOperand);
            g.DrawString(t, _fOperand, _bDimGray,
                cell.X + (cell.Width - os.Width) / 2, cell.Y + 6 + ms.Height);
        }
    }

    private static string Truncate(Graphics g, string s, int maxWidth, Font f)
    {
        if (g.MeasureString(s, f).Width <= maxWidth) return s;
        while (s.Length > 1 && g.MeasureString(s + "…", f).Width > maxWidth)
            s = s[..^1];
        return s + "…";
    }

    // ---- mouse -----------------------------------------------------------------------------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();

        // Device point → logical point (undo the scroll translate and the zoom scale).
        var content = new Point((int)((e.X - AutoScrollPosition.X) / _zoom), (int)((e.Y - AutoScrollPosition.Y) / _zoom));

        int hitIndex = -1;
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            if (_hits[i].Bounds.Contains(content))
            {
                hitIndex = i;
                break;
            }
        }

        if (hitIndex >= 0)
        {
            var hr = _hits[hitIndex];
            _selRung = hr.RungIndex;
            _selElem = _program is not null && hr.RungIndex < _program.Rungs.Count
                ? _program.Rungs[hr.RungIndex].Elements.IndexOf(hr.Element)
                : -1;
        }
        else
        {
            _selRung = RungAtY(content.Y);
            _selElem = -1;
        }
        UpdateMenuState();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_selElem >= 0 && TryGetSelectedInstruction(out _, out _, out _))
            EditSelectedOperand();
        else if (_selElem < 0 && CurrentRung() is not null)
            EditRungComment();
    }

    private int RungAtY(int y)
    {
        for (int i = 0; i < _layouts.Count; i++)
            if (y >= _layouts[i].Y && y < _layouts[i].Y + _layouts[i].Height)
                return i;
        return -1;
    }

    // ---- zoom ------------------------------------------------------------------------------------

    public void ZoomIn() => SetZoom(_zoom * 1.25f);
    public void ZoomOut() => SetZoom(_zoom / 1.25f);
    public void ZoomReset() => SetZoom(1.0f);

    /// <summary>Sets the zoom factor (clamped 40%–300%) and re-lays-out / re-paints.</summary>
    public void SetZoom(float z)
    {
        z = Math.Clamp(z, 0.4f, 3.0f);
        if (Math.Abs(z - _zoom) < 0.001f) return;
        _zoom = z;
        Relayout();
        Invalidate();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised after the zoom factor changes (form updates the status bar).</summary>
    public event EventHandler? ZoomChanged;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // Ctrl+wheel zooms (RSLogix convention); plain wheel leaves scrolling to the scrollbars.
        if ((ModifierKeys & Keys.Control) != Keys.Control) return;
        if (e.Delta > 0) ZoomIn();
        else if (e.Delta < 0) ZoomOut();
    }

    // ---- disposal ---------------------------------------------------------------------------------

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _contextMenu.Dispose();
            _railPen.Dispose();
            _bGray.Dispose();
            _bDimGray.Dispose();
            _bBoxText.Dispose();
            _bSelText.Dispose();
            _bWhite.Dispose();
            _bOnFill.Dispose();
            _bSelFill.Dispose();
            _fMnemonic.Dispose();
            _fOperand.Dispose();
            _fText.Dispose();
            _fSmall.Dispose();
            _fToken.Dispose();
            _fComment.Dispose();
        }
        base.Dispose(disposing);
    }
}