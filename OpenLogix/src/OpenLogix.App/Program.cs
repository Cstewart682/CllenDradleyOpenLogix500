using OpenLogix.Core;
using OpenLogix.Core.Addressing;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;
using OpenLogix.Core.Persistence;

namespace OpenLogix.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // OpenLogix.exe project.olx — open a saved project directly.
        if (args.Length >= 1 && !args[0].StartsWith("--", StringComparison.Ordinal))
        {
            try
            {
                Application.Run(new MainForm(ProjectStore.Load(args[0])));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open “{args[0]}”:\n{ex.Message}",
                    "OpenLogix", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }

#if DEBUG
        // OpenLogix.exe --demo — prebuilt seal-in/timer demo, already online. Dev-only.
        if (args.Length == 1 && args[0] == "--demo")
        {
            Application.Run(new MainForm(DemoProject(), goOnline: true));
            return;
        }

        // OpenLogix.exe --demo --shot=FILE [--zoom=N] — demo mode that captures a PNG of the
        // window after the scan timer has run, then exits. --zoom presets the ladder zoom so
        // zoomed rendering can be checked visually. Used for automated visual checks.
        if (args.Length >= 2 && args[0] == "--demo" && args[1].StartsWith("--shot=", StringComparison.Ordinal))
        {
            string shotPath = args[1]["--shot=".Length..];
            var form = new MainForm(DemoProject(), goOnline: true);
            foreach (var a in args)
                if (a.StartsWith("--zoom=", StringComparison.Ordinal) &&
                    float.TryParse(a["--zoom=".Length..], out var zoom) && zoom > 0)
                    form.DevSetZoom(zoom);
            form.Shown += async (_, _) =>
            {
                await Task.Delay(2500);   // let several scans + the timer run
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
                form.BeginInvoke(form.Close);
            };
            Application.Run(form);
            return;
        }

        // OpenLogix.exe --shot <file.RSS|.olx> <out.png> [datafile] [--online] — capture a
        // PNG of a real (imported or saved) project, optionally selecting a data file in the
        // monitor and optionally going online first. Dev-only automated visual checks.
        if (args.Length >= 3 && args[0] == "--shot")
        {
            string source = args[1];
            string shotPath = args[2];
            string? dataFile = args.Length > 3 && !args[3].StartsWith("--", StringComparison.Ordinal) ? args[3] : null;
            bool goOnline = args.Any(a => a == "--online");
            try
            {
                Project shotProject = source.EndsWith(".rss", StringComparison.OrdinalIgnoreCase)
                    ? OpenLogix.Core.Rss.RssImporter.Import(source).Project
                    : ProjectStore.Load(source);
                var form = new MainForm(shotProject, goOnline: goOnline);
                form.Shown += async (_, _) =>
                {
                    await Task.Delay(goOnline ? 2500 : 1200);   // let scans / layout settle
                    if (dataFile is not null) form.SelectDataFile(dataFile);
                    await Task.Delay(400);                      // let the monitor rebuild rows
                    using var bmp = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
                    form.BeginInvoke(form.Close);
                };
                Application.Run(form);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"SHOT FAILED: {ex.Message}");
                Environment.ExitCode = 2;
            }
            return;
        }
#endif

        // Startup wizard: choose processor model and project name.
        using var startup = new NewProjectForm();
        if (startup.ShowDialog() != DialogResult.OK)
            return;

        var project = new Project(startup.Processor) { Name = startup.ProjectName };
        Application.Run(new MainForm(project));
    }

#if DEBUG
    private static Instruction Ins(string mnemonic, params string[] operands) =>
        new(InstructionCatalog.Find(mnemonic) ?? throw new InvalidOperationException($"No def: {mnemonic}"), operands);

    /// <summary>A small showcase ladder: seal-in branch, on-delay timer, comparator.</summary>
    private static Project DemoProject()
    {
        var p = new Project(ProcessorType.ML1200) { Name = "Demo — Seal-in & Timer" };
        var main = p.MainProgram;

        var r0 = new Rung(0) { Comment = "Run light — input I:0/0 forced ON" };
        r0.Add(Ins("XIC", "I:0/0"));
        r0.Add(Ins("OTE", "O:0/0"));

        var r1 = new Rung(1) { Comment = "Seal-in branch: start OR seal, interlocked by stop" };
        r1.Add(Ins("XIO", "I:0/1"));
        r1.Elements.Add(RungElement.Bst());
        r1.Add(Ins("XIC", "I:0/0"));
        r1.Elements.Add(RungElement.Nxb());
        r1.Add(Ins("XIC", "O:0/0"));
        r1.Elements.Add(RungElement.Bnd());
        r1.Add(Ins("OTE", "O:0/1"));

        var r2 = new Rung(2) { Comment = "0.5 s on-delay timer" };
        r2.Add(Ins("XIC", "O:0/1"));
        r2.Add(Ins("TON", "T4:0", ".01", "50"));

        var r3 = new Rung(3) { Comment = "Timer done → indicator" };
        r3.Add(Ins("XIC", "T4:0.DN"));
        r3.Add(Ins("OTE", "O:0/2"));

        var r4 = new Rung(4) { Comment = "Comparator: N7:10 = 100? (N7:10 is 0 — stays off)" };
        r4.Add(Ins("EQU", "N7:10", "100"));
        r4.Add(Ins("OTE", "O:0/3"));

        main.Rungs.AddRange(new[] { r0, r1, r2, r3, r4 });

        // Force the input image: I:0/0 ON, I:0/1 OFF (word 0, bit 0).
        p.Data.SetWord(Address.Parse("I:0"), 1);
        return p;
    }
#endif
}