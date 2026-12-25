using System;
using System.Text;

namespace OpenLogix.Core;

/// <summary>
/// Plain-text exchange for the symbol / description database, mirroring <see cref="AsciiDataFile"/>:
/// an open, self-documented format (not a byte-claim of any legacy RSLogix layout). Round-trips:
/// <c>Import(Export(s)) == s</c>.
/// </summary>
/// <remarks>
/// Line grammar: <c>&lt;address&gt; &lt;description&gt;</c> — the address ends at the first run of
/// whitespace; the rest of the line (spaces included) is the description. Blank lines and
/// <c>#</c> comments are ignored. Addresses must parse (<see cref="Address"/>); malformed lines
/// raise <see cref="FormatException"/> with a line number.
/// </remarks>
public static class AsciiSymbols
{
    public static string Export(SymbolStore store)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# OpenLogix ASCII symbol export");
        sb.AppendLine("# format: <address> <description>   (# comments and blank lines ignored)");
        foreach (var e in store.Entries)
            sb.AppendLine($"{e.Address} {e.Description}");
        return sb.ToString();
    }

    /// <summary>Applies the ASCII text to <paramref name="store"/>. Returns the number of entries
    /// applied. Throws <see cref="FormatException"/> with a line number on a malformed line.</summary>
    public static int Import(SymbolStore store, string text)
    {
        int applied = 0, lineNo = 0;
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int sp = line.IndexOfAny(new[] { ' ', '\t' });
            if (sp <= 0)
                throw new FormatException($"Line {lineNo}: expected \"<address> <description>\", got \"{line}\".");

            var addr = line[..sp];
            var desc = line[(sp + 1)..].Trim();
            if (!store.Set(addr, desc))
                throw new FormatException($"Line {lineNo}: \"{addr}\" is not a valid address.");
            applied++;
        }
        return applied;
    }
}