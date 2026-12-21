using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Rss;

/// <summary>
/// Writes .RSS files by patching the original Rockwell file (template-patch design).
///
/// The original .RSS is kept as the container template: every stream it carries (the VBA
/// project, PROCESSOR, COMPILER, MEM_DATABASE, DATA FILES, ...) is copied byte-for-byte,
/// and only the PROGRAM FILES stream body is regenerated. Inside that body, each rung is
/// either copied verbatim (when its model digest matches the import-time digest — the
/// byte-identical path, which preserves unknown-opcode records, editor layout bytes and
/// trailers exactly) or re-serialized from the model over the byte span recorded at import.
///
/// The record layout used by the re-serializer was decoded from the sample file and is the
/// inverse of RssImporter: RUNGHDR = 07 80 09 80 | u16 NN; structural records and
/// instructions = 0B 80 | u16 cnt | (u8 len + ascii)* | u16 flag | u16 op, with flag = 1
/// for instructions and 0 for structural records (0x00 MARK_00, 0x01 MARK_01, 0x02 BST,
/// 0x03 BND, 0x04 leg-open, 0x05 leg-close). See RssImporter for the structural vocabulary.
///
/// Known v0 limits (documented, deliberate):
///  - DATA FILES is copied from the template untouched: data-table edits are NOT written.
///  - Rungs added after import have no byte span and cannot be spliced; export throws.
///  - Re-serialized rungs lose the inter-record layout/trailer bytes the editor stored
///    (RSLogix re-derives layout on open; unverified until the Rs500.exe oracle pass).
/// </summary>
public static class RssExporter
{
    /// <summary>Import-time fingerprint of one rung: its header shape and canonical digest.</summary>
    public readonly record struct RungShape(bool WithHeader, string Sha256);

    /// <summary>Everything Export needs about the .RSS the project was imported from.</summary>
    public sealed class ExportContext
    {
        /// <summary>Path of the original .RSS used as the container template.</summary>
        public required string TemplatePath { get; init; }

        /// <summary>The original inflated PROGRAM FILES stream body the spans index into.</summary>
        public required byte[] ProgramBody { get; init; }

        /// <summary>Per-rung byte spans [Start, End) in ProgramBody (from the import report).</summary>
        public required IReadOnlyDictionary<Rung, (int Start, int End)> RungSpans { get; init; }

        /// <summary>Per-rung import-time shapes (header presence + canonical digest).</summary>
        public required IReadOnlyDictionary<Rung, RungShape> RungShapes { get; init; }
    }

    /// <summary>Outcome of one export.</summary>
    public sealed class ExportResult
    {
        public int RungsWrittenVerbatim { get; init; }
        public int RungsReSerialized { get; init; }
        public int BodyBytesBefore { get; init; }
        public int BodyBytesAfter { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    // Structural opcodes (mirror RssImporter's private constants; kept separate so the
    // exporter has no hidden dependency on importer internals).
    private const ushort OpRungStart = 0x00;
    private const ushort OpRungEnd = 0x01;
    private const ushort OpBst = 0x02;
    private const ushort OpBnd = 0x03;
    private const ushort OpLegOpen = 0x04;
    private const ushort OpLegClose = 0x05;

    /// <summary>Canonical byte form of one rung — the unit that gets spliced into the body.</summary>
    public static byte[] SerializeRung(Rung rung, bool withHeader)
    {
        var b = new List<byte>(rung.Elements.Count * 10 + 16);
        int topLevel = CountTopLevelElements(rung);
        if (withHeader)
        {
            b.Add(0x07); b.Add(0x80); b.Add(0x09); b.Add(0x80);
            WriteU16(b, (ushort)(topLevel + 2));   // NN = top-level count + MARK_00/MARK_01
            EmitStructural(b, OpRungStart);        // MARK_00
        }
        EmitSequence(b, rung.Elements, 0);
        EmitStructural(b, OpRungEnd);              // MARK_01
        return b.ToArray();
    }

    /// <summary>Import-time (and export-time) fingerprint of a rung in a given shape.</summary>
    public static RungShape ComputeShape(Rung rung, bool withHeader)
    {
        byte[] bytes = SerializeRung(rung, withHeader);
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        return new RungShape(withHeader, sha);
    }

    /// <summary>
    /// Exports <paramref name="project"/> as an .RSS file: copies the template container and
    /// replaces the PROGRAM FILES stream with the spliced body. Throws NotSupportedException
    /// for post-import rungs (no span to splice into).
    /// </summary>
    public static ExportResult Export(Project project, ExportContext ctx, string outPath)
    {
        // v0 guards: the splice model can only express in-place edits. A deleted rung would
        // leave its bytes in the stream (resurrecting on re-import) and a moved/renumbered
        // rung would land at its source position — both silent corruptions. Refuse loudly.
        var liveRungs = new HashSet<Rung>();
        foreach (var prog in project.Programs)
            foreach (var rung in prog.Rungs)
                liveRungs.Add(rung);
        foreach (var (rung, _) in ctx.RungSpans)
            if (!liveRungs.Contains(rung))
                throw new NotSupportedException(
                    "A rung present in the source file was deleted after import; .RSS export (v0) " +
                    "cannot remove its bytes from the stream. Add the rung back, or make the " +
                    "structural change in RSLogix.");
        foreach (var prog in project.Programs)
        {
            int lastStart = -1;
            foreach (var rung in prog.Rungs)
            {
                if (!ctx.RungSpans.TryGetValue(rung, out var sp))
                    continue;   // added-after-import rungs throw in the splice loop below
                if (sp.Start < lastStart)
                    throw new NotSupportedException(
                        $"Rungs in {prog.Name} were moved or renumbered after import; .RSS export " +
                        "(v0) writes rungs at their source positions and cannot reorder them.");
                lastStart = sp.Start;
            }
        }

        byte[] body = (byte[])ctx.ProgramBody.Clone();
        int before = body.Length;

        // Splice in reverse span order so earlier replacements don't shift later offsets.
        var edits = new List<(int Start, int End, byte[] Bytes)>();
        int verbatim = 0, reserialized = 0;
        foreach (var prog in project.Programs)
        {
            foreach (var rung in prog.Rungs)
            {
                if (!ctx.RungSpans.TryGetValue(rung, out var span))
                    throw new NotSupportedException(
                        $"Rung {prog.Name} #{rung.Number} was added after import; .RSS export can only " +
                        "splice rungs that existed in the source file. Add it in RSLogix instead.");

                bool withHeader = ctx.RungShapes.TryGetValue(rung, out var shape0) && shape0.WithHeader;
                RungShape now = ComputeShape(rung, withHeader);
                if (ctx.RungShapes.TryGetValue(rung, out var orig) && orig.Sha256 == now.Sha256)
                {
                    verbatim++;
                    continue;
                }
                edits.Add((span.Start, span.End, SerializeRung(rung, withHeader)));
                reserialized++;
            }
        }
        foreach (var (start, end, bytes) in edits.OrderByDescending(e => e.Start))
        {
            var merged = new byte[start + bytes.Length + (body.Length - end)];
            Buffer.BlockCopy(body, 0, merged, 0, start);
            Buffer.BlockCopy(bytes, 0, merged, start, bytes.Length);
            Buffer.BlockCopy(body, end, merged, start + bytes.Length, body.Length - end);
            body = merged;
        }

        var warnings = new List<string>
        {
            "Data-table edits are not written: the DATA FILES stream is copied from the source file. " +
            "Re-check data tables in RSLogix after transferring.",
        };

        PatchProgramFilesStream(ctx.TemplatePath, outPath, body);
        return new ExportResult
        {
            RungsWrittenVerbatim = verbatim,
            RungsReSerialized = reserialized,
            BodyBytesBefore = before,
            BodyBytesAfter = body.Length,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// Resolves the export context for <paramref name="project"/>: the session context captured
    /// at import if present, otherwise rebuilt from <see cref="Project.RssTemplatePath"/> by
    /// re-importing the template and matching its rungs to the project by program name and rung
    /// number. Returns null when no template is known or the template file is gone; throws
    /// NotSupportedException when the project's rung structure no longer matches the template
    /// (deleted/renumbered rungs) — the splice model cannot describe that difference.
    /// </summary>
    public static ExportContext? ResolveContext(Project project)
    {
        if (project.RssExportContext is not null)
            return project.RssExportContext;
        string? tpl = project.RssTemplatePath;
        if (tpl is null || !File.Exists(tpl))
            return null;

        RssImportReport rep = RssImporter.Import(tpl);
        var spans = new Dictionary<Rung, (int Start, int End)>();
        var shapes = new Dictionary<Rung, RungShape>();
        int unmatched = 0;
        foreach (LadderProgram prog in rep.Project.Programs)
        {
            LadderProgram? cur = project.FindProgram(prog.Name);
            foreach (Rung r in prog.Rungs)
            {
                Rung? match = cur?.Rungs.FirstOrDefault(x => x.Number == r.Number);
                if (match is null) { unmatched++; continue; }
                if (rep.RungSpans.TryGetValue(r, out var sp)) spans[match] = sp;
                if (rep.RungShapes.TryGetValue(r, out var sh)) shapes[match] = sh;
            }
        }
        if (unmatched > 0 || spans.Count == 0)
            throw new NotSupportedException(
                $"The saved project no longer matches its source .RSS template ({unmatched} rung(s) " +
                "deleted or renumbered since import). Re-import the original .RSS to export again.");

        return new ExportContext
        {
            TemplatePath = tpl,
            ProgramBody = rep.ProgramStreamBody,
            RungSpans = spans,
            RungShapes = shapes,
        };
    }

    // ---- stream patching ---------------------------------------------------------------------

    /// <summary>
    /// Copies the template compound file to <paramref name="outPath"/> with the PROGRAM FILES
    /// ObjectData stream replaced: the bytes before the zlib magic (the stream's own header)
    /// are kept, then a fresh 78 9C zlib stream over <paramref name="body"/>.
    /// </summary>
    private static void PatchProgramFilesStream(string templatePath, string outPath, byte[] body)
    {
        if (File.Exists(outPath)) File.Delete(outPath);
        File.Copy(templatePath, outPath);

        // OpenMcdf 3.0 persistence facts (verified with the --cfupd probe):
        //  - StorageModeFlags.None applies SetLength+Write to the file immediately; no Commit.
        //  - Transacted mode silently drops stream writes on Commit.
        //  - Delete+CreateStream never persists content in either mode.
        // So: open non-transacted, resize and rewrite the existing ObjectData stream in place.
        using var root = OpenMcdf.RootStorage.Open(outPath, FileMode.Open, OpenMcdf.StorageModeFlags.None);
        OpenMcdf.CfbStream stream = OpenProgramFilesStream(root);
        byte[] orig = ReadAll(stream);
        int magic = FindZlibMagic(orig);
        if (magic < 0)
            throw new InvalidDataException("PROGRAM FILES stream has no zlib magic; cannot replace its body.");

        byte[] deflated = DeflateZlib(body);
        var outStream = new byte[magic + 2 + deflated.Length];
        Buffer.BlockCopy(orig, 0, outStream, 0, magic);
        outStream[magic] = 0x78; outStream[magic + 1] = 0x9C;
        Buffer.BlockCopy(deflated, 0, outStream, magic + 2, deflated.Length);

        // The stream header (16 bytes on the sample) carries the compressed and inflated
        // payload lengths as u32s at offsets 8 and 12 — keep them consistent with what we
        // actually write, since RSLogix may validate them.
        WriteU32(outStream, 8, (uint)deflated.Length);
        WriteU32(outStream, 12, (uint)body.Length);

        stream.Seek(0, SeekOrigin.Begin);   // ReadAll left the position at end-of-stream
        stream.SetLength(outStream.Length);
        stream.Write(outStream, 0, outStream.Length);
    }

    public static OpenMcdf.CfbStream OpenProgramFilesStream(OpenMcdf.Storage root)
    {
        if (root.TryOpenStream("PROGRAM FILES", out OpenMcdf.CfbStream? direct) && direct is not null) return direct;
        if (root.TryOpenStorage("PROGRAM FILES", out OpenMcdf.Storage? folder) && folder is not null)
        {
            foreach (OpenMcdf.EntryInfo e in folder.EnumerateEntries())
                if (e.Type == OpenMcdf.EntryType.Stream &&
                    string.Equals(e.Name, "ObjectData", StringComparison.OrdinalIgnoreCase))
                    return folder.OpenStream(e.Name);
        }
        throw new InvalidDataException("No 'PROGRAM FILES' stream found in the .RSS container.");
    }

    private static byte[] ReadAll(OpenMcdf.CfbStream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Offset of the zlib magic (78 01/5E/9C/DA) in the first 256 bytes, else -1.</summary>
    private static int FindZlibMagic(byte[] data)
    {
        int scan = Math.Min(data.Length, 256);
        for (int off = 0; off + 2 <= scan; off++)
        {
            if (data[off] != 0x78) continue;
            if (data[off + 1] is not (0x01 or 0x5E or 0x9C or 0xDA)) continue;
            return off;
        }
        return -1;
    }

    private static byte[] DeflateZlib(byte[] body)
    {
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(body, 0, body.Length);
        return ms.ToArray();   // raw deflate; the 78 9C header is added by the caller
    }

    // ---- record serialization -----------------------------------------------------------------

    /// <summary>
    /// Emits the rung's element list. Branch tokens map back to the raw vocabulary:
    /// BST→0x02, leg→0x04...0x05 pair per parallel branch (Nxb separates legs and has no
    /// record of its own), BND→0x03. Nested BST/BND recurse inside the enclosing leg.
    /// </summary>
    private static int EmitSequence(List<byte> b, IReadOnlyList<RungElement> els, int i)
    {
        while (i < els.Count)
        {
            RungElement el = els[i];
            switch (el.Role)
            {
                case ElementRole.Normal:
                    if (el.Instruction is null) throw new InvalidDataException("Rung element with no instruction.");
                    EmitInstruction(b, el.Instruction);
                    i++;
                    break;

                case ElementRole.BranchStart:
                    EmitStructural(b, OpBst);
                    i++;
                    while (true)
                    {
                        EmitStructural(b, OpLegOpen);
                        i = EmitSequence(b, els, i);          // leg body until Nxb/Bnd at this level
                        EmitStructural(b, OpLegClose);
                        if (i < els.Count && els[i].Role == ElementRole.NextBranch) i++;  // Nxb: no record
                        else break;                           // els[i] is the matching Bnd
                    }
                    EmitStructural(b, OpBnd);
                    i++;
                    break;

                case ElementRole.NextBranch:
                case ElementRole.BranchEnd:
                    return i;                                 // terminator consumed by the caller
            }
        }
        return i;
    }

    private static void EmitInstruction(List<byte> b, Instruction inst)
    {
        b.Add(0x0B); b.Add(0x80);
        WriteU16(b, (ushort)inst.Operands.Count);
        foreach (string op in inst.Operands)
        {
            byte[] ascii = System.Text.Encoding.ASCII.GetBytes(op);
            if (ascii.Length > 255)
                throw new InvalidDataException($"Operand too long for one record byte-length: '{op}'.");
            b.Add((byte)ascii.Length);
            b.AddRange(ascii);
        }
        WriteU16(b, 1);                        // flag = 1: instruction record
        WriteU16(b, OpcodeOf(inst.Def.Mnemonic));
    }

    private static void EmitStructural(List<byte> b, ushort op)
    {
        b.Add(0x0B); b.Add(0x80);
        WriteU16(b, 0);                        // cnt
        WriteU16(b, 0);                        // flag = 0: structural record
        WriteU16(b, op);
    }

    /// <summary>Mnemonic → raw opcode, via the importer's table (unknown OP_nn round-trips by name).</summary>
    private static ushort OpcodeOf(string mnemonic)
    {
        foreach (var (op, name) in RssImporter.OpcodeMnemonics)
            if (string.Equals(name, mnemonic, StringComparison.OrdinalIgnoreCase)) return op;
        if (mnemonic.StartsWith("OP_", StringComparison.OrdinalIgnoreCase) &&
            mnemonic.Length == 5 && ushort.TryParse(mnemonic.Substring(3),
            System.Globalization.NumberStyles.HexNumber, null, out ushort raw))
            return raw;
        throw new NotSupportedException($"No raw opcode known for mnemonic '{mnemonic}'.");
    }

    /// <summary>Top-level element count the way the RUNGHDR NN does: branch runs count as one.</summary>
    private static int CountTopLevelElements(Rung rung)
    {
        int count = 0;
        for (int i = 0; i < rung.Elements.Count; i++)
        {
            switch (rung.Elements[i].Role)
            {
                case ElementRole.Normal:
                    count++;
                    break;
                case ElementRole.BranchStart:
                    count++;
                    int depth = 0;
                    while (++i < rung.Elements.Count)
                    {
                        if (rung.Elements[i].Role == ElementRole.BranchStart) depth++;
                        else if (rung.Elements[i].Role == ElementRole.BranchEnd)
                        {
                            if (depth == 0) break;
                            depth--;
                        }
                    }
                    break;
            }
        }
        return count;
    }

    private static void WriteU16(List<byte> b, ushort v)
    {
        b.Add((byte)(v & 0xFF));
        b.Add((byte)(v >> 8));
    }

    private static void WriteU32(byte[] b, int offset, uint v)
    {
        b[offset] = (byte)(v & 0xFF);
        b[offset + 1] = (byte)((v >> 8) & 0xFF);
        b[offset + 2] = (byte)((v >> 16) & 0xFF);
        b[offset + 3] = (byte)((v >> 24) & 0xFF);
    }
}