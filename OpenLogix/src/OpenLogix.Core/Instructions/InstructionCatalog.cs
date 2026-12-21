using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenLogix.Core.Instructions;

/// <summary>
/// The MicroLogix instruction catalog, organized in the same groups the
/// RSLogix Micro instruction tree uses. Instructions marked Executable = false
/// are recognized and displayed but not executed by the v1 scan engine.
/// </summary>
public static class InstructionCatalog
{
    public static IReadOnlyList<InstructionDef> All { get; } = Build();

    private static Dictionary<string, InstructionDef> _byMnemonic = null!;

    static InstructionCatalog()
    {
        _byMnemonic = All.ToDictionary(d => d.Mnemonic, StringComparer.Ordinal);
    }

    public static InstructionDef? Find(string mnemonic) =>
        _byMnemonic.TryGetValue(mnemonic?.Trim().ToUpperInvariant() ?? "", out var d) ? d : null;

    public static bool IsExecutable(string mnemonic) => Find(mnemonic) is { Executable: true };

    public static IEnumerable<string> Categories => All.Select(d => d.Category).Distinct();

    public static IEnumerable<InstructionDef> ByCategory(string category) =>
        All.Where(d => d.Category == category).OrderBy(d => d.Mnemonic, StringComparer.Ordinal);

    private static InstructionDef D(string mnemonic, string name, string category, OperandKind[]? operands = null,
        bool executable = true, bool isContact = false, params OperandDef[] extra)
    {
        var defs = extra.Length > 0
            ? extra
            : (operands ?? Array.Empty<OperandKind>()).Select((k, i) => new OperandDef($"Operand{i + 1}", k)).ToArray();
        return new InstructionDef
        {
            Mnemonic = mnemonic,
            Name = name,
            Category = category,
            Operands = defs,
            Executable = executable,
            IsContact = isContact,
        };
    }

    private static List<InstructionDef> Build()
    {
        var list = new List<InstructionDef>();
        const string bit = "Bit (Relay) Instructions";
        const string logic = "Move and Logical Instructions";
        const string cmp = "Comparator Instructions";
        const string math = "Math Instructions";
        const string timers = "Timer Instructions";
        const string counters = "Counter Instructions";
        const string control = "Control Instructions";
        const string file = "Data Table (File) Instructions";
        const string seq = "Sequencer Instructions";
        const string ascii = "ASCII Instructions";
        const string advanced = "Advanced (not executed in v1)";

        // ---- Bit / relay ----------------------------------------------------------
        list.Add(D("XIC", "Examine If Closed", bit, new[] { OperandKind.BitAddress }, isContact: true));
        list.Add(D("XIO", "Examine If Open", bit, new[] { OperandKind.BitAddress }, isContact: true));
        list.Add(D("OTE", "Energize/De-energize Output", bit, new[] { OperandKind.BitAddress }));
        list.Add(D("OTL", "Latch Output", bit, new[] { OperandKind.BitAddress }));
        list.Add(D("OTU", "Unlatch Output", bit, new[] { OperandKind.BitAddress }));
        list.Add(D("OSR", "One Shot Rising (ML1200+ form; leave Output Bit blank for the ML1000 single-operand form)", bit,
            extra: new[]
            {
                new OperandDef("Storage Bit", OperandKind.BitAddress),
                new OperandDef("Output Bit (blank = ML1000 form)", OperandKind.BitAddress),
            }));
        list.Add(D("OSF", "One Shot Falling (storage bit + output bit)", bit, new[] { OperandKind.BitAddress },
            extra: new[]
            {
                new OperandDef("Storage Bit", OperandKind.BitAddress),
                new OperandDef("Output Bit", OperandKind.BitAddress),
            }));
        list.Add(D("ONS", "One Shot Rising (MicroLogix 1200/1400/1500)", bit, new[] { OperandKind.BitAddress }, isContact: true));

        // ---- Move and logical ------------------------------------------------------
        list.Add(D("MOV", "Move Data", logic, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("MVM", "Masked Move", logic,
            new[] { OperandKind.WordAddressOrConstant },
            extra: new[]
            {
                new OperandDef("Source", OperandKind.WordAddressOrConstant),
                new OperandDef("Mask", OperandKind.Mask),
                new OperandDef("Destination", OperandKind.WordAddress),
            }));
        list.Add(D("AND", "Bit-wise AND of two words", logic,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("OR", "Bit-wise OR of two words", logic,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("XOR", "Bit-wise XOR of two words", logic,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("NOT", "Bit-wise NOT of a word", logic,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));

        // ---- Comparators ------------------------------------------------------------
        list.Add(D("EQU", "Equal Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("NEQ", "Not Equal Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("LES", "Less Than Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("LEQ", "Less Than or Equal Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("GRT", "Greater Than Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("GEQ", "Greater Than or Equal Comparison", cmp, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant }));
        list.Add(D("MEQ", "Masked Comparison", cmp,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.Mask }));
        list.Add(D("LIM", "Limit Test", cmp,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant },
            extra: new[]
            {
                // Help p201003 parameter order: Test, Low Limit, High Limit (the .RSS
                // record order matches; the scanner reads this order).
                new OperandDef("Test Value", OperandKind.WordAddressOrConstant),
                new OperandDef("Low Limit", OperandKind.WordAddressOrConstant),
                new OperandDef("High Limit", OperandKind.WordAddressOrConstant),
            }));

        // ---- Math -------------------------------------------------------------------
        list.Add(D("ABS", "Absolute Value", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("ADD", "Add", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("SUB", "Subtract", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("MUL", "Multiply", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("DIV", "Divide", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        // DDV has two operands only (Help icon: Source, Dest) — the dividend is the
        // 32-bit math register S:13/S:14, written by a preceding MUL/DIV (p201042).
        list.Add(D("DDV", "Double divide (dividend = math register)", math,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("NEG", "Negate (two's complement)", math, new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));
        list.Add(D("CPT", "Compute (arithmetic expression)", math,
            new[] { OperandKind.WordAddress },
            extra: new[]
            {
                new OperandDef("Destination", OperandKind.WordAddress),
                new OperandDef("Expression", OperandKind.Text),
            }));
        list.Add(D("SCL", "Scale Data", math,
            extra: new[]
            {
                new OperandDef("Source", OperandKind.WordAddress),
                new OperandDef("Rate (x10000)", OperandKind.WordAddressOrConstant),
                new OperandDef("Offset", OperandKind.WordAddressOrConstant),
                new OperandDef("Destination", OperandKind.WordAddress),
            }));
        list.Add(D("SCP", "Scale with Parameters", math,
            extra: new[]
            {
                new OperandDef("Input", OperandKind.WordAddressOrConstant),
                new OperandDef("Input Min", OperandKind.WordAddressOrConstant),
                new OperandDef("Input Max", OperandKind.WordAddressOrConstant),
                new OperandDef("Scaled Min", OperandKind.WordAddressOrConstant),
                new OperandDef("Scaled Max", OperandKind.WordAddressOrConstant),
                new OperandDef("Destination", OperandKind.WordAddress),
            }));
        list.Add(D("SWP", "Swap Bytes", math, new[] { OperandKind.WordAddress }));
        list.Add(D("GCD", "Greatest Common Denominator", math,
            new[] { OperandKind.WordAddressOrConstant, OperandKind.WordAddressOrConstant, OperandKind.WordAddress }));

        // Trig / transcendental: recognized in v1 but not executed (operand scaling unverified).
        foreach (var (mn, nm) in new[]
                 {
                     ("COS", "Cosine"), ("SIN", "Sine"), ("TAN", "Tangent"),
                     ("ACS", "Arccosine"), ("ASN", "Arcsine"), ("ATN", "Arctangent"),
                     ("EXP", "Exponential"), ("LN", "Natural Logarithm"), ("LOG", "Common Logarithm"),
                     ("SQR", "Square Root"), ("XPY", "x to the power y"),
                     ("DEG", "Degrees (radians->degrees)"), ("RAD", "Radians (degrees->radians)"),
                 })
        {
            list.Add(new InstructionDef
            {
                Mnemonic = mn,
                Name = nm,
                Category = math,
                Operands = new[] { new OperandDef("Source", OperandKind.WordAddressOrConstant), new OperandDef("Destination", OperandKind.WordAddress) },
                Executable = false,
            });
        }

        // ---- Timers -----------------------------------------------------------------
        list.Add(D("TON", "Timer On Delay", timers,
            new[] { OperandKind.TimerElement, OperandKind.TimeBase },
            extra: new[]
            {
                new OperandDef("Timer", OperandKind.TimerElement),
                new OperandDef("Time Base", OperandKind.TimeBase),
                new OperandDef("Preset", OperandKind.Constant),
            }));
        list.Add(D("TOF", "Timer Off Delay", timers,
            extra: new[]
            {
                new OperandDef("Timer", OperandKind.TimerElement),
                new OperandDef("Time Base", OperandKind.TimeBase),
                new OperandDef("Preset", OperandKind.Constant),
            }));
        list.Add(D("RTO", "Retentive Timer On", timers,
            extra: new[]
            {
                new OperandDef("Timer", OperandKind.TimerElement),
                new OperandDef("Time Base", OperandKind.TimeBase),
                new OperandDef("Preset", OperandKind.Constant),
            }));
        list.Add(D("RES", "Reset (timer/counter/HSC)", timers, new[] { OperandKind.TimerElement }));

        // ---- Counters ----------------------------------------------------------------
        list.Add(D("CTU", "Count Up", counters,
            extra: new[]
            {
                new OperandDef("Counter", OperandKind.CounterElement),
                new OperandDef("Preset", OperandKind.Constant),
            }));
        list.Add(D("CTD", "Count Down", counters,
            extra: new[]
            {
                new OperandDef("Counter", OperandKind.CounterElement),
                new OperandDef("Preset", OperandKind.Constant),
            }));

        // ---- Control -------------------------------------------------------------------
        list.Add(D("JMP", "Jump to Label", control, new[] { OperandKind.LabelOrFileNumber }));
        list.Add(D("LBL", "Label", control, new[] { OperandKind.LabelOrFileNumber }));
        list.Add(D("MCR", "Master Control Reset", control, Array.Empty<OperandKind>()));
        list.Add(D("JSR", "Jump to Subroutine", control, new[] { OperandKind.LabelOrFileNumber }));
        list.Add(D("SBR", "Subroutine Start", control, new[] { OperandKind.LabelOrFileNumber }));
        list.Add(D("RET", "Return from Subroutine", control, Array.Empty<OperandKind>()));
        list.Add(D("SUS", "Suspend Scan", control, Array.Empty<OperandKind>()));
        list.Add(D("TND", "Disable Key Scan (Test End)", control, Array.Empty<OperandKind>()));
        list.Add(D("END", "End of Scan", control, Array.Empty<OperandKind>()));
        list.Add(D("REF", "Update I/O References", control, Array.Empty<OperandKind>()));
        // Interrupts & communication: recognized, not executed in v1.
        list.Add(D("INT", "Enable Interrupt", control, new[] { OperandKind.LabelOrFileNumber }, executable: false));
        list.Add(D("STS", "Set Interrupt Status", control, new[] { OperandKind.Text }, executable: false));
        list.Add(D("STD", "Disable Interrupts", control, Array.Empty<OperandKind>(), executable: false));
        list.Add(D("STE", "Enable Interrupts", control, Array.Empty<OperandKind>(), executable: false));
        list.Add(D("UID", "Disable Undefined Event", control, Array.Empty<OperandKind>(), executable: false));
        list.Add(D("UIE", "Enable Undefined Event", control, Array.Empty<OperandKind>(), executable: false));
        list.Add(D("UIF", "Undefined Event Fault", control, Array.Empty<OperandKind>(), executable: false));
        list.Add(D("SVC", "Service Communication", control, Array.Empty<OperandKind>(), executable: false));

        // ---- File instructions ------------------------------------------------------------
        var fileOps = new[] { OperandKind.FileAddress, OperandKind.FileAddress, OperandKind.Constant };
        list.Add(D("COP", "Copy Data File", file, fileOps,
            extra: new[]
            {
                new OperandDef("Source", OperandKind.FileAddress),
                new OperandDef("Destination", OperandKind.FileAddress),
                new OperandDef("Length", OperandKind.Constant),
            }));
        list.Add(D("CPW", "Copy Word", file,
            extra: new[]
            {
                new OperandDef("Source", OperandKind.FileAddress),
                new OperandDef("Destination", OperandKind.FileAddress),
                new OperandDef("Length", OperandKind.Constant),
            }));
        list.Add(D("FLL", "Fill Word", file,
            extra: new[]
            {
                new OperandDef("Source", OperandKind.WordAddressOrConstant),
                new OperandDef("Destination", OperandKind.FileAddress),
                new OperandDef("Length", OperandKind.Constant),
            }));
        list.Add(D("FBC", "File Bit Comparison (diagnostic)", file, executable: false));
        list.Add(D("DDT", "Diagnostic Detect", file, executable: false));
        list.Add(D("BSL", "Bit Shift Left", file, executable: false));
        list.Add(D("BSR", "Bit Shift Right", file, executable: false));
        list.Add(D("FFL", "First In First Out (Load)", file, executable: false));
        list.Add(D("FFU", "First In First Out (Unload)", file, executable: false));
        list.Add(D("LFL", "Last In First Out (Load)", file, executable: false));
        list.Add(D("LFU", "Last In First Out (Unload)", file, executable: false));
        list.Add(D("DCD", "Decoder", file, executable: false));
        list.Add(D("ENC", "Encoder", file, executable: false));

        // ---- Sequencers ------------------------------------------------------------------
        list.Add(D("SQO", "Sequencer Output", seq, executable: false));
        list.Add(D("SQC", "Sequencer Compare", seq, executable: false));
        list.Add(D("SQL", "Sequencer Load", seq, executable: false));

        // ---- ASCII -------------------------------------------------------------------------
        foreach (var mn in new[] { "ABL", "ACB", "ACI", "ACL", "ACN", "AEX", "AHL", "AIC", "ARD", "ARL", "ASC", "ASR", "AWA", "AWT" })
            list.Add(D(mn, $"ASCII {mn}", ascii, executable: false));

        // ---- PID / comm / HSC / PTO ---------------------------------------------------------
        list.Add(D("PID", "PID Loop", advanced, new[] { OperandKind.Text }, executable: false));
        list.Add(D("MSG", "Message", advanced, new[] { OperandKind.Text }, executable: false));
        list.Add(D("RCP", "Recipe (remote) — advanced", advanced, executable: false));
        foreach (var mn in new[] { "HSE", "HSD", "HSL", "RAC", "OTL (HSC)", "OTE (HSC)" })
            list.Add(D(mn, $"High Speed Counter: {mn}", advanced, executable: false));
        list.Add(D("PTO", "Pulse Train Output", advanced, executable: false));
        list.Add(D("PWM", "Pulse Width Modulation", advanced, executable: false));

        // Comparators act as series contacts in the rung.
        foreach (var d in list)
            if (d.Category == cmp) d.IsContact = true;

        return list;
    }
}