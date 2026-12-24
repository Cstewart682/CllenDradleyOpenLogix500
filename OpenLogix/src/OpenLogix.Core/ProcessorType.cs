using System;
using System.Collections.Generic;

namespace OpenLogix.Core;

/// <summary>MicroLogix controller family members supported by OpenLogix.</summary>
public enum MicroLogixModel
{
    MicroLogix1000,
    MicroLogix1100,
    MicroLogix1200,
    MicroLogix1400,
    MicroLogix1500,
}

/// <summary>
/// Static description of a controller: name, memory, and the default data-table layout
/// (which files exist and how big they are) for a fresh project.
/// </summary>
public sealed class ProcessorType
{
    public required string Name { get; init; }
    public required MicroLogixModel Model { get; init; }
    public required string CatalogPrefix { get; init; }   // e.g. "1761-L11"
    public required string Description { get; init; }

    /// <summary>Program memory in words (ladder + data). Documentation only for v1.</summary>
    public int MemoryWords { get; init; }

    /// <summary>
    /// Default data files created with a new project for this processor:
    /// key = file name ("N7", "B3", "T4"...), value = element count.
    /// </summary>
    public required IReadOnlyDictionary<string, int> DefaultDataFiles { get; init; }

    /// <summary>Number of words in the input image (I) file.</summary>
    public int InputImageWords { get; init; }

    /// <summary>Number of words in the output image (O) file.</summary>
    public int OutputImageWords { get; init; }

    /// <summary>
    /// Indexed addressing ('#', offset from S:24) is valid on every MicroLogix model
    /// (help 199356: SLC 5/02+ and MicroLogix 1000).
    /// </summary>
    public bool SupportsIndexed { get; init; } = true;

    /// <summary>
    /// Indirect addressing (bracketed substitutes) requires MicroLogix 1100+ / SLC 5/03 OS302+
    /// (help 199357); the MicroLogix 1000 does not support it.
    /// </summary>
    public bool SupportsIndirect { get; init; } = true;

    public static readonly ProcessorType ML1000 = new()
    {
        Name = "MicroLogix 1000",
        Model = MicroLogixModel.MicroLogix1000,
        CatalogPrefix = "1761-L",
        Description = "MicroLogix 1000 programmable logic controller",
        MemoryWords = 2048,
        InputImageWords = 1,
        OutputImageWords = 1,
        SupportsIndirect = false,   // help 199357: indirect needs MicroLogix 1100+
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 4),
    };

    public static readonly ProcessorType ML1100 = new()
    {
        Name = "MicroLogix 1100",
        Model = MicroLogixModel.MicroLogix1100,
        CatalogPrefix = "1761-L11",
        Description = "MicroLogix 1100 programmable logic controller",
        MemoryWords = 8192,
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType ML1200 = new()
    {
        Name = "MicroLogix 1200",
        Model = MicroLogixModel.MicroLogix1200,
        CatalogPrefix = "1762-L24",
        Description = "MicroLogix 1200 programmable logic controller",
        MemoryWords = 16384,
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType ML1400 = new()
    {
        Name = "MicroLogix 1400",
        Model = MicroLogixModel.MicroLogix1400,
        CatalogPrefix = "1766-L32",
        Description = "MicroLogix 1400 programmable logic controller",
        MemoryWords = 32768,
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType ML1500 = new()
    {
        Name = "MicroLogix 1500",
        Model = MicroLogixModel.MicroLogix1500,
        CatalogPrefix = "1766-L32",
        Description = "MicroLogix 1500 programmable logic controller",
        MemoryWords = 65536,
        InputImageWords = 2,
        OutputImageWords = 2,
        DefaultDataFiles = DefaultFiles(ioIn: 2, ioOut: 2, integers: 6),
    };

    public static readonly IReadOnlyList<ProcessorType> All = new ProcessorType[]
    {
        ML1000, ML1100, ML1200, ML1400, ML1500,
    };

    public static ProcessorType ByModel(MicroLogixModel model) => model switch
    {
        MicroLogixModel.MicroLogix1000 => ML1000,
        MicroLogixModel.MicroLogix1100 => ML1100,
        MicroLogixModel.MicroLogix1200 => ML1200,
        MicroLogixModel.MicroLogix1400 => ML1400,
        MicroLogixModel.MicroLogix1500 => ML1500,
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    /// <summary>
    /// Standard MicroLogix table set for a new project. Sizes follow RSLogix Micro defaults
    /// (verify against the sample project analysis; users can resize tables at runtime anyway).
    /// </summary>
    private static Dictionary<string, int> DefaultFiles(int ioIn, int ioOut, int integers)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["I"] = ioIn,     // input image (words)
            ["O"] = ioOut,    // output image (words)
            // Status: at least 26 words — S:24 carries the indexed-address offset (help 199356).
            ["S"] = 26,
            ["B3"] = 10,      // binary (bit) file — words, 16 bits each
            ["R6"] = 10,      // control (word) file
            ["T4"] = 22,      // timers: 3 words each (control, preset, accum)
            ["C5"] = 11,      // counters: 3 words each (control, preset, accum)
            ["N7"] = 104,     // integer files
        };
        for (int n = 8; n < 7 + integers; n++) d[$"N{n}"] = 104;
        return d;
    }
}