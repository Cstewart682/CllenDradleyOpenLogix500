using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenLogix.Core.Ladder;

/// <summary>
/// Plain-text rendering of a ladder program for print/preview and reports: one block per
/// rung with branch tokens, comments and operands, mirroring what the editor shows.
/// </summary>
public static class ProgramText
{
    public static string FormatProgram(LadderProgram program)
    {
        var sb = new StringBuilder();
        foreach (var rung in program.Rungs)
        {
            sb.Append("Rung ").Append(rung.Number).AppendLine(":");
            if (!string.IsNullOrWhiteSpace(rung.Comment))
                sb.AppendLine($"  ; {rung.Comment.Trim()}");
            foreach (var el in rung.Elements)
            {
                if (el.IsBranchToken)
                {
                    // Editor tokens, matching the canvas and .olx role names.
                    var token = el.Role switch
                    {
                        ElementRole.BranchStart => "BST",
                        ElementRole.NextBranch => "NXB",
                        ElementRole.BranchEnd => "BND",
                        _ => el.Role.ToString(),
                    };
                    sb.AppendLine($"  {token}");
                    continue;
                }
                if (el.Instruction is not { } ins) continue;
                sb.Append("  ").Append(ins.Def.Mnemonic);
                foreach (var op in ins.Operands.Where(o => !string.IsNullOrWhiteSpace(o)))
                    sb.Append(' ').Append(op);
                sb.AppendLine();
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Print header lines: project, processor, program file + page title, timestamp.</summary>
    public static List<string> FormatHeader(string projectName, string processorName,
        LadderProgram program, DateTime when)
    {
        return new List<string>
        {
            projectName,
            processorName,
            string.IsNullOrWhiteSpace(program.Title)
                ? $"Program file: {program.Name}"
                : $"Program file: {program.Name} — {program.Title}",
            when.ToString("yyyy-MM-dd HH:mm"),
        };
    }
}