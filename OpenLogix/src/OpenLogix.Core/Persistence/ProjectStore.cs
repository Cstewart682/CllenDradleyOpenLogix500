using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Persistence;

/// <summary>
/// Project persistence for OpenLogix: the <c>.olx</c> file format (OpenLogix project).
///
/// Design notes
/// ------------
/// A faithful RSLogix <c>.RSS</c> reader/writer is NOT attempted in v1. The .RSS container
/// (OLE2/CFBF) and its PROGRAM FILES stream are decodable (see ref/RSS_FORMAT_NOTES.md),
/// but ladder instruction opcodes are binary and unidentified — correlating them requires
/// several more samples of known ladder. Until then, .olx is OpenLogix's own self-describing
/// XML format: human-readable, diff-friendly, and guaranteed to round-trip everything the
/// editor and scan engine need. A .RSS converter can be layered on later without touching
/// the editor (ProjectStore is the only persistence seam).
///
/// Format (version 1):
///   &lt;OpenLogixProject format="1" savedBy="OpenLogix"&gt;
///     &lt;Processor model="MicroLogix1200" /&gt;
///     &lt;Name&gt;...&lt;/Name&gt;  &lt;Comments&gt;...&lt;/Comments&gt;
///     &lt;DataFiles&gt;
///       &lt;File name="N7" elements="104" wordsPerElement="1" bitAddressable="false"&gt;
///         &lt;Words&gt;&lt;W i="3" v="25" /&gt;...&lt;/Words&gt;   (sparse: non-zero words only)
///       &lt;/File&gt; ...
///     &lt;/DataFiles&gt;
///     &lt;Programs&gt;
///       &lt;Program name="LAD2" comment=""&gt;
///         &lt;Rung number="0" comment=""&gt;
///           &lt;E mnemonic="XIC"&gt;&lt;Op&gt;I:0/0&lt;/Op&gt;&lt;/E&gt;      (normal element)
///           &lt;E role="BST" /&gt; &lt;E role="NXB" /&gt; &lt;E role="BND" /&gt;
///         &lt;/Rung&gt; ...
///       &lt;/Program&gt; ...
///     &lt;/Programs&gt;
///   &lt;/OpenLogixProject&gt;
///
/// Word storage convention (matches DataModel): word index i is absolute within the file
/// (element * WordsPerElement + offset); values are unsigned 16-bit (0..65535).
/// </summary>
public static class ProjectStore
{
    public const int FormatVersion = 1;
    public const string FileExtension = ".olx";

    /// <summary>Write a project to a .olx file. Atomic: writes a .tmp sibling, then replaces.</summary>
    public static void Save(Project project, string path)
    {
        var doc = ToXml(project);
        var tmp = path + ".tmp";
        try
        {
            using (var fs = File.Create(tmp))
            using (var writer = XmlWriter.Create(fs, new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                Encoding = new System.Text.UTF8Encoding(false),
            }))
            {
                doc.Save(writer);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Load a project from a .olx file. Throws InvalidDataException on malformed input.</summary>
    public static Project Load(string path)
    {
        using var fs = File.OpenRead(path);
        return FromXml(fs);
    }

    // ---- serialize ----------------------------------------------------------------

    public static XDocument ToXml(Project project)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("OpenLogixProject",
                new XAttribute("format", FormatVersion),
                new XAttribute("savedBy", "OpenLogix"),
                new XElement("Processor", new XAttribute("model", project.Processor.Model.ToString())),
                new XElement("Name", project.Name),
                new XElement("Comments", project.Comments),
                SerializeDataFiles(project),
                SerializePrograms(project),
                SerializeSymbols(project),
                // Optional: lets .RSS export survive a reload (exporter re-imports the template).
                // Older builds ignore unknown elements; newer builds treat a missing one as null.
                project.RssTemplatePath is { Length: > 0 } tpl
                    ? new XElement("RssTemplate", new XAttribute("path", tpl))
                    : null));
        return doc;
    }

    private static XElement SerializeDataFiles(Project project)
    {
        var root = new XElement("DataFiles");
        foreach (var f in project.Data.Files)
        {
            var words = new XElement("Words");
            for (int i = 0; i < f.Words.Length; i++)
            {
                if (f.Words[i] != 0)
                    words.Add(new XElement("W", new XAttribute("i", i), new XAttribute("v", f.Words[i])));
            }
            root.Add(new XElement("File",
                new XAttribute("name", f.Name),
                new XAttribute("elements", f.ElementCount),
                new XAttribute("wordsPerElement", f.WordsPerElement),
                new XAttribute("bitAddressable", f.BitAddressable ? "true" : "false"),
                words));
        }
        return root;
    }

    private static XElement SerializeSymbols(Project project)
    {
        var root = new XElement("Symbols");
        foreach (var e in project.Symbols.Entries)
            root.Add(new XElement("Symbol", new XAttribute("addr", e.Address), e.Description));
        return root;
    }

    private static XElement SerializePrograms(Project project)
    {
        var root = new XElement("Programs");
        foreach (var prog in project.Programs)
        {
            var rungs = new XElement("Rungs");
            foreach (var rung in prog.Rungs)
            {
                var r = new XElement("Rung",
                    new XAttribute("number", rung.Number),
                    new XAttribute("comment", rung.Comment));
                foreach (var el in rung.Elements)
                {
                    if (el.IsBranchToken)
                    {
                        var roleTag = el.Role switch
                        {
                            ElementRole.BranchStart => "BST",
                            ElementRole.NextBranch => "NXB",
                            ElementRole.BranchEnd => "BND",
                            _ => el.Role.ToString(),
                        };
                        r.Add(new XElement("E", new XAttribute("role", roleTag)));
                    }
                    else if (el.Instruction is { } inst)
                    {
                        var e = new XElement("E", new XAttribute("mnemonic", inst.Def.Mnemonic));
                        foreach (var op in inst.Operands) e.Add(new XElement("Op", op));
                        r.Add(e);
                    }
                }
                rungs.Add(r);
            }
            root.Add(new XElement("Program",
                new XAttribute("name", prog.Name),
                new XAttribute("comment", prog.Comment),
                new XAttribute("title", prog.Title),
                rungs));
        }
        return root;
    }

    // ---- deserialize ----------------------------------------------------------------

    public static Project FromXml(Stream stream)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(stream);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Not a valid .olx project file: {ex.Message}", ex);
        }

        var root = doc.Root ?? throw new InvalidDataException("Empty .olx document (no root element).");
        if (root.Name != "OpenLogixProject")
            throw new InvalidDataException($"Unexpected root element <{root.Name}>; expected <OpenLogixProject>.");

        if (!int.TryParse(root.Attribute("format")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var fmt) || fmt != FormatVersion)
            throw new InvalidDataException($"Unsupported .olx format version '{root.Attribute("format")?.Value}' (this build reads version {FormatVersion}).");

        var modelAttr = root.Element("Processor")?.Attribute("model")?.Value
            ?? throw new InvalidDataException("Missing <Processor model=.../> element.");
        if (!Enum.TryParse<ProcessorModel>(modelAttr, out var model))
            throw new InvalidDataException($"Unknown processor model '{modelAttr}'.");

        var project = new Project(ProcessorType.ByModel(model));
        project.Name = root.Element("Name")?.Value ?? "Untitled";
        project.Comments = root.Element("Comments")?.Value ?? "";
        string? tplPath = root.Element("RssTemplate")?.Attribute("path")?.Value;
        project.RssTemplatePath = string.IsNullOrEmpty(tplPath) ? null : tplPath;

        LoadDataFiles(project, root.Element("DataFiles") ?? throw new InvalidDataException("Missing <DataFiles> element."));
        LoadPrograms(project, root.Element("Programs") ?? throw new InvalidDataException("Missing <Programs> element."));
        LoadSymbols(project, root.Element("Symbols"));
        return project;
    }

    private static void LoadSymbols(Project project, XElement? symbols)
    {
        if (symbols is null) return;   // pre-symbols .olx files load clean
        foreach (var el in symbols.Elements("Symbol"))
        {
            var addr = el.Attribute("addr")?.Value;
            if (string.IsNullOrWhiteSpace(addr)) continue;
            project.Symbols.Set(addr, el.Value);   // invalid addresses are skipped (tolerant load)
        }
    }

    private static void LoadDataFiles(Project project, XElement dataFiles)
    {
        foreach (var fileEl in dataFiles.Elements("File"))
        {
            var name = fileEl.Attribute("name")?.Value ?? throw new InvalidDataException("<File> missing name attribute.");
            if (!TrySplitFileKey(name, out var type, out var number))
                throw new InvalidDataException($"Invalid data file name '{name}'.");

            int elements = ReadAttrInt(fileEl, "elements", name);
            int wpe = ReadAttrInt(fileEl, "wordsPerElement", name);
            bool bitAddr = fileEl.Attribute("bitAddressable")?.Value == "true";

            // Consistency checks: geometry is implied by the file type; a mismatch means a
            // hand-edited or corrupt file rather than a resizable table.
            // (F = 32-bit float: 2 words per element, as declared by RSLogix add-on files.)
            int expectedWpe = type is "T" or "C" ? 3 : type is "F" ? 2 : 1;
            if (wpe != expectedWpe)
                throw new InvalidDataException($"Data file '{name}': wordsPerElement={wpe} but type '{type}' requires {expectedWpe}.");
            bool expectedBitAddr = type is "I" or "O" or "B" or "S";
            if (bitAddr != expectedBitAddr)
                throw new InvalidDataException($"Data file '{name}': bitAddressable={bitAddr} but type '{type}' requires {expectedBitAddr}.");
            if (elements < 1 || elements > 4096)
                throw new InvalidDataException($"Data file '{name}': element count {elements} out of supported range (1..4096).");

            // Replace any default file of the same name so the saved geometry wins.
            project.Data.RemoveFile(name);
            var f = project.Data.GetOrCreateFile(type, number, elements, wpe, bitAddr);

            foreach (var w in fileEl.Element("Words")?.Elements("W") ?? Enumerable.Empty<XElement>())
            {
                int i = ReadAttrInt(w, "i", name);
                int v = ReadAttrInt(w, "v", name);
                if ((uint)i >= (uint)f.Words.Length)
                    throw new InvalidDataException($"Data file '{name}': word index {i} out of range (0..{f.Words.Length - 1}).");
                if ((uint)v > 0xFFFF)
                    throw new InvalidDataException($"Data file '{name}': word value {v} out of 16-bit range.");
                f.SetWord(i / wpe, i % wpe, v);
            }
        }
    }

    private static void LoadPrograms(Project project, XElement programs)
    {
        project.Programs.Clear();   // drop the default LAD2 the constructor created
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var progEl in programs.Elements("Program"))
        {
            var name = progEl.Attribute("name")?.Value ?? throw new InvalidDataException("<Program> missing name attribute.");
            if (!seen.Add(name))
                throw new InvalidDataException($"Duplicate program name '{name}' in .olx file.");

            var prog = new LadderProgram
            {
                Name = name,
                Comment = progEl.Attribute("comment")?.Value ?? "",
                Title = progEl.Attribute("title")?.Value ?? "",
            };
            foreach (var rungEl in progEl.Element("Rungs")?.Elements("Rung") ?? Enumerable.Empty<XElement>())
            {
                var rung = new Rung(ReadAttrInt(rungEl, "number", name), rungEl.Attribute("comment")?.Value ?? "");
                foreach (var el in rungEl.Elements("E"))
                {
                    var roleAttr = el.Attribute("role")?.Value;
                    if (roleAttr is not null)
                    {
                        switch (roleAttr.ToUpperInvariant())
                        {
                            case "BST": rung.Elements.Add(RungElement.Bst()); break;
                            case "NXB": rung.Elements.Add(RungElement.Nxb()); break;
                            case "BND": rung.Elements.Add(RungElement.Bnd()); break;
                            default:
                                throw new InvalidDataException($"Program '{name}': unknown branch role '{roleAttr}'.");
                        }
                    }
                    else
                    {
                        var mnemonic = el.Attribute("mnemonic")?.Value
                            ?? throw new InvalidDataException($"Program '{name}': <E> with neither role nor mnemonic.");
                        var operands = new List<string>();
                        foreach (var op in el.Elements("Op")) operands.Add(op.Value);
                        // Catalog definitions first; imported OP_Nx placeholders (unrecognized
                        // RSS opcodes) are valid project members and are recreated verbatim;
                        // anything else is a corrupt or hand-edited file and is rejected.
                        var def = InstructionCatalog.Find(mnemonic)
                            ?? SyntheticInstructions.GetDef(mnemonic, operands.Count)
                            ?? throw new InvalidDataException($"Program '{name}': unknown instruction '{mnemonic}'.");
                        rung.Add(new Instruction(def, operands));
                    }
                }
                prog.Rungs.Add(rung);
            }
            project.Programs.Add(prog);
        }
        if (project.Programs.Count == 0)
            throw new InvalidDataException("Project contains no ladder programs.");
    }

    // ---- small helpers ----------------------------------------------------------------

    private static int ReadAttrInt(XElement el, string attr, string ctx)
    {
        var a = el.Attribute(attr);
        if (a is null || !int.TryParse(a.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            throw new InvalidDataException($"Missing or invalid '{attr}' attribute in <{el.Name}> ({ctx}).");
        return v;
    }

    private static bool TrySplitFileKey(string name, out string type, out int number)
    {
        type = ""; number = 0;
        if (string.IsNullOrEmpty(name)) return false;
        int cut = 0;
        while (cut < name.Length && !char.IsDigit(name[cut])) cut++;
        if (cut == 0 || cut > 2) return false;
        type = name.Substring(0, cut);
        if (cut == name.Length) { number = 0; return type is "I" or "O" or "S"; }
        if (!int.TryParse(name.Substring(cut), NumberStyles.None, CultureInfo.InvariantCulture, out number)) return false;
        return type is not ("I" or "O" or "S");   // numbered files must not be I/O/S
    }
}