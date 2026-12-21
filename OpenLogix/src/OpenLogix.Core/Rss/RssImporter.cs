using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;
using OpenMcdf;

namespace OpenLogix.Core.Rss;

/// <summary>Outcome of a successful .RSS import: the loaded project plus diagnostics.</summary>
public sealed class RssImportReport
{
    public required Project Project { get; init; }

    /// <summary>CIns records parsed from the PROGRAM FILES stream (sample: 1,367).</summary>
    public int RecordsParsed { get; init; }
    public int Rungs { get; init; }
    public int Instructions { get; init; }

    /// <summary>21-byte empty rung-slot records skipped (sample: 236).</summary>
    public int UnitsSkipped { get; init; }

    /// <summary>Structural records skipped (RUNGHDR header blocks; the 0x02–0x05 branch
    /// records are reconstructed since v2; 0x09 is an unknown zero-operand element, not a
    /// structural skip — see OpLegTerm).</summary>
    public int StructuralRecordsSkipped { get; init; }

    /// <summary>Branch groups (CBranch) reconstructed from the 0x02/0x03 records (sample: 80).</summary>
    public int Branches { get; init; }

    /// <summary>Parallel branch legs (CBranchLeg, 0x04/0x05 records) (sample: 333).</summary>
    public int BranchLegs { get; init; }

    /// <summary>Deepest branch nesting depth seen (1 = a flat rung; the sample nests twice).</summary>
    public int MaxBranchDepth { get; init; }

    /// <summary>
    /// Byte span [Start, End) in the inflated PROGRAM FILES stream for each kept rung: from
    /// its RUNGHDR block to the end of its MARK_01 record. The .RSS exporter uses these to
    /// splice edited rungs in place, leaving every other stream byte (unit slots, class
    /// declarations, unknown-opcode records) untouched.
    /// </summary>
    public IReadOnlyDictionary<Rung, (int Start, int End)> RungSpans { get; init; }
        = new Dictionary<Rung, (int, int)>();

    /// <summary>
    /// Import-time fingerprint per rung (header shape + canonical digest of the serialized
    /// rung). The exporter compares against a freshly computed digest to decide which rungs
    /// can be copied verbatim and which must be re-serialized.
    /// </summary>
    public IReadOnlyDictionary<Rung, RssExporter.RungShape> RungShapes { get; init; }
        = new Dictionary<Rung, RssExporter.RungShape>();

    /// <summary>
    /// The inflated PROGRAM FILES stream bytes the <see cref="RungSpans"/> index into.
    /// Kept on the report so the .RSS exporter (and the --exportdiff oracle) can work
    /// against the exact byte array the spans were measured in.
    /// </summary>
    public byte[] ProgramStreamBody { get; init; } = Array.Empty<byte>();

    public IReadOnlyList<string> Warnings => WarningsMutable;

    /// <summary>Distinct data-file references found in operands (e.g. N241, B245, MG243).</summary>
    public IReadOnlyList<string> ReferencedFiles => ReferencedFilesMutable;

    /// <summary>Data file tables created from the DATA_FILES stream, e.g. "N241 (NODE MISC, 7 el)".</summary>
    public IReadOnlyList<string> ImportedDataFiles => ImportedDataFilesMutable;

    internal List<string> WarningsMutable { get; set; } = new();
    internal List<string> ReferencedFilesMutable { get; set; } = new();
    internal List<string> ImportedDataFilesMutable { get; set; } = new();

    /// <summary>Timer definitions collected from the ladder (op 0xA7 records): timer address + preset.</summary>
    internal List<(string Address, int Preset)> TimerDefs { get; set; } = new();
}

/// <summary>Thrown when an .RSS file cannot be opened or contains no importable ladder.</summary>
public sealed class RssImportException : Exception
{
    public RssImportException(string message) : base(message) { }
}

/// <summary>
/// Importer for RSLogix Micro .RSS files (v2: import-only; no OLE2 re-serialization).
/// <para>
/// The PROGRAM FILES stream of an .RSS is a zlib-compressed MFC serialization of the
/// ladder programs. This importer walks that stream with the anchor-based algorithm
/// validated against the DRIVE_CONTROL_ML1100 sample (1,367/1,367 records, 5 programs,
/// 34 rung headers, 5 ENDs) and builds the in-memory project model.
/// </para>
/// <para>
/// Record framing (CIns): <c>0B 80 | u16 cnt | [u8 len + ASCII]×cnt | u16 flag | u16 op</c>,
/// where len may be 0 (empty operands occur). Variable-length trail bytes follow each
/// record and are skipped by resynchronizing on the next anchor. Program names are
/// <c>03 80 | u16 id | 01 00 | name</c> records; 21-byte all-zero unit records are empty
/// rung slots and are skipped.
/// </para>
/// <para>
/// v2: parallel branches are reconstructed. RSLogix serializes a rung's branch group as a
/// CBranch tree — <c>0x02</c> opens / <c>0x03</c> closes the group, and each parallel leg is
/// wrapped in <c>0x04</c>/<c>0x05</c> (CBranchLeg); legs may contain nested branches.
/// The importer flattens the tree into the editor's BST/NXB/BND token model
/// (0x02 → BST, each leg after the first prefixed by NXB, 0x03 → BND), which the ladder
/// canvas, scanner and .olx persistence already understand. The rung-header NN field
/// (<c>07 80 09 80 | u16 NN</c>) is the rung's top-level element count + 2 (the MARK_00/
/// MARK_01 wrappers; the program-END pseudo-rung counts its END as well) and is verified
/// at every rung close.
/// </para>
/// </summary>
public static class RssImporter
{
    /// <summary>
    /// Imports the ladder programs and data files of an RSLogix Micro .RSS file.
    /// The processor defaults to MicroLogix 1100 (the sample platform); the caller can
    /// override it. Ladder programs come from the PROGRAM FILES stream; data file tables
    /// (add-on types such as N241/B245/MG243) come from the DATA FILES stream when present.
    /// </summary>
    public static RssImportReport Import(string rssPath, ProcessorType? processor = null)
    {
        if (!File.Exists(rssPath))
            throw new RssImportException($"File not found: {rssPath}");

        using var root = RootStorage.OpenRead(rssPath);

        CfbStream? programStream = FindStream(root, "PROGRAM FILES");
        if (programStream is null)
            throw new RssImportException(
                "This file does not contain a 'PROGRAM FILES' stream — it may not be an RSLogix Micro .RSS file.");

        byte[] programBody;
        using (programStream)
        {
            byte[]? inflated = TryInflate(ReadAll(programStream));
            if (inflated is null)
                throw new RssImportException(
                    "The PROGRAM FILES stream is not zlib-compressed as expected; the file may use a different format.");
            programBody = inflated;
        }

        var report = Parse(programBody, Path.GetFileNameWithoutExtension(rssPath), processor ?? ProcessorType.ML1100);
        report.Project.RssTemplatePath = rssPath;   // lets .RSS export survive .olx reloads

        CfbStream? dataStream = FindStream(root, "DATA FILES");
        if (dataStream is not null)
        {
            using (dataStream)
            {
                byte[]? dataBody = TryInflate(ReadAll(dataStream));
                if (dataBody is not null)
                    ApplyDataFiles(report, dataBody);
                else
                    report.WarningsMutable.Add("DATA FILES stream is not zlib-compressed as expected; data tables not imported.");
            }
        }
        else
        {
            report.WarningsMutable.Add("No DATA FILES stream found; data tables not imported.");
        }

        FinalizeReferenceWarnings(report);
        return report;
    }

    // ---- stream access ----------------------------------------------------------------------------

    /// <summary>Finds a stream by name: a stream entry directly, or the "ObjectData" stream
    /// inside a storage entry of the same name (the .RSS layout), searched recursively.</summary>
    private static CfbStream? FindStream(Storage storage, string name)
    {
        foreach (EntryInfo e in storage.EnumerateEntries())
        {
            string kind = e.Type.ToString();
            if (kind == "Stream" && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                return storage.OpenStream(e.Name);

            if (kind == "Storage")
            {
                Storage sub = storage.OpenStorage(e.Name);
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (EntryInfo e2 in sub.EnumerateEntries())
                        if (e2.Type.ToString() == "Stream" &&
                            string.Equals(e2.Name, "ObjectData", StringComparison.OrdinalIgnoreCase))
                            return sub.OpenStream(e2.Name);
                }
                CfbStream? found = FindStream(sub, name);
                if (found is not null) return found;
            }
        }
        return null;
    }

    private static byte[] ReadAll(CfbStream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Returns inflated bytes if the data contains a zlib stream (ObjectData payloads carry
    /// an 8-byte header before the 78 xx magic), else null. Same approach as RssProbe.
    /// </summary>
    private static byte[]? TryInflate(byte[] data)
    {
        int scan = Math.Min(data.Length, 256);
        for (int off = 0; off + 2 <= scan; off++)
        {
            if (data[off] != 0x78) continue;
            if (data[off + 1] is not (0x01 or 0x5E or 0x9C or 0xDA)) continue;
            try
            {
                using var input = new MemoryStream(data, off + 2, data.Length - off - 2); // skip zlib header
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                deflate.CopyTo(output);
                return output.ToArray();
            }
            catch
            {
                // false positive; keep scanning
            }
        }
        return null;
    }

    // ---- opcode map ---------------------------------------------------------------------------------

    /// <summary>
    /// Opcode → mnemonic map, GROUND TRUTH decoded from the RSLogix Micro install tree:
    /// RSLGX500.dll contains a length-prefixed UTF-16 instruction-name table at file
    /// offset 0x5C3270 (entry = u16 char-count + chars; three u16 zero "empty slots" are
    /// padding and consume no opcode). Opcode = (index among non-empty entries) + 0x0E;
    /// the instruction table covers 0x0E..0xA7 (154 names: RTO TON TOF CTU CTD RES CLR
    /// JSR JMP TOD FRD IIM IOM NOT MOV DDV NEG SUS DCD FLL COP AND OR XOR MVM ADD SUB
    /// MUL DIV BSR BSL SQO [empty] SQC OTE OTL OTU EQU NEQ GRT GEQ LES LEQ MEQ XIC XIO
    /// LBL OSR SBR NUL LIM SQL FFL FFU LFL LFU SCL SQR PID REF MSG SVC INT IIE IID RPI
    /// STD STE STS [second block of variants 0x52..0x77] ... ABS DEG AZN DLG BTR BTW RHC
    /// TDF RMP FBC DDT NOP CPW RTA GCD RCP). The entries after 0xA7 (" ", "New Rung",
    /// "Branch") are UI strings, NOT opcodes. Anchors verified against the sample:
    /// MOV=0x1C, OTE=0x2F, OTL=0x30,
    /// OTU=0x31, EQU..LEQ=0x32..0x37, MEQ=0x38 (fills the old 0x38 gap), XIC=0x39,
    /// XIO=0x3A; operand shapes re-verified per entry against Help (Help\MICROINSET,
    /// pages indexed by numeric id; the page id is cited per entry) and the sample.
    /// Names outside the MicroLogix catalog (e.g. CLR=0x14, BTR=0x9C) are NOT promoted —
    /// ProjectStore would reject them at load — and add-on slots whose sample operands
    /// contradict the table name (0x15/0x16/0x3B: JSR/JMP/LBL vs U:/Q: operands) stay
    /// verbatim too. Opcodes below 0x0E are structural (0x00-0x0C, plus 0x09).
    /// Unmapped opcodes import as OP_Nx with operands verbatim.
    /// </summary>
    internal static readonly Dictionary<ushort, string> OpcodeMnemonics = new()
    {
        // Table-verified (name table @0x5C3270 + 0x0E): 0x13 = RES. The sample's single
        // timer operand (T238:0) matches the catalog's TimerElement signature, and the
        // rung context confirms it: the instruction follows MOV(T238:0.ACC, ...) — the
        // classic "read the timer accumulator, then reset it" pattern. Scanner implements
        // RES (ExecuteReset).
        // Timers/counters — table names re-verified 2026-12-20 by an anchored forward walk of
        // the name table at 0x5C3270 (walk must reproduce MOV=0x1C, OTE=0x2F, XIC=0x39,
        // MEQ=0x38, RES=0x13; only one candidate start passes): 0x0E RTO, 0x0F TON, 0x10 TOF,
        // 0x11 CTU, 0x12 CTD. All six are in the catalog and the scanner (Scanner.cs timer /
        // counter cases). The sample contains no records for these opcodes, so their operand
        // record shapes are untested — listed in UnverifiedMnemonics so imports that use them
        // warn. (0x17 = TOD per the same walk; not in the MicroLogix catalog — stays unmapped.)
        [0x0E] = "RTO",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x0F] = "TON",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x10] = "TOF",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x11] = "CTU",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x12] = "CTD",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x13] = "RES",     // verified (table + shape + rung context)
        // 0x14 = CLR per the table, but CLR is not in the MicroLogix catalog — promoting
        // it would make ProjectStore reject the file. Sample operands [addr|value]
        // (N247:0,0 / N241:6,17) stay verbatim.
        [0x14] = "OP_14",   // table says CLR (not in catalog) — kept verbatim
        // 0x15 = JSR per the table, but the sample operands are U-file elements (U:100,
        // U:240, U:241), which contradict JSR's label/file-number signature — an add-on
        // (PowerFlex) instruction reusing the slot. Kept verbatim.
        [0x15] = "OP_15",   // add-on slot (table: JSR) — operand mismatch, kept verbatim
        // 0x16 = JMP per the table; same add-on-slot situation (no occurrences in the
        // sample). Kept verbatim.
        [0x16] = "OP_16",   // add-on slot (table: JMP) — kept verbatim
        // MOV Help p201069 documents (Source, Destination); the sample's 52/52 records keep
        // a non-constant destination second, confirming record order = display order.
        [0x1C] = "MOV",     // verified
        // FLL — table-verified (0x21). Help p201030 documents (Source = constant or element,
        // Destination = #file address, Length); the sample's first operand is always a
        // constant (0 / 0.0) — fill-like. The scanner fills word 0 of each element and
        // skips float sources with a warning; safe.
        [0x21] = "FLL",     // verified (table + shape)
        // COP — table-verified (0x22). Help p201029 documents (#Source, #Destination,
        // Length — '#' required on both); the sample matches exactly. The scanner skips
        // operands it cannot parse (e.g. indirect #B246:[N247:54]) without faulting.
        [0x22] = "COP",     // verified (table + shape)
        // 0x23 = AND per the table (3-pair records = A, B, dest with word pairs; the
        // scanner computes op0 & op1 → op2). No occurrences in the sample, but the
        // mapping is table-verified and AND is in the catalog + scanner.
        [0x23] = "AND",     // verified (table); absent from sample
        // 0x27 = ADD per the table — the earlier "LIM-shaped" reading was wrong. The
        // sample shows the MUL→ADD scaling idiom: OP_29(B246:0, 5, N247:53) followed by
        // OP_27(N247:53, 47, N247:54), and OP_27(1, N241:6, N241:6) is an increment.
        // Record order (A, B, dest) matches Help and the scanner (op0 + op1 → op2).
        [0x27] = "ADD",     // verified (table + shape + data flow)
        // 0x29 = MUL per the table; record (B246:0, 5, N247:53) fits (A, B, dest) and
        // the scanner computes op0 * op1 → op2. One sample record has an F-file operand
        // (MUL(F244:0, B245:1, B246:3)) — read back from the word DIV just wrote; the
        // v1 engine treats it as a word (see STATE-006 float note).
        [0x29] = "MUL",     // verified (table + shape)
        // 0x2A = DIV per the table; the sample writes six results to F244:0..F244:5
        // (DIV(B245:10, B245:1, F244:0) etc.) — the F-file is used as a word array
        // here; the scanner performs integer division op0 / op1 → op2.
        [0x2A] = "DIV",     // verified (table + shape); F destinations are word-array use
        [0x2F] = "OTE",     // verified (rung context); Help p201081, single bit operand
        // OTL/OTU — table-verified (0x30/0x31, adjacent after OTE as Help pp201082/201083
        // document: single bit operands).
        [0x30] = "OTL",     // verified (table)
        [0x31] = "OTU",     // verified (table)
        // Comparators — table-verified (0x32..0x37 in table order EQU NEQ GRT GEQ LES LEQ;
        // note this differs from the Help-tree order EQU NEQ LES LEQ GRT GEQ). Help
        // pp200996-201001 document two word-address-or-constant operands (A, B).
        // 0x38 = MEQ per the table (fills the old 0x38 gap between LEQ and XIC — the anchor
        // walk of 2026-12-20 reproduces it). In the catalog + scanner (Masked Comparison);
        // no sample occurrences, so the record shape is untested — UnverifiedMnemonics warns.
        [0x38] = "MEQ",     // table-verified; shape untested (see UnverifiedMnemonics)
        [0x32] = "EQU",     // verified (table); Help p200996
        [0x33] = "NEQ",     // verified (table); Help p200997
        [0x34] = "GRT",     // verified (table); Help p201000
        [0x35] = "GEQ",     // verified (table); Help p201001
        [0x36] = "LES",     // verified (table); Help p200998
        [0x37] = "LEQ",     // verified (table); Help p200999
        [0x39] = "XIC",     // verified (table + rung context); Help p201079, single bit operand
        [0x3A] = "XIO",     // verified (table); Help p201080
        // 0x3B = LBL per the table, but the sample operand is a Q-file element (Q0:1),
        // which contradicts LBL's label/file-number signature — add-on slot reuse.
        // Kept verbatim.
        [0x3B] = "OP_3B",   // add-on slot (table: LBL) — operand mismatch, kept verbatim
        // 0x3F = LIM per the table — the real LIM (the earlier OP_27=LIM guess was wrong;
        // 0x27 is ADD). Help p201003 documents the parameter order (Test, Low Limit,
        // High Limit); the sample records OP_3F(17, N241:0, N241:5) fit with Test = the
        // constant 17 (Help: Test may be a constant). Scanner + catalog labels were
        // fixed to that order (they previously read Low, Test, High).
        [0x3F] = "LIM",     // verified (table + Help order); scanner order fixed to match
        // 0x9C = BTR (block transfer read) per the table; BTR is not in the MicroLogix
        // catalog. The sample operand [MG243:3, empty, B246:50] fits a block-read shape.
        // Kept verbatim (promoting would make ProjectStore reject the file).
        [0x9C] = "OP_9C",   // table says BTR (not in catalog) — kept verbatim
        // Timer definition record [timer|base|preset|type?]. TON Help p201094 documents
        // (address, time base, preset); the preset field matches T238.PRE (32767) exactly,
        // corroborating the role. Open questions: the Help says MicroLogix timer bases are
        // 0.01 s / 1 s but the record says 0.001 (add-on scaling?), and the 4th field (17)
        // is undecoded (timer type TON/TOF/RTO?). The name table assigns this slot to RCP
        // ("Recipe (remote)", non-executable) — the .RSS serializer evidently uses the
        // slot for the add-on's timer-definition record instead, so it stays special-cased
        // (OpTimerDef) rather than mapped to RCP.
        [0xA7] = "OP_A7",
    };

    /// <summary>Opcodes whose 4/6-operand records store (typed-address, resolved-value) pairs;
    /// only the even-indexed operands (the typed text) are kept for the editor.</summary>
    private static readonly HashSet<ushort> PairShapedOps = new()
        { 0x1C, 0x23, 0x27, 0x29, 0x2A, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x3F };

    /// <summary>Mnemonics whose mapping is not yet confirmed against records from a real
    /// project (for import warnings). Two flavors coexist: opcode assignment inferred from
    /// operand shapes (none currently — the RSLGX500.dll name-table decode table-verified
    /// every name), and table-verified names whose operand record shapes have never been
    /// observed (timers/counters/MEQ — the sample has no such records). The mechanism stays
    /// for future mappings added without record-level evidence.</summary>
    private static readonly HashSet<string> UnverifiedMnemonics = new()
        { "RTO", "TON", "TOF", "CTU", "CTD", "MEQ" };

    // Opcodes handled as program/rung structure, never emitted as instructions.
    private const ushort OpRungStart = 0x00;   // MARK_00
    private const ushort OpRungEnd = 0x01;     // MARK_01
    private const ushort OpEnd = 0x0C;         // END
    private const ushort OpTimerDef = 0xA7;    // Timer definition record [addr|base|preset|?]

    // v2 branch structure: RSLogix serializes a rung's parallel branches as a CBranch
    // tree — 0x02 opens a branch group and 0x03 closes it; each parallel leg is wrapped
    // in 0x04/0x05 (CBranchLeg). Legs may contain nested branch groups. The importer
    // flattens the tree into the editor's token model:
    //   0x02 → BST, first leg verbatim, every further leg prefixed by NXB, 0x03 → BND.
    private const ushort OpBranchOpen = 0x02;
    private const ushort OpBranchClose = 0x03;
    private const ushort OpLegOpen = 0x04;
    private const ushort OpLegClose = 0x05;
    // 0x09: zero-operand element seen only at branch-leg transitions (always adjacent to a
    // leg close, a branch close, or the rung end; the 0x04/0x05 and 0x02/0x03 pairings stay
    // balanced without it). It IS counted as a rung element by RSLogix's own rung-header NN
    // (top-level count + 2), so it must be imported verbatim (OP_09), not skipped — skipping
    // it breaks the NN cross-check and loses fidelity for any future .RSS export. Identity
    // still unknown (junction/terminator-element candidate); the editor shows an OP_09 box.
    private const ushort OpLegTerm = 0x09;

    /// <summary>Complete set of opcodes seen in the sample; a record with any other opcode is a parse failure.</summary>
    private static readonly HashSet<ushort> KnownOps = new()
    {
        0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x09, 0x0C, 0x13, 0x14, 0x15, 0x16, 0x1C,
        0x21, 0x22, 0x23, 0x27, 0x29, 0x2A, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35,
        0x36, 0x37, 0x39, 0x3A, 0x3B, 0x3F, 0x9C, 0xA7,
    };

    // ---- parsing ------------------------------------------------------------------------------------

    private readonly record struct CInsRecord(int End, string[] Strings, int Flag, ushort Op);

    private static RssImportReport Parse(byte[] b, string fileName, ProcessorType processor)
    {
        int n = b.Length;
        int i = 0;
        int recordsParsed = 0, unitsSkipped = 0, structuralSkipped = 0, instructionsEmitted = 0, rungsEmitted = 0;
        var warnings = new List<string>();
        var programs = new List<LadderProgram>();
        var referencedFiles = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownOpUsage = new SortedDictionary<ushort, int>();
        var timerDefs = new List<(string Address, int Preset)>();

        LadderProgram? program = null;
        Rung? rung = null;
        bool programEnded = false;

        // v2 branch reconstruction state (reset at every rung/program boundary).
        var branches = new Stack<BranchCtx>();
        int branchCount = 0, legCount = 0, maxBranchDepth = 0, orphanElements = 0;

        // Rung-header NN bookkeeping (see the RUNGHDR handler).
        int pendingRungNN = -1, rungNNChecked = 0, rungNNMismatch = 0;
        var rungNNDetails = new List<string>();

        // Byte-span bookkeeping for .RSS export (see RssImportReport.RungSpans).
        int pendingSpanStart = -1, pendingSpanEnd = -1, rungOpenOffset = -1;
        var rungSpans = new Dictionary<Rung, (int, int)>();
        // Whether each rung's span began with a RUNGHDR block (the first rung of the first
        // program has none in the sample); the exporter mirrors the original shape per rung.
        var rungWithHeader = new Dictionary<Rung, bool>();

        void ResetBranchState(string context)
        {
            if (branches.Count > 0)
                warnings.Add($"Rung boundary ({context}) reached with {branches.Count} branch(es) still open; the incomplete branch structure was discarded.");
            branches.Clear();
        }

        /// <summary>
        /// Appends an element to the innermost open branch leg, or — when no leg is open —
        /// to the rung's main flow. Elements found directly under a branch with no open leg
        /// are counted (they do not occur in the sample) and placed on the main flow.
        /// </summary>
        void EmitElement(RungElement el)
        {
            if (branches.Count > 0 && branches.Peek().TryAddToCurrentLeg(el)) return;
            if (branches.Count > 0) orphanElements++;
            if (program is null) return;   // before any program name: nowhere to put it
            if (rung is null) { rung = new Rung(); rungOpenOffset = i; }
            rung.Elements.Add(el);
        }

        void CloseRung()
        {
            if (program is not null && rung is not null)
            {
                if (pendingRungNN >= 0)
                {
                    // RUNGHDR NN = top-level element count + 2 (MARK_00/MARK_01 wrappers);
                    // the program-END pseudo-rung also carries its END record (+1).
                    // A branch group counts as ONE element regardless of its flattened size.
                    int expected = CountTopLevelElements(rung) + 2 + (programEnded ? 1 : 0);
                    rungNNChecked++;
                    if (pendingRungNN != expected)
                    {
                        rungNNMismatch++;
                        if (rungNNDetails.Count < 8)
                            rungNNDetails.Add($"{program.Name} rung #{program.Rungs.Count + 1}: header NN={pendingRungNN}, counted {expected - 2 - (programEnded ? 1 : 0)} top-level element(s)");
                    }
                    pendingRungNN = -1;
                }
                if (rung.Elements.Count > 0)
                {
                    rung.Number = program.Rungs.Count + 1;
                    program.Rungs.Add(rung);
                    rungsEmitted++;
                    // The first rung of the first program has no RUNGHDR block (RSLogix
                    // omits it), so fall back to the offset where the rung was opened.
                    int spanStart = pendingSpanStart >= 0 ? pendingSpanStart : rungOpenOffset;
                    if (spanStart >= 0 && pendingSpanEnd > spanStart)
                        rungSpans[rung] = (spanStart, pendingSpanEnd);
                    rungWithHeader[rung] = pendingSpanStart >= 0;
                }
            }
            // NOTE: pendingSpanStart/End are NOT reset here — CloseRung runs twice per rung
            // boundary (MARK_01 closes, the next MARK_00 calls it again as a no-op). They are
            // overwritten by the next RUNGHDR and cleared at program-name boundaries instead.
            rungOpenOffset = -1;
            rung = null;
        }

        while (i < n)
        {
            // 1. Class declaration: FF FF 80 00 | u16 len | name
            if (b[i] == 0xFF && b[i + 1] == 0xFF && b[i + 2] == 0x80 && b[i + 3] == 0x00)
            {
                int len = ReadU16(b, i + 4);
                if (len is >= 3 and <= 32 && i + 6 + len <= n && IsPrintable(b, i + 6, len))
                {
                    i += 6 + len;
                    continue;
                }
            }

            // 2. CIns record: 0B 80 ...
            if (b[i] == 0x0B && b[i + 1] == 0x80 && TryParseCIns(b, i, out CInsRecord rec))
            {
                recordsParsed++;
                bool structural = false;

                if (rec.Op == OpRungStart)
                {
                    // Rung header: close any unfinished rung (should not happen) and open a new one.
                    CloseRung();
                    ResetBranchState("MARK_00");
                    rung = new Rung();
                    rungOpenOffset = i;
                    structural = true;
                }
                else if (rec.Op == OpRungEnd)
                {
                    pendingSpanEnd = rec.End;
                    CloseRung();   // no-op when no rung is open (trailing marker after END)
                    ResetBranchState("MARK_01");
                    structural = true;
                }
                else if (rec.Op == OpEnd)
                {
                    // Program terminator: close the program. The enclosing MARK_00...MARK_01
                    // pseudo-rung carries no instructions and is discarded by CloseRung.
                    // programEnded is set BEFORE CloseRung so the wrapper's NN check counts
                    // the END record it carries (+1).
                    programEnded = true;
                    CloseRung();
                    ResetBranchState("END");
                    structural = true;
                }
                else if (rec.Op == OpBranchOpen)
                {
                    // v2: CBranch group open — everything until the matching 0x03 belongs
                    // to a parallel branch; legs open with 0x04 and close with 0x05.
                    branches.Push(new BranchCtx());
                    branchCount++;
                    if (branches.Count > maxBranchDepth) maxBranchDepth = branches.Count;
                    structural = true;
                }
                else if (rec.Op == OpLegOpen)
                {
                    if (branches.Count == 0)
                    {
                        warnings.Add("Leg record (0x04) outside any branch; ignored.");
                    }
                    else
                    {
                        BranchCtx top = branches.Peek();
                        if (top.HasOpenLeg)
                            warnings.Add("Leg (0x04) opened while another leg was still open; the previous leg was closed early.");
                        top.BeginLeg();
                        legCount++;
                    }
                    structural = true;
                }
                else if (rec.Op == OpLegClose)
                {
                    if (branches.Count > 0 && branches.Peek().HasOpenLeg)
                        branches.Peek().EndLeg();
                    else
                        warnings.Add("Leg close (0x05) without an open leg; ignored.");
                    structural = true;
                }
                else if (rec.Op == OpBranchClose)
                {
                    if (branches.Count == 0)
                    {
                        warnings.Add("Branch close (0x03) without an open branch; ignored.");
                    }
                    else
                    {
                        BranchCtx ctx = branches.Pop();
                        if (ctx.LegCount == 0)
                        {
                            warnings.Add("Branch group contained no legs; dropped.");
                        }
                        else
                        {
                            // Flatten to tokens: BST, leg0, [NXB, legN]…, BND. Tokens land in
                            // the enclosing leg when nested, otherwise in the rung's main flow.
                            foreach (RungElement tok in ctx.ToTokens())
                                EmitElement(tok);
                        }
                    }
                    structural = true;
                }
                else if (rec.Flag == 0)
                {
                    structuralSkipped++;
                    structural = true;
                }
                else
                {
                    // Real instruction (flag == 1). Op 0x09 (flag=1, no operands) lands here
                    // as OP_09 — RSLogix's rung-header NN counts it, so it stays an element.
                    if (program is null)
                    {
                        warnings.Add("Skipped an instruction record that appeared before any program name.");
                    }
                    else if (programEnded)
                    {
                        warnings.Add($"Skipped instruction op 0x{rec.Op:X2} appearing after the program's END.");
                    }
                    else
                    {
                        Instruction inst = BuildInstruction(rec, unknownOpUsage);
                        CollectFileReferences(rec.Strings, referencedFiles);
                        if (rec.Op == OpTimerDef && rec.Strings.Length >= 3)
                            CollectTimerDef(rec.Strings, timerDefs);
                        EmitElement(new RungElement(inst));
                        instructionsEmitted++;
                    }
                }

                i = rec.End;
                if (!structural) { /* instruction emitted above */ }
                continue;
            }

            // 3. Rung header block: 07 80 09 80 | u16 NN | 00 00.
            // NN = the rung's top-level element count + 2 (the MARK_00/MARK_01 wrappers);
            // the program-END pseudo-rung counts its END record too. Verified at rung close.
            if (b[i] == 0x07 && b[i + 1] == 0x80 && b[i + 2] == 0x09 && b[i + 3] == 0x80)
            {
                pendingRungNN = ReadU16(b, i + 4);
                pendingSpanStart = i;
                structuralSkipped++;
                i += 6;
                continue;
            }

            // 4. 03 80 records: 21-byte empty rung slots, or program name records.
            if (b[i] == 0x03 && b[i + 1] == 0x80)
            {
                if (i + 21 <= n && IsZeroRegion(b, i + 6, 10))
                {
                    unitsSkipped++;
                    i += 21;
                    continue;
                }
                if (TryParseProgramName(b, i, out string pname, out int nameEnd))
                {
                    CloseRung();
                    ResetBranchState("program name");
                    pendingRungNN = -1;
                    pendingSpanStart = pendingSpanEnd = -1;
                    program = new LadderProgram { Name = pname };
                    programs.Add(program);
                    programEnded = false;
                    rung = null;
                    i = nameEnd;
                    continue;
                }
                // Neither: fall through to gap handling.
            }

            // 5. Gap: trail bytes and anything unrecognized — resync on the next anchor.
            i = NextAnchor(b, i, n);
        }

        CloseRung();

        if (programs.Count == 0)
            throw new RssImportException("No ladder programs found in the PROGRAM FILES stream.");

        // Import-time fingerprints for the .RSS exporter's change detection.
        var rungShapes = new Dictionary<Rung, RssExporter.RungShape>();
        foreach (var prog in programs)
            foreach (var r in prog.Rungs)
                rungShapes[r] = RssExporter.ComputeShape(r, rungWithHeader.TryGetValue(r, out bool wh) && wh);

        // ---- assemble project -------------------------------------------------------------------------
        var project = new Project(processor) { Name = fileName };
        project.Programs.Clear();   // drop the default LAD2 stub
        foreach (LadderProgram p in programs)
            project.Programs.Add(p);

        // ---- diagnostics ------------------------------------------------------------------------------
        if (unknownOpUsage.Count > 0)
        {
            string list = string.Join(", ", unknownOpUsage.Select(kv => $"OP_{kv.Key:X2} ({kv.Value})"));
            warnings.Add($"Unrecognized opcodes imported verbatim: {list}.");
        }
        if (UnverifiedMnemonics.Any(m => OpcodeMnemonics.ContainsValue(m)))
        {
            // Only warn about the ones actually used.
            var used = OpcodeMnemonics.Values.Where(UnverifiedMnemonics.Contains).Distinct().OrderBy(x => x).ToList();
            warnings.Add(
                "Opcode mapping for " + string.Join(", ", used) +
                " is not yet confirmed against records from a real project (names verified against the " +
                "RSLogix Micro name table); review imported rungs using them before trusting scan results.");
            if (used.Contains("FLL") || used.Contains("COP"))
                warnings.Add("Note: FLL and COP execute in the v1 scan engine; review imported rungs using them before trusting scan results.");
        }
        if (orphanElements > 0)
        {
            warnings.Add($"{orphanElements} element(s) appeared directly under a branch with no open leg; they were placed on the rung's main flow.");
        }
        if (rungNNMismatch > 0)
        {
            warnings.Add($"{rungNNMismatch} of {rungNNChecked} rung-header element counts (NN) did not match the reconstructed ladder.");
            foreach (string d in rungNNDetails)
                warnings.Add($"  NN detail: {d}");
        }
        warnings.Add($"Processor assumed to be {processor.Name}; verify in project properties.");

        return new RssImportReport
        {
            Project = project,
            RecordsParsed = recordsParsed,
            Rungs = rungsEmitted,
            Instructions = instructionsEmitted,
            UnitsSkipped = unitsSkipped,
            StructuralRecordsSkipped = structuralSkipped,
            RungSpans = rungSpans,
            RungShapes = rungShapes,
            ProgramStreamBody = b,
            Branches = branchCount,
            BranchLegs = legCount,
            MaxBranchDepth = maxBranchDepth,
            WarningsMutable = warnings,
            ReferencedFilesMutable = referencedFiles.ToList(),
            TimerDefs = timerDefs,
        };
    }

    /// <summary>
    /// Counts the rung's top-level elements the way the RSLogix rung header (NN) does:
    /// plain instructions outside any branch count one each, and a whole branch group
    /// (BST…BND, nested branches included) counts as one. Branch depth is tracked so
    /// elements inside nested legs are not counted individually.
    /// </summary>
    private static int CountTopLevelElements(Rung rung)
    {
        int count = 0;
        int depth = 0;
        foreach (RungElement el in rung.Elements)
        {
            if (!el.IsBranchToken)
            {
                if (depth == 0) count++;
                continue;
            }
            switch (el.Role)
            {
                case ElementRole.BranchStart:
                    depth++;
                    if (depth == 1) count++;
                    break;
                case ElementRole.BranchEnd:
                    if (depth > 0) depth--;
                    break;
            }
        }
        return count;
    }

    /// <summary>
    /// One open CBranch group while parsing: the legs seen so far, in order. At the closing
    /// 0x03 record it flattens to the editor's token model — BST, leg0, then each further
    /// leg prefixed by NXB, then BND — which LadderCanvas.ParseRung turns back into a
    /// branch tree (nesting included, because flattened tokens land in the enclosing leg).
    /// </summary>
    private sealed class BranchCtx
    {
        private readonly List<List<RungElement>> _legs = new();
        private List<RungElement>? _current;

        public int LegCount => _legs.Count;
        public bool HasOpenLeg => _current is not null;

        public void BeginLeg()
        {
            _current = new List<RungElement>();
            _legs.Add(_current);
        }

        public void EndLeg() => _current = null;

        /// <summary>Adds to the leg currently open; false when no leg is open.</summary>
        public bool TryAddToCurrentLeg(RungElement el)
        {
            if (_current is null) return false;
            _current.Add(el);
            return true;
        }

        public List<RungElement> ToTokens()
        {
            var tokens = new List<RungElement> { RungElement.Bst() };
            for (int i = 0; i < _legs.Count; i++)
            {
                // Empty legs carry no NXB stub — e.g. a leg that held only a 0x09 leg
                // terminator, which is skipped, would otherwise emit a degenerate NXB.
                if (_legs[i].Count == 0) continue;
                if (tokens.Count > 1) tokens.Add(RungElement.Nxb());
                tokens.AddRange(_legs[i]);
            }
            tokens.Add(RungElement.Bnd());
            return tokens;
        }
    }

    // ---- data files ---------------------------------------------------------------------------------

    /// <summary>
    /// Parses the DATA_FILES stream and creates data tables for the add-on-defined files
    /// (N241, B245, MG243, ...). Tables whose value region decoded cleanly are seeded with
    /// the file's initial words; the rest import zeroed. Timer presets come from the
    /// ladder's timer-definition records (op 0xA7) instead.
    /// </summary>
    private static void ApplyDataFiles(RssImportReport report, byte[] dataFilesBody)
    {
        var defs = RssDataFiles.Parse(dataFilesBody);
        var data = report.Project.Data;

        foreach (RssDataFileDef def in defs)
        {
            if (def.Letter is null)
            {
                report.WarningsMutable.Add(
                    $"Data file #{def.Number} ('{def.TypeName}') has a type name OpenLogix does not know; not imported.");
                continue;
            }
            if (def.ElementCount <= 0)
            {
                report.WarningsMutable.Add(
                    $"Data file {def.Letter}{def.Number} ('{def.TypeName}') declares no size; not imported.");
                continue;
            }

            bool bitAddr = def.Letter is "B";
            DataFile file = data.GetOrCreateFile(def.Letter, def.Number, def.ElementCount, def.WordsPerElement, bitAddr);

            if (def.InitialWords is not null)
            {
                int limit = Math.Min(def.InitialWords.Length, file.Words.Length);
                for (int w = 0; w < limit; w++)
                    file.SetWord(w / file.WordsPerElement, w % file.WordsPerElement, def.InitialWords[w]);
            }

            string seeded = def.InitialWords is null ? ", zeroed" : ", seeded";
            report.ImportedDataFilesMutable.Add($"{file.Name} ({def.TypeName}, {def.ElementCount} el{seeded})");
        }

        // Add-on placeholder files the ladder references but no stream defines (U, Q ...).
        foreach (string key in report.ReferencedFilesMutable)
        {
            if (data.FindFile(key) is not null) continue;
            if (key is "U" or "U0")
            {
                // "U:100" parses as numberless file U, element 100; the sample references
                // elements 100/239/240/241, so the file needs 242+ elements.
                data.GetOrCreateFile("U", 0, 256, 1, false);
                report.ImportedDataFilesMutable.Add("U0 (add-on, 256 el, placeholder size)");
                report.WarningsMutable.Add("Data file U (add-on PowerFlex type) has no definition in the file; created a 256-element placeholder.");
            }
            else
            {
                int cut = 0;
                while (cut < key.Length && !char.IsDigit(key[cut])) cut++;
                string type = cut > 0 ? key[..cut] : key;
                int number = cut < key.Length ? int.Parse(key[cut..]) : 0;
                // Bit-addressable follows the codebase convention (I/O/B/S only); Q0 is a
                // placeholder, and ProjectStore validates geometry against that convention.
                data.GetOrCreateFile(type, number, 16, 1, type is "B");
                report.ImportedDataFilesMutable.Add($"{DataFile.FileKey(type, number)} (add-on, 16 el, placeholder size)");
                report.WarningsMutable.Add($"Data file {key} (add-on type) has no definition in the file; created a 16-element placeholder.");
            }
        }

        // Timer presets from the ladder's definition records (op 0xA7).
        foreach (var (addr, preset) in report.TimerDefs)
        {
            if (!Addressing.Address.TryParse(addr, out Addressing.Address a)) continue;
            if (a.FileType is not ("T" or "C")) continue;
            DataFile? file = data.FindFile(DataFile.FileKey(a.FileType, a.FileNumber));
            if (file is null || a.Element >= file.ElementCount) continue;
            if (a.FileType == "T") file.SetTimerPreset(a.Element, preset);
            else file.SetCounterPreset(a.Element, preset);
            report.ImportedDataFilesMutable.Add($"{file.Name}:{a.Element} preset = {preset} (from ladder)");
        }
    }

    /// <summary>Reports referenced files that still have no table after the DATA FILES import.</summary>
    private static void FinalizeReferenceWarnings(RssImportReport report)
    {
        var defaults = new HashSet<string>(report.Project.Processor.DefaultDataFiles.Keys, StringComparer.OrdinalIgnoreCase);
        var missing = report.ReferencedFilesMutable
            .Where(f =>
            {
                // "U:100" parses as numberless file U, number 0 → file key "U0".
                string key = f == "U" ? "U0" : f;
                return report.Project.Data.FindFile(key) is null && !defaults.Contains(key);
            })
            .ToList();
        if (missing.Count > 0)
        {
            report.WarningsMutable.Add(
                "Data tables still missing after import (" + string.Join(", ", missing) + ").");
        }
    }

    private static void CollectTimerDef(string[] operands, List<(string Address, int Preset)> sink)
    {
        // op 0xA7 record: [timer addr | time base | preset | ?]
        if (int.TryParse(operands[2], out int preset))
            sink.Add((operands[0], preset));
    }

    private static bool TryParseCIns(byte[] b, int p, out CInsRecord rec)
    {
        rec = default;
        int n = b.Length;
        if (b[p] != 0x0B || b[p + 1] != 0x80 || p + 4 > n) return false;

        int cnt = ReadU16(b, p + 2);
        if (cnt is < 0 or > 16) return false;

        int q = p + 4;
        var strs = new string[cnt];
        for (int k = 0; k < cnt; k++)
        {
            if (q + 1 > n) return false;
            int len = b[q];
            q += 1;
            if (len > 64 || q + len > n) return false;
            strs[k] = len == 0 ? "" : Encoding.ASCII.GetString(b, q, len);
            q += len;
        }
        if (q + 4 > n) return false;

        int flag = ReadU16(b, q);
        ushort op = (ushort)ReadU16(b, q + 2);
        if (flag is < 0 or > 1) return false;
        if (!KnownOps.Contains(op)) return false;

        rec = new CInsRecord(q + 4, strs, flag, op);
        return true;
    }

    /// <summary>
    /// Program name record: <c>03 80 | u16 id | 01 00 | name</c>. The name is the printable
    /// run starting at +6, ending at the first non-printable byte. Heuristic: when the run
    /// ends with a lowercase letter directly followed by 00 00, that letter is the tail's
    /// file-number byte (e.g. 0x64='d' before U:100), not part of the name — drop it.
    /// (RSLogix program names are conventionally uppercase; the sample's "USER PRGRM"
    /// is the only record affected.)
    /// </summary>
    private static bool TryParseProgramName(byte[] b, int i, out string name, out int end)
    {
        name = "";
        end = i;
        if (i + 6 > b.Length) return false;
        if (b[i + 4] != 0x01 || b[i + 5] != 0x00) return false;   // name records carry subtype 01 00

        int q = i + 6;
        var sb = new StringBuilder();
        while (q < b.Length && sb.Length < 32)
        {
            byte c = b[q];
            if (c < 0x20 || c > 0x7E) break;
            sb.Append((char)c);
            q++;
        }
        if (sb.Length == 0) return false;

        // Drop a trailing lowercase letter when it is followed by 00 00 (tail ID byte).
        if (sb.Length > 1 && q + 1 < b.Length && b[q] == 0 && b[q + 1] == 0 &&
            sb[^1] is >= 'a' and <= 'z')
        {
            sb.Length--;
        }

        name = sb.ToString();
        end = q;
        return true;
    }

    /// <summary>Scans forward from <paramref name="i"/> to the next structural anchor.</summary>
    private static int NextAnchor(byte[] b, int i, int n)
    {
        int j = i + 1;
        while (j < n)
        {
            if (b[j] == 0xFF && j + 3 < n && b[j + 1] == 0xFF && b[j + 2] == 0x80 && b[j + 3] == 0x00)
                return j;
            if (b[j] == 0x0B && j + 1 < n && b[j + 1] == 0x80 && TryParseCIns(b, j, out _))
                return j;
            if (b[j] == 0x07 && j + 3 < n && b[j + 1] == 0x80 && b[j + 2] == 0x09 && b[j + 3] == 0x80)
                return j;
            if (b[j] == 0x03 && j + 1 < n && b[j + 1] == 0x80)
                return j;
            j++;
        }
        return n;
    }

    // ---- instruction building ------------------------------------------------------------------------

    private static Instruction BuildInstruction(CInsRecord rec, SortedDictionary<ushort, int> unknownOpUsage)
    {
        string mnemonic = OpcodeMnemonics.TryGetValue(rec.Op, out string? m) ? m : $"OP_{rec.Op:X2}";
        if (!OpcodeMnemonics.ContainsKey(rec.Op))
            unknownOpUsage[rec.Op] = unknownOpUsage.GetValueOrDefault(rec.Op) + 1;

        string[] operands = rec.Strings;
        if (PairShapedOps.Contains(rec.Op) && operands.Length >= 4 && operands.Length % 2 == 0)
            operands = operands.Where((_, idx) => idx % 2 == 0).ToArray();

        return new Instruction(GetDef(mnemonic, operands.Length), operands);
    }

    // Catalog definitions win; everything else is an OP_Nx synthetic (shared with
    // ProjectStore so imported projects round-trip through .olx save/load).
    private static InstructionDef GetDef(string mnemonic, int operandCount) =>
        InstructionCatalog.Find(mnemonic)
        ?? SyntheticInstructions.GetDef(mnemonic, operandCount)
        ?? throw new InvalidOperationException($"Neither catalog nor synthetic definition for '{mnemonic}'.");

    // ---- helpers ---------------------------------------------------------------------------------------

    private static readonly Regex FileRefRegex = new(@"^#?([A-Za-z]{1,2}[0-9]{0,3}):", RegexOptions.Compiled);

    private static void CollectFileReferences(string[] operands, SortedSet<string> sink)
    {
        foreach (string operand in operands)
        {
            if (operand.Length == 0) continue;
            Match m = FileRefRegex.Match(operand);
            if (m.Success) sink.Add(m.Groups[1].Value);
        }
    }

    private static int ReadU16(byte[] b, int offset) => b[offset] | (b[offset + 1] << 8);

    private static bool IsPrintable(byte[] b, int offset, int len)
    {
        for (int k = 0; k < len; k++)
        {
            byte c = b[offset + k];
            if (c < 0x20 || c > 0x7E) return false;
        }
        return true;
    }

    private static bool IsZeroRegion(byte[] b, int offset, int len)
    {
        for (int k = 0; k < len; k++)
            if (b[offset + k] != 0) return false;
        return true;
    }
}