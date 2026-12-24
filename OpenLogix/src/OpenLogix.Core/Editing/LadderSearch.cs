using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Editing;

/// <summary>Which part of a ladder element a search match was found in.</summary>
public enum SearchField
{
    Mnemonic,
    Operand,
    RungComment,
    ProgramComment,
}

/// <summary>One text match found while scanning ladder programs.</summary>
public sealed record SearchMatch(
    string ProgramName,
    int RungIndex,
    int RungNumber,
    int ElementIndex,
    SearchField Field,
    string FieldText,
    string MatchedText);

/// <summary>Restricts where a search looks.</summary>
[Flags]
public enum SearchScope
{
    Instructions = 1,
    Operands = 2,
    Comments = 4,
    All = Instructions | Operands | Comments,
}

/// <summary>
/// Case-insensitive text search across ladder programs: instruction mnemonics, operand strings
/// and rung/program comments. Backs the editor's Find/Replace and "search results" views.
/// </summary>
public static class LadderSearch
{
    public static List<SearchMatch> Find(IEnumerable<LadderProgram> programs, string text, SearchScope scope)
    {
        var matches = new List<SearchMatch>();
        if (string.IsNullOrWhiteSpace(text)) return matches;
        foreach (var program in programs)
        {
            if ((scope & SearchScope.Comments) != 0 &&
                program.Comment.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(new SearchMatch(program.Name, -1, -1, -1,
                    SearchField.ProgramComment, program.Comment, text));
            }

            for (int r = 0; r < program.Rungs.Count; r++)
            {
                var rung = program.Rungs[r];
                if ((scope & SearchScope.Comments) != 0 &&
                    rung.Comment.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(new SearchMatch(program.Name, r, rung.Number, -1,
                        SearchField.RungComment, rung.Comment, text));
                }

                for (int e = 0; e < rung.Elements.Count; e++)
                {
                    var el = rung.Elements[e];
                    if (el.Instruction is not { } inst) continue;

                    if ((scope & SearchScope.Instructions) != 0 &&
                        inst.Def.Mnemonic.Contains(text, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(new SearchMatch(program.Name, r, rung.Number, e,
                            SearchField.Mnemonic, inst.Def.Mnemonic, text));
                    }

                    if ((scope & SearchScope.Operands) != 0)
                    {
                        for (int o = 0; o < inst.Operands.Count; o++)
                        {
                            if (inst.Operands[o].Contains(text, StringComparison.OrdinalIgnoreCase))
                            {
                                matches.Add(new SearchMatch(program.Name, r, rung.Number, e,
                                    SearchField.Operand, $"operand {o + 1}", inst.Operands[o]));
                                break;   // one hit per element is enough to locate it
                            }
                        }
                    }
                }
            }
        }
        return matches;
    }

    /// <summary>
    /// Replaces <paramref name="oldText"/> with <paramref name="newText"/> in every operand of
    /// every instruction whose operand contains it (case-insensitive, whole-operand match).
    /// Returns the number of operands changed. Mnemonics and comments are not replaced here.
    /// </summary>
    public static int ReplaceOperands(IEnumerable<LadderProgram> programs, string oldText, string newText)
    {
        if (string.IsNullOrEmpty(oldText)) return 0;
        int count = 0;
        foreach (var program in programs)
        {
            foreach (var rung in program.Rungs)
            {
                foreach (var el in rung.Elements)
                {
                    if (el.Instruction is not { } inst) continue;
                    for (int o = 0; o < inst.Operands.Count; o++)
                    {
                        if (inst.Operands[o].Contains(oldText, StringComparison.OrdinalIgnoreCase))
                        {
                            inst.Operands[o] = inst.Operands[o].Replace(oldText, newText, StringComparison.OrdinalIgnoreCase);
                            count++;
                        }
                    }
                }
            }
        }
        return count;
    }
}