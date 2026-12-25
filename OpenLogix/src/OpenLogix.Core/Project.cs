using System;
using System.Collections.Generic;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core;

/// <summary>
/// A complete controller project: processor type, data memory, and all ladder programs.
/// </summary>
public sealed class Project
{
    public string Name { get; set; } = "Untitled";
    public ProcessorType Processor { get; set; }
    public DataModel Data { get; }
    public List<LadderProgram> Programs { get; } = new();
    public string Comments { get; set; } = "";

    /// <summary>Symbol / description database (address → description), persisted in .olx.</summary>
    public SymbolStore Symbols { get; } = new();

    /// <summary>
    /// Set when the project was imported from an .RSS during this session: the template-patch
    /// context (original file path, PROGRAM FILES stream bytes, per-rung byte spans and import
    /// digests) that RssExporter needs to write a .RSS backup. Not persisted in .olx (v0):
    /// after reloading a saved project, re-import the original .RSS to enable .RSS export.
    /// </summary>
    public OpenLogix.Core.Rss.RssExporter.ExportContext? RssExportContext { get; set; }

    /// <summary>
    /// Path of the .RSS this project was imported from (persisted in .olx so .RSS export keeps
    /// working after a reload). The exporter re-imports the template at export time to rebuild
    /// spans/digests; a missing or moved file disables export with an explanatory message.
    /// </summary>
    public string? RssTemplatePath { get; set; }

    public Project(ProcessorType processor)
    {
        Processor = processor;
        Data = DataModel.CreateForProcessor(processor);
        Programs.Add(new LadderProgram { Name = "LAD2" });   // MicroLogix main ladder file
    }

    /// <summary>The main ladder program (LAD2).</summary>
    public LadderProgram MainProgram =>
        Programs.Find(p => p.IsMain) ?? Programs[0];

    public LadderProgram? FindProgram(string name) =>
        Programs.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Subroutine programs (SBR files), in file-number order.</summary>
    public IEnumerable<LadderProgram> Subroutines => Programs.Where(p => !p.IsMain);

    /// <summary>
    /// Adds a subroutine program with a unique, non-empty, non-reserved name. MicroLogix has a
    /// single main file, so LAD2/LADDER/MAIN are refused for new files.
    /// </summary>
    public LadderProgram AddProgram(string name)
    {
        if (Programs.Count >= Processor.MaxProgramFiles)
            throw new InvalidOperationException(
                $"{Processor.Name} allows at most {Processor.MaxProgramFiles} program files (help 199327).");
        ValidateProgramName(name, ignore: null);
        var p = new LadderProgram { Name = name.Trim() };
        Programs.Add(p);
        return p;
    }

    /// <summary>Renames a non-main program to a unique, non-reserved name.</summary>
    public void RenameProgram(LadderProgram program, string newName)
    {
        if (program.IsMain) throw new InvalidOperationException("The main ladder file cannot be renamed.");
        ValidateProgramName(newName, ignore: program);
        program.Name = newName.Trim();
    }

    /// <summary>Removes a subroutine program. The main file and the last remaining program are protected.</summary>
    public void RemoveProgram(LadderProgram program)
    {
        if (program.IsMain) throw new InvalidOperationException("The main ladder file cannot be deleted.");
        if (Programs.Count <= 1) throw new InvalidOperationException("A project must keep at least one program file.");
        Programs.Remove(program);
    }

    private void ValidateProgramName(string name, LadderProgram? ignore)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Program name is required.", nameof(name));
        name = name.Trim();
        foreach (var p in Programs)
            if (!ReferenceEquals(p, ignore) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"A program named '{name}' already exists.");
        if (name.Equals("LAD2", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("LADDER", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("MAIN", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{name}' is reserved for the main ladder file.");
    }

    public override string ToString() => $"{Name} — {Processor.Name}, {Programs.Count} program file(s)";
}