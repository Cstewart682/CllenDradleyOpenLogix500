using System.Text;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Editing;

/// <summary>
/// A deep, serialisable snapshot of one ladder program's editable structure — rungs, branch
/// tokens, instructions and operands, rung comments. Used by the undo/redo manager and by the
/// clipboard. Scan-only state (<see cref="Rung.RungTrue"/>) and instruction scratch are not part
/// of a snapshot: they are recomputed by the scan engine, not user data.
/// </summary>
public sealed class LadderSnapshot
{
    public required string ProgramName { get; init; }
    public string ProgramComment { get; set; } = "";
    public List<RungState> Rungs { get; } = new();

    public sealed class RungState
    {
        public string Comment = "";
        public List<ElementState> Elements = new();
    }

    public sealed class ElementState
    {
        public ElementRole Role;
        /// <summary>Mnemonic, or null when the element carries no instruction (branch token / empty).</summary>
        public string? Mnemonic;
        public string[] Operands = Array.Empty<string>();
    }

    /// <summary>Captures the editable structure of <paramref name="program"/> by value.</summary>
    public static LadderSnapshot Capture(LadderProgram program)
    {
        var snap = new LadderSnapshot { ProgramName = program.Name, ProgramComment = program.Comment };
        foreach (var rung in program.Rungs)
        {
            var rs = new LadderSnapshot.RungState { Comment = rung.Comment };
            foreach (var el in rung.Elements)
            {
                var es = new LadderSnapshot.ElementState { Role = el.Role };
                if (el.Instruction is { } inst)
                {
                    es.Mnemonic = inst.Def.Mnemonic;
                    es.Operands = inst.Operands.ToArray();
                }
                rs.Elements.Add(es);
            }
            snap.Rungs.Add(rs);
        }
        return snap;
    }

    /// <summary>
    /// Restores this snapshot into the live <paramref name="program"/>, mutating the existing
    /// object graph in place (rung and element lists keep their identity) so the scan engine and
    /// the editor's index-based selection stay consistent. Rungs and elements are matched by
    /// index; count differences are grown/shrunk at the tail.
    /// </summary>
    public void Restore(LadderProgram program)
    {
        program.Comment = ProgramComment;

        // Grow or shrink the rung list to the snapshot's rung count.
        while (program.Rungs.Count > Rungs.Count)
            program.Rungs.RemoveAt(program.Rungs.Count - 1);
        while (program.Rungs.Count < Rungs.Count)
            program.Rungs.Add(new Rung());

        for (int i = 0; i < Rungs.Count; i++)
            RestoreRung(program.Rungs[i], Rungs[i]);
    }

    private static void RestoreRung(Rung rung, RungState state)
    {
        rung.Comment = state.Comment;

        while (rung.Elements.Count > state.Elements.Count)
            rung.Elements.RemoveAt(rung.Elements.Count - 1);
        while (rung.Elements.Count < state.Elements.Count)
            rung.Elements.Add(new RungElement());

        for (int j = 0; j < state.Elements.Count; j++)
            RestoreElement(rung.Elements[j], state.Elements[j]);
    }

    private static void RestoreElement(RungElement el, ElementState state)
    {
        el.Role = state.Role;

        if (state.Mnemonic is null)
        {
            el.Instruction = null;
            return;
        }

        var def = InstructionCatalog.Find(state.Mnemonic);
        if (def is null)
        {
            // An instruction the catalog no longer knows: keep the element as-is rather than
            // destroy data we cannot reconstruct.
            return;
        }

        if (el.Instruction is null || !ReferenceEquals(el.Instruction.Def, def))
            el.Instruction = new Instruction(def, state.Operands);
        else
        {
            el.Instruction.Operands.Clear();
            el.Instruction.Operands.AddRange(state.Operands);
        }
    }

    /// <summary>
    /// A compact structural signature of the snapshot. Two snapshots with equal signatures have
    /// identical editable structure; the editor uses this to skip recording no-op edits.
    /// </summary>
    public string Signature()
    {
        var sb = new StringBuilder();
        sb.Append(ProgramName).Append('|').Append(ProgramComment);
        foreach (var r in Rungs)
        {
            sb.Append("\nR:").Append(r.Comment);
            foreach (var e in r.Elements)
            {
                sb.Append('\n').Append((int)e.Role).Append(':').Append(e.Mnemonic ?? "-");
                foreach (var op in e.Operands)
                    sb.Append(',').Append(op);
            }
        }
        return sb.ToString();
    }
}