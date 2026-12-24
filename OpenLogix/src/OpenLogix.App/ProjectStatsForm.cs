using OpenLogix.Core;

namespace OpenLogix.App;

/// <summary>
/// Project statistics (RSLogix Micro "Project statistics", help 199776): a read-only summary of the
/// loaded project — processor, program/rung/instruction counts and data-memory usage.
/// </summary>
public sealed class ProjectStatsForm : Form
{
    private readonly ListView _grid = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        Font = new Font("Segoe UI", 9F),
    };

    public ProjectStatsForm(Project project)
    {
        Text = "Project Statistics";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 380);
        MinimumSize = new Size(360, 260);
        Font = new Font("Segoe UI", 9F);

        _grid.Columns.Add("Metric", 240);
        _grid.Columns.Add("Value", 150);
        Controls.Add(_grid);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Dock = DockStyle.Bottom, Height = 34 };
        Controls.Add(close);
        CancelButton = close;

        int rungs = 0, instructions = 0;
        foreach (var p in project.Programs)
            foreach (var r in p.Rungs)
            {
                rungs++;
                foreach (var el in r.Elements)
                    if (el.Instruction is not null) instructions++;
            }

        int words = 0;
        foreach (var f in project.Data.Files) words += f.ElementCount * f.WordsPerElement;

        Add("Project", project.Name);
        Add("Processor", project.Processor.Name);
        Add("Program files", project.Programs.Count.ToString());
        Add("Total rungs", rungs.ToString());
        Add("Total instructions", instructions.ToString());
        Add("Data files", project.Data.Files.Count.ToString());
        Add("Data memory (words)", words.ToString());

        void Add(string metric, string value)
        {
            var item = new ListViewItem(metric);
            item.SubItems.Add(value);
            _grid.Items.Add(item);
        }
    }
}