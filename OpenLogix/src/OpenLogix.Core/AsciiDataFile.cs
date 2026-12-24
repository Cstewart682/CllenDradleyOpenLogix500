using System;
using System.Globalization;
using System.Text;

namespace OpenLogix.Core;

/// <summary>
/// Plain-text (ASCII) exchange for a single data file, the RSLogix "export/import data table" idea
/// (help 199541 family). This is an <b>open, self-documented format</b> — not a byte-claim of the
/// legacy RSLogix ASCII layout, which could not be verified against the install. Round-trips cleanly:
/// <c>Import(Export(f)) == f</c> for every single-word-per-element file.
/// </summary>
/// <remarks>
/// Line grammar: <c>&lt;address&gt; &lt;value&gt;</c>, whitespace-separated; blank lines and
/// <c>#</c> comments are ignored. Word files use <c>NAME:elem</c>; bit-addressable files use
/// <c>NAME:elem/bit</c>. Values are 16-bit (0..65535) or 0/1 for bits. Multi-word files
/// (timers/counters, 3 words per element) are not supported yet and raise <see cref="NotSupportedException"/>.
/// </remarks>
public static class AsciiDataFile
{
    public static string Export(DataFile f)
    {
        EnsureSupported(f);
        var sb = new StringBuilder();
        sb.AppendLine("# OpenLogix ASCII data export");
        sb.AppendLine($"# file: {f.Name} ({f.ElementCount} elements)");
        sb.AppendLine("# format: <address> <value>   (bit files use file:elem/bit)");
        if (f.BitAddressable)
        {
            for (int e = 0; e < f.ElementCount; e++)
                for (int b = 0; b < 16; b++)
                    sb.AppendLine($"{f.Name}:{e}/{b} {(f.GetBit(e, b) ? 1 : 0)}");
        }
        else
        {
            for (int e = 0; e < f.ElementCount; e++)
                sb.AppendLine($"{f.Name}:{e} {f.GetWord(e)}");
        }
        return sb.ToString();
    }

    /// <summary>Applies the ASCII text to <paramref name="f"/>. Returns the number of assignments made.
    /// Throws <see cref="FormatException"/> with a line number on a malformed line.</summary>
    public static int Import(DataFile f, string text)
    {
        EnsureSupported(f);
        int applied = 0, lineNo = 0;
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                throw new FormatException($"Line {lineNo}: expected \"<address> <value>\", got \"{line}\".");
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw new FormatException($"Line {lineNo}: \"{parts[1]}\" is not an integer value.");

            var addr = parts[0];
            int colon = addr.IndexOf(':');
            if (colon <= 0 || !string.Equals(addr[..colon], f.Name, StringComparison.OrdinalIgnoreCase))
                throw new FormatException($"Line {lineNo}: address \"{addr}\" does not belong to file {f.Name}.");
            var rest = addr[(colon + 1)..];

            int slash = rest.IndexOf('/');
            if (slash >= 0)
            {
                if (!f.BitAddressable)
                    throw new FormatException($"Line {lineNo}: {f.Name} is not bit-addressable, cannot set \"{addr}\".");
                if (!int.TryParse(rest[..slash], out int elem) || !int.TryParse(rest[(slash + 1)..], out int bit)
                    || elem < 0 || elem >= f.ElementCount || bit < 0 || bit > 15)
                    throw new FormatException($"Line {lineNo}: bit address \"{addr}\" is out of range.");
                f.SetBit(elem, bit, value != 0);
            }
            else
            {
                if (!int.TryParse(rest, out int elem) || elem < 0 || elem >= f.ElementCount)
                    throw new FormatException($"Line {lineNo}: element \"{addr}\" is out of range.");
                f.SetWord(elem, 0, value);
            }
            applied++;
        }
        return applied;
    }

    private static void EnsureSupported(DataFile f)
    {
        if (f.WordsPerElement != 1)
            throw new NotSupportedException(
                $"ASCII exchange supports single-word-per-element files; {f.Name} has {f.WordsPerElement} words/element.");
    }
}