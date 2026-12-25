using System.Drawing.Printing;
using OpenLogix.Core;
using OpenLogix.Core.Comm;
using OpenLogix.Core.Editing;
using OpenLogix.Core.Execution;
using OpenLogix.Core.Ladder;
using OpenLogix.Core.Persistence;
using OpenLogix.Core.Rss;
using OpenLogix.Core.Verification;

namespace OpenLogix.App;

/// <summary>
/// Main window: menu + toolbar, ladder canvas over a data-monitor grid, and a status bar
/// showing scan state/count/time, warnings and MCR zone state. The scan timer drives
/// ScanOnce + live repaint while online.
/// </summary>
public sealed class MainForm : Form
{
    private Project _project;
    private Scanner? _scanner;
    private bool _dirty;
    private string _file = "";
    private bool _loadingPrograms;

    private readonly System.Windows.Forms.Timer _scanTimer = new() { Interval = 100 };

    private LadderCanvas _canvas = null!;
    private DataMonitorControl _dataMonitor = null!;
    private ComboBox _programBox = null!;
    private SplitContainer _split = null!;

    private ToolStripStatusLabel _lblState = null!;
    private ToolStripStatusLabel _lblScan = null!;
    private ToolStripStatusLabel _lblWarn = null!;
    private ToolStripStatusLabel _lblMcr = null!;
    private ToolStripStatusLabel _lblLink = null!;
    private ToolStripStatusLabel _lblZoom = null!;
    private ToolStripStatusLabel _lblFile = null!;

    // DF1 serial link (RSLinx-equivalent driver layer); session only, not auto-persisted.
    private DriverConfig _driverConfig = new();
    private Df1Session? _commSession;

    private ToolStripMenuItem _miMonitor = null!;
    private ToolStripMenuItem _miUndo = null!, _miRedo = null!, _miCopy = null!, _miCut = null!,
        _miPaste = null!, _miFind = null!, _miCopyInst = null!, _miPasteInst = null!;
    private ToolStripButton _tbUndo = null!, _tbRedo = null!;

    /// <summary>Ladder undo/redo history, scoped to the program file currently being edited.</summary>
    private readonly LadderUndoManager _undo = new();

    /// <summary>Modeless project organizer; created on demand and kept in sync with the project.</summary>
    private ProjectOrganizerForm? _organizer;

    public MainForm(Project project, bool goOnline = false)
    {
        _project = project;
        BuildUi();
        _undo.Bind(() => _canvas.CaptureLadderSnapshot(), snap => _canvas.RestoreLadderSnapshot(snap));
        _undo.Changed += UpdateEditCommands;
        _canvas.Undo = _undo;
        SetProject(project);
        if (goOnline) GoOnline();
    }

    // ---- UI construction ------------------------------------------------------------------------

    private void BuildUi()
    {
        Text = "OpenLogix";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1120, 720);
        MinimumSize = new Size(820, 520);
        Font = new Font("Segoe UI", 9F);

        // -- menu bar
        var menu = new MenuStrip();

        var fileMenu = new ToolStripMenuItem("&File");
        fileMenu.DropDownItems.Add(Mi("&New", Keys.Control | Keys.N, (_, _) => NewProject()));
        fileMenu.DropDownItems.Add(Mi("&Open…", Keys.Control | Keys.O, (_, _) => OpenProject()));
        fileMenu.DropDownItems.Add(Mi("&Save", Keys.Control | Keys.S, (_, _) => SaveProject()));
        fileMenu.DropDownItems.Add(Mi("Save &As…", Keys.Control | Keys.Shift | Keys.S, (_, _) => SaveProjectAs()));
        fileMenu.DropDownItems.Add(Mi("&Backup Project…", Keys.None, (_, _) => BackupProject()));
        fileMenu.DropDownItems.Add(Mi("E&xport .RSS Backup…", Keys.None, (_, _) => ExportRss()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(Mi("Print &Preview…", Keys.Control | Keys.P, (_, _) => ShowPrintPreview()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(Mi("E&xit", Keys.None, (_, _) => Close()));

        var editMenu = new ToolStripMenuItem("&Edit");
        _miUndo = Mi("&Undo", Keys.Control | Keys.Z, (_, _) => UndoEdit());
        _miRedo = Mi("&Redo", Keys.Control | Keys.Y, (_, _) => RedoEdit());
        editMenu.DropDownItems.Add(_miUndo);
        editMenu.DropDownItems.Add(_miRedo);
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        _miCut = Mi("Cu&t Rung", Keys.None, (_, _) => CutRung());
        _miCopy = Mi("&Copy Rung", Keys.None, (_, _) => CopyRung());
        _miPaste = Mi("&Paste Rung(s)", Keys.None, (_, _) => PasteRung());
        editMenu.DropDownItems.Add(_miCut);
        editMenu.DropDownItems.Add(_miCopy);
        editMenu.DropDownItems.Add(_miPaste);
        _miCopyInst = Mi("Copy &Instruction", Keys.None, (_, _) => CopyInstruction());
        _miPasteInst = Mi("&Paste Instruction", Keys.None, (_, _) => PasteInstruction());
        editMenu.DropDownItems.Add(_miCopyInst);
        editMenu.DropDownItems.Add(_miPasteInst);
        editMenu.DropDownItems.Add(Mi("&Duplicate Rung", Keys.Control | Keys.D, (_, _) => DuplicateRung()));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        _miFind = Mi("&Find / Replace…", Keys.Control | Keys.F, (_, _) => FindReplace());
        editMenu.DropDownItems.Add(_miFind);
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(Mi("&Insert Instruction…", Keys.None, (_, _) => _canvas.InsertInstructionAtSelection()));
        editMenu.DropDownItems.Add(Mi("&Edit Operand…", Keys.None, (_, _) => _canvas.EditSelectedOperand()));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(Mi("&Delete", Keys.Delete, (_, _) => _canvas.DeleteSelected()));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(Mi("Insert Branch (BST…BND)", Keys.None, (_, _) => _canvas.InsertBranchPair()));
        editMenu.DropDownItems.Add(Mi("Insert BST", Keys.None, (_, _) => _canvas.InsertBranchToken(ElementRole.BranchStart)));
        editMenu.DropDownItems.Add(Mi("Insert NXB", Keys.None, (_, _) => _canvas.InsertBranchToken(ElementRole.NextBranch)));
        editMenu.DropDownItems.Add(Mi("Insert BND", Keys.None, (_, _) => _canvas.InsertBranchToken(ElementRole.BranchEnd)));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(Mi("Add &Rung", Keys.None, (_, _) => _canvas.AddRung()));
        editMenu.DropDownItems.Add(Mi("Delete Rung", Keys.None, (_, _) => _canvas.DeleteRung()));
        editMenu.DropDownItems.Add(Mi("Move Rung Up", Keys.None, (_, _) => _canvas.MoveRung(-1)));
        editMenu.DropDownItems.Add(Mi("Move Rung Down", Keys.None, (_, _) => _canvas.MoveRung(1)));
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(Mi("Rung Comment…", Keys.None, (_, _) => _canvas.EditRungComment()));
        editMenu.DropDownItems.Add(Mi("Program &Title…", Keys.None, (_, _) => SetProgramTitle()));

        var viewMenu = new ToolStripMenuItem("&View");
        _miMonitor = Mi("&Data Monitor", Keys.Control | Keys.M, (_, _) => _split.Panel2Collapsed = !_miMonitor.Checked);
        _miMonitor.CheckOnClick = true;
        _miMonitor.Checked = true;
        viewMenu.DropDownItems.Add(_miMonitor);
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        viewMenu.DropDownItems.Add(Mi("&Cross-Reference…", Keys.None, (_, _) => ShowCrossReference()));
        viewMenu.DropDownItems.Add(Mi("&Go To…", Keys.Control | Keys.G, (_, _) => ShowGoTo()));
        viewMenu.DropDownItems.Add(Mi("&Verify Project…", Keys.None, (_, _) => ShowVerifyResults()));
        viewMenu.DropDownItems.Add(Mi("&Symbol Table…", Keys.None, (_, _) => ShowSymbols()));
        viewMenu.DropDownItems.Add(Mi("Logic &Trace…", Keys.None, (_, _) => ShowLogicTrace()));
        viewMenu.DropDownItems.Add(Mi("&Keyboard Shortcuts…", Keys.None, (_, _) => ShowShortcuts()));
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        viewMenu.DropDownItems.Add(Mi("Project &Organizer…", Keys.None, (_, _) => ShowOrganizer()));
        viewMenu.DropDownItems.Add(Mi("Project &Statistics…", Keys.None, (_, _) => ShowProjectStats()));
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        var zoomMenu = new ToolStripMenuItem("Zoom");
        zoomMenu.DropDownItems.Add(Mi("Zoom &In", Keys.None, (_, _) => _canvas.ZoomIn()));
        zoomMenu.DropDownItems.Add(Mi("Zoom &Out", Keys.None, (_, _) => _canvas.ZoomOut()));
        zoomMenu.DropDownItems.Add(Mi("&Actual Size (100%)", Keys.None, (_, _) => _canvas.ZoomReset()));
        viewMenu.DropDownItems.Add(zoomMenu);

        var onlineMenu = new ToolStripMenuItem("&Online");
        onlineMenu.DropDownItems.Add(Mi("&Go Online", Keys.F2, (_, _) => GoOnline()));
        onlineMenu.DropDownItems.Add(Mi("&Stop", Keys.F3, (_, _) => StopOnline()));
        onlineMenu.DropDownItems.Add(Mi("&Reset Fault", Keys.F4, (_, _) => ResetFault()));
        onlineMenu.DropDownItems.Add(new ToolStripSeparator());
        onlineMenu.DropDownItems.Add(Mi("Configure &DF1 Driver…", Keys.None, (_, _) => ConfigureDriver()));
        onlineMenu.DropDownItems.Add(Mi("&Connect to PLC…", Keys.None, (_, _) => ConnectToPlc()));

        var helpMenu = new ToolStripMenuItem("&Help");
        helpMenu.DropDownItems.Add(Mi("&About OpenLogix", Keys.None, (_, _) => ShowAbout()));

        menu.Items.AddRange(new ToolStripItem[] { fileMenu, editMenu, viewMenu, onlineMenu, helpMenu });
        MainMenuStrip = menu;

        // -- toolbar
        var tool = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
        tool.Items.Add(Tb("New", (_, _) => NewProject()));
        tool.Items.Add(Tb("Open", (_, _) => OpenProject()));
        tool.Items.Add(Tb("Save", (_, _) => SaveProject()));
        tool.Items.Add(new ToolStripSeparator());
        _tbUndo = Tb("Undo", (_, _) => UndoEdit());
        _tbRedo = Tb("Redo", (_, _) => RedoEdit());
        tool.Items.Add(_tbUndo);
        tool.Items.Add(_tbRedo);
        tool.Items.Add(new ToolStripSeparator());
        tool.Items.Add(Tb("Insert…", (_, _) => _canvas.InsertInstructionAtSelection()));
        tool.Items.Add(Tb("Delete", (_, _) => _canvas.DeleteSelected()));
        tool.Items.Add(Tb("Find…", (_, _) => FindReplace()));
        tool.Items.Add(new ToolStripSeparator());
        tool.Items.Add(Tb("Zoom −", (_, _) => _canvas.ZoomOut()));
        tool.Items.Add(Tb("Zoom +", (_, _) => _canvas.ZoomIn()));
        tool.Items.Add(Tb("100%", (_, _) => _canvas.ZoomReset()));
        tool.Items.Add(new ToolStripSeparator());
        tool.Items.Add(Tb("Go Online", (_, _) => GoOnline()));
        tool.Items.Add(Tb("Stop", (_, _) => StopOnline()));
        tool.Items.Add(Tb("Reset Fault", (_, _) => ResetFault()));

        // -- body: ladder canvas above data monitor
        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 420,
        };

        var programBar = new Panel { Dock = DockStyle.Top, Height = 32 };
        var lblProgram = new Label { Text = "Program:", Left = 8, Top = 7, AutoSize = true };
        _programBox = new ComboBox { Left = 68, Top = 4, Width = 180, DropDownStyle = ComboBoxStyle.DropDownList };
        _programBox.SelectedIndexChanged += OnProgramChanged;
        programBar.Controls.Add(lblProgram);
        programBar.Controls.Add(_programBox);

        _canvas = new LadderCanvas { Dock = DockStyle.Fill };
        _canvas.ProgramEdited += (_, _) => MarkDirty();
        _canvas.ZoomChanged += (_, _) => UpdateZoomLabel();

        _dataMonitor = new DataMonitorControl { Dock = DockStyle.Fill };
        _dataMonitor.DataEdited += (_, _) => MarkDirty();
        _dataMonitor.EditFailed += (_, msg) =>
        {
            _lblWarn.Text = msg;
            _lblWarn.ForeColor = Color.Firebrick;
        };

        _split.Panel1.Controls.Add(_canvas);   // Fill control first
        _split.Panel1.Controls.Add(programBar);
        _split.Panel2.Controls.Add(_dataMonitor);

        // -- status bar
        var status = new StatusStrip { SizingGrip = false };
        _lblState = new ToolStripStatusLabel("Offline") { BorderSides = ToolStripStatusLabelBorderSides.Left };
        _lblScan = new ToolStripStatusLabel("");
        _lblWarn = new ToolStripStatusLabel("") { BorderSides = ToolStripStatusLabelBorderSides.Left };
        _lblMcr = new ToolStripStatusLabel("");
        _lblLink = new ToolStripStatusLabel("PLC link: none");
        _lblZoom = new ToolStripStatusLabel("100%") { ToolTipText = "Ladder zoom (Ctrl+wheel to zoom)" };
        _lblFile = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        status.Items.AddRange(new ToolStripItem[] { _lblState, _lblScan, _lblWarn, _lblMcr, _lblLink, _lblZoom, _lblFile });

        // Add order matters: Fill first, then edges; the menu strip last.
        Controls.Add(_split);
        Controls.Add(tool);
        Controls.Add(status);
        Controls.Add(menu);

        _scanTimer.Tick += DoScanTick;

        FormClosing += OnFormClosing;
    }

    private static ToolStripMenuItem Mi(string text, Keys shortcut, EventHandler handler)
    {
        var item = new ToolStripMenuItem(text);
        if (shortcut != Keys.None) item.ShortcutKeys = shortcut;
        item.Click += handler;
        return item;
    }

    private static ToolStripButton Tb(string text, EventHandler handler)
    {
        var btn = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = text };
        btn.Click += handler;
        return btn;
    }

    // ---- project lifecycle -----------------------------------------------------------------------

    private void SetProject(Project project)
    {
        _scanTimer.Stop();
        _scanner = null;
        _project = project;
        _file = "";
        PopulatePrograms();
        _canvas.SetProject(project);
        _dataMonitor.SetProject(project);
        _undo.Reset();
        _organizer?.Close();
        _organizer = null;
        _dirty = false;
        UpdateTitle();
        UpdateStatusStrip();
        UpdateEditCommands();
    }

    /// <summary>Selects a data file in the monitor (used by the --shot dev mode; no-op if absent).</summary>
    public void SelectDataFile(string name) => _dataMonitor.SelectFile(name);

    private void PopulatePrograms()
    {
        _loadingPrograms = true;
        _programBox.Items.Clear();
        foreach (var p in _project.Programs)
            _programBox.Items.Add(p.Name);
        _programBox.SelectedIndex = _programBox.Items.Count > 0 ? 0 : -1;
        _loadingPrograms = false;
    }

    private void OnProgramChanged(object? sender, EventArgs e)
    {
        if (_loadingPrograms || _programBox.SelectedIndex < 0) return;
        _canvas.ShowProgram(_project.Programs[_programBox.SelectedIndex]);
        _undo.Reset();   // undo history is scoped to a single program file
        UpdateEditCommands();
    }

    private void MarkDirty()
    {
        if (!_dirty)
        {
            _dirty = true;
            UpdateTitle();
        }
    }

    private void UpdateTitle()
    {
        Text = $"{_project.Name}{(_dirty ? "*" : "")} — OpenLogix  [{_project.Processor.Name}]";
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (ConfirmSave()) return;
        e.Cancel = true;
    }

    private bool ConfirmSave()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this,
            "The project has unsaved changes. Save before continuing?",
            "OpenLogix", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Yes)
        {
            SaveProject();
            return !_dirty;
        }
        return r == DialogResult.No;
    }

    // ---- file commands -----------------------------------------------------------------------------

    private void NewProject()
    {
        if (!ConfirmSave()) return;
        using var dlg = new NewProjectForm();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SetProject(new Project(dlg.Processor) { Name = dlg.ProjectName });
    }

    private void OpenProject()
    {
        if (!ConfirmSave()) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Open Project",
            Filter = "OpenLogix Project (*.olx)|*.olx|RSLogix Micro Project (*.RSS)|*.RSS|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (Path.GetExtension(dlg.FileName).Equals(".rss", StringComparison.OrdinalIgnoreCase))
            {
                // Import-only: the .RSS is the source; saving goes through Save Project As (.olx).
                RssImportReport report = RssImporter.Import(dlg.FileName);
                report.Project.RssExportContext = new RssExporter.ExportContext
                {
                    TemplatePath = dlg.FileName,
                    ProgramBody = report.ProgramStreamBody,
                    RungSpans = report.RungSpans,
                    RungShapes = report.RungShapes,
                };
                SetProject(report.Project);   // SetProject resets _file to "" (unsaved)
                UpdateTitle();
                ShowImportSummary(report);
            }
            else
            {
                var p = ProjectStore.Load(dlg.FileName);
                SetProject(p);
                _file = dlg.FileName;
                UpdateTitle();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open the project:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>One-step backup: a timestamped .olx copy of the project plus, when the session
    /// still carries its source .RSS template, a matching .RSS export. This is the project-level
    /// counterpart of RSLogix's backup story; PLC-side upload/download rides the comm layer once
    /// its wire profile is verified.</summary>
    private void BackupProject()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Backup folder: writes a timestamped .olx copy and, when available, a .RSS export",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string baseName = _project.Name.Length > 0 ? _project.Name : "project";
        var written = new List<string>();
        try
        {
            string olxPath = Path.Combine(dlg.SelectedPath, baseName + "-" + stamp + ".olx");
            ProjectStore.Save(_project, olxPath);
            written.Add(Path.GetFileName(olxPath));

            RssExporter.ExportContext? ctx = RssExporter.ResolveContext(_project);
            if (ctx is not null)
            {
                string rssPath = Path.Combine(dlg.SelectedPath, baseName + "-" + stamp + ".rss");
                RssExporter.Export(_project, ctx, rssPath);
                written.Add(Path.GetFileName(rssPath));
            }

            MessageBox.Show(this,
                "Backup written to " + dlg.SelectedPath + ":\n  " + string.Join("\n  ", written) +
                (ctx is null ? "\n(no .RSS: this project was not opened from an .RSS file)" : ""),
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Backup failed:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportRss()
    {
        RssExporter.ExportContext? ctx;
        try
        {
            ctx = RssExporter.ResolveContext(_project);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not export the .RSS file:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (ctx is null)
        {
            MessageBox.Show(this,
                ".RSS export needs the original RSLogix file as its container template.\n" +
                "Open the original .RSS first (File → Open…), then export from that session.\n" +
                "For a native backup of this project use Save (Save Project As, .olx).",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new SaveFileDialog
        {
            Title = "Export .RSS Backup",
            Filter = "RSLogix Micro Project (*.RSS)|*.RSS",
            FileName = (_project.Name.Length > 0 ? _project.Name : "project") + ".rss",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            RssExporter.ExportResult result = RssExporter.Export(_project, ctx, dlg.FileName);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Exported {dlg.FileName}");
            sb.AppendLine($"{result.RungsWrittenVerbatim} rung(s) copied verbatim from the source file, " +
                          $"{result.RungsReSerialized} rung(s) re-serialized from edits.");
            foreach (string w in result.Warnings)
                sb.AppendLine($"  • {w}");
            sb.AppendLine();
            sb.AppendLine("Open the file in RSLogix Micro to verify before transferring to a controller.");
            MessageBox.Show(this, sb.ToString(), "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not export the .RSS file:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowImportSummary(RssImportReport report)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Imported '{report.Project.Name}' from the RSLogix Micro project.");
        sb.AppendLine($"{report.Project.Programs.Count} program(s), {report.Rungs} rung(s), " +
                      $"{report.Instructions} instruction(s).");
        if (report.Branches > 0)
            sb.AppendLine($"{report.Branches} branch group(s) reconstructed ({report.BranchLegs} parallel leg(s), max depth {report.MaxBranchDepth}).");
        if (report.ImportedDataFiles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Data tables created from the file's DATA FILES stream ({report.ImportedDataFiles.Count}):");
            foreach (string d in report.ImportedDataFiles)
                sb.AppendLine($"  • {d}");
        }
        if (report.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notes:");
            foreach (string w in report.Warnings.Take(6))
                sb.AppendLine($"  • {w}");
            if (report.Warnings.Count > 6)
                sb.AppendLine($"  … and {report.Warnings.Count - 6} more.");
        }
        MessageBox.Show(this, sb.ToString(), "OpenLogix",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void SaveProject()
    {
        if (string.IsNullOrEmpty(_file))
        {
            SaveProjectAs();
            return;
        }
        try
        {
            ProjectStore.Save(_project, _file);
            _dirty = false;
            UpdateTitle();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save the project:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveProjectAs()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Save Project As",
            Filter = "OpenLogix Project (*.olx)|*.olx",
            FileName = _project.Name + ".olx",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            ProjectStore.Save(_project, dlg.FileName);
            _file = dlg.FileName;
            _dirty = false;
            UpdateTitle();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save the project:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---- editor commands: undo/redo, clipboard, find, cross-reference, go to --------------------

    private void UndoEdit()
    {
        if (_undo.CanUndo) _undo.Undo();
        UpdateEditCommands();
    }

    private void RedoEdit()
    {
        if (_undo.CanRedo) _undo.Redo();
        UpdateEditCommands();
    }

    private void CopyRung()
    {
        if (_canvas.CopySelectedRung())
        {
            _lblWarn.Text = "Rung copied to the clipboard.";
            _lblWarn.ForeColor = SystemColors.GrayText;
        }
        UpdateEditCommands();
    }

    private void CutRung()
    {
        if (_canvas.CutSelectedRung())
        {
            _lblWarn.Text = "Rung cut to the clipboard.";
            _lblWarn.ForeColor = SystemColors.GrayText;
        }
        UpdateEditCommands();
    }

    private void PasteRung()
    {
        int n = _canvas.PasteRungs();
        _lblWarn.Text = n > 0 ? $"Pasted {n} rung(s) from the clipboard." : "The clipboard is empty.";
        _lblWarn.ForeColor = n > 0 ? SystemColors.GrayText : Color.DarkOrange;
        UpdateEditCommands();
    }

    private void CopyInstruction()
    {
        if (_canvas.CopySelectedInstruction())
        {
            _lblWarn.Text = "Instruction copied to the clipboard.";
            _lblWarn.ForeColor = SystemColors.GrayText;
        }
        UpdateEditCommands();
    }

    private void PasteInstruction()
    {
        bool ok = _canvas.PasteInstruction();
        _lblWarn.Text = ok ? "Instruction pasted." : "No instruction on the clipboard.";
        _lblWarn.ForeColor = ok ? SystemColors.GrayText : Color.DarkOrange;
        UpdateEditCommands();
    }

    /// <summary>Opens the modeless project organizer and keeps it wired to the live project.</summary>
    private void ShowOrganizer()
    {
        if (_organizer is null || _organizer.IsDisposed)
        {
            _organizer = new ProjectOrganizerForm(_project,
                (prog, rung) =>
                {
                    if (prog >= 0 && prog < _project.Programs.Count && _programBox.SelectedIndex != prog)
                        _programBox.SelectedIndex = prog;   // fires OnProgramChanged → ShowProgram
                    _canvas.NavigateTo(rung, -1);
                },
                name => _dataMonitor.SelectFile(name));
            _organizer.Changed += OnOrganizerChanged;
            _organizer.FormClosed += (_, _) => _organizer = null;
        }
        _organizer.Show(this);
        _organizer.BringToFront();
    }

    /// <summary>
    /// The organizer changed the project (program or data file added/removed/renamed): refresh the
    /// program combo, the canvas and the data monitor so all views stay in sync.
    /// </summary>
    private void OnOrganizerChanged()
    {
        int keep = _programBox.SelectedIndex;
        PopulatePrograms();
        if (keep >= 0 && keep < _programBox.Items.Count) _programBox.SelectedIndex = keep;
        if (_programBox.SelectedIndex >= 0)
            _canvas.ShowProgram(_project.Programs[_programBox.SelectedIndex]);
        _dataMonitor.SetProject(_project);
        _undo.Reset();
        UpdateEditCommands();
    }

    private void ShowProjectStats()
    {
        using var dlg = new ProjectStatsForm(_project);
        dlg.ShowDialog(this);
    }

    private void UpdateZoomLabel() => _lblZoom.Text = $"{(int)(_canvas.Zoom * 100)}%";

    /// <summary>Dev hook (used by the --shot --zoom=N capture): set the ladder zoom directly.</summary>
    public void DevSetZoom(float z) => _canvas.SetZoom(z);

    /// <summary>Jump the editor to a program/rung/element found by Find or Cross-Reference.</summary>
    private void NavigateToMatch(string programName, int rungIndex, int elemIndex)
    {
        var program = _project.FindProgram(programName);
        if (program is null) return;
        int idx = _project.Programs.IndexOf(program);
        if (idx >= 0 && _programBox.SelectedIndex != idx)
            _programBox.SelectedIndex = idx;   // fires OnProgramChanged → ShowProgram
        if (rungIndex >= 0)
            _canvas.NavigateTo(rungIndex, elemIndex);
    }

    private void FindReplace()
    {
        using var dlg = new FindReplaceForm(_project.Programs, _canvas.GetSelectedOperandText());
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ChosenMatch is { } m)
            NavigateToMatch(m.ProgramName, m.RungIndex, m.ElementIndex);
        UpdateEditCommands();
    }

    private void ShowCrossReference()
    {
        using var dlg = new CrossReferenceForm(_project.Programs, _canvas, _project.Symbols);
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ChosenUsage is { } u)
            NavigateToMatch(u.ProgramName, u.RungIndex, u.ElementIndex);
    }

    private void ShowVerifyResults()
    {
        var issues = ProgramVerifier.Verify(_project);
        using var dlg = new VerifyForm(issues);
        dlg.ShowDialog(this);
        if (dlg.ChosenIssue is { } i)
            NavigateToMatch(i.Program, FindRungIndexByNumber(i.RungNumber), -1);
        _lblWarn.Text = issues.Count == 0
            ? "Verification passed: no issues found."
            : $"Verification found {issues.Count} issue(s).";
        _lblWarn.ForeColor = issues.Exists(x => x.Severity == VerifySeverity.Error)
            ? Color.Firebrick : Color.DarkOrange;
    }

    private void ShowSymbols()
    {
        using var dlg = new SymbolsForm(_project.Symbols);
        dlg.ShowDialog(this);
        _dataMonitor.RefreshValues();   // refresh the Description column
        _dirty = true;
    }

    private void ShowLogicTrace()
    {
        using var dlg = new LogicTraceForm(() => _scanner);
        dlg.ShowDialog(this);
    }

    private void DuplicateRung()
    {
        if (!_canvas.CopySelectedRung()) return;
        int n = _canvas.PasteRungs();
        if (n > 0)
        {
            _dirty = true;
            _lblWarn.Text = "Rung duplicated.";
            _lblWarn.ForeColor = SystemColors.GrayText;
            UpdateEditCommands();
        }
    }

    private void ShowShortcuts()
    {
        using var dlg = new ShortcutsForm();
        dlg.ShowDialog(this);
    }

    private void SetProgramTitle()
    {
        var program = _canvas.CurrentProgram;
        if (program is null) return;
        using var dlg = new ProgramTitleForm(program.Title);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        program.Title = dlg.Title;
        _dirty = true;
        _lblWarn.Text = string.IsNullOrEmpty(dlg.Title)
            ? "Program title cleared."
            : $"Program title set to \"{dlg.Title}\".";
        _lblWarn.ForeColor = SystemColors.GrayText;
    }

    private void ShowPrintPreview()
    {
        var program = _canvas.CurrentProgram;
        if (program is null) return;

        var font = new Font("Consolas", 9F);
        var doc = new PrintDocument { DocumentName = $"OpenLogix — {program.Name}" };
        doc.PrintPage += (_, e) =>
        {
            var lines = new List<string>();
            lines.AddRange(ProgramText.FormatHeader(_project.Name, _project.Processor.Name, program, DateTime.Now));
            lines.Add("");
            lines.AddRange(ProgramText.FormatProgram(program).Replace("\r\n", "\n").Split('\n'));

            if (e.Graphics is not { } g) { e.HasMorePages = false; return; }
            float lineHeight = font.GetHeight();   // default-DPI metric; avoids nullable e.Graphics
            float y = e.MarginBounds.Top;
            int i = 0;
            for (; i < lines.Count; i++)
            {
                if (y + lineHeight > e.MarginBounds.Bottom) break;
                g.DrawString(lines[i], font, Brushes.Black, e.MarginBounds.Left, y);
                y += lineHeight;
            }
            e.HasMorePages = i < lines.Count;
        };

        using var preview = new PrintPreviewDialog
        {
            Document = doc,
            WindowState = FormWindowState.Maximized,
        };
        preview.ShowDialog(this);
    }

    private void ShowGoTo()
    {
        using var dlg = new GoToForm();
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        if (dlg.TryGetRungNumber(out int number))
        {
            int index = FindRungIndexByNumber(number);
            if (index >= 0) _canvas.NavigateTo(index, -1);
            else
            {
                _lblWarn.Text = $"No rung numbered {number} in {_canvas.CurrentProgram?.Name}.";
                _lblWarn.ForeColor = Color.DarkOrange;
            }
        }
        else
        {
            string file = dlg.GetDataFileName();
            if (file.Length > 0) _dataMonitor.SelectFile(file);
        }
        UpdateEditCommands();
    }

    private int FindRungIndexByNumber(int number)
    {
        var prog = _canvas.CurrentProgram;
        if (prog is null) return -1;
        for (int i = 0; i < prog.Rungs.Count; i++)
            if (prog.Rungs[i].Number == number) return i;
        return number >= 0 && number < prog.Rungs.Count ? number : -1;
    }

    /// <summary>Refresh the enabled state of the editor commands (undo/redo, clipboard, find).</summary>
    private void UpdateEditCommands()
    {
        if (_miUndo is null || _canvas is null) return;
        _miUndo.Enabled = _undo.CanUndo;
        _miRedo.Enabled = _undo.CanRedo;
        _tbUndo.Enabled = _undo.CanUndo;
        _tbRedo.Enabled = _undo.CanRedo;
        _miCopy.Enabled = _canvas.HasRungSelection;
        _miCut.Enabled = _canvas.HasRungSelection;
        _miPaste.Enabled = LadderClipboard.HasContents;
        _miCopyInst.Enabled = _canvas.TryGetSelectedInstruction(out _, out _, out _);
        _miPasteInst.Enabled = LadderClipboard.HasInstruction;
        _miFind.Enabled = _project is not null;
    }

    // Keep the ladder-editor shortcuts from stealing keys while the user types in a text box on the
    // main form (data-table cell editing); the focused control handles them instead.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ActiveControl is TextBoxBase &&
            (keyData == (Keys.Control | Keys.Z) || keyData == (Keys.Control | Keys.Y) ||
             keyData == (Keys.Control | Keys.F) || keyData == (Keys.Control | Keys.D)))
        {
            return false;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---- online commands ------------------------------------------------------------------------------

    private void GoOnline()
    {
        if (_scanner is { State: ScanState.Running }) return;
        _scanner = new Scanner(_project);
        _canvas.SetScanner(_scanner);
        _scanner.StartScan();
        _scanTimer.Start();
        UpdateStatusStrip();
        DoScanTick(this, EventArgs.Empty);
    }

    private void StopOnline()
    {
        _scanTimer.Stop();
        if (_scanner is not null) _scanner.Stop();
        _canvas.SetScanner(null);
        if (_commSession is { IsConnected: true })
        {
            _commSession.Disconnect();
            _commSession = null;
        }
        UpdateStatusStrip();
        _canvas.Invalidate();
    }

    private void ResetFault()
    {
        if (_commSession is { IsConnected: true })
        {
            MessageBox.Show(this,
                "Program-control commands (change mode / download mode, RM516 7-5/7-9) exist in " +
                "the wire profile but have never run against hardware; the simulator's fault " +
                "reset works offline. Hardware sessions verify them first.",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _scanner?.ResetFault();
        UpdateStatusStrip();
    }

    // ---- DF1 serial link (RSLinx-equivalent driver layer) --------------------------------------

    private void ConfigureDriver()
    {
        using var dlg = new CommConfigForm(_driverConfig);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _driverConfig = dlg.Config;
            UpdateStatusStrip();
        }
    }

    private void ConnectToPlc()
    {
        _commSession?.Disconnect();
        _commSession = null;

        using var dlg = new CommConfigForm(_driverConfig);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _driverConfig = dlg.Config;

        try
        {
            var profile = dlg.UseSimulator ? Df1WireProfile.TestProfile() : new Df1WireProfile();
            ICommTransport transport = dlg.UseSimulator
                ? new SimulatedTransport(_driverConfig, dlg.SimulatedPlc)
                : new SerialTransport(_driverConfig);
            var session = new Df1Session(profile, _driverConfig, transport);
            session.Connect(dlg.AllowUnverified);
            _commSession = session;
            MessageBox.Show(this,
                $"Connected: {session.Description}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (NotSupportedException ex)
        {
            MessageBox.Show(this, ex.Message, "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not connect:\n{ex.Message}",
                "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        UpdateStatusStrip();
    }

    private void DoScanTick(object? sender, EventArgs e)
    {
        if (_scanner is null || _scanner.State == ScanState.Stopped) return;
        _scanner.ScanOnce();
        UpdateStatusStrip();
        _dataMonitor.RefreshValues();
        _canvas.Invalidate();
    }

    // ---- status bar -------------------------------------------------------------------------------------

    private void UpdateStatusStrip()
    {
        _lblFile.Text = string.IsNullOrEmpty(_file)
            ? _dirty ? $"{_project.Name} (unsaved)" : _project.Name
            : Path.GetFileName(_file) + (_dirty ? " (unsaved changes)" : "");

        if (_scanner is null)
        {
            _lblState.Text = "Offline";
            _lblState.ForeColor = SystemColors.GrayText;
            _lblScan.Text = "";
            _lblWarn.Text = "";
            _lblWarn.ForeColor = SystemColors.GrayText;
            _lblMcr.Text = "";
            _lblLink.Text = _commSession is { IsConnected: true }
                ? "PLC link: " + _commSession.Description : "PLC link: none";
            _lblLink.ForeColor = _commSession is { IsConnected: true } ? Color.Green : SystemColors.GrayText;
            return;
        }

        var s = _scanner;
        switch (s.State)
        {
            case ScanState.Running:
                _lblState.Text = "RUN";
                _lblState.ForeColor = Color.Green;
                break;
            case ScanState.Faulted:
                _lblState.Text = $"FAULT {s.FaultCode:0000}";
                _lblState.ForeColor = Color.Firebrick;
                break;
            case ScanState.Suspended:
                _lblState.Text = "SUSPENDED";
                _lblState.ForeColor = Color.DarkOrange;
                break;
            default:
                _lblState.Text = "STOPPED";
                _lblState.ForeColor = SystemColors.GrayText;
                break;
        }

        _lblScan.Text = $"Scans: {s.ScanCount:N0}    Last: {s.LastScanTimeMs} ms";

        if (s.FaultCode != 0)
        {
            _lblWarn.Text = $"Fault {s.FaultCode:0000}: {s.FaultMessage} — press F4 to reset.";
            _lblWarn.ForeColor = Color.Firebrick;
        }
        else if (s.ScanWarnings.Count > 0)
        {
            _lblWarn.Text = $"{s.ScanWarnings.Count} warning(s): {s.ScanWarnings[^1]}";
            _lblWarn.ForeColor = Color.DarkOrange;
        }
        else
        {
            _lblWarn.Text = "No warnings";
            _lblWarn.ForeColor = SystemColors.GrayText;
        }

        _lblMcr.Text = $"MCR zone: {(s.McrZoneEnabled ? "enabled" : "disabled")}";
        _lblLink.Text = _commSession is { IsConnected: true }
            ? "PLC link: " + _commSession.Description
            : "PLC link: none";
        _lblLink.ForeColor = _commSession is { IsConnected: true } ? Color.Green : SystemColors.GrayText;
    }

    // ---- help -------------------------------------------------------------------------------------------

    private void ShowAbout()
    {
        MessageBox.Show(this,
            "OpenLogix 0.1\n\n" +
            "A faithful working subset of RSLogix 500 / MicroLogix ladder programming.\n" +
            "Simulates MicroLogix 1000/1100/1200/1400/1500 base units (slot 0 I/O).\n\n" +
            "Projects are saved in the open .olx XML format.",
            "About OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}