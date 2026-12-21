// RssProbe — dev tool for inspecting RSLogix Micro .RSS compound-file samples.
// Usage: RssProbe <file.RSS> [output.txt]
// Opens the known stream names of an .RSS file (PROGRAM FILES, DATA FILES, ...) and
// writes a hex+ASCII dump of each, transparently inflating zlib-compressed payloads.
// Analysis fuel for a future .RSS importer, not a product feature.

using System.IO.Compression;
using System.Text;
using OpenMcdf;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: RssProbe <file.RSS> [output.txt]");
    Console.Error.WriteLine("       RssProbe --raw <file.RSS> <outdir>   (write each stream, fully inflated, as .bin)");
    Console.Error.WriteLine("       RssProbe --import <file.RSS>         (run the Core importer, print the report)");
    Console.Error.WriteLine("       RssProbe --roundtrip <file.RSS>      (import → save .olx → reload → compare)");
    Console.Error.WriteLine("       RssProbe --api");
    return 1;
}

if (args[0] == "--raw")
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("usage: RssProbe --raw <file.RSS> <outdir>");
        return 1;
    }
    string outDir = args[2];
    Directory.CreateDirectory(outDir);
    using var rootRaw = RootStorage.OpenRead(args[1]);
    var manifest = new StringBuilder();
    void DumpAll(Storage storage, string path)
    {
        foreach (EntryInfo e in storage.EnumerateEntries())
        {
            string kind = e.Type.ToString();
            if (kind == "Stream")
            {
                using CfbStream stream = storage.OpenStream(e.Name);
                byte[] data = ReadAll(stream);
                byte[]? inflated = TryInflate(data);
                byte[] body = inflated ?? data;
                string stem = (path + "__" + e.Name).Replace(' ', '_');
                foreach (char c in Path.GetInvalidFileNameChars())
                    stem = stem.Replace(c, '_');
                string fileName = stem + ".bin";
                File.WriteAllBytes(Path.Combine(outDir, fileName), body);
                manifest.AppendLine($"{fileName}\t{data.Length}\t{(inflated is null ? "raw" : "inflated")}\t{body.Length}");
                Console.WriteLine($"{fileName}  ({data.Length} -> {body.Length}{(inflated is null ? "" : " inflated")})");
            }
            else if (kind == "Storage")
            {
                Storage sub = storage.OpenStorage(e.Name);
                DumpAll(sub, path == "" ? e.Name : path + "__" + e.Name);
            }
        }
    }
    DumpAll(rootRaw, "");
    File.WriteAllText(Path.Combine(outDir, "manifest.txt"), manifest.ToString());
    Console.WriteLine($"raw streams written to {outDir}");
    return 0;
}

if (args[0] == "--import")
{
    // End-to-end test of OpenLogix.Core's RssImporter against a real .RSS file.
    // Usage: RssProbe --import <file.RSS>
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --import <file.RSS>");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        var p = report.Project;
        Console.WriteLine($"records parsed : {report.RecordsParsed}");
        Console.WriteLine($"programs       : {p.Programs.Count}");
        Console.WriteLine($"rungs          : {report.Rungs}");
        Console.WriteLine($"instructions   : {report.Instructions}");
        Console.WriteLine($"units skipped  : {report.UnitsSkipped}");
        Console.WriteLine($"structural skip: {report.StructuralRecordsSkipped}");
        Console.WriteLine($"branches       : {report.Branches} group(s), {report.BranchLegs} leg(s), max depth {report.MaxBranchDepth}");
        Console.WriteLine();
        foreach (var prog in p.Programs)
        {
            int branchRungs = prog.Rungs.Count(r => r.Elements.Any(e => e.IsBranchToken));
            Console.WriteLine($"  program '{prog.Name}' — {prog.Rungs.Count} rungs, {branchRungs} with branches");
            foreach (var rung in prog.Rungs.Take(3))
            {
                string els = string.Join("  ", rung.Elements.Select(FormatElement));
                if (els.Length > 150) els = els[..150] + "…";
                Console.WriteLine($"    rung {rung.Number}: {els}");
            }
            if (prog.Rungs.Count > 3) Console.WriteLine($"    … ({prog.Rungs.Count - 3} more rungs)");
            // Print the first branch-bearing rung in full so the token stream can be eyeballed.
            var br = prog.Rungs.FirstOrDefault(r => r.Elements.Any(e => e.IsBranchToken));
            if (br is not null)
                Console.WriteLine($"    [branch example] rung {br.Number}: {string.Join("  ", br.Elements.Select(FormatElement))}");
        }
        Console.WriteLine();
        Console.WriteLine("data files imported (DATA_FILES stream):");
        if (report.ImportedDataFiles.Count == 0) Console.WriteLine("  (none)");
        foreach (var d in report.ImportedDataFiles) Console.WriteLine("  " + d);
        Console.WriteLine();
        Console.WriteLine("data tables in model after import:");
        foreach (var f in report.Project.Data.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            string w0 = f.ElementCount > 0
                ? $"  w0 = {f.GetWord(0, 0)}"
                : "";
            Console.WriteLine($"  {f.Name,-5} {f.ElementCount,4} el x {f.WordsPerElement} w{w0}");
        }
        Console.WriteLine();
        Console.WriteLine("referenced files: " + string.Join(", ", report.ReferencedFiles));
        Console.WriteLine();
        foreach (var w in report.Warnings)
            Console.WriteLine($"warning: {w}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"IMPORT FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--datadump")
{
    // Dump the word contents of the imported data files, to inspect initial values the
    // import seeded (e.g. test float hypotheses for F files) and the operands the scan
    // engine will work with. Small files (< 32 elements) print every element; larger
    // files print only elements with a non-zero word. Each 2-word element also shows
    // both float decodes: "lo-first" = (w1<<16)|w0 (little-endian word order),
    // "hi-first" = (w0<<16)|w1.
    // Usage: RssProbe --datadump <file.RSS> [type-prefix-filter, e.g. F]
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --datadump <file.RSS> [type-prefix-filter]");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        string? filter = args.Length > 2 ? args[2] : null;
        foreach (var f in report.Project.Data.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (filter is not null && !f.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase)) continue;
            bool showAll = f.ElementCount < 32;
            var lines = new List<string>();
            for (int elem = 0; elem < f.ElementCount; elem++)
            {
                bool anyNonZero = false;
                for (int w = 0; w < f.WordsPerElement; w++)
                    if (f.GetWord(elem, w) != 0) { anyNonZero = true; break; }
                if (!showAll && !anyNonZero) continue;
                var words = new string[f.WordsPerElement];
                for (int w = 0; w < f.WordsPerElement; w++)
                    words[w] = $"{(uint)f.GetWord(elem, w) & 0xFFFF:X4}";
                string floats = "";
                if (f.WordsPerElement >= 2)
                {
                    uint w0 = (uint)f.GetWord(elem, 0) & 0xFFFF;
                    uint w1 = (uint)f.GetWord(elem, 1) & 0xFFFF;
                    float loFirst = BitConverter.ToSingle(BitConverter.GetBytes((w1 << 16) | w0), 0);
                    float hiFirst = BitConverter.ToSingle(BitConverter.GetBytes((w0 << 16) | w1), 0);
                    floats = $"   float lo-first={loFirst:R}  hi-first={hiFirst:R}";
                }
                lines.Add($"  {f.Name}:{elem,-4} [{string.Join(" ", words)}]{floats}");
            }
            if (lines.Count > 0)
            {
                Console.WriteLine($"=== {f.Name}: {f.ElementCount} el x {f.WordsPerElement} w ({(showAll ? "all elements" : "non-zero elements only")}) ===");
                foreach (var l in lines) Console.WriteLine(l);
            }
        }
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"DATADUMP FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--exec")
{
    // Headless scan check: import a .RSS, run the scan engine, and report scan state,
    // faults and the resulting data-file contents. Usage: RssProbe --exec <file.RSS> [scans]
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --exec <file.RSS> [scans]");
        return 1;
    }
    try
    {
        int scans = args.Length > 2 ? int.Parse(args[2]) : 3;
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        var scanner = new OpenLogix.Core.Execution.Scanner(report.Project);
        scanner.StartScan();
        for (int i = 0; i < scans; i++)
        {
            scanner.ScanOnce();
            Console.WriteLine($"scan {scanner.ScanCount}: state={scanner.State} fault={scanner.FaultCode}" +
                (scanner.FaultMessage is null ? "" : $" \"{scanner.FaultMessage}\"") +
                $" time={scanner.LastScanTimeMs}ms");
            if (scanner.State == OpenLogix.Core.Execution.ScanState.Faulted) break;
        }
        scanner.Stop();

        Console.WriteLine();
        Console.WriteLine("data after scan (non-zero elements; F files also decoded lo-first):");
        foreach (var f in report.Project.Data.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            for (int elem = 0; elem < f.ElementCount; elem++)
            {
                bool anyNonZero = false;
                for (int w = 0; w < f.WordsPerElement; w++)
                    if (f.GetWord(elem, w) != 0) { anyNonZero = true; break; }
                if (!anyNonZero) continue;
                var words = new string[f.WordsPerElement];
                for (int w = 0; w < f.WordsPerElement; w++)
                    words[w] = $"{(uint)f.GetWord(elem, w) & 0xFFFF:X4}";
                string floats = "";
                if (f.WordsPerElement >= 2 && f.Type == "F")
                {
                    uint w0 = (uint)f.GetWord(elem, 0) & 0xFFFF;
                    uint w1 = (uint)f.GetWord(elem, 1) & 0xFFFF;
                    float v = BitConverter.ToSingle(BitConverter.GetBytes((w1 << 16) | w0), 0);
                    floats = $"   = {v:R}";
                }
                Console.WriteLine($"  {f.Name}:{elem,-4} [{string.Join(" ", words)}]{floats}");
            }
        }
        return scanner.FaultCode == 0 ? 0 : 2;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"EXEC FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--cfapi")
{
    // Print OpenMcdf's public API surface (the XML docs are sparse) so the .RSS
    // exporter can be written against the real write-side members.
    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
        Type[] types;
        try { types = asm.GetTypes(); } catch { continue; }
        foreach (var t in types.Where(t => t.Namespace == "OpenMcdf" && t.IsPublic))
        {
            Console.WriteLine($"== {t.FullName}");
            foreach (var m in t.GetMembers(System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Static
                    | System.Reflection.BindingFlags.DeclaredOnly)
                .OrderBy(m => m.Name))
                Console.WriteLine("   " + m);
        }
    }
    return 0;
}

if (args[0] == "--cfupd")
{
    // Isolate OpenMcdf 3.0 update semantics: which open mode + write pattern actually
    // persists stream content? Variant A: FileMode.Open + None, SetLength+Write in place.
    // Variant B: FileMode.Open + Transacted, Delete+CreateStream+Write, then Commit.
    string src = args[1];
    // A: none+in-place+commit (expect commit error)   B: transacted+recreate+commit
    // C: transacted+in-place+commit                   D: none+in-place (no commit)
    // E: none+recreate (no commit)
    foreach (var variant in new[] { "A", "B", "C", "D", "E" })
    {
        string tmp = $"cfupd-{variant}.rss";
        File.Copy(src, tmp, true);
        try
        {
            bool transacted = variant is "B" or "C";
            bool recreate = variant is "B" or "E";
            using (var cfRoot = OpenMcdf.RootStorage.Open(tmp, FileMode.Open,
                transacted ? OpenMcdf.StorageModeFlags.Transacted : OpenMcdf.StorageModeFlags.None))
            {
                using var st = OpenLogix.Core.Rss.RssExporter.OpenProgramFilesStream(cfRoot);
                var payload = new byte[64];
                payload[0] = 0x78; payload[1] = 0x9C;
                for (int k = 2; k < 64; k++) payload[k] = (byte)(0xA0 + k);
                if (recreate)
                {
                    OpenMcdf.Storage parent = st.Parent;
                    parent.Delete("ObjectData");
                    OpenMcdf.CfbStream fresh = parent.CreateStream("ObjectData");
                    fresh.Write(payload, 0, payload.Length);
                }
                else
                {
                    st.SetLength(payload.Length);
                    st.Write(payload, 0, payload.Length);
                }
                if (transacted) cfRoot.Commit();
            }
            using (var chk = OpenMcdf.RootStorage.OpenRead(tmp))
            {
                using var cs = OpenLogix.Core.Rss.RssExporter.OpenProgramFilesStream(chk);
                using var ms = new MemoryStream();
                cs.CopyTo(ms);
                byte[] got = ms.ToArray();
                Console.WriteLine($"variant {variant}: stored {got.Length} bytes; head: " +
                    string.Join(" ", got.Take(8).Select(x => $"{x:X2}")));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"variant {variant}: FAILED {ex.Message}");
        }
        File.Delete(tmp);
    }
    return 0;
}

if (args[0] == "--export")
{
    // .RSS export verification: export via RssExporter (template-patch), then re-import
    // the result. Untouched projects must round-trip byte-identically; --touch PROG:n edits
    // one rung first so the splice + re-serialization path is exercised.
    // Usage: RssProbe --export <in.RSS> <out.rss> [--touch PROG:n]...
    if (args.Length < 3)
    {
        Console.Error.WriteLine("usage: RssProbe --export <in.RSS> <out.rss> [--touch PROG:n]...");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        var project = report.Project;
        for (int t = 3; t < args.Length; t++)
        {
            if (args[t] != "--touch" || t + 1 >= args.Length) continue;
            string[] parts = args[++t].Split(':');
            var prog = project.Programs.FirstOrDefault(p =>
                p.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
            var rung = prog?.Rungs.FirstOrDefault(r => r.Number == int.Parse(parts[1]));
            var el = rung?.Elements.FirstOrDefault(e => !e.IsBranchToken && e.Instruction is not null);
            if (el?.Instruction is null)
            {
                Console.Error.WriteLine($"touch: no instruction found in {args[t - 1]}");
                return 2;
            }
            var ops = el.Instruction.Operands;
            if (ops.Count > 0 && ops[0].Length > 0 && ops[0].All(char.IsDigit))
                ops[0] = (int.Parse(ops[0]) + 1).ToString();
            else
                ops.Add("N7:99");
            Console.WriteLine($"touched {prog!.Name} rung {rung!.Number}: first operand now '{ops[0]}'");
        }

        var ctx = new OpenLogix.Core.Rss.RssExporter.ExportContext
        {
            TemplatePath = args[1],
            ProgramBody = report.ProgramStreamBody,
            RungSpans = report.RungSpans,
            RungShapes = report.RungShapes,
        };
        string exportPath = args[2];
        var result = OpenLogix.Core.Rss.RssExporter.Export(project, ctx, exportPath);
        Console.WriteLine($"exported: verbatim={result.RungsWrittenVerbatim} reserialized={result.RungsReSerialized} " +
                          $"body {result.BodyBytesBefore}->{result.BodyBytesAfter} bytes");
        foreach (var w in result.Warnings) Console.WriteLine("warning: " + w);

        // Debug: dump the head of the PROGRAM FILES stream as actually stored in the export.
        using (var dbg = OpenMcdf.RootStorage.OpenRead(exportPath))
        {
            using var ds = OpenLogix.Core.Rss.RssExporter.OpenProgramFilesStream(dbg);
            using var dms = new MemoryStream();
            ds.CopyTo(dms);
            byte[] db = dms.ToArray();
            Console.WriteLine($"stored stream: {db.Length} bytes; head: " +
                string.Join(" ", db.Take(24).Select(x => $"{x:X2}")));
        }

        var re = OpenLogix.Core.Rss.RssImporter.Import(exportPath);
        bool identical = re.ProgramStreamBody.Length == report.ProgramStreamBody.Length &&
                         re.ProgramStreamBody.AsSpan().SequenceEqual(report.ProgramStreamBody);
        int reInstr = re.Project.Programs.Sum(p => p.Rungs.Sum(r => r.Elements.Count(e => !e.IsBranchToken)));
        int origInstr = report.Project.Programs.Sum(p => p.Rungs.Sum(r => r.Elements.Count(e => !e.IsBranchToken)));
        Console.WriteLine(identical
            ? "VERIFY OK: re-imported PROGRAM FILES body byte-identical"
            : $"VERIFY DIFF (expected when touched): {re.ProgramStreamBody.Length} vs {report.ProgramStreamBody.Length} bytes; " +
              $"instructions re-imported={reInstr} original={origInstr}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"EXPORT FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--exportguard")
{
    // Persistence + guard chain: import → save .olx → reload (RssTemplatePath must survive);
    // ResolveContext rebuilds spans from the template by (program, rung number) and the
    // reloaded project must export cleanly; then deleting a rung must make ResolveContext
    // refuse instead of exporting a file whose stream bytes no longer match the editor.
    // Usage: RssProbe --exportguard <in.RSS> <out.olx> <out.rss>
    if (args.Length < 4)
    {
        Console.Error.WriteLine("usage: RssProbe --exportguard <in.RSS> <out.olx> <out.rss>");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        var session = report.Project;
        OpenLogix.Core.Persistence.ProjectStore.Save(session, args[2]);
        var loaded = OpenLogix.Core.Persistence.ProjectStore.Load(args[2]);
        Console.WriteLine(loaded.RssTemplatePath == args[1]
            ? "TEMPLATE PATH OK (survives .olx round-trip)"
            : $"TEMPLATE PATH MISMATCH: '{loaded.RssTemplatePath}' vs '{args[1]}'");
        if (loaded.RssTemplatePath != args[1]) return 2;

        var ctx = OpenLogix.Core.Rss.RssExporter.ResolveContext(loaded);
        if (ctx is null)
        {
            Console.Error.WriteLine("RESOLVE FAILED: null context for reloaded project");
            return 2;
        }
        Console.WriteLine($"RESOLVE OK: {ctx.RungSpans.Count} span(s) matched by (program, rung number)");
        var res = OpenLogix.Core.Rss.RssExporter.Export(loaded, ctx, args[3]);
        Console.WriteLine($"RELOADED EXPORT OK: verbatim={res.RungsWrittenVerbatim} " +
                          $"reserialized={res.RungsReSerialized}");

        var main = loaded.Programs.FirstOrDefault(p => p.IsMain) ?? loaded.Programs[0];
        if (main.Rungs.Count == 0)
        {
            Console.Error.WriteLine("GUARD TEST SKIPPED: no rungs to delete");
            return 2;
        }
        main.Rungs.RemoveAt(main.Rungs.Count - 1);
        try
        {
            OpenLogix.Core.Rss.RssExporter.ResolveContext(loaded);
            Console.Error.WriteLine("GUARD FAILED: deleted rung did not refuse");
            return 2;
        }
        catch (NotSupportedException ex)
        {
            Console.WriteLine("GUARD OK (deleted rung refused): " + ex.Message);
        }
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"EXPORTGUARD FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--exportdiff")
{
    // .RSS-export oracle: dump the per-rung byte spans in the inflated PROGRAM FILES
    // stream, check they don't overlap, and show the inter-rung gap bytes (unit slots,
    // class declarations, trailers) that a splice-based exporter must preserve verbatim.
    // Usage: RssProbe --exportdiff <file.RSS>
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --exportdiff <file.RSS>");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        byte[] body = report.ProgramStreamBody;
        var spans = report.RungSpans;
        Console.WriteLine($"PROGRAM FILES inflated: {body.Length} bytes; spans: {spans.Count}");
        int headLen = Math.Min(0x140, body.Length);
        for (int h = 0; h < headLen; h += 16)
        {
            int chunk = Math.Min(16, headLen - h);
            Console.WriteLine($"  {h:X6}: {string.Join(" ", body.Skip(h).Take(chunk).Select(x => $"{x:X2}"))}");
        }
        int covered = 0, problems = 0, prevEnd = -1;
        foreach (var prog in report.Project.Programs)
        {
            Console.WriteLine($"program '{prog.Name}':");
            foreach (var rung in prog.Rungs)
            {
                if (!spans.TryGetValue(rung, out var sp))
                {
                    Console.WriteLine($"  rung {rung.Number}: NO SPAN");
                    problems++;
                    continue;
                }
                if (sp.Start < prevEnd)
                {
                    Console.WriteLine($"  rung {rung.Number}: span {sp.Start:X6}..{sp.End:X6} overlaps prev end {prevEnd:X6}");
                    problems++;
                }
                else if (prevEnd >= 0 && sp.Start > prevEnd)
                {
                    int gapLen = sp.Start - prevEnd;
                    covered += gapLen;
                    var gap = new ArraySegment<byte>(body, prevEnd, gapLen);
                    string hex = string.Join(" ", gap.Take(24).Select(x => $"{x:X2}"));
                    Console.WriteLine($"  gap {prevEnd:X6}..{sp.Start:X6} ({gapLen} B): {hex}{(gapLen > 24 ? " …" : "")}");
                }
                covered += sp.End - sp.Start;
                prevEnd = sp.End;
                Console.WriteLine($"  rung {rung.Number}: span {sp.Start:X6}..{sp.End:X6} ({sp.End - sp.Start} B)");
            }
        }
        Console.WriteLine($"covered {covered} of {body.Length} bytes ({body.Length - covered} outside spans); problems: {problems}");
        return problems == 0 ? 0 : 2;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"EXPORTDIFF FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--roundtrip")
{
    // Import a .RSS, save it as .olx, load it back, and compare the ladder and data
    // structures. Proves branch tokens (BST/NXB/BND), instructions and operands, and
    // data-file contents survive ProjectStore persistence.
    // Usage: RssProbe --roundtrip <file.RSS>
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --roundtrip <file.RSS>");
        return 1;
    }
    try
    {
        var report = OpenLogix.Core.Rss.RssImporter.Import(args[1]);
        string tmp = Path.Combine(Path.GetTempPath(), "openlogix-roundtrip.olx");
        OpenLogix.Core.Persistence.ProjectStore.Save(report.Project, tmp);
        var reloaded = OpenLogix.Core.Persistence.ProjectStore.Load(tmp);
        File.Delete(tmp);

        int failures = 0;
        void Check(string label, int before, int after)
        {
            bool ok = before == after;
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {label}: {before} -> {after}");
        }

        Check("programs", report.Project.Programs.Count, reloaded.Programs.Count);
        int progCount = Math.Min(report.Project.Programs.Count, reloaded.Programs.Count);
        for (int i = 0; i < progCount; i++)
        {
            var p1 = report.Project.Programs[i];
            var p2 = reloaded.Programs[i];
            Check($"'{p1.Name}' rungs", p1.Rungs.Count, p2.Rungs.Count);
            string d1 = RungDigest(p1), d2 = RungDigest(p2);
            bool same = d1 == d2;
            if (!same) failures++;
            Console.WriteLine($"{(same ? "PASS" : "FAIL")}  '{p1.Name}' element digest (roles, mnemonics, operands)");
            if (!same)
            {
                // Show the first differing line to help debugging.
                var l1 = d1.Split('\n'); var l2 = d2.Split('\n');
                for (int k = 0; k < Math.Min(l1.Length, l2.Length); k++)
                    if (l1[k] != l2[k]) { Console.WriteLine($"   first diff line {k}:\n    orig: {l1[k]}\n    reload: {l2[k]}"); break; }
            }
        }

        Check("data files", report.Project.Data.Files.Count, reloaded.Data.Files.Count);
        foreach (var f1 in report.Project.Data.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var f2 = reloaded.Data.Files.FirstOrDefault(f => f.Name == f1.Name);
            if (f2 is null) { Console.WriteLine($"FAIL  data file {f1.Name}: missing after reload"); failures++; continue; }
            Check($"file {f1.Name} elements", f1.ElementCount, f2.ElementCount);
            Check($"file {f1.Name} words/elem", f1.WordsPerElement, f2.WordsPerElement);
            int nz1 = CountNonZero(f1), nz2 = CountNonZero(f2);
            Check($"file {f1.Name} non-zero words", nz1, nz2);
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ROUNDTRIP OK" : $"ROUNDTRIP FAILED ({failures} difference(s))");
        return failures == 0 ? 0 : 2;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ROUNDTRIP FAILED: {ex.Message}");
        return 2;
    }
}

if (args[0] == "--scan")
{
    // Structural scan of the PROGRAM FILES stream.
    // Unlike --ladder (which resyncs on 0B 80 and assumes a fixed record shape), this
    // prints, for every 0B 80 marker, the parsed record PLUS the raw bytes that follow
    // it, so the real record/trailer layout can be read off the bytes instead of guessed.
    // It also groups records by opcode and operand signature to fingerprint unknowns.
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --scan <inflated PROGRAM_FILES .bin> [out.txt]");
        return 1;
    }
    byte[] data = File.ReadAllBytes(args[1]);
    int n = data.Length;
    var sbScan = new StringBuilder();

    static string HexRange(byte[] d, int start, int len)
    {
        int end = Math.Min(start + len, d.Length);
        var hx = new StringBuilder();
        for (int i = start; i < end; i++) hx.Append(d[i].ToString("X2")).Append(' ');
        return hx.ToString().TrimEnd();
    }

    // ---- pass A: every 0B 80 marker, parsed record + 24 raw bytes of trailing context
    sbScan.AppendLine("=== 0B 80 markers: record + trailing context ===");
    var byOp = new Dictionary<int, List<string>>();
    int pA = 0;
    int markerCount = 0;
    while (pA + 1 < n)
    {
        if (data[pA] == 0x0B && data[pA + 1] == 0x80)
        {
            markerCount++;
            int q = pA + 2;
            var line = new StringBuilder();
            line.Append($"@{pA:X6}  ");
            if (q + 2 <= n)
            {
                int count = data[q] | (data[q + 1] << 8); q += 2;
                line.Append($"cnt={count} ");
                if (count is >= 0 and <= 12 && q <= n)
                {
                    var ops = new List<string>();
                    bool ok = true;
                    for (int k = 0; k < count; k++)
                    {
                        if (q + 1 > n) { ok = false; break; }
                        int len = data[q]; q += 1;
                        if (len > 80 || q + len > n) { ok = false; break; }
                        var s = new StringBuilder();
                        bool good = true;
                        for (int j = 0; j < len; j++)
                        {
                            byte c = data[q + j];
                            if (c < 0x20 || c > 0x7E) { good = false; break; }
                            s.Append((char)c);
                        }
                        q += len;
                        if (!good) { ok = false; break; }
                        ops.Add(s.ToString());
                    }
                    if (ok && q + 4 <= n)
                    {
                        int flag = data[q] | (data[q + 1] << 8); q += 2;
                        int opcode = data[q] | (data[q + 1] << 8); q += 2;
                        line.Append($"flag={flag} op={opcode:X2} ops=[{string.Join(" | ", ops)}]");
                        line.Append($"  trail: {HexRange(data, q, 24)}");
                        var key = $"{count}:{string.Join("|", ops.Select(o => o.Length))}";
                        if (!byOp.TryGetValue(opcode, out var list)) { list = []; byOp[opcode] = list; }
                        list.Add($"{key}  {string.Join(" | ", ops)}");
                        pA = q; // continue after parsed record (trailer handled by resync scan)
                        sbScan.AppendLine(line.ToString());
                        continue;
                    }
                }
            }
            line.Append($"<unparsed>  raw: {HexRange(data, pA, 32)}");
            sbScan.AppendLine(line.ToString());
        }
        pA++;
    }
    sbScan.AppendLine($"  ({markerCount} markers)");

    // ---- pass B: opcode -> operand-signature fingerprint (what each opcode's operands look like)
    sbScan.AppendLine();
    sbScan.AppendLine("=== opcode operand-signature fingerprints ===");
    foreach (var kv in byOp.OrderBy(k => k.Key))
    {
        var groups = kv.Value.GroupBy(v => v.Split(' ')[0]).OrderByDescending(g => g.Count());
        sbScan.AppendLine($"  op {kv.Key:X2}  ({kv.Value.Count} records)");
        foreach (var g in groups)
            sbScan.AppendLine($"      {g.Key,-24} x{g.Count()}   e.g. {g.First()}");
    }

    // ---- pass C: 03 80 blocks with context (suspected per-rung / named-object records)
    sbScan.AppendLine();
    sbScan.AppendLine("=== 03 80 markers with context ===");
    int cCount = 0;
    for (int i = 0; i + 2 <= n; i++)
    {
        if (data[i] == 0x03 && data[i + 1] == 0x80)
        {
            cCount++;
            if (cCount <= 80) // head samples; the tail region is regular
                sbScan.AppendLine($"  @{i:X6}  {HexRange(data, i, 32)}");
        }
    }
    sbScan.AppendLine($"  ({cCount} markers total)");

    string scanOut = args.Length > 2 ? args[2] : "scan-out.txt";
    File.WriteAllText(scanOut, sbScan.ToString());
    Console.WriteLine($"scan written to {scanOut} ({sbScan.Length} chars)");
    return 0;
}

if (args[0] == "--ladder")
{
    // Decode the PROGRAM FILES stream (MFC serialization) into a linear instruction listing.
    // Grounds format questions in parsed bytes instead of hand-decoding hex.
    // Input is the fully-inflated PROGRAM FILES body (see --raw output), e.g.
    //   rss-raw\PROGRAM_FILES__ObjectData.bin
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --ladder <inflated PROGRAM_FILES .bin>");
        return 1;
    }
    byte[] data = File.ReadAllBytes(args[1]);
    int n = data.Length;
    var report = new StringBuilder();

    string OpName(ushort op) => op switch
    {
        0x00 => "MARK_00", 0x01 => "MARK_01",
        0x02 => "BST?", 0x03 => "BND?",
        0x04 => "LEG_START?", 0x05 => "LEG_END?",
        0x0C => "END",
        0x2F => "OTE",
        0x32 => "EQU", 0x33 => "NEQ", 0x34 => "GRT",
        0x35 => "GEQ", 0x36 => "LES", 0x37 => "LEQ",
        0x39 => "XIC",
        _ => "OP_" + op.ToString("X2"),
    };

    // Pass 1: class declarations  FF FF 80 00 [u16 len] [printable ascii name]
    report.AppendLine("=== class declarations (FF FF 80 00 len name) ===");
    int declCount = 0;
    for (int i = 0; i + 6 < n; i++)
    {
        if (data[i] == 0xFF && data[i + 1] == 0xFF && data[i + 2] == 0x80 && data[i + 3] == 0x00)
        {
            int len = data[i + 4] | (data[i + 5] << 8);
            if (len is >= 3 and <= 32 && i + 6 + len <= n)
            {
                bool printable = true;
                for (int j = 0; j < len; j++)
                {
                    byte c = data[i + 6 + j];
                    if (c < 0x20 || c > 0x7E) { printable = false; break; }
                }
                if (printable)
                {
                    string name = Encoding.ASCII.GetString(data, i + 6, len);
                    report.AppendLine($"  @{i:X6}  [{len,2}] {name}");
                    declCount++;
                }
            }
        }
    }
    report.AppendLine($"  ({declCount} declarations)");
    report.AppendLine();

    // Pass 2: CIns records anchored on the 0B 80 marker observed before each instruction.
    // Layout per reverse-engineering: [0B 80][WORD count][count x (u8 len + text)][WORD flag][WORD opcode]
    report.AppendLine("=== CIns records (anchored on 0B 80) ===");
    int found = 0;
    var opCounts = new Dictionary<ushort, int>();
    int p2 = 0;
    while (p2 + 10 < n)
    {
        if (data[p2] == 0x0B && data[p2 + 1] == 0x80)
        {
            int p = p2 + 2;
            ushort count = (ushort)(data[p] | (data[p + 1] << 8)); p += 2;
            if (count is >= 0 and <= 8)
            {
                var ops = new StringBuilder();
                int opCount = 0;
                bool ok = true;
                for (int k = 0; k < count; k++)
                {
                    if (p + 1 > n) { ok = false; break; }
                    int len = data[p]; p += 1;
                    if (len > 64 || p + len > n) { ok = false; break; }
                    var s = new StringBuilder();
                    bool good = true;
                    for (int j = 0; j < len; j++)
                    {
                        byte c = data[p + j];
                        if (c < 0x20 || c > 0x7E) { good = false; break; }
                        s.Append((char)c);
                    }
                    p += len;
                    if (!good) { ok = false; break; }
                    if (opCount > 0) ops.Append(" | ");
                    ops.Append(s);
                    opCount++;
                }
                if (ok && p + 4 <= n)
                {
                    ushort flag = (ushort)(data[p] | (data[p + 1] << 8)); p += 2;
                    ushort opcode = (ushort)(data[p] | (data[p + 1] << 8)); p += 2;
                    report.AppendLine($"  @{p2:X6}  {OpName(opcode),-12} cnt={count} flag={flag}  [{ops}]");
                    found++;
                    opCounts[opcode] = opCounts.GetValueOrDefault(opcode) + 1;
                    p2 = p; // resync: scan forward from end of this record
                    continue;
                }
            }
        }
        p2++;
    }
    report.AppendLine($"  ({found} records)");

    // Opcode frequency: which codes dominate, so multi-operand/unknown ones stand out.
    report.AppendLine();
    report.AppendLine("=== opcode frequency ===");
    foreach (var kv in opCounts.OrderByDescending(k => k.Value))
        report.AppendLine($"  {kv.Key:X2}  {OpName(kv.Key),-12} {kv.Value}");

    string ladderOutPath = "ladder-decode.txt";
    File.WriteAllText(ladderOutPath, report.ToString());
    Console.WriteLine(report.ToString());
    Console.WriteLine($"written to {ladderOutPath}");
    return 0;
}

if (args[0] == "--strings")
{
    // Dump printable ASCII runs (default >= 4 chars) with file offsets.
    // Grounds symbol/name/extended-file-number questions in the real bytes.
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --strings <bin> [minLen]");
        return 1;
    }
    byte[] sData = File.ReadAllBytes(args[1]);
    int minLen = args.Length > 2 ? int.Parse(args[2]) : 4;
    var sbS = new StringBuilder();
    int run = 0, runStart = 0;
    for (int i = 0; i <= sData.Length; i++)
    {
        bool printable = i < sData.Length && sData[i] >= 0x20 && sData[i] <= 0x7E;
        if (printable)
        {
            if (run == 0) runStart = i;
            run++;
        }
        else
        {
            if (run >= minLen)
                sbS.AppendLine($"{runStart:X6}  {Encoding.ASCII.GetString(sData, runStart, run)}");
            run = 0;
        }
    }
    string stringsOut = "strings-dump.txt";
    File.WriteAllText(stringsOut, sbS.ToString());
    Console.WriteLine($"wrote {stringsOut} ({sbS.Length} chars)");
    return 0;
}

if (args[0] == "--hex")
{
    // Hex+ASCII dump of a byte range: RssProbe --hex <file> <startHex> <length>
    if (args.Length < 4)
    {
        Console.Error.WriteLine("usage: RssProbe --hex <file> <startHex> <length>");
        return 1;
    }
    byte[] hData = File.ReadAllBytes(args[1]);
    int hStart = Convert.ToInt32(args[2], 16);
    int hLen = Convert.ToInt32(args[3], 16);
    int hEnd = Math.Min(hStart + hLen, hData.Length);
    for (int i = hStart; i < hEnd; i += 16)
    {
        int chunkEnd = Math.Min(i + 16, hEnd);
        var hx = new StringBuilder();
        var asText = new StringBuilder();
        for (int j = i; j < chunkEnd; j++)
        {
            hx.Append(hData[j].ToString("X2")).Append(' ');
            asText.Append(hData[j] is >= 0x20 and <= 0x7E ? (char)hData[j] : '.');
        }
        Console.WriteLine($"{i:X6}  {hx,-48}  {asText}");
    }
    return 0;
}

if (args[0] == "--api")
{
    // Dev aid: dump the public API surface of the OpenMcdf types used here.
    Type[] types = new[] { typeof(RootStorage), typeof(CfbStream) };
    foreach (string n in new[] { "OpenMcdf.EntryInfo, OpenMcdf", "OpenMcdf.DirectoryTreeEnumerator, OpenMcdf", "OpenMcdf.Storage, OpenMcdf", "OpenMcdf.DirectoryEntry, OpenMcdf" })
    {
        Type? t = Type.GetType(n);
        if (t is not null) types = [.. types, t];
    }

    foreach (Type t in types)
    {
        Console.WriteLine($"== {t.FullName} (public={t.IsPublic}) ==");
        foreach (var m in t.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            Console.WriteLine($"  {m}");
    }
    return 0;
}

if (args[0] == "--crcscan")
{
    // Scan a binary (e.g. RSLinx's AB_DF1.DRV) for a contiguous 256-entry u16 CRC-16 table.
    // Usage: RssProbe --crcscan <file> [polyHex]...   (default polynomials: A001 B001 8005 840D)
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: RssProbe --crcscan <file> [polyHex]...");
        return 1;
    }
    byte[] data = File.ReadAllBytes(args[1]);
    var polys = new List<uint>();
    for (int a = 2; a < args.Length; a++) polys.Add(Convert.ToUInt32(args[a], 16));
    if (polys.Count == 0) polys.AddRange(new uint[] { 0xA001, 0xB001, 0x8005, 0x840D });
    bool found = false;
    foreach (uint poly in polys)
    {
        var tbl = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            ushort c = (ushort)i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (ushort)((c >> 1) ^ poly) : (ushort)(c >> 1);
            tbl[i] = c;
        }
        for (int off = 0; off <= data.Length - 512; off++)
        {
            bool ok = true;
            for (int i = 0; i < 256; i++)
                if (BitConverter.ToUInt16(data, off + 2 * i) != tbl[i]) { ok = false; break; }
            if (ok)
            {
                Console.WriteLine($"CRC-16 table poly 0x{poly:X4} found at offset 0x{off:X}");
                found = true;
            }
        }
    }
    if (!found) Console.WriteLine("no standard CRC-16 table found");
    return 0;
}

var sb = new StringBuilder();
void Log(string line)
{
    Console.WriteLine(line);
    sb.AppendLine(line);
}

// Stream names seen in RSLogix Micro .RSS files; unknown ones simply fail to open.
using var root = RootStorage.OpenRead(args[0]);
Log($"opened {args[0]}");

void Walk(Storage storage, string indent)
{
    foreach (EntryInfo e in storage.EnumerateEntries())
    {
        string kind = e.Type.ToString();
        if (kind == "Stream")
        {
            using CfbStream stream = storage.OpenStream(e.Name);
            byte[] data = ReadAll(stream);
            Log($"{indent}[stream] {e.Name}  ({data.Length} bytes)");
            byte[]? inflated = TryInflate(data);
            byte[] body = inflated ?? data;
            if (inflated is not null)
                Log($"{indent}    (zlib-inflated: {data.Length} -> {body.Length} bytes)");
            DumpHex(body, sb);
        }
        else if (kind == "Storage")
        {
            Log($"{indent}[storage] {e.Name}");
            Storage sub = storage.OpenStorage(e.Name);
            Walk(sub, indent + "    ");
        }
        else
        {
            Log($"{indent}[{kind}] {e.Name}  ({e.Length} bytes)");
        }
    }
}

Walk(root, "");

string outPath = args.Length > 1 ? args[1] : "rss-dump.txt";
File.WriteAllText(outPath, sb.ToString());
Console.WriteLine($"dump written to {outPath}");
return 0;

static byte[] ReadAll(CfbStream stream)
{
    using var ms = new MemoryStream();
    stream.CopyTo(ms);
    return ms.ToArray();
}

/// <summary>
/// Returns inflated bytes if the data contains a zlib stream (ObjectData payloads
/// carry an 8-byte header before the 78 9C magic), else null.
/// </summary>
static byte[]? TryInflate(byte[] data)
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

static void DumpHex(byte[] data, StringBuilder sb)
{
    const int max = 32 * 1024;
    int count = Math.Min(data.Length, max);
    for (int off = 0; off < count; off += 16)
    {
        var hex = new StringBuilder();
        var ascii = new StringBuilder();
        for (int i = 0; i < 16; i++)
        {
            if (off + i < count)
            {
                byte b = data[off + i];
                hex.Append(b.ToString("X2")).Append(' ');
                ascii.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
            }
            else
            {
                hex.Append("   ");
                ascii.Append(' ');
            }
        }
        sb.AppendLine($"{off:X6}  {hex} {ascii}");
    }
    if (data.Length > max)
        sb.AppendLine($"... truncated at {max} bytes of {data.Length}");
}

// Renders one rung element for --import previews: branch tokens as BST/NXB/BND,
// instructions as Mnemonic(operands).
static string FormatElement(OpenLogix.Core.Ladder.RungElement e) => e.Role switch
{
    OpenLogix.Core.Ladder.ElementRole.BranchStart => "[BST]",
    OpenLogix.Core.Ladder.ElementRole.NextBranch => "[NXB]",
    OpenLogix.Core.Ladder.ElementRole.BranchEnd => "[BND]",
    _ => e.ToString() ?? "",
};

// Full structural digest of a program (rung elements in order: roles, mnemonics, operands)
// for the --roundtrip comparison.
static string RungDigest(OpenLogix.Core.Ladder.LadderProgram p)
{
    var sb = new StringBuilder();
    foreach (var r in p.Rungs)
    {
        sb.Append('R').Append(r.Number).Append(':');
        foreach (var e in r.Elements)
        {
            if (e.IsBranchToken) sb.Append('|').Append(e.Role);
            else
            {
                var inst = e.Instruction;
                sb.Append('|').Append(inst?.Def.Mnemonic ?? "?")
                  .Append('(').Append(inst is null ? "" : string.Join(",", inst.Operands)).Append(')');
            }
        }
        sb.Append('\n');
    }
    return sb.ToString();
}

static int CountNonZero(OpenLogix.Core.DataFile f)
{
    int n = 0;
    foreach (int w in f.Words) if (w != 0) n++;
    return n;
}