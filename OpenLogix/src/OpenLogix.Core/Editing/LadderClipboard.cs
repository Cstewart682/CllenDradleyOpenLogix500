using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Editing;

/// <summary>
/// Editor clipboard for ladder rungs. Copied rungs are deep-cloned at copy time, so later edits
/// to the source rung do not affect what is pasted. Paste inserts fresh clones, leaving the
/// clipboard intact (copy/paste/cut all route through here).
/// </summary>
public static class LadderClipboard
{
    private static List<Rung>? _contents;

    public static bool HasContents => _contents is { Count: > 0 };
    public static int Count => _contents?.Count ?? 0;

    /// <summary>Deep-clones a contiguous range of rungs into the clipboard.</summary>
    public static void Copy(IReadOnlyList<Rung> rungs, int startIndex, int count)
    {
        if (startIndex < 0 || count <= 0 || startIndex + count > rungs.Count)
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        _contents = rungs.Skip(startIndex).Take(count).Select(CloneRung).ToList();
    }

    public static void Clear() => _contents = null;

    // ---- instruction-level clipboard ---------------------------------------------------------
    private static Instruction? _instruction;

    public static bool HasInstruction => _instruction is not null;

    /// <summary>Deep-clones <paramref name="inst"/> into the instruction clipboard.</summary>
    public static void CopyInstruction(Instruction inst) =>
        _instruction = new Instruction(inst.Def, inst.Operands);

    /// <summary>A fresh clone of the copied instruction, or null when the clipboard is empty.</summary>
    public static Instruction? GetInstructionClone() =>
        _instruction is null ? null : new Instruction(_instruction.Def, _instruction.Operands);

    public static void ClearInstruction() => _instruction = null;

    /// <summary>
    /// Inserts clones of the clipboard rungs into <paramref name="program"/> so the first copied
    /// rung lands at <paramref name="insertAt"/>; returns the number pasted.
    /// </summary>
    public static int Paste(LadderProgram program, int insertAt)
    {
        if (_contents is null || _contents.Count == 0) return 0;
        insertAt = Math.Clamp(insertAt, 0, program.Rungs.Count);
        foreach (var rung in _contents.Select(CloneRung))
            program.Rungs.Insert(insertAt++, rung);
        return _contents.Count;
    }

    /// <summary>Structural deep clone of a rung: elements, branch tokens, instructions, operands.</summary>
    public static Rung CloneRung(Rung source)
    {
        var clone = new Rung { Number = source.Number, Comment = source.Comment };
        foreach (var el in source.Elements)
            clone.Elements.Add(CloneElement(el));
        return clone;
    }

    private static RungElement CloneElement(RungElement source)
    {
        var clone = new RungElement { Role = source.Role };
        if (source.Instruction is { } inst)
            clone.Instruction = new Instruction(inst.Def, inst.Operands);
        return clone;
    }
}