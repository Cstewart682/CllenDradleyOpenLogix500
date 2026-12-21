using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenLogix.Core.Comm;

/// <summary>SLC/MicroLogix data-file type codes for typed-logical commands.
/// PROVENANCE: RM516 ch. 7-17 (text lines 4125-4137 of ref-extract\rm516.txt).</summary>
public static class PlcFileType
{
    public const byte Status = 0x84;
    public const byte Bit = 0x85;
    public const byte Timer = 0x86;
    public const byte Counter = 0x87;
    public const byte Control = 0x88;
    public const byte Integer = 0x89;
    public const byte FloatingPoint = 0x8A;
    public const byte OutputLogicalBySlot = 0x8B;
    public const byte InputLogicalBySlot = 0x8C;
    public const byte String = 0x8D;
    public const byte Ascii = 0x8E;
    public const byte Bcd = 0x8F;

    /// <summary>True when the code is one RM516 permits for typed-logical commands
    /// (80-83 hex are reserved; other values "may result in unpredictable results").</summary>
    public static bool IsValid(byte code) =>
        code is >= 0x84 and <= 0x8F;
}

/// <summary>One RSLogix-500 / RSLogix-Micro-compatible controller.
/// Wire limits are null where the sources do not state a number — the drivers then impose no
/// family limit rather than guess one.</summary>
public sealed class PlcModel
{
    public required string Name { get; init; }
    public required PlcFamily Family { get; init; }
    /// <summary>Catalog numbers stated by the sources (RM516 processor/status tables).</summary>
    public IReadOnlyList<string> CatalogNumbers { get; init; } = Array.Empty<string>();
    /// <summary>Protected typed logical read DATA limit in bytes (RM516 7-17), DF1 framing.</summary>
    public int? TypedLogicalReadMaxBytes { get; init; }
    /// <summary>Protected typed logical write DATA limit in bytes (RM516 7-18), DF1 framing.</summary>
    public int? TypedLogicalWriteMaxBytes { get; init; }
    /// <summary>RM516 1-6: channel-0 DH-485 support, or interface-module only.</summary>
    public bool Dh485Channel0 { get; init; }
    public string Notes { get; init; } = "";
}

public enum PlcFamily
{
    Slc500,
    MicroLogix,
}

/// <summary>
/// Catalog of the controllers RSLogix 500 / RSLogix Micro programmed. PROVENANCE: processor
/// families, catalog numbers and per-family typed-logical DATA limits from publication 1770-RM516
/// (workspace copy; line refs in STATE-012/013); MicroLogix product-name prefixes and the
/// SLC-family command set over EtherNet/IP from the libplctag identification table
/// (ref\protocols\src\libplctag-release\src\libplctag\protocols\ab\ab_common.c lines 239-245).
/// RM516 predates MicroLogix 1100/1200/1400/1500, so those entries carry no RM516-sourced
/// limits; libplctag treats every MicroLogix prefix with the same SLC command vtable, which is
/// the wire fact recorded here.
/// </summary>
public static class PlcCatalog
{
    public static readonly IReadOnlyList<PlcModel> Models = new PlcModel[]
    {
        new()
        {
            Name = "SLC 500", Family = PlcFamily.Slc500,
            CatalogNumbers = new[] { "1747-L20", "1747-L30", "1747-L40" },
            Dh485Channel0 = false,
            Notes = "RM516 lists typed-logical support but states no DATA limit; treated as the " +
                    "5/01-5/02 group until a capture says otherwise.",
        },
        new()
        {
            Name = "SLC 5/01", Family = PlcFamily.Slc500,
            CatalogNumbers = new[] { "1747-L511", "1747-L514" },
            TypedLogicalReadMaxBytes = 82, TypedLogicalWriteMaxBytes = 82,
            Dh485Channel0 = false,
            Notes = "RM516 7-17/7-18: 82 bytes (41 words) DATA.",
        },
        new()
        {
            Name = "SLC 5/02", Family = PlcFamily.Slc500,
            CatalogNumbers = new[] { "1747-L524" },
            TypedLogicalReadMaxBytes = 82, TypedLogicalWriteMaxBytes = 82,
            Dh485Channel0 = false,
            Notes = "RM516 7-17/7-18: 82 bytes (41 words) DATA; word addressing only before " +
                    "series C FRN 3.",
        },
        new()
        {
            Name = "SLC 5/03", Family = PlcFamily.Slc500,
            CatalogNumbers = new[] { "1747-L532" },
            TypedLogicalReadMaxBytes = 236, TypedLogicalWriteMaxBytes = 234,
            Dh485Channel0 = true,
            Notes = "RM516 7-17/7-18: 236/234 bytes without internet protocol (DF1); 225/223 " +
                    "with it. Channel-0 DH-485 and half-duplex DF1 (OS302).",
        },
        new()
        {
            Name = "SLC 5/04", Family = PlcFamily.Slc500,
            CatalogNumbers = new[] { "1747-L541", "1747-L542", "1747-L543" },
            TypedLogicalReadMaxBytes = 236, TypedLogicalWriteMaxBytes = 234,
            Dh485Channel0 = true,
            Notes = "RM516 7-17/7-18: 236/234 bytes without internet protocol (DF1). " +
                    "Channel-0 DH-485 and half-duplex DF1 (OS401).",
        },
        new()
        {
            Name = "SLC 505", Family = PlcFamily.Slc500,
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Notes = "Programmed with RSLogix 500 per Rockwell product history, but no sourced " +
                    "facts exist in the workspace corpus (RM516 predates it); wire facts and " +
                    "limits are pending a source. Entry exists so the catalog is complete.",
        },
        new()
        {
            Name = "MicroLogix 1000", Family = PlcFamily.MicroLogix,
            CatalogNumbers = new[]
            {
                "1761-L16AWA", "1761-L16BBB", "1761-L16BWB",
                "1761-L32AWA", "1761-L32BWA", "1761-L32BWB",
            },
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Dh485Channel0 = true,
            Notes = "RM516 9-7 lists the 1761-L32BWB (series C or later) for DH-485. RM516 gives " +
                    "tag-based protected typed file limits (248 read / 241 write) but does not " +
                    "list this family for typed logical, so no typed-logical limit is asserted.",
        },
        new()
        {
            Name = "MicroLogix 1100", Family = PlcFamily.MicroLogix,
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Notes = "Post-RM516 controller; SLC command vtable per libplctag. Product name " +
                    "prefix 1763- per the libplctag identification table.",
        },
        new()
        {
            Name = "MicroLogix 1200", Family = PlcFamily.MicroLogix,
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Notes = "Post-RM516 controller; SLC command vtable per libplctag. Product name " +
                    "prefix 1762- per the libplctag identification table.",
        },
        new()
        {
            Name = "MicroLogix 1400", Family = PlcFamily.MicroLogix,
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Notes = "Post-RM516 controller; SLC command vtable per libplctag. Product name " +
                    "prefix 1763- per the libplctag identification table.",
        },
        new()
        {
            Name = "MicroLogix 1500", Family = PlcFamily.MicroLogix,
            TypedLogicalReadMaxBytes = null, TypedLogicalWriteMaxBytes = null,
            Notes = "Post-RM516 controller; SLC command vtable per libplctag. Product name " +
                    "prefix 1764- per the libplctag identification table.",
        },
    };

    /// <summary>libplctag identification prefixes (ab_common.c 239-245): which family a CIP
    /// product-name string belongs to. Returned family is null for non-SLC/MicroLogix products.</summary>
    public static PlcFamily? IdentifyFamilyFromProductName(string productName)
    {
        if (productName == null) return null;
        string name = productName.Trim();
        if (StartsWith(name, "1747-L")) return PlcFamily.Slc500;
        if (StartsWith(name, "1761-NET-ENI")) return null;      // interface module, not a PLC
        if (StartsWith(name, "1761-") || StartsWith(name, "1762-")
            || StartsWith(name, "1763-") || StartsWith(name, "1764-")
            || StartsWith(name, "1766-")) return PlcFamily.MicroLogix;
        return null;
    }

    public static PlcModel? ByName(string name) =>
        Models.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool StartsWith(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}