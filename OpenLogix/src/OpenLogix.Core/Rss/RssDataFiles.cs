using System.Text;

namespace OpenLogix.Core.Rss;

/// <summary>
/// One data file definition extracted from the DATA_FILES stream of an .RSS file.
/// </summary>
/// <param name="Number">Data file number (e.g. 241 for N241).</param>
/// <param name="TypeName">The add-on's descriptive name (e.g. "NODE MISC").</param>
/// <param name="Letter">MicroLogix file type letter (N, B, T, ST, F, MG...). Null when the
/// name is not in the known type map; such files are reported but not turned into tables.</param>
/// <param name="ElementCount">Element count from the record's size field (F0).</param>
/// <param name="WordsPerElement">Words per element (F1, clamped to 1..4).</param>
/// <param name="InitialWords">Initial word values when the record's value region decoded
/// cleanly (length matched exactly); null otherwise (file imports zeroed).</param>
public sealed record RssDataFileDef(
    int Number,
    string TypeName,
    string? Letter,
    int ElementCount,
    int WordsPerElement,
    int[]? InitialWords);

/// <summary>
/// Parser for the DATA_FILES stream of RSLogix Micro .RSS files (v1).
/// <para>
/// The stream is an MFC serialization holding a type catalog (OUTPUT, INPUT, STATUS, BINARY,
/// TIMER, COUNTER, CONTROL, INTEGER, FLOAT), a table of 236 standard file slots (numbers
/// 9..254 minus the add-on-registered numbers), and one record per add-on-defined data file.
/// Each add-on file record ends with <c>[num u16][00][u8 len][TypeName]</c> and carries a
/// size field (elements) and a words-per-element field before its value region.
/// </para>
/// <para>
/// File-type letters are resolved from the descriptive name via <see cref="NameToLetter"/>
/// (verified against the sample project's ladder operand references); unmapped names import
/// as reported-but-uncreated. Initial values are seeded only when the value region length
/// matches the declared element count exactly — structured records (messages, descriptions)
/// deliberately do not match and import zeroed. Timer records are never seeded here; timer
/// presets come from the ladder's timer-definition records instead (see RssImporter).
/// </para>
/// </summary>
public static class RssDataFiles
{
    /// <summary>Add-on type name → MicroLogix file letter. Verified against the sample's
    /// ladder operands (NODE TIMER→T238, NODE MISC→N241, DC FLOATS→F244, DC MSGS→MG243, ...).</summary>
    private static readonly Dictionary<string, string> NameToLetter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NODE TIMER"] = "T",
        ["NODE STS"] = "B",
        ["NODE CTRL"] = "B",
        ["NODE MISC"] = "N",
        ["NODE DESCR"] = "ST",
        ["DC MSGS"] = "MG",
        ["DC FLOATS"] = "F",
        ["DC STATUS"] = "B",
        ["DC CMMNDS"] = "B",
        ["DC MISC"] = "N",
        ["SCAN TIMER"] = "T",
    };

    public static IReadOnlyList<RssDataFileDef> Parse(byte[] body)
    {
        var defs = new List<RssDataFileDef>();
        int n = body.Length;
        int i = 0;
        while (i + 8 < n)
        {
            // Tail pattern: [num u16][00][u8 len][printable name][00 00 00 ...]
            int num = body[i] | (body[i + 1] << 8);
            if (num is < 200 or > 255 || body[i + 2] != 0)
            {
                i++;
                continue;
            }
            int len = body[i + 3];
            if (len is < 5 or > 16 || i + 4 + len + 3 > n)
            {
                i++;
                continue;
            }
            string name = Encoding.ASCII.GetString(body, i + 4, len);
            if (!IsTypeName(name))
            {
                i++;
                continue;
            }
            // Record terminator: at least 3 zero bytes, then 03 80 or end of stream.
            int after = i + 4 + len;
            int zeros = 0;
            while (after + zeros < n && body[after + zeros] == 0 && zeros < 8) zeros++;
            if (zeros < 3) { i++; continue; }
            if (after + zeros < n && !(body[after + zeros] == 0x03 && body[after + zeros + 1] == 0x80))
            {
                i++;
                continue;
            }

            // Locate the record start by walking back to a 03 80 marker with a valid shape.
            int start = FindRecordStart(body, i - 2);
            if (start < 0) { i++; continue; }

            defs.Add(BuildDef(body, start, num, name, i));
            i = after + zeros;   // continue after this record
        }
        return defs;
    }

    private static bool IsTypeName(string s)
    {
        if (s.Length < 5 || s.Length > 16) return false;
        if (!char.IsUpper(s[0])) return false;
        foreach (char c in s)
            if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is ' ' or '.' or '_' or '-'))
                return false;
        return true;
    }

    /// <summary>
    /// Walks backwards from <paramref name="from"/> to the nearest 03 80 whose shape matches
    /// either the custom-file record layout (ID u16, 6 zero bytes, F0 u16, F1 u16, 00 00, FF FF)
    /// or the standard-slot layout (ID 0x0A, 12 zero bytes, FF FF).
    /// </summary>
    private static int FindRecordStart(byte[] body, int from)
    {
        int n = body.Length;
        for (int p = from; p >= 0; p--)
        {
            if (body[p] != 0x03 || body[p + 1] != 0x80) continue;
            if (p + 18 > n) continue;
            ushort id = (ushort)(body[p + 2] | (body[p + 3] << 8));
            bool sixZero = true, twelveZero = true;
            for (int k = 4; k <= 9; k++) if (body[p + k] != 0) sixZero = false;
            for (int k = 4; k <= 15; k++) if (body[p + k] != 0) twelveZero = false;
            bool marker = body[p + 16] == 0xFF && body[p + 17] == 0xFF;
            if (!marker) continue;
            if (id == 0x0A && twelveZero) return p;      // standard slot record
            if (id != 0x0A && sixZero) return p;        // custom file record
        }
        return -1;
    }

    private static RssDataFileDef BuildDef(byte[] body, int start, int number, string name, int tailNumPos)
    {
        ushort id = (ushort)(body[start + 2] | (body[start + 3] << 8));
        bool isSlot = id == 0x0A;

        string? letter = NameToLetter.TryGetValue(name, out string? l) ? l : null;

        if (isSlot)
        {
            // Standard slot record: no size fields; element count unknown.
            return new RssDataFileDef(number, name, letter, 0, 1, null);
        }

        int f0 = body[start + 10] | (body[start + 11] << 8);   // element count
        int f1 = body[start + 12] | (body[start + 13] << 8);   // words per element
        int wpe = f1 is >= 1 and <= 4 ? f1 : 1;

        // Value region: from after the FF FF marker to the tail's file-number field.
        int regionStart = start + 18;
        int regionLen = tailNumPos - regionStart;

        int[]? initial = null;
        if (letter is not null && letter != "T" && f0 > 0)
        {
            if (letter == "F")
            {
                // 32-bit little-endian IEEE754 floats, packed two words per element.
                if (regionLen == f0 * 4)
                {
                    initial = new int[f0 * 2];
                    for (int e = 0; e < f0; e++)
                    {
                        uint bits = (uint)(body[regionStart + e * 4]
                                         | (body[regionStart + e * 4 + 1] << 8)
                                         | (body[regionStart + e * 4 + 2] << 16)
                                         | (body[regionStart + e * 4 + 3] << 24));
                        initial[e * 2] = (int)(bits & 0xFFFF);
                        initial[e * 2 + 1] = (int)(bits >> 16);
                    }
                }
            }
            else if (regionLen == f0 * wpe * 2)
            {
                initial = new int[f0 * wpe];
                for (int w = 0; w < initial.Length; w++)
                    initial[w] = body[regionStart + w * 2] | (body[regionStart + w * 2 + 1] << 8);
            }
        }

        return new RssDataFileDef(number, name, letter, f0, wpe, initial);
    }
}