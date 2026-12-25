using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using OpenLogix.Core.Addressing;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;

namespace OpenLogix.Core.Execution;

public enum ScanState
{
    Stopped,
    Running,
    Suspended,
    Faulted,
}

/// <summary>
/// The MicroLogix scan engine. Executes the ladder programs of a <see cref="Project"/>
/// once per <see cref="ScanOnce"/> call, following MicroLogix semantics as documented in
/// the RSLogix Micro help: branch-stack rung evaluation, MCR zone control, JMP/LBL,
/// JSR/SBR/RET, real-time-based TON/TOF/RTO, edge-counted CTU/CTD, and one-shots.
/// </summary>
public sealed class Scanner
{
    private const int ScanGuardLimit = 100_000;   // max rung elements evaluated per scan
    private const int MaxSubroutineNesting = 8;   // MicroLogix nesting limit

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public Project Project { get; }
    public ScanState State { get; private set; } = ScanState.Stopped;
    public int ScanCount { get; private set; }
    public int LastScanTimeMs { get; private set; }
    public int FaultCode { get; private set; }
    public string? FaultMessage { get; private set; }
    public bool FirstPass { get; private set; }

    /// <summary>Non-fatal problems seen during the last scan (bad operands, unknown labels, ...).</summary>
    public List<string> ScanWarnings { get; } = new();

    /// <summary>One logic-trace entry: a rung's continuity result during one scan.</summary>
    public sealed record TraceEntry(int Scan, string Program, int Rung, bool True);

    private const int TraceLogCapacity = 20000;
    private readonly List<TraceEntry> _traceLog = new();

    /// <summary>When true, every evaluated rung is appended to <see cref="TraceLog"/> (RSLogix "Logic Trace").</summary>
    public bool TraceEnabled { get; set; }

    /// <summary>Recorded rung evaluations, oldest first, capped at <see cref="TraceLogCapacity"/>.</summary>
    public IReadOnlyList<TraceEntry> TraceLog => _traceLog;

    public void ClearTrace() => _traceLog.Clear();

    /// <summary>
    /// Continuity result per ladder element from the most recent scan, for online monitoring.
    /// Condition instructions record their evaluated result; outputs and other instructions
    /// record the series state passed into them. Cleared and refilled each <see cref="ScanOnce"/>.
    /// </summary>
    public IReadOnlyDictionary<RungElement, bool> ElementStates => _elementStates;
    private readonly Dictionary<RungElement, bool> _elementStates = new();

    /// <summary>True while the most recent scan left an enabled MCR zone in effect.</summary>
    public bool McrZoneEnabled => _mcrZoneEnabled;
    private bool _mcrZoneEnabled;      // enabled state of the most recently started MCR zone;
                                       // persists across scans (unlike _mcrZoneActive, which the
                                       // end-MCR resets) so the UI can show the zone's state.

    // Per-scan control-flow state
    private bool _mcrZoneActive;        // true while inside an ENABLED MCR zone
    private bool _mcrZoneDefined;       // true after a start-MCR until the end-MCR
    private bool _endScanReached;       // END or SUS executed
    private bool _returnFromSub;        // RET executed in the subroutine currently running
    private int _jsrDepth;
    private int _evalCount;
    private long _scanStartTicks;

    public Scanner(Project project)
    {
        Project = project ?? throw new ArgumentNullException(nameof(project));
    }

    // ---- Operator control ---------------------------------------------------------

    public void StartScan()
    {
        State = ScanState.Running;
        FaultCode = 0;
        FaultMessage = null;
        FirstPass = ScanCount == 0;
    }

    public void Stop() => State = ScanState.Stopped;

    public void Resume()
    {
        if (State == ScanState.Suspended) State = ScanState.Running;
    }

    public void ResetFault()
    {
        if (State == ScanState.Faulted)
        {
            State = ScanState.Running;
            FaultCode = 0;
            FaultMessage = null;
        }
    }

    private void Fault(int code, string message)
    {
        if (State == ScanState.Faulted) return;
        State = ScanState.Faulted;
        FaultCode = code;
        FaultMessage = message;
    }

    /// <summary>
    /// Execute one complete program scan. No-op unless State == Running.
    /// </summary>
    public void ScanOnce()
    {
        if (State != ScanState.Running) return;

        ScanWarnings.Clear();
        _elementStates.Clear();
        _mcrZoneActive = false;
        _mcrZoneDefined = false;
        _endScanReached = false;
        _returnFromSub = false;
        _jsrDepth = 0;
        _evalCount = 0;
        _scanStartTicks = _clock.ElapsedTicks;

        FirstPass = ScanCount == 0;
        TrySetFirstPassBit(FirstPass);

        ExecuteProgram(Project.MainProgram, isSubroutine: false);

        if (FirstPass) TrySetFirstPassBit(false);

        LastScanTimeMs = (int)((_clock.ElapsedTicks - _scanStartTicks) * 1000.0 / Stopwatch.Frequency);
        ScanCount++;
        FirstPass = false;
    }

    private void TrySetFirstPassBit(bool value)
    {
        try
        {
            var s = Project.Data.GetFile("S");
            if (s.ElementCount > 1) s.SetBit(1, 15, value);   // S:1/15 First Pass
        }
        catch { /* status file optional */ }
    }

    // ---- Math status semantics (Help p201038–p201042) ----------------------------------
    // S:0/1   overflow bit — set when a math result leaves signed 16-bit range.
    // S:2/14  math overflow selection bit — when set, overflow keeps the unsigned,
    //         truncated low 16 bits in the destination instead of clamping to 32767.
    // S:13/S:14  math register — 32-bit scratch: MUL stores the full product; DIV stores
    //         the unrounded quotient (S:13) and remainder (S:14); DDV reads its dividend
    //         from S:13/S:14 and writes the new quotient/remainder back there.
    // Not modeled (documented but out of scope): the S:5/0 trap bit + major error 0020 on
    // ADD/SUB overflow, and the ADD/SUB destination value on overflow (wrap is kept).
    private void SetOverflowBit()
    {
        try { Project.Data.GetFile("S").SetBit(0, 1, true); } catch { /* status file optional */ }
    }

    private bool MathOverflowLsbMode()
    {
        try { return (Project.Data.GetFile("S").GetWord(2) & (1 << 14)) != 0; } catch { return false; }
    }

    private void SetMathRegister(int high, int low)
    {
        try
        {
            var s = Project.Data.GetFile("S");
            s.SetWord(13, 0, (int)((uint)high & 0xFFFF));
            s.SetWord(14, 0, (int)((uint)low & 0xFFFF));
        }
        catch { /* status file optional */ }
    }

    private (int High, int Low) GetMathRegister()
    {
        try { var s = Project.Data.GetFile("S"); return (s.GetWord(13), s.GetWord(14)); }
        catch { return (0, 0); }
    }

    /// <summary>Destination value for a 32-bit math result, per Help: clamp to 32767 and
    /// set S:0/1 on positive overflow (or keep the low 16 bits when S:2/14 is set);
    /// negative overflow is undocumented — wrap.</summary>
    private int MathDest(long result)
    {
        if (result > 32767)
        {
            SetOverflowBit();
            return MathOverflowLsbMode() ? (int)((uint)result & 0xFFFF) : 32767;
        }
        if (result < -32768) return Wrap((int)result);
        return (int)result;
    }

    /// <summary>Rounded quotient for DIV/DDV. Help p201041: "if the remainder is 0.5 or
    /// greater, the destination is rounded up"; negative-remainder behavior is not
    /// documented — half-away-from-zero chosen.</summary>
    private static int RoundedQuotient(long dividend, long divisor) =>
        (int)Math.Round((double)dividend / divisor, MidpointRounding.AwayFromZero);

    // ---- Program / rung execution ---------------------------------------------------

    private void ExecuteProgram(LadderProgram program, bool isSubroutine)
    {
        // Resolve JMP labels for this program pass (labels are per-program).
        var labels = new Dictionary<int, int>();
        for (int k = 0; k < program.Rungs.Count; k++)
        {
            foreach (var el in program.Rungs[k].Elements)
            {
                if (el.Instruction is { Def.Mnemonic: "LBL" })
                {
                    if (int.TryParse(el.Instruction.Operand(0), out var lbl) && !labels.ContainsKey(lbl))
                        labels[lbl] = k;
                }
            }
        }

        int jumpTarget = -1;
        int i = 0;

        // The jump redirect is checked at the top of every pass rather than relying on a
        // for-loop increment: a JMP issued while evaluating the *last* rung would otherwise
        // be dropped, because the loop condition exits before the pending jump is honored.
        while (true)
        {
            if (_endScanReached || _returnFromSub) break;

            if (jumpTarget >= 0)
            {
                i = jumpTarget;
                jumpTarget = -1;
            }

            if (i >= program.Rungs.Count) break;   // fell off the end of the program

            var rung = program.Rungs[i];
            rung.RungTrue = EvaluateRung(rung, labels, ref jumpTarget);

            if (TraceEnabled)
            {
                _traceLog.Add(new TraceEntry(ScanCount, program.Name, rung.Number, rung.RungTrue));
                if (_traceLog.Count >= TraceLogCapacity)
                    _traceLog.RemoveRange(0, TraceLogCapacity / 2);   // amortised trim, oldest half
            }

            if (State == ScanState.Faulted) return;

            i++;
        }
    }

    /// <summary>
    /// Evaluate one rung with the classic SLC branch-stack algorithm and return its
    /// final continuity state. Control instructions act on program flow through the
    /// scanner's fields and the <paramref name="jumpTarget"/> ref parameter.
    /// </summary>
    private bool EvaluateRung(Rung rung, Dictionary<int, int> labels, ref int jumpTarget)
    {
        bool state = true;
        var stack = new List<bool>();
        bool branchOr = false;

        foreach (var el in rung.Elements)
        {
            if (++_evalCount > ScanGuardLimit)
            {
                Fault(0005, "Scan guard exceeded — possible infinite loop (JMP/label). Scan aborted.");
                return false;
            }

            switch (el.Role)
            {
                case ElementRole.BranchStart:
                    stack.Add(state);
                    state = true;
                    branchOr = false;
                    continue;

                case ElementRole.NextBranch:
                    branchOr |= state;
                    state = true;
                    continue;

                case ElementRole.BranchEnd:
                    branchOr |= state;
                    state = stack.Count > 0 ? stack[^1] && branchOr : branchOr;
                    if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                    branchOr = false;
                    continue;
            }

            var inst = el.Instruction;
            if (inst is null) continue;

            // --- Control instructions (act on program flow) ---
            switch (inst.Def.Mnemonic)
            {
                case "LBL":
                    continue;                                  // always true, no effect on continuity

                case "JMP":
                    if (state && int.TryParse(inst.Operand(0), out var lblNum))
                    {
                        if (labels.TryGetValue(lblNum, out var target)) jumpTarget = target;
                        else ScanWarnings.Add($"Rung {rung.Number}: JMP to undefined label {lblNum} ignored.");
                    }
                    continue;

                case "JSR":
                    if (state) CallSubroutine(inst);
                    continue;

                case "RET":
                    _returnFromSub = true;
                    continue;

                case "END":
                    _endScanReached = true;
                    continue;

                case "SUS":
                    State = ScanState.Suspended;
                    _endScanReached = true;
                    continue;

                case "MCR":
                    HandleMcr(state);
                    continue;

                case "TND":
                case "REF":
                    continue;                                  // no-ops in the simulator
            }

            // --- Contact-style instructions (modify continuity) ---
            if (IsConditionInstruction(inst))
            {
                // One-shots must be evaluated every scan — even when the series is already
                // false — so their edge memory can reset on a falling rung condition.
                // All other conditions short-circuit as usual.
                bool cond = (inst.Def.Mnemonic is "ONS" or "OSR")
                    ? OneShotRisingContact(inst, state)
                    : state && EvaluateCondition(inst, state);
                state = cond;
                _elementStates[el] = cond;
                continue;
            }

            // --- Output instructions (executed every element visit; they inspect the
            //     current series state and decide whether to act) ---
            _elementStates[el] = state;
            ExecuteOutputInstruction(inst, state);
        }

        return state;
    }

    private static bool IsConditionInstruction(Instruction inst) => inst.Def.Mnemonic switch
    {
        "XIC" or "XIO" => true,
        "EQU" or "NEQ" or "LES" or "LEQ" or "GRT" or "GEQ" or "MEQ" or "LIM" => true,
        "ONS" => true,
        "OSR" => IsOneShotContactForm(inst),
        _ => false,
    };

    /// <summary>OSR acts as a contact only in the ML1000 single-operand form
    /// (second operand missing or blank).</summary>
    private static bool IsOneShotContactForm(Instruction inst) =>
        inst.Operands.Count < 2 || string.IsNullOrWhiteSpace(inst.Operand(1));

    private void CallSubroutine(Instruction jsr)
    {
        var numStr = jsr.Operand(0);
        if (!int.TryParse(numStr, out int fileNum))
        {
            ScanWarnings.Add($"JSR: bad subroutine number '{numStr}'.");
            return;
        }

        if (_jsrDepth >= MaxSubroutineNesting)
        {
            Fault(0009, $"Subroutine nesting limit ({MaxSubroutineNesting}) exceeded.");
            return;
        }

        // Subroutine files follow the MicroLogix SBR<n> naming convention.
        var sub = Project.FindProgram($"SBR{fileNum}") ?? Project.FindProgram($"LAD{fileNum}");
        if (sub is null)
        {
            ScanWarnings.Add($"JSR: subroutine file {fileNum} not found — call skipped.");
            return;
        }

        _jsrDepth++;
        _returnFromSub = false;
        ExecuteProgram(sub, isSubroutine: true);
        _returnFromSub = false;   // subroutine finished — the calling rung continues
        _jsrDepth--;
    }

    private void HandleMcr(bool rungState)
    {
        if (!_mcrZoneDefined)
        {
            // Start MCR: its rung condition enables or disables the zone.
            _mcrZoneDefined = true;
            _mcrZoneActive = rungState;
            _mcrZoneEnabled = rungState;
        }
        else
        {
            // End MCR: terminate the zone (its rung must contain only this instruction).
            _mcrZoneDefined = false;
            _mcrZoneActive = false;
        }
    }

    // ---- Condition (contact) evaluation ----------------------------------------------

    private bool EvaluateCondition(Instruction inst, bool seriesState)
    {
        switch (inst.Def.Mnemonic)
        {
            case "XIC":
                return ReadBitOperand(inst, 0);

            case "XIO":
                return !ReadBitOperand(inst, 0);

            case "ONS":
            case "OSR":
                return OneShotRisingContact(inst, seriesState);

            case "EQU": return ResolveWord(inst, 0) == ResolveWord(inst, 1);
            case "NEQ": return ResolveWord(inst, 0) != ResolveWord(inst, 1);
            case "LES": return ResolveWord(inst, 0) < ResolveWord(inst, 1);
            case "LEQ": return ResolveWord(inst, 0) <= ResolveWord(inst, 1);
            case "GRT": return ResolveWord(inst, 0) > ResolveWord(inst, 1);
            case "GEQ": return ResolveWord(inst, 0) >= ResolveWord(inst, 1);
            case "MEQ":
                return ((ResolveWord(inst, 0) ^ ResolveWord(inst, 1)) & ResolveMask(inst, 2)) == 0;
            case "LIM":
                // Help p201003 documents the parameter order (Test, Low Limit, High
                // Limit), and .RSS records store operands in Help order (verified for
                // MOV and for LIM records like LIM(17, N241:0, N241:5) where the test
                // operand is the constant).
                int test = ResolveWord(inst, 0), lo = ResolveWord(inst, 1), hi = ResolveWord(inst, 2);
                return test >= lo && test <= hi;

            default:
                ScanWarnings.Add($"{inst.Def.Mnemonic}: unexpected condition operand.");
                return false;
        }
    }

    private bool ReadBitOperand(Instruction inst, int idx)
    {
        var raw = inst.Operand(idx);
        if (!Address.TryParse(raw, out var addr))
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: invalid bit address '{raw}'.");
            return false;
        }
        try { return Project.Data.GetBit(addr); }
        catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); return false; }
    }

    /// <summary>
    /// ONS / ML1000 OSR (contact form): the series goes true for exactly one scan on a
    /// false-to-true transition of the rung condition. The operand bit is the edge memory.
    /// </summary>
    private bool OneShotRisingContact(Instruction inst, bool seriesState)
    {
        var raw = inst.Operand(0);
        if (!Address.TryParse(raw, out var addr))
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: invalid storage bit '{raw}'.");
            return false;
        }

        try
        {
            bool prev = Project.Data.GetBit(addr);
            if (seriesState)
            {
                if (!prev)
                {
                    Project.Data.SetBit(addr, true);
                    return true;                    // pulse: this scan only
                }
                return false;                       // still true — no pulse
            }
            Project.Data.SetBit(addr, false);       // rung false — reset edge memory
            return false;
        }
        catch (Exception ex)
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}");
            return false;
        }
    }

    // ---- Output instruction execution --------------------------------------------------

    private void ExecuteOutputInstruction(Instruction inst, bool rungTrue)
    {
        // Inside a disabled MCR zone: OTEs are forced off, TON/RTO/CTU/CTD freeze.
        // TOF keeps timing, and retentive/other instructions execute normally
        // (per the MCR help: "all non-retentive outputs in the controlled zone are disabled").
        bool mcrBlocks = _mcrZoneDefined && !_mcrZoneActive;

        switch (inst.Def.Mnemonic)
        {
            // ----- One-shot output forms (always evaluated; edge-driven) -----
            case "OSR":
                OneShotRisingOutput(inst, rungTrue);
                return;
            case "OSF":
                OneShotFalling(inst, rungTrue);
                return;

            // ----- Coils -----
            case "OTE":
                // The output bit follows the rung state every scan; forced off in a disabled zone.
                WriteBitOperand(inst, 0, rungTrue && !mcrBlocks);
                return;
            case "OTL":
                // Latched outputs are retentive — unaffected by MCR.
                if (!rungTrue) return;
                WriteBitOperand(inst, 0, true);
                return;
            case "OTU":
                if (!rungTrue) return;
                WriteBitOperand(inst, 0, false);
                return;

            // ----- Timers -----
            case "TON": case "TOF": case "RTO":
                if (mcrBlocks && inst.Def.Mnemonic != "TOF") return;   // TOF times inside inactive MCR zones
                ExecuteTimer(inst, rungTrue);
                return;
            case "RES":
                if (!rungTrue) return;
                ExecuteReset(inst);
                return;

            // ----- Counters -----
            case "CTU": case "CTD":
                if (mcrBlocks) return;
                ExecuteCounter(inst, rungTrue);
                return;

            // ----- Math / move -----
            case "MOV": case "MVM": case "AND": case "OR": case "XOR": case "NOT":
            case "ADD": case "SUB": case "MUL": case "DIV": case "DDV": case "ABS": case "NEG":
            case "SWP": case "GCD": case "CPT": case "SCL": case "SCP":
                if (!rungTrue) return;
                ExecuteMath(inst);
                return;

            // ----- File instructions -----
            case "COP": case "CPW": case "FLL":
                if (!rungTrue) return;
                ExecuteFileInstruction(inst);
                return;

            default:
                if (!inst.Def.Executable) return;    // recognized, not executed in v1 — silent skip
                ScanWarnings.Add($"Instruction {inst.Def.Mnemonic}: not implemented in scan engine.");
                return;
        }
    }

    private void WriteBitOperand(Instruction inst, int idx, bool value)
    {
        var raw = inst.Operand(idx);
        if (!Address.TryParse(raw, out var addr))
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: invalid address '{raw}'.");
            return;
        }
        try
        {
            if (addr.IsQualBit) throw new InvalidOperationException("Cannot write through a qualified bit.");
            if (addr.IsBit) Project.Data.SetBit(addr, value);
            else Project.Data.SetWord(addr, value ? 1 : 0);   // whole-word coil
        }
        catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); }
    }

    // ---- One-shot output forms ---------------------------------------------------------

    /// <summary>
    /// OSR (ML1200+ form, operands [storage bit, output bit]):
    /// false-to-true transition sets both bits; while the rung stays true the output is
    /// reset and the storage stays set; when the rung goes false both reset.
    /// </summary>
    private void OneShotRisingOutput(Instruction inst, bool rungTrue)
    {
        if (!TryGetBitPair(inst, out var storage, out var output)) return;
        try
        {
            if (rungTrue)
            {
                bool wasSet = Project.Data.GetBit(storage);
                Project.Data.SetBit(storage, true);
                Project.Data.SetBit(output, !wasSet);   // pulse on transition, held off while staying true
            }
            else
            {
                Project.Data.SetBit(storage, false);
                Project.Data.SetBit(output, false);
            }
        }
        catch (Exception ex) { ScanWarnings.Add($"OSR: {ex.Message}"); }
    }

    /// <summary>
    /// OSF (operands [storage bit, output bit]): the output bit is set for one scan on a
    /// true-to-false transition of the rung condition.
    /// </summary>
    private void OneShotFalling(Instruction inst, bool rungTrue)
    {
        if (!TryGetBitPair(inst, out var storage, out var output)) return;
        try
        {
            bool prev = Project.Data.GetBit(storage);
            if (rungTrue)
            {
                Project.Data.SetBit(storage, true);
                Project.Data.SetBit(output, false);
            }
            else if (prev)
            {
                Project.Data.SetBit(storage, false);
                Project.Data.SetBit(output, true);     // one-scan pulse
            }
            else
            {
                Project.Data.SetBit(output, false);
            }
        }
        catch (Exception ex) { ScanWarnings.Add($"OSF: {ex.Message}"); }
    }

    private bool TryGetBitPair(Instruction inst, out Address storage, out Address output)
    {
        storage = default;
        output = default;
        if (Address.TryParse(inst.Operand(0), out storage) && Address.TryParse(inst.Operand(1), out output)
            && storage.IsBit && output.IsBit)
            return true;

        ScanWarnings.Add($"{inst.Def.Mnemonic}: storage and output operands must both be valid bit addresses " +
                         $"(got '{inst.Operand(0)}', '{inst.Operand(1)}').");
        return false;
    }

    // ---- Timers ---------------------------------------------------------------------------

    /// <summary>
    /// Returns milliseconds elapsed since this instruction's previous evaluation, and
    /// refreshes the timestamp. If the rung was skipped for one or more whole scans
    /// (JMP/JSR/END jumped over it), the skipped interval is DISCARDED — the help states
    /// timers skipped by JMP/LBL/JSR/SBR do not adjust their accumulated value.
    /// </summary>
    private long ElapsedMsSince(Instruction inst, string ticksKey, string scanKey)
    {
        long now = _clock.ElapsedTicks;
        int scanId = ScanCount;

        int lastScan = inst.Scratch.TryGetValue(scanKey, out var sv) && sv is int li ? li : -1;
        inst.Scratch[scanKey] = scanId;

        bool haveTicks = false;
        long lastTicks = 0;
        if (inst.Scratch.TryGetValue(ticksKey, out var tv) && tv is long t)
        {
            haveTicks = true;
            lastTicks = t;
        }
        inst.Scratch[ticksKey] = now;

        if (!haveTicks) return 0;                                  // first evaluation
        if (lastScan >= 0 && scanId - lastScan > 1) return 0;      // rung was skipped — discard gap

        return (now - lastTicks) * 1000 / Stopwatch.Frequency;
    }

    private void ExecuteTimer(Instruction inst, bool rungTrue)
    {
        var raw = inst.Operand(0);
        if (!Address.TryParse(raw, out var addr) || addr.FileType != "T" || addr.IsQualBit || addr.IsBit || addr.IsWordQual)
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: '{raw}' is not a timer element address (e.g. T4:0).");
            return;
        }

        DataFile tfile;
        try { tfile = Project.Data.GetFile($"T{addr.FileNumber}"); }
        catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); return; }

        int elem = addr.Element;
        if ((uint)elem >= (uint)tfile.ElementCount)
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: timer element {addr} out of range.");
            return;
        }

        // Time base is entered in seconds (.01 or 1); default .01 s.
        double timeBaseMs = 10.0;
        var tbRaw = inst.Operand(1);
        if (!string.IsNullOrWhiteSpace(tbRaw) &&
            double.TryParse(tbRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var tb) && tb > 0)
            timeBaseMs = tb * 1000.0;

        int preset = ResolveIntOperand(inst, 2);
        int accum = tfile.TimerAccum(elem);   // unsigned 16-bit word

        if (preset < 0)
        {
            // A negative preset raises a documented timer error; in the simulator this is
            // reported as a warning and the value is clamped (no scan halt).
            ScanWarnings.Add($"{inst.Def.Mnemonic} {addr}: negative preset clamped to 0.");
            preset = 0;
        }

        long elapsedMs = ElapsedMsSince(inst, "__lastTicks", "__lastScan");
        int inc = (int)(elapsedMs / timeBaseMs);

        switch (inst.Def.Mnemonic)
        {
            case "TON":
                if (rungTrue)
                {
                    accum += inc;
                    if (accum > preset) accum = preset;             // clamps at the preset
                    tfile.SetTimerAccum(elem, accum);
                    tfile.SetWord(elem, 0,
                        (1 << 15) |                                   // EN
                        (accum < preset ? 1 << 14 : 0) |              // TT
                        (accum >= preset ? 1 << 13 : 0));             // DN
                }
                else
                {
                    // Rung false: ACC and all status bits reset.
                    tfile.SetTimerAccum(elem, 0);
                    tfile.SetWord(elem, 0, 0);
                }
                break;

            case "RTO":
                if (rungTrue)
                {
                    accum += inc;                                    // retentive: never clamped, never reset
                    tfile.SetTimerAccum(elem, accum);
                    int bits = 1 << 15;                              // EN
                    if (accum < preset) bits |= 1 << 14;             // TT
                    if (accum >= preset) bits |= 1 << 13;            // DN
                    tfile.SetWord(elem, 0, bits);
                }
                else
                {
                    // Rung false: ACC and DN retained; EN and TT clear.
                    int w = tfile.GetWord(elem, 0);
                    w &= ~((1 << 15) | (1 << 14));
                    tfile.SetWord(elem, 0, w);
                }
                break;

            case "TOF":
                // Per the help: EN = rung true; TT = rung false while ACC < PRE;
                // DN = rung true, or rung false while ACC < PRE (cleared only when
                // the rung is false and the timer has completed). ACC resets on rung true.
                if (rungTrue)
                {
                    tfile.SetTimerAccum(elem, 0);
                    tfile.SetWord(elem, 0, (1 << 15) | (1 << 13));   // EN + DN
                }
                else
                {
                    accum += inc;
                    if (accum > preset) accum = preset;
                    tfile.SetTimerAccum(elem, accum);
                    int bits = 0;
                    if (accum < preset) bits |= 1 << 14;             // TT (still timing)
                    else bits |= 0;                                  // completed: DN cleared
                    tfile.SetWord(elem, 0, bits);
                }
                break;
        }
    }

    /// <summary>RES: clears the control/status word and the accumulated value.
    /// The preset word is retained (per the timer/counter overview help).</summary>
    private void ExecuteReset(Instruction inst)
    {
        var raw = inst.Operand(0);
        if (!Address.TryParse(raw, out var addr))
        {
            ScanWarnings.Add($"RES: invalid address '{raw}'.");
            return;
        }
        if ((addr.FileType != "T" && addr.FileType != "C") || addr.IsBit || addr.IsQualBit || addr.IsWordQual)
        {
            ScanWarnings.Add($"RES: '{raw}' is not a timer or counter element address.");
            return;
        }

        try
        {
            var file = Project.Data.GetFile($"{addr.FileType}{addr.FileNumber}");
            if ((uint)addr.Element >= (uint)file.ElementCount)
            {
                ScanWarnings.Add($"RES: element {addr} out of range.");
                return;
            }
            file.SetWord(addr.Element, 0, 0);   // control/status word
            file.SetWord(addr.Element, 2, 0);   // accumulated value (preset at offset 1 retained)
        }
        catch (Exception ex) { ScanWarnings.Add($"RES: {ex.Message}"); }
    }

    // ---- Counters ----------------------------------------------------------------------------

    /// <summary>
    /// CTU/CTD. Per the MicroLogix help, BOTH counters count on false-to-true
    /// (rising) transitions of the rung condition; counts are retained while the rung
    /// is false. CTU: DN at ACC >= PRE, OV on overflow. CTD: DN at ACC <= PRE,
    /// UN on underflow (ACC &lt; 0). The CU/CD enable bits are always set in run mode.
    /// </summary>
    private void ExecuteCounter(Instruction inst, bool rungTrue)
    {
        var raw = inst.Operand(0);
        if (!Address.TryParse(raw, out var addr) || addr.FileType != "C" || addr.IsQualBit || addr.IsBit || addr.IsWordQual)
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: '{raw}' is not a counter element address (e.g. C5:0).");
            return;
        }

        DataFile cfile;
        try { cfile = Project.Data.GetFile($"C{addr.FileNumber}"); }
        catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); return; }

        int elem = addr.Element;
        if ((uint)elem >= (uint)cfile.ElementCount)
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: counter element {addr} out of range.");
            return;
        }

        bool prev = inst.Scratch.TryGetValue("__prev", out var pv) && pv is bool b && b;
        int accum = cfile.CounterAccum(elem);
        int preset = ResolveIntOperand(inst, 1);

        if (rungTrue && !prev)                    // false-to-true transition
        {
            if (inst.Def.Mnemonic == "CTU")
            {
                if (accum < 32767) accum++;       // saturate at the 16-bit maximum
            }
            else
            {
                accum--;                          // may go negative (underflow)
            }
        }
        inst.Scratch["__prev"] = rungTrue;
        cfile.SetCounterAccum(elem, accum);

        int status = 0;
        if (inst.Def.Mnemonic == "CTU")
        {
            status |= 1 << 15;                                  // CU enable
            if (accum >= preset) status |= 1 << 13;             // DN
            if (accum > 9999) status |= 1 << 12;                // OV (count-up overflow)
        }
        else
        {
            status |= 1 << 14;                                  // CD enable
            if (accum <= preset) status |= 1 << 13;             // DN at the preset point
            if (accum < 0) status |= 1 << 11;                   // UN (count-down underflow)
        }
        cfile.SetWord(elem, 0, status);
    }

    // ---- Math / move --------------------------------------------------------------------------

    private void ExecuteMath(Instruction inst)
    {
        var data = Project.Data;
        switch (inst.Def.Mnemonic)
        {
            case "MOV":
                WriteWordOperand(inst, 1, ResolveWord(inst, 0));
                return;

            case "MVM":
            {
                int src = ResolveWord(inst, 0), mask = ResolveMask(inst, 1);
                Address dst = ResolveWordAddressOnly(inst, 2);
                try { data.SetWord(dst, (src & mask) | (data.GetWord(dst) & ~mask)); }
                catch (Exception ex) { ScanWarnings.Add($"MVM: {ex.Message}"); }
                return;
            }

            case "AND": WriteWordOperand(inst, 2, ResolveWord(inst, 0) & ResolveWord(inst, 1)); return;
            case "OR":  WriteWordOperand(inst, 2, ResolveWord(inst, 0) | ResolveWord(inst, 1)); return;
            case "XOR": WriteWordOperand(inst, 2, ResolveWord(inst, 0) ^ ResolveWord(inst, 1)); return;
            case "NOT": WriteWordOperand(inst, 1, ~ResolveWord(inst, 0)); return;

            case "ADD":
            {
                long sum = (long)ResolveWord(inst, 0) + ResolveWord(inst, 1);
                if (sum > 32767 || sum < -32768) SetOverflowBit();   // S:5/0 trap + major 0020 not modeled
                WriteWordOperand(inst, 2, Wrap((int)sum));
                return;
            }
            case "SUB":
            {
                long diff = (long)ResolveWord(inst, 0) - ResolveWord(inst, 1);
                if (diff > 32767 || diff < -32768) SetOverflowBit();
                WriteWordOperand(inst, 2, Wrap((int)diff));
                return;
            }
            case "MUL":
            {
                long mulProduct = (long)ResolveWord(inst, 0) * ResolveWord(inst, 1);
                SetMathRegister((int)((uint)(mulProduct & 0xFFFFFFFFL) >> 16), (int)((uint)mulProduct & 0xFFFF));
                WriteWordOperand(inst, 2, MathDest(mulProduct));
                return;
            }
            case "DIV":
            {
                int d2 = ResolveWord(inst, 1);
                if (d2 == 0) { Fault(0006, $"{inst.Def.Mnemonic}: division by zero."); return; }
                int a = ResolveWord(inst, 0);
                int q = a / d2, r = a - q * d2;
                SetMathRegister(q, r);   // unrounded quotient + remainder (p201041)
                WriteWordOperand(inst, 2, MathDest(RoundedQuotient(a, d2)));
                return;
            }
            case "DDV":
            {
                // Two operands (Help icon: Source, Dest). The dividend is the 32-bit
                // math register S:13/S:14, not an operand (p201042).
                int dv = ResolveWord(inst, 0);
                if (dv == 0) { Fault(0006, $"{inst.Def.Mnemonic}: division by zero."); return; }
                var (mh, ml) = GetMathRegister();
                int dividend = unchecked((int)(((uint)mh << 16) | ((uint)ml & 0xFFFF)));
                int q = dividend / dv, r = dividend - q * dv;
                SetMathRegister(q, r);
                WriteWordOperand(inst, 1, MathDest(RoundedQuotient(dividend, dv)));
                return;
            }
            case "ABS":
            {
                int av = ResolveWord(inst, 0);
                WriteWordOperand(inst, 1, av == -32768 ? 32767 : Wrap(Math.Abs(av)));
                return;
            }
            case "NEG": WriteWordOperand(inst, 1, Wrap(-ResolveWord(inst, 0))); return;

            case "SWP":
            {
                Address sw = ResolveWordAddressOnly(inst, 0);
                try
                {
                    int v = data.GetWord(sw);
                    data.SetWord(sw, ((v & 0xFF) << 8) | ((v >> 8) & 0xFF));
                }
                catch (Exception ex) { ScanWarnings.Add($"SWP: {ex.Message}"); }
                return;
            }

            case "GCD":
                WriteWordOperand(inst, 2, Wrap(Gcd(ResolveWord(inst, 0), ResolveWord(inst, 1))));
                return;

            case "CPT":
                ExecuteCpt(inst);
                return;

            case "SCL":
                // Scaled = (Source × Rate) / 10000 + Offset; out-of-range results clamp to ±32767.
                int sSrc = ResolveWord(inst, 0);
                int sRate = ResolveWord(inst, 1);
                int sOff = ResolveWord(inst, 2);
                long product = ((long)sSrc * sRate) / 10000;
                long sclResult = product + sOff;
                sclResult = Math.Clamp(sclResult, -32768, 32767);
                WriteWordOperand(inst, 3, (int)sclResult);
                return;

            case "SCP":
            {
                double inVal = ResolveWord(inst, 0);
                double inMin = ResolveWord(inst, 1), inMax = ResolveWord(inst, 2);
                double outMin = ResolveWord(inst, 3), outMax = ResolveWord(inst, 4);
                double span = inMax - inMin;
                double result = span == 0 ? outMin : (inVal - inMin) * (outMax - outMin) / span + outMin;
                result = Math.Clamp(result, -32768, 32767);
                WriteWordOperand(inst, 5, (int)Math.Round(result, MidpointRounding.AwayFromZero));
                return;
            }
        }
    }

    private static int Gcd(int a, int b)
    {
        a = Math.Abs(a); b = Math.Abs(b);
        while (b != 0) { (a, b) = (b, a % b); }
        return a;
    }

    private static int Wrap(int v) => (short)v;

    private void ExecuteCpt(Instruction inst)
    {
        var expr = inst.Operand(1);
        try
        {
            var parser = new ExpressionParser(expr, ResolveToken);
            WriteWordOperand(inst, 0, parser.Evaluate());
        }
        catch (Exception ex)
        {
            ScanWarnings.Add($"CPT: {ex.Message}");
        }
    }

    private int ResolveToken(string token)
    {
        if (Address.TryParse(token, out var addr))
        {
            try { return unchecked((short)Project.Data.GetWord(addr)); }
            catch (Exception ex) { throw new FormatException($"{token}: {ex.Message}"); }
        }
        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c)) return c;
        throw new FormatException($"'{token}' is not a valid address or constant");
    }

    // ---- File instructions --------------------------------------------------------------------

    private void ExecuteFileInstruction(Instruction inst)
    {
        switch (inst.Def.Mnemonic)
        {
            case "COP":
            case "CPW":
                if (!TryParseFileRef(inst.Operand(0), out var srcFile, out var srcElem) ||
                    !TryParseFileRef(inst.Operand(1), out var dstFile, out var dstElem)) return;
                int len = ResolveIntOperand(inst, 2);
                try
                {
                    var src = Project.Data.GetFile(srcFile);
                    var dst = Project.Data.GetFile(dstFile);
                    for (int i = 0; i < len; i++)
                        dst.SetWord(dstElem + i, 0, src.GetWord(srcElem + i));
                }
                catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); }
                return;

            case "FLL":
                if (!TryParseFileRef(inst.Operand(1), out var fDst, out var fElem)) return;
                int fillVal = ResolveWord(inst, 0);
                int fLen = ResolveIntOperand(inst, 2);
                try
                {
                    var f = Project.Data.GetFile(fDst);
                    for (int i = 0; i < fLen; i++) f.SetWord(fElem + i, 0, fillVal);
                }
                catch (Exception ex) { ScanWarnings.Add($"FLL: {ex.Message}"); }
                return;
        }
    }

    private bool TryParseFileRef(string raw, out string fileName, out int element)
    {
        fileName = ""; element = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (raw[0] == '#') raw = raw.Substring(1);
        if (!Address.TryParse(raw, out var addr) || addr.IsBit || addr.IsQualBit)
        {
            ScanWarnings.Add($"File operand '{raw}' is not a valid file element reference (e.g. #N7:0).");
            return false;
        }
        fileName = $"{addr.FileType}{addr.FileNumber}";
        element = addr.Element;
        return true;
    }

    // ---- Operand resolution ----------------------------------------------------------------------

    private bool ResolveWord(Instruction inst, int idx, out int value)
    {
        var raw = inst.Operand(idx);
        if (Address.TryParse(raw, out var addr))
        {
            // Words are 16-bit two's complement: sign-extend so arithmetic and comparisons
            // see signed values (storage itself is unsigned — see DataFile.SetWord).
            try { value = unchecked((short)Project.Data.GetWord(addr)); return true; }
            catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); value = 0; return false; }
        }
        if (TryParseWordLiteral(raw, out value)) return true;
        ScanWarnings.Add($"{inst.Def.Mnemonic}: operand '{raw}' is not a word address or constant.");
        value = 0;
        return false;
    }

    /// <summary>Parses a 16-bit word constant — decimal, or hex with a "0x" / "&H" prefix —
    /// normalized to a signed 16-bit value, matching how the processor stores constants.</summary>
    private static bool TryParseWordLiteral(string raw, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();

        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
        {
            var hex = raw.Substring(2);
            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h))
            {
                value = unchecked((short)(h & 0xFFFF));
                return true;
            }
            return false;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c))
        {
            value = unchecked((short)c);
            return true;
        }
        return false;
    }

    private int ResolveWord(Instruction inst, int idx)
    {
        ResolveWord(inst, idx, out var v);
        return v;
    }

    private int ResolveIntOperand(Instruction inst, int idx)
    {
        var raw = inst.Operand(idx);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
        return ResolveWord(inst, idx);
    }

    private int ResolveMask(Instruction inst, int idx)
    {
        var raw = inst.Operand(idx);
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
        {
            var hex = raw.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Replace("&H", "", StringComparison.OrdinalIgnoreCase);
            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h)) return h;
        }
        return ResolveWord(inst, idx);
    }

    private Address ResolveWordAddressOnly(Instruction inst, int idx)
    {
        var raw = inst.Operand(idx);
        if (Address.TryParse(raw, out var addr) && !addr.IsQualBit) return addr;
        ScanWarnings.Add($"{inst.Def.Mnemonic}: operand '{raw}' must be a word address.");
        return new Address("N", 7, 0);   // fallback; the warning above explains the substitution
    }

    private void WriteWordOperand(Instruction inst, int idx, int value)
    {
        var raw = inst.Operand(idx);
        if (!Address.TryParse(raw, out var addr))
        {
            ScanWarnings.Add($"{inst.Def.Mnemonic}: destination '{raw}' is not a valid address.");
            return;
        }
        try { Project.Data.SetWord(addr, value); }
        catch (Exception ex) { ScanWarnings.Add($"{inst.Def.Mnemonic}: {ex.Message}"); }
    }
}