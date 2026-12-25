using System;
using System.Collections.Generic;
using OpenLogix.Core.Addressing;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Verification;

public enum VerifySeverity { Warning, Error }

/// <summary>One finding of <see cref="ProgramVerifier"/>.</summary>
public sealed record VerifyIssue(VerifySeverity Severity, string Program, int RungNumber, string Message);

/// <summary>
/// Offline verification pass (the RSLogix "Verify results" idea, help 213006 family): walks every
/// program and reports unknown data files, out-of-range elements, unsupported I/O slots, bad labels,
/// missing subroutines and indexed addresses on multi-word files.
/// Literal addresses are checked; indexed/indirect offsets resolve at scan time, so the verifier
/// checks the base file/element and the substitute addresses themselves.
/// </summary>
public static class ProgramVerifier
{
    /// <summary>Operand kinds that must parse as addresses when non-empty.</summary>
    private static readonly OperandKind[] AddressKinds =
    {
        OperandKind.BitAddress, OperandKind.WordAddress, OperandKind.FileAddress,
        OperandKind.TimerElement, OperandKind.CounterElement, OperandKind.StringFileElement,
    };

    public static List<VerifyIssue> Verify(Project project)
    {
        var issues = new List<VerifyIssue>();
        foreach (var program in project.Programs)
            VerifyProgram(project, program, issues);
        return issues;
    }

    private static void VerifyProgram(Project project, LadderProgram program, List<VerifyIssue> issues)
    {
        // Label pass mirrors Scanner.ExecuteProgram: first definition wins; duplicates are errors.
        var labels = new HashSet<int>();
        foreach (var rung in program.Rungs)
            foreach (var el in rung.Elements)
                if (el.Instruction is { Def.Mnemonic: "LBL" } && int.TryParse(el.Instruction.Operand(0), out var lbl))
                {
                    if (!labels.Add(lbl))
                        issues.Add(new VerifyIssue(VerifySeverity.Error, program.Name, rung.Number,
                            $"Duplicate label {lbl} (first definition wins at scan)."));
                }

        foreach (var rung in program.Rungs)
        {
            for (int e = 0; e < rung.Elements.Count; e++)
            {
                var inst = rung.Elements[e].Instruction;
                if (inst is null) continue;
                var def = inst.Def;

                switch (def.Mnemonic)
                {
                    case "JMP":
                        if (int.TryParse(inst.Operand(0), out var j) && !labels.Contains(j))
                            issues.Add(new VerifyIssue(VerifySeverity.Error, program.Name, rung.Number,
                                $"JMP to undefined label {j}."));
                        break;

                    case "JSR":
                        if (int.TryParse(inst.Operand(0), out var s))
                        {
                            var sub = project.FindProgram($"SBR{s}") ?? project.FindProgram($"LAD{s}");
                            if (sub is null)
                                issues.Add(new VerifyIssue(VerifySeverity.Error, program.Name, rung.Number,
                                    $"JSR to missing subroutine file SBR{s}/LAD{s}."));
                        }
                        else if (!string.IsNullOrWhiteSpace(inst.Operand(0)))
                            issues.Add(new VerifyIssue(VerifySeverity.Warning, program.Name, rung.Number,
                                $"JSR operand '{inst.Operand(0)}' is not a file number."));
                        break;
                }

                // Operand address checks, aligned to the catalog's operand kinds.
                for (int o = 0; o < def.Operands.Count && o < 4; o++)
                {
                    var kind = def.Operands[o].Kind;
                    var text = inst.Operand(o);
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    if (kind == OperandKind.WordAddressOrConstant && !Address.TryParse(text, out _)) continue; // a constant
                    if (!Address.TryParse(text, out var addr))
                    {
                        if (Array.IndexOf(AddressKinds, kind) >= 0)
                            issues.Add(new VerifyIssue(VerifySeverity.Error, program.Name, rung.Number,
                                $"{def.Mnemonic} operand '{text}' is not a valid address."));
                        continue;
                    }
                    CheckAddress(project, program.Name, rung.Number, text, addr, issues);
                    if (addr.ElementSub is { } es) CheckAddress(project, program.Name, rung.Number, text, es.Value, issues);
                    if (addr.BitSub is { } bs) CheckAddress(project, program.Name, rung.Number, text, bs.Value, issues);
                }
            }
        }
    }

    private static void CheckAddress(Project project, string program, int rungNumber, string text,
        Address a, List<VerifyIssue> issues)
    {
        var key = DataFile.FileKey(a.FileType, a.FileNumber);
        var f = project.Data.FindFile(key);
        if (f is null)
        {
            issues.Add(new VerifyIssue(VerifySeverity.Error, program, rungNumber,
                $"'{text}' references unknown data file {key}."));
            return;
        }
        if (!a.IsIndexed && a.ElementSub is null && a.Element >= f.ElementCount)
            issues.Add(new VerifyIssue(VerifySeverity.Error, program, rungNumber,
                $"'{text}' element {a.Element} out of range for {key} (0..{f.ElementCount - 1})."));
        if (a.IsIndexed && a.FileType is "T" or "C")
            issues.Add(new VerifyIssue(VerifySeverity.Warning, program, rungNumber,
                $"'{text}' uses indexed addressing on multi-word file {key} (help 199356: invalid)."));
        if (a.FileType is "I" or "O" && a.Element != 0)
            issues.Add(new VerifyIssue(VerifySeverity.Warning, program, rungNumber,
                $"'{text}' references expansion slot {a.Element}; v1 supports the base unit only."));
    }
}