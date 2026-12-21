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

    public override string ToString() => $"{Name} — {Processor.Name}, {Programs.Count} program file(s)";
}