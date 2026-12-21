using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OpenLogix.Core.Instructions;

/// <summary>
/// Instruction definitions for unrecognized opcodes that the .RSS importer keeps
/// verbatim as <c>OP_Nx</c> mnemonics (see RssImporter). These are deliberately NOT
/// part of the instruction catalog: they cannot be inserted from the palette, the
/// scan engine does not execute them (Executable = false), but they are valid
/// members of an imported project and must round-trip through .olx save/load.
/// </summary>
public static class SyntheticInstructions
{
    private static readonly Regex OpMnemonic =
        new(@"^OP_([0-9A-Fa-f]{2})$", RegexOptions.Compiled);

    private static readonly Dictionary<string, InstructionDef> _defs = new();

    /// <summary>
    /// Gets (creating on first use) the cached definition for an <c>OP_Nx</c> mnemonic
    /// with the given operand count, or null when the mnemonic is not in that form.
    /// The mnemonic itself carries the opcode (OP_15 → 0x15), so the display name can
    /// be reconstructed without extra metadata.
    /// </summary>
    public static InstructionDef? GetDef(string mnemonic, int operandCount)
    {
        string mn = mnemonic ?? "";
        Match m = OpMnemonic.Match(mn);
        if (!m.Success) return null;

        string normalized = mn.ToUpperInvariant();
        string key = $"{normalized}:{operandCount}";
        if (!_defs.TryGetValue(key, out InstructionDef? def))
        {
            int op = Convert.ToInt32(m.Groups[1].Value, 16);
            var operands = new OperandDef[operandCount];
            for (int k = 0; k < operandCount; k++)
                operands[k] = new OperandDef($"Operand{k + 1}", OperandKind.Text);
            def = new InstructionDef
            {
                Mnemonic = normalized,
                Name = $"Unrecognized instruction (opcode 0x{op:X2})",
                Category = "Unrecognized (imported)",
                Operands = operands,
                Executable = false,
            };
            _defs[key] = def;
        }
        return def;
    }
}