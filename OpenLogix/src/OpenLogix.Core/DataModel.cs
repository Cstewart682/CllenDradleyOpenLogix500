using System;
using System.Collections.Generic;
using System.Globalization;
using OpenLogix.Core.Addressing;

namespace OpenLogix.Core;

/// <summary>
/// One data file (table) in the controller memory: an array of 16-bit words.
/// Bit-addressable files (I, O, B3, S) expose bit access; timer/counter files use
/// three words per element (control word, preset, accumulated value).
/// </summary>
public sealed class DataFile
{
    public string Type { get; }        // "I","O","S","B","R","T","C","N","ST"...
    public int Number { get; }

    /// <summary>
    /// Registry key for a file: I/O and status files carry no number (<c>I</c>, <c>O</c>, <c>S</c>);
    /// all others include it (<c>N7</c>, <c>T4</c>, <c>B3</c>).
    /// </summary>
    public static string FileKey(string type, int number) => type is "I" or "O" or "S" ? type : $"{type}{number}";

    public string Name => FileKey(Type, Number);
    public int ElementCount { get; set; }
    public int WordsPerElement { get; }
    public int[] Words { get; private set; }

    /// <summary>True when elements are addressed as bits (file:/elem/bit).</summary>
    public bool BitAddressable { get; }

    public DataFile(string type, int number, int elementCount, int wordsPerElement = 1, bool bitAddressable = false)
    {
        Type = type;
        Number = number;
        ElementCount = elementCount;
        WordsPerElement = wordsPerElement;
        BitAddressable = bitAddressable;
        Words = new int[elementCount * wordsPerElement];
    }

    public DataFile Clone()
    {
        var f = new DataFile(Type, Number, ElementCount, WordsPerElement, BitAddressable);
        Array.Copy(Words, f.Words, Words.Length);
        return f;
    }

    /// <summary>
    /// Grow or shrink the file. Existing element values are preserved up to the smaller of the old
    /// and new sizes; grown elements read as zero. Raises when the new size is negative.
    /// </summary>
    public void Resize(int newElementCount)
    {
        if (newElementCount < 0) throw new ArgumentOutOfRangeException(nameof(newElementCount));
        if (newElementCount == ElementCount) return;
        var next = new int[newElementCount * WordsPerElement];
        int copy = Math.Min(Words.Length, next.Length);
        Array.Copy(Words, next, copy);
        Words = next;
        ElementCount = newElementCount;
    }

    private int WordIndex(int element, int offset = 0)
    {
        if ((uint)element >= (uint)ElementCount)
            throw new ArgumentOutOfRangeException(nameof(element), $"Element {element} out of range for {Name} (0..{ElementCount - 1}).");
        return element * WordsPerElement + offset;
    }

    public int GetWord(int element, int offset = 0) => Words[WordIndex(element, offset)];

    /// <summary>Stores a 16-bit word. Storage is unsigned (0..65535); consumers apply
    /// signed-16 interpretation where the instruction semantics require it (arithmetic,
    /// counter accumulation), so bit-mask operations (MVM, MEQ) round-trip cleanly.</summary>
    public void SetWord(int element, int offset, int value) => Words[WordIndex(element, offset)] = value & 0xFFFF;

    public bool GetBit(int element, int bit)
    {
        if ((uint)bit > 15) throw new ArgumentOutOfRangeException(nameof(bit));
        return (Words[WordIndex(element)] & (1 << bit)) != 0;
    }

    public void SetBit(int element, int bit, bool value)
    {
        if ((uint)bit > 15) throw new ArgumentOutOfRangeException(nameof(bit));
        var idx = WordIndex(element);
        if (value) Words[idx] |= 1 << bit;
        else Words[idx] &= ~(1 << bit);
    }

    // Timer element layout: word 0 = control/status, word 1 = preset, word 2 = accumulated.
    public int TimerPreset(int element) => GetWord(element, 1);
    public int TimerAccum(int element) => GetWord(element, 2);
    public void SetTimerPreset(int element, int value) => SetWord(element, 1, value);
    public void SetTimerAccum(int element, int value) => SetWord(element, 2, value);

    // Counter element layout mirrors timers. Counters are signed 16-bit: CTU counts up
    // toward the preset, CTD counts down past zero into negative territory.
    public int CounterPreset(int element) => GetWord(element, 1);
    public int CounterAccum(int element) => unchecked((short)GetWord(element, 2));
    public void SetCounterPreset(int element, int value) => SetWord(element, 1, value);
    public void SetCounterAccum(int element, int value) => SetWord(element, 2, value);

    public override string ToString() => $"{Name} ({ElementCount} elements)";
}

/// <summary>
/// The controller data memory: all data files plus address-based access helpers.
/// </summary>
public sealed class DataModel
{
    private readonly Dictionary<string, DataFile> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised after any word write; arguments: file, element, offset, new value.</summary>
    public event Action<DataFile, int, int, int>? WordWritten;

    public IReadOnlyCollection<DataFile> Files => _files.Values;

    public DataFile? FindFile(string name) => _files.GetValueOrDefault(name);

    public DataFile GetFile(string name) =>
        _files.TryGetValue(name, out var f) ? f : throw new KeyNotFoundException($"Data file '{name}' does not exist.");

    public DataFile GetOrCreateFile(string type, int number, int elementCount, int wordsPerElement = 1, bool bitAddressable = false)
    {
        var name = DataFile.FileKey(type, number);
        if (!_files.TryGetValue(name, out var f))
        {
            f = new DataFile(type, number, elementCount, wordsPerElement, bitAddressable);
            _files[name] = f;
        }
        return f;
    }

    public void RemoveFile(string name) => _files.Remove(name);

    /// <summary>Create the standard MicroLogix table set for a new project.</summary>
    public static DataModel CreateForProcessor(ProcessorType proc)
    {
        var model = new DataModel();
        foreach (var (name, size) in proc.DefaultDataFiles)
        {
            // Split "N7" -> ("N", 7); "I"/"O"/"S" have no number.
            int cut = 0;
            while (cut < name.Length && !char.IsDigit(name[cut])) cut++;
            var type = name.Substring(0, cut);
            var number = cut < name.Length ? int.Parse(name.Substring(cut), CultureInfo.InvariantCulture) : 0;
            bool bitAddr = type is "I" or "O" or "B" or "S";
            int wpe = type is "T" or "C" ? 3 : 1;
            model.GetOrCreateFile(type, number, size, wpe, bitAddr);
        }
        return model;
    }

    private DataFile ResolveFile(Address addr)
    {
        var key = DataFile.FileKey(addr.FileType, addr.FileNumber);
        var f = FindFile(key);
        if (f is null)
            throw new KeyNotFoundException($"Data file '{key}' referenced by {addr} does not exist.");
        return f;
    }

    /// <summary>Status word that carries the indexed-address offset (help 199356).</summary>
    private const int IndexOffsetWord = 24;

    /// <summary>
    /// Resolve indexed / indirect addressing to a concrete literal address (help 199356 / 199357):
    /// bracketed substitute addresses supply the element and/or bit numbers at access time, and a
    /// leading '#' adds the signed offset held in S:24. Plain addresses pass through unchanged.
    /// </summary>
    private Address Resolve(Address a)
    {
        if (!a.IsIndexed && a.ElementSub is null && a.BitSub is null) return a;

        int element = a.Element;
        int bit = a.Bit;
        if (a.ElementSub is { } es) element = GetWord(es.Value);
        if (a.BitSub is { } bs) bit = GetWord(bs.Value);
        if (a.IsIndexed)
        {
            var sFile = ResolveFile(new Address("S", 0, 0));
            if (IndexOffsetWord >= sFile.ElementCount)
                throw new ArgumentOutOfRangeException(nameof(a),
                    $"{a} needs status word S:{IndexOffsetWord}; {sFile.Name} has {sFile.ElementCount} elements.");
            element += (short)sFile.GetWord(IndexOffsetWord);   // offset is signed
        }

        if (a.BitSub is not null)
        {
            int max = a.FileType is "I" or "O" ? 255 : 15;
            if (bit < 0 || bit > max)
                throw new ArgumentOutOfRangeException(nameof(a),
                    $"Indirect bit {bit} from {a.BitSub} is out of range for {a} (0..{max}).");
        }
        if (bit < 0) bit = 0;   // an indirect reference is always a bit reference once BitSub supplied it
        return new Address(a.FileType, a.FileNumber, element, a.IsBit ? bit : -1, a.Qualifier);
    }

    // ---- Address-based access ----------------------------------------------------

    public int GetWord(Address a)
    {
        a = Resolve(a);
        var f = ResolveFile(a);
        if (a.IsWordQual) return f.GetWord(a.Element, a.Qualifier == "ACC" ? 2 : 1);
        if (a.IsQualBit) return GetQualifiedWord(f, a);
        return f.GetWord(a.Element);
    }

    public void SetWord(Address a, int value)
    {
        a = Resolve(a);
        var f = ResolveFile(a);
        if (a.IsQualBit) throw new InvalidOperationException($"Cannot write whole word through qualified bit {a}.");
        if (a.IsWordQual && a.Element >= f.ElementCount)
            throw new ArgumentOutOfRangeException(nameof(a), $"Element {a.Element} out of range for {f.Name} (0..{f.ElementCount - 1}).");
        int offset = a.IsWordQual ? (a.Qualifier == "ACC" ? 2 : 1) : 0;
        f.SetWord(a.Element, offset, value);
        WordWritten?.Invoke(f, a.Element, offset, (short)value);
    }

    public bool GetBit(Address a)
    {
        a = Resolve(a);
        var f = ResolveFile(a);
        if (a.IsWordQual) throw new InvalidOperationException($"{a} is a word reference, not a bit.");
        if (a.IsQualBit) return (GetQualifiedWord(f, a) & 1) != 0;
        if (!a.IsBit)
        {
            // Whole-word reference used as a bit: bit 0 (rare; treat word as bit field LSB).
            return (f.GetWord(a.Element) & 1) != 0;
        }
        return f.GetBit(IoWord(a), a.Bit % 16);
    }

    public void SetBit(Address a, bool value)
    {
        a = Resolve(a);
        var f = ResolveFile(a);
        if (a.IsWordQual) throw new InvalidOperationException($"{a} is a word reference, not a bit.");
        if (a.IsQualBit) throw new InvalidOperationException($"Cannot write qualified bit {a} directly.");
        if (!a.IsBit) throw new InvalidOperationException($"{a} is not a bit address.");
        f.SetBit(IoWord(a), a.Bit % 16, value);
    }

    /// <summary>
    /// Word index within the file for an I/O bit reference. For I/O files the Element field holds the
    /// slot number and Bit is linearized (0..255); v1 supports the base unit (slot 0) only.
    /// Non-I/O addresses pass their element straight through.
    /// </summary>
    private static int IoWord(Address a)
    {
        if (a.FileType is not ("I" or "O")) return a.Element;
        if (a.Element != 0)
            throw new ArgumentOutOfRangeException(nameof(a),
                $"{a} references expansion slot {a.Element}; v1 supports the base unit (slot 0) only.");
        return a.Bit / 16;
    }

    /// <summary>Read the timer/counter status word and return the value of the qualifier bit.</summary>
    private static int GetQualifiedWord(DataFile f, Address a)
    {
        int bit = a.Qualifier switch
        {
            "EN" or "CU" => 15,
            "TT" or "CD" => 14,
            "DN" => 13,
            "OV" => 12,
            "UN" => 11,
            _ => throw new InvalidOperationException($"Unknown qualifier '{a.Qualifier}'.")
        };
        return (f.GetWord(a.Element) >> bit) & 1;
    }

    public override string ToString() => $"DataModel ({_files.Count} files)";
}