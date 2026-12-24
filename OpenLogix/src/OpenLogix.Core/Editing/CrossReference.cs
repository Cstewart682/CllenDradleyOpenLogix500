using System.Text.RegularExpressions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Editing;

/// <summary>One place an address is used: a program, rung and element.</summary>
public sealed record CrossRefUsage(string ProgramName, int RungIndex, int RungNumber, int ElementIndex);

/// <summary>An address (or address-like operand) and every location that references it.</summary>
public sealed class CrossRefEntry
{
    public required string Address { get; init; }
    public List<CrossRefUsage> Usages { get; } = new();
    public int Count => Usages.Count;
}

/// <summary>
/// Builds an address cross-reference across all ladder programs: for every address-like operand
/// (e.g. <c>N7:10</c>, <c>B3:0/1</c>, <c>T4:7.ACC</c>, <c>#N7:0</c>), the list of rungs/elements
/// that use it. Backs the Cross-Reference report (RSLogix Micro help 199661).
/// </summary>
public static class CrossReference
{
    // File-type letters, ':', element number, optional .qualifier and /bit. A leading '#'
    // (pointer/file-address operand) is kept as part of the address text.
    private static readonly Regex AddressPattern =
        new(@"#?[A-Za-z]{1,2}\d*:\d+(?:\.[A-Za-z]+)?(?:/\d+)?", RegexOptions.Compiled);

    public static List<CrossRefEntry> Build(IEnumerable<LadderProgram> programs)
    {
        var map = new Dictionary<string, CrossRefEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var program in programs)
        {
            for (int r = 0; r < program.Rungs.Count; r++)
            {
                var rung = program.Rungs[r];
                for (int e = 0; e < rung.Elements.Count; e++)
                {
                    if (rung.Elements[e].Instruction is not { } inst) continue;
                    foreach (string op in inst.Operands)
                    {
                        foreach (Match m in AddressPattern.Matches(op))
                        {
                            string addr = m.Value;
                            if (!map.TryGetValue(addr, out var entry))
                            {
                                entry = new CrossRefEntry { Address = addr };
                                map[addr] = entry;
                            }
                            entry.Usages.Add(new CrossRefUsage(program.Name, r, rung.Number, e));
                        }
                    }
                }
            }
        }

        return map.Values
            .OrderBy(e => e.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}