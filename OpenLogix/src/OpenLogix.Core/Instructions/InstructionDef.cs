using System;
using System.Collections.Generic;

namespace OpenLogix.Core.Instructions;

public enum OperandKind
{
    /// <summary>A bit address such as I:1/3, B3:0/5, N7:2.3.</summary>
    BitAddress,
    /// <summary>A word address such as N7:10, B3:0, T4:0.ACC.</summary>
    WordAddress,
    /// <summary>Either a word address or a 16-bit constant.</summary>
    WordAddressOrConstant,
    /// <summary>A file reference such as #N7:0, #B3:5 (source or destination of file instructions).</summary>
    FileAddress,
    /// <summary>A constant integer (preset, length, count).</summary>
    Constant,
    /// <summary>A bit mask (MVM).</summary>
    Mask,
    /// <summary>A timer element address (T4:0) — instruction supplies preset/timebase.</summary>
    TimerElement,
    /// <summary>A counter element address (C5:0).</summary>
    CounterElement,
    /// <summary>A timer time base: "0.01s" or "1.0s".</summary>
    TimeBase,
    /// <summary>A label number (JMP/LBL) or subroutine file number (JSR/SBR).</summary>
    LabelOrFileNumber,
    /// <summary>A data file name reference for block instructions (e.g. ST14:0 for ASCII).</summary>
    StringFileElement,
    /// <summary>Free-form text (comments/parameters for advanced instructions).</summary>
    Text,
}

public sealed record OperandDef(string Name, OperandKind Kind, bool Required = true, string? DefaultValue = null);

/// <summary>Static description of one ladder instruction type.</summary>
public sealed class InstructionDef
{
    public required string Mnemonic { get; init; }
    public required string Name { get; init; }          // e.g. "Examine If Closed"
    public required string Category { get; init; }
    public IReadOnlyList<OperandDef> Operands { get; init; } = Array.Empty<OperandDef>();

    /// <summary>False for instructions the v1 scan engine does not execute (MSG, PID, ASCII, HSC...).</summary>
    public bool Executable { get; init; } = true;

    /// <summary>True when the instruction appears as a series contact (input) rather than an output coil.</summary>
    public bool IsContact { get; set; }

    /// <summary>True when the instruction can appear in the branch (NST) stack area.</summary>
    public bool CanBranch { get; init; } = true;

    public override string ToString() => Mnemonic;
}