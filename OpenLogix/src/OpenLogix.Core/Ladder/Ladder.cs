using System;
using System.Collections.Generic;
using OpenLogix.Core.Instructions;

namespace OpenLogix.Core.Ladder;

/// <summary>Where an element sits on a rung: normal flow, or branch-stack control tokens.</summary>
public enum ElementRole
{
    /// <summary>Part of the main left-to-right flow.</summary>
    Normal,
    /// <summary>Begin Branch (BST) — opens a new branch.</summary>
    BranchStart,
    /// <summary>Next Branch (NXB) — next parallel branch.</summary>
    NextBranch,
    /// <summary>Branch End (BND) — closes all branches.</summary>
    BranchEnd,
}

/// <summary>One element on a rung: either a branch token or an instruction with operands.</summary>
public sealed class RungElement
{
    public ElementRole Role { get; set; } = ElementRole.Normal;

    /// <summary>Set when Role != Normal (the instruction is null for branch tokens).</summary>
    public Instruction? Instruction { get; set; }

    public RungElement() { }

    public RungElement(Instruction inst) { Instruction = inst; }

    public static RungElement Bst() => new() { Role = ElementRole.BranchStart };
    public static RungElement Nxb() => new() { Role = ElementRole.NextBranch };
    public static RungElement Bnd() => new() { Role = ElementRole.BranchEnd };

    public bool IsBranchToken => Role != ElementRole.Normal;

    public override string ToString() =>
        IsBranchToken ? Role.ToString()
            : Instruction is null ? ""
            : $"{Instruction.Def.Mnemonic}({string.Join(", ", Instruction.Operands)})";
}

/// <summary>A ladder instruction instance with its operand strings as typed in the editor.</summary>
public sealed class Instruction
{
    public InstructionDef Def { get; init; }

    /// <summary>Operands as raw strings, e.g. ["N7:10", "N7:11", "N7:12"] for ADD.</summary>
    public List<string> Operands { get; } = new();

    /// <summary>Scratch storage used by the scan engine between executions of this instance.</summary>
    public Dictionary<string, object> Scratch { get; } = new();

    public Instruction(InstructionDef def, IEnumerable<string>? operands = null)
    {
        Def = def;
        if (operands is not null) Operands.AddRange(operands);
    }

    public string Operand(int i) => i < Operands.Count ? Operands[i] : "";

    public override string ToString() => $"{Def.Mnemonic}({string.Join(", ", Operands)})";
}

/// <summary>One rung of ladder: an ordered list of elements plus an optional comment.</summary>
public sealed class Rung
{
    public int Number { get; set; }
    public string Comment { get; set; } = "";

    /// <summary>Rung-level enable state computed during the last scan (for online monitoring).</summary>
    public bool RungTrue { get; set; }

    public List<RungElement> Elements { get; } = new();

    public Rung() { }
    public Rung(int number, string comment = "") { Number = number; Comment = comment; }

    public void Add(Instruction inst) => Elements.Add(new RungElement(inst));

    public void Renumber(int start)
    {
        for (int i = 0; i < Elements.Count; i++) { /* numbers unchanged; kept for display */ }
    }

    public override string ToString() => $"Rung {Number}: {Elements.Count} elements";
}

/// <summary>
/// A ladder program (main or subroutine). Main programs use names like LAD2;
/// subroutine files are SBR2, SBR3, ... following MicroLogix convention.
/// </summary>
public sealed class LadderProgram
{
    public required string Name { get; set; }
    public string Comment { get; set; } = "";

    /// <summary>
    /// Page title (the RSLogix 500 program "title"): shown in print headers and the organizer.
    /// Not persisted by old builds; missing attribute loads as empty.
    /// </summary>
    public string Title { get; set; } = "";
    public List<Rung> Rungs { get; } = new();

    public bool IsMain => Name.Equals("LAD2", StringComparison.OrdinalIgnoreCase) ||
                          Name.Equals("LADDER", StringComparison.OrdinalIgnoreCase) ||
                          Name.Equals("MAIN", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Name} ({Rungs.Count} rungs)";
}