using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenLogix.Core.Addressing;

/// <summary>
/// A parsed SLC 500 / MicroLogix data address.
/// <para>Grammar (per RSLogix "Help addresses" documentation):</para>
/// <list type="bullet">
/// <item><description><c>N7:15</c> — element address: file type + number, colon, element (word).</description></item>
/// <item><description><c>B3:64/15</c> — bit address: slash separates the bit from the element.</description></item>
/// <item><description><c>T4:7.ACC</c> — word qualifier: period selects a word inside a timer/counter element
/// (ACC = accumulator, PRE = preset). <c>T4:7.DN</c> — status-bit qualifier (EN/TT/DN, CU/CD/DN/OV/UN).</description></item>
/// <item><description><c>I:4.1/3</c> — I/O bit address: the period separates the word from the slot, the slash the
/// bit from the word (slot 4, word 1, bit 3). Equivalent linear form: <c>I:4/19</c> (bit = word*16 + bit).</description></item>
/// <item><description><c>#N7:3</c> — <b>indexed</b> address: the '#' prefix marks an offset taken from
/// status word S:24 at scan time (help 199356); the offset may be negative.</description></item>
/// <item><description><c>B3:[N7:1]/[N7:12]</c> — <b>indirect</b> address: bracketed substitute addresses
/// supply the element and/or bit numbers at scan time (help 199357), e.g. <c>B3:[N7:1]</c> takes the word
/// number from N7:1 and <c>B3:0/[N7:12]</c> takes the bit number from N7:12.</description></item>
/// </list>
/// I/O and status files carry no file number (<c>I:0.0/5</c>, <c>S:1/15</c>). For I/O files the Element field
/// holds the slot number and Bit is linearized (0..255); v1 supports the base unit (slot 0) only.
/// </summary>
public readonly struct Address : IEquatable<Address>
{
    /// <summary>File type letters: I, O, S, B, R, T, C, N, F, ST (strings), etc.</summary>
    public string FileType { get; }

    /// <summary>File number (the digits after the letter, e.g. 7 in N7:12). 0 for numberless files (I, O, S).</summary>
    public int FileNumber { get; }

    /// <summary>
    /// Element index within the file. For I/O files this is the SLOT number; for timer/counter files the
    /// 3-word element; for all others the word index.
    /// </summary>
    public int Element { get; }

    /// <summary>
    /// Bit index: 0-15 for normal files; for I/O files a linearized bit 0-255 (word*16 + bit), -1 when not a bit reference.
    /// </summary>
    public int Bit { get; }

    /// <summary>
    /// Qualifier for timer/counter references: "", EN, TT, DN (timers), CU, CD, DN, OV, UN (counters),
    /// or the word qualifiers ACC/PRE. Empty string when not applicable.
    /// </summary>
    public string Qualifier { get; }

    /// <summary>True when written with a leading '#': indexed addressing, offset applied from S:24
    /// at scan time (help 199356).</summary>
    public bool IsIndexed { get; }

    /// <summary>Indirect addressing (help 199357): substitute address supplying the element number
    /// (<c>B3:[N7:1]</c>). Null when the element is a literal.</summary>
    public AddressSub? ElementSub { get; }

    /// <summary>Indirect addressing: substitute address supplying the bit number
    /// (<c>B3:0/[N7:12]</c>). Null when the bit is a literal or absent.</summary>
    public AddressSub? BitSub { get; }

    public bool IsBit => Bit >= 0 || BitSub is not null;

    /// <summary>True for status-bit qualifiers on timer/counter elements (bit access).</summary>
    public bool IsQualBit => Qualifier.Length > 0 && !IsWordQual;

    /// <summary>True for word qualifiers (.ACC / .PRE) selecting a word inside a timer/counter element.</summary>
    public bool IsWordQual => Qualifier is "ACC" or "PRE";

    public Address(string fileType, int fileNumber, int element, int bit = -1, string qualifier = "",
        bool isIndexed = false, AddressSub? elementSub = null, AddressSub? bitSub = null)
    {
        FileType = fileType ?? throw new ArgumentNullException(nameof(fileType));
        FileNumber = fileNumber;
        Element = element;
        Bit = bit;
        Qualifier = qualifier ?? "";
        IsIndexed = isIndexed;
        ElementSub = elementSub;
        BitSub = bitSub;
    }

    /// <summary>Largest legal bit number for this file type (I/O images linearize up to 255).</summary>
    public int MaxBit => FileType is "I" or "O" ? 255 : 15;

    public bool IsValid => FileType.Length > 0 && Element >= 0 && Bit >= -1 && Bit <= MaxBit;

    private static readonly Regex Direct = new(
        @"^(?<type>[A-Za-z]{1,2})(?<file>\d*):(?<element>\d+|\[[^\]]+\])(?:\.(?<ioword>\d+))?(/(?<bit>\d{1,3}|\[[^\]]+\]))?(?:\.(?<qual>[A-Za-z]{1,3}))?$",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture);

    public static bool TryParse(string? text, out Address address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        // Leading '#' marks indexed addressing (offset from S:24, help 199356).
        bool indexed = false;
        if (text[0] == '#') { indexed = true; text = text.Substring(1); }
        var m = Direct.Match(text);
        if (!m.Success) return false;

        var type = m.Groups["type"].Value.ToUpperInvariant();
        // 'ST' string files; everything else is single letter.
        if (type.Length > 1 && type != "ST") return false;

        bool isIo = type is "I" or "O";

        // File number is optional (I/O and status files are numberless); default 0.
        int file = 0;
        var fileStr = m.Groups["file"].Value;
        if (fileStr.Length > 0 && !int.TryParse(fileStr, NumberStyles.None, CultureInfo.InvariantCulture, out file)) return false;

        // Element: literal digits, or a bracketed substitute address for indirect addressing (help 199357).
        AddressSub? elementSub = null;
        int element = 0;
        var elemRaw = m.Groups["element"].Value;
        if (elemRaw.StartsWith('['))
        {
            if (!TryParse(elemRaw[1..^1], out var es) || es.IsBit || es.IsIndexed) return false;
            elementSub = new AddressSub(es);
        }
        else if (!int.TryParse(elemRaw, NumberStyles.None, CultureInfo.InvariantCulture, out element)) return false;

        // Dotted element component (slot.word) is only meaningful for I/O files.
        bool hasIoWord = m.Groups["ioword"].Success;
        if (hasIoWord && !isIo) return false;
        if (hasIoWord && elementSub is not null) return false;   // indirect + I/O slot word not supported
        if (!int.TryParse(m.Groups["ioword"].Value, out var ioWord)) ioWord = 0;

        // Bit: literal, or a bracketed substitute address.
        int bit = -1;
        AddressSub? bitSub = null;
        if (m.Groups["bit"].Success)
        {
            var bitRaw = m.Groups["bit"].Value;
            if (bitRaw.StartsWith('['))
            {
                if (!TryParse(bitRaw[1..^1], out var bs) || bs.IsBit || bs.IsIndexed) return false;
                bitSub = new AddressSub(bs);
            }
            else if (!int.TryParse(bitRaw, out bit)) return false;
        }

        if (bit >= 0)
        {
            if (isIo)
            {
                // Linearize: word component * 16 + bit component. With an explicit word part, the
                // bit after the slash must be 0-15 (it is a bit within that word).
                if (hasIoWord && bit > 15) return false;
                bit = ioWord * 16 + bit;
                if (bit > 255) return false;
            }
            else if (bit > 15)
            {
                return false;
            }
        }

        var qual = m.Groups["qual"].Success ? m.Groups["qual"].Value.ToUpperInvariant() : "";
        if (qual.Length > 0)
        {
            // Qualifiers require a timer/counter file.
            if (type != "T" && type != "C") return false;
            if (!TimerQualifiers.Contains(qual) && !CounterQualifiers.Contains(qual) && !WordQualifiers.Contains(qual)) return false;
            // A word qualifier (.ACC/.PRE) selects a whole word; it cannot combine with a bit reference.
            if (WordQualifiers.Contains(qual) && bit >= 0) return false;
        }

        address = new Address(type, file, element, bit, qual, indexed, elementSub, bitSub);
        return address.IsValid;
    }

    public static Address Parse(string text) =>
        TryParse(text, out var a) ? a : throw new FormatException($"'{text}' is not a valid PLC address.");

    public static readonly HashSet<string> TimerQualifiers = new(StringComparer.Ordinal) { "EN", "TT", "DN" };
    public static readonly HashSet<string> CounterQualifiers = new(StringComparer.Ordinal) { "CU", "CD", "DN", "OV", "UN" };
    public static readonly HashSet<string> WordQualifiers = new(StringComparer.Ordinal) { "ACC", "PRE" };

    public override string ToString()
    {
        // Numberless I/O and status files print without a file number.
        var numPart = (FileType is "I" or "O" or "S" && FileNumber == 0) ? "" : FileNumber.ToString(CultureInfo.InvariantCulture);
        var elem = ElementSub is null ? Element.ToString(CultureInfo.InvariantCulture) : $"[{ElementSub}]";
        var s = $"{(IsIndexed ? "#" : "")}{FileType}{numPart}:{elem}";
        if (BitSub is not null) s += $"/[{BitSub}]";
        else if (IsBit) s += $"/{Bit}";
        if (Qualifier.Length > 0) s += $".{Qualifier}";
        return s;
    }

    public bool Equals(Address other) =>
        string.Equals(FileType, other.FileType, StringComparison.Ordinal) &&
        FileNumber == other.FileNumber && Element == other.Element &&
        Bit == other.Bit && string.Equals(Qualifier, other.Qualifier, StringComparison.Ordinal) &&
        IsIndexed == other.IsIndexed &&
        Nullable.Equals(ElementSub?.Value, other.ElementSub?.Value) &&
        Nullable.Equals(BitSub?.Value, other.BitSub?.Value);

    public override bool Equals(object? obj) => obj is Address a && Equals(a);
    public override int GetHashCode() => HashCode.Combine(FileType, FileNumber, Element, Bit, Qualifier,
        IsIndexed, ElementSub?.Value.GetHashCode() ?? 0, BitSub?.Value.GetHashCode() ?? 0);
    public static bool operator ==(Address left, Address right) => left.Equals(right);
    public static bool operator !=(Address left, Address right) => !left.Equals(right);
}

/// <summary>
/// Reference wrapper for indirect-address substitute addresses. <see cref="Address"/> is a struct,
/// so a plain <c>Address?</c> field would create a layout cycle (CS0523); the wrapper keeps the
/// address data with value semantics behind a reference.
/// </summary>
public sealed class AddressSub
{
    public Address Value { get; }
    public AddressSub(Address value) => Value = value;
    public override string ToString() => Value.ToString();
}