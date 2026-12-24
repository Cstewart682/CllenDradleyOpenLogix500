using System;
using System.Collections.Generic;

namespace OpenLogix.Core;

/// <summary>
/// Controller model keys for the catalog: MicroLogix family members plus the SLC 500 series.
/// The name is historical (the catalog started MicroLogix-only); member names are persisted in
/// .olx files, so they must not be renamed.
/// </summary>
public enum ProcessorModel
{
    MicroLogix1000,
    MicroLogix1100,
    MicroLogix1200,
    MicroLogix1400,
    MicroLogix1500,
    SLC501_1K,
    SLC501_4K,
    SLC502,
    SLC503,
    SLC504,
    SLC505,
}

/// <summary>
/// Static description of a controller: name, memory, and the default data-table layout
/// (which files exist and how big they are) for a fresh project.
/// </summary>
public sealed class ProcessorType
{
    public required string Name { get; init; }
    public required ProcessorModel Model { get; init; }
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

    /// <summary>
    /// Maximum program files. Help 199327: SLC and MicroLogix 1200/1500 allow up to 256;
    /// MicroLogix 1000 up to 16. (1100/1400 not stated; assumed 256.)
    /// </summary>
    public int MaxProgramFiles { get; init; } = 256;

    public static readonly ProcessorType ML1000 = new()
    {
        Name = "MicroLogix 1000",
        Model = ProcessorModel.MicroLogix1000,
        CatalogPrefix = "1761-L",
        Description = "MicroLogix 1000 programmable logic controller",
        MemoryWords = 2048,
        InputImageWords = 1,
        OutputImageWords = 1,
        SupportsIndirect = false,   // help 199357: indirect needs MicroLogix 1100+
        MaxProgramFiles = 16,       // help 199327: MicroLogix 1000 allows up to 16 program files
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 4),
    };

    public static readonly ProcessorType ML1100 = new()
    {
        Name = "MicroLogix 1100",
        Model = ProcessorModel.MicroLogix1100,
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
        Model = ProcessorModel.MicroLogix1200,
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
        Model = ProcessorModel.MicroLogix1400,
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
        Model = ProcessorModel.MicroLogix1500,
        CatalogPrefix = "1766-L32",
        Description = "MicroLogix 1500 programmable logic controller",
        MemoryWords = 65536,
        InputImageWords = 2,
        OutputImageWords = 2,
        DefaultDataFiles = DefaultFiles(ioIn: 2, ioOut: 2, integers: 6),
    };

    // ---- SLC 500 series ------------------------------------------------------------------------
    // Model families are named throughout the extracted RSLogix help (199635 names the 5/01 1K and
    // 4K variants plus 5/02-5/04; the status pages name the 5/05). Indexed/indirect availability
    // follows 199356/199357. Memory sizes: the 5/01 1K/4K figures come from 199635; the other
    // models' sizes are NOT stated in the extracted help and are series-consistent estimates,
    // flagged here so they can be confirmed against the install / hardware.

    public static readonly ProcessorType SLC501_1K = new()
    {
        Name = "SLC 5/01 (1K)",
        Model = ProcessorModel.SLC501_1K,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller, 1K-word variant (help 199635)",
        MemoryWords = 1024,
        InputImageWords = 1,
        OutputImageWords = 1,
        SupportsIndexed = false,   // help 199356: indexed needs SLC 5/02+
        SupportsIndirect = false,  // help 199357: indirect needs 5/03 OS302+
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 4),
    };

    public static readonly ProcessorType SLC501_4K = new()
    {
        Name = "SLC 5/01 (4K)",
        Model = ProcessorModel.SLC501_4K,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller, 4K-word variant (help 199635)",
        MemoryWords = 4096,
        InputImageWords = 1,
        OutputImageWords = 1,
        SupportsIndexed = false,
        SupportsIndirect = false,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 4),
    };

    public static readonly ProcessorType SLC502 = new()
    {
        Name = "SLC 5/02",
        Model = ProcessorModel.SLC502,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller (help 199635)",
        MemoryWords = 4096,   // estimate — not stated in extracted help; verify
        InputImageWords = 1,
        OutputImageWords = 1,
        SupportsIndexed = true,   // help 199356
        SupportsIndirect = false, // help 199357
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType SLC503 = new()
    {
        Name = "SLC 5/03",
        Model = ProcessorModel.SLC503,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller (help 199635)",
        MemoryWords = 8192,   // estimate — not stated in extracted help; verify
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType SLC504 = new()
    {
        Name = "SLC 5/04",
        Model = ProcessorModel.SLC504,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller (help 199635)",
        MemoryWords = 8192,   // estimate — not stated in extracted help; verify
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 5),
    };

    public static readonly ProcessorType SLC505 = new()
    {
        Name = "SLC 5/05",
        Model = ProcessorModel.SLC505,
        CatalogPrefix = "1764-",
        Description = "SLC 500 series controller, Ethernet-capable (help 199509)",
        MemoryWords = 12288,  // estimate — not stated in extracted help; verify
        InputImageWords = 1,
        OutputImageWords = 1,
        DefaultDataFiles = DefaultFiles(ioIn: 1, ioOut: 1, integers: 6),
    };

    public static readonly IReadOnlyList<ProcessorType> All = new ProcessorType[]
    {
        ML1000, ML1100, ML1200, ML1400, ML1500,
        SLC501_1K, SLC501_4K, SLC502, SLC503, SLC504, SLC505,
    };

    public static ProcessorType ByModel(ProcessorModel model) => model switch
    {
        ProcessorModel.MicroLogix1000 => ML1000,
        ProcessorModel.MicroLogix1100 => ML1100,
        ProcessorModel.MicroLogix1200 => ML1200,
        ProcessorModel.MicroLogix1400 => ML1400,
        ProcessorModel.MicroLogix1500 => ML1500,
        ProcessorModel.SLC501_1K => SLC501_1K,
        ProcessorModel.SLC501_4K => SLC501_4K,
        ProcessorModel.SLC502 => SLC502,
        ProcessorModel.SLC503 => SLC503,
        ProcessorModel.SLC504 => SLC504,
        ProcessorModel.SLC505 => SLC505,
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