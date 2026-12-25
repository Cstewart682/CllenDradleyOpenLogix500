using System.Diagnostics;
using System.IO;
using System.Linq;
using OpenLogix.Core;
using OpenLogix.Core.Addressing;
using OpenLogix.Core.Comm;
using OpenLogix.Core.Editing;
using OpenLogix.Core.Execution;
using OpenLogix.Core.Instructions;
using OpenLogix.Core.Ladder;
using OpenLogix.Core.Persistence;
using OpenLogix.Core.Verification;

// ============================================================================
// OpenLogix scanner smoke tests — verifies the scan engine against documented
// MicroLogix semantics (RSLogix Micro help). Run: dotnet run --project ...
// Exit code 0 = all passed, 1 = failures present.
// ============================================================================

int passed = 0, failed = 0;
var failures = new List<string>();

void Check(bool cond, string name, string detail = "")
{
    if (cond) { passed++; Console.WriteLine($"  PASS  {name}"); }
    else { failed++; failures.Add(name); Console.WriteLine($"  FAIL  {name}   {detail}"); }
}

void Section(string title)
{
    Console.WriteLine();
    Console.WriteLine($"== {title} ==");
}

// ---- helpers ----------------------------------------------------------------

static Project NewProject() => new(ProcessorType.ML1200);
static Instruction Ins(string mnemonic, params string[] operands) =>
    new(InstructionCatalog.Find(mnemonic) ?? throw new InvalidOperationException($"No def: {mnemonic}"), operands);

static Rung MkRung(int num, params object[] els)
{
    var r = new Rung(num);
    foreach (var e in els)
    {
        switch (e)
        {
            case Instruction ins: r.Add(ins); break;
            case "BST": r.Elements.Add(RungElement.Bst()); break;
            case "NXB": r.Elements.Add(RungElement.Nxb()); break;
            case "BND": r.Elements.Add(RungElement.Bnd()); break;
            default: throw new InvalidOperationException($"bad element {e}");
        }
    }
    return r;
}

static Address A(string s)
{
    if (!Address.TryParse(s, out var a)) throw new InvalidOperationException($"bad address '{s}'");
    return a;
}

static void SetBit(Project p, string s, bool v) => p.Data.SetBit(A(s), v);
static bool GetBit(Project p, string s) => p.Data.GetBit(A(s));
static void SetWord(Project p, string s, int v) => p.Data.SetWord(A(s), v);
static int GetWord(Project p, string s) => p.Data.GetWord(A(s));

static (int en, int tt, int dn) TimerBits(Project p, int file, int elem)
{
    int w = p.Data.GetFile($"T{file}").GetWord(elem, 0);
    return ((w >> 15) & 1, (w >> 14) & 1, (w >> 13) & 1);
}
static int TimerAcc(Project p, int file, int elem) => p.Data.GetFile($"T{file}").TimerAccum(elem);
static int TimerPre(Project p, int file, int elem) => p.Data.GetFile($"T{file}").TimerPreset(elem);

static (int cu, int cd, int dn, int ov, int un) CounterBits(Project p, int file, int elem)
{
    int w = p.Data.GetFile($"C{file}").GetWord(elem, 0);
    return ((w >> 15) & 1, (w >> 14) & 1, (w >> 13) & 1, (w >> 12) & 1, (w >> 11) & 1);
}
static int CounterAcc(Project p, int file, int elem) => p.Data.GetFile($"C{file}").CounterAccum(elem);

static Scanner NewScanner(Project p)
{
    var sc = new Scanner(p);
    sc.StartScan();
    return sc;
}

/// <summary>Returns "" when two projects are structurally identical, else the first difference found.</summary>
static string DiffProject(Project a, Project b)
{
    if (a.Name != b.Name) return $"name '{a.Name}' vs '{b.Name}'";
    if (a.Processor.Model != b.Processor.Model) return "processor model";
    if (a.Comments != b.Comments) return "project comments";
    var fa = a.Data.Files.ToList();
    var fb = b.Data.Files.ToList();
    if (fa.Count != fb.Count) return $"file count {fa.Count} vs {fb.Count}";
    foreach (var f in fa)
    {
        var g = b.Data.FindFile(f.Name);
        if (g is null) return $"file {f.Name} missing after load";
        if (f.ElementCount != g.ElementCount || f.WordsPerElement != g.WordsPerElement || f.BitAddressable != g.BitAddressable)
            return $"geometry of {f.Name}";
        if (!f.Words.SequenceEqual(g.Words)) return $"words of {f.Name}";
    }
    if (a.Programs.Count != b.Programs.Count) return $"program count {a.Programs.Count} vs {b.Programs.Count}";
    for (int i = 0; i < a.Programs.Count; i++)
    {
        var pa = a.Programs[i]; var pb = b.Programs[i];
        if (pa.Name != pb.Name || pa.Comment != pb.Comment) return $"program {i} header";
        if (pa.Rungs.Count != pb.Rungs.Count) return $"rung count of {pa.Name}";
        for (int r = 0; r < pa.Rungs.Count; r++)
        {
            var ra = pa.Rungs[r]; var rb = pb.Rungs[r];
            if (ra.Number != rb.Number || ra.Comment != rb.Comment) return $"rung header {pa.Name}/{r}";
            if (ra.Elements.Count != rb.Elements.Count) return $"element count {pa.Name}/{r}";
            for (int e = 0; e < ra.Elements.Count; e++)
            {
                var ea = ra.Elements[e]; var eb = rb.Elements[e];
                if (ea.IsBranchToken != eb.IsBranchToken) return $"branch token {pa.Name}/{r}/{e}";
                if (ea.IsBranchToken && ea.Role != eb.Role) return $"branch role {pa.Name}/{r}/{e}";
                if (!ea.IsBranchToken)
                {
                    if (ea.Instruction is null || eb.Instruction is null) return $"instruction null {pa.Name}/{r}/{e}";
                    if (ea.Instruction.Def.Mnemonic != eb.Instruction.Def.Mnemonic) return $"mnemonic {pa.Name}/{r}/{e}";
                    if (!ea.Instruction.Operands.SequenceEqual(eb.Instruction.Operands)) return $"operands {pa.Name}/{r}/{e}";
                }
            }
        }
    }
    return "";
}

static bool Throws<T>(Action act) where T : Exception
{
    try { act(); return false; }
    catch (T) { return true; }
    catch { return false; }
}

// ============================================================================
Section("Address grammar");
{
    Check(Address.TryParse("N7:15", out var a1) && a1.FileType == "N" && a1.FileNumber == 7 && a1.Element == 15 && !a1.IsBit,
        "N7:15 element address");
    Check(Address.TryParse("B3:64/15", out var a2) && a2.IsBit && a2.Bit == 15 && a2.FileNumber == 3 && a2.Element == 64,
        "B3:64/15 bit address");
    Check(Address.TryParse("T4:7.ACC", out var a3) && a3.IsWordQual && a3.Element == 7 && a3.Bit == -1,
        "T4:7.ACC word qualifier");
    Check(Address.TryParse("T4:7.PRE", out var a4) && a4.IsWordQual && a4.Element == 7,
        "T4:7.PRE word qualifier");
    Check(Address.TryParse("T4:0.DN", out var a5) && a5.IsQualBit && a5.Qualifier == "DN" && a5.Bit == -1,
        "T4:0.DN status-bit qualifier");
    Check(Address.TryParse("C5:2.UN", out var a6) && a6.IsQualBit && a6.Qualifier == "UN",
        "C5:2.UN status-bit qualifier");
    Check(Address.TryParse("I:0.0/5", out var a7) && a7.FileType == "I" && a7.FileNumber == 0 && a7.Element == 0 && a7.Bit == 5,
        "I:0.0/5 slot.word/bit form");
    Check(Address.TryParse("I:0/19", out var a8) && a8.Element == 0 && a8.Bit == 19,
        "I:0/19 linearized bit form");
    Check(Address.TryParse("I:4.1/3", out var a9) && a9.Element == 4 && a9.Bit == 19,
        "I:4.1/3 linearizes to bit 19 (same as I:4/19)");
    Check(Address.TryParse("O:0.1/3", out var a10) && a10.FileType == "O" && a10.Bit == 19,
        "O:0.1/3 output image form");
    Check(Address.TryParse("S:1/15", out var a11) && a11.FileNumber == 0 && a11.Element == 1 && a11.Bit == 15,
        "S:1/15 status file (numberless)");
    Check(Address.TryParse("#N7:3", out var a12) && a12.FileType == "N" && a12.Element == 3,
        "#N7:3 file address");
    Check(!Address.TryParse("N7:15.ACC", out _), "word qualifier rejected on non-T/C file");
    Check(!Address.TryParse("B3:0.1/5", out _), "dotted slot form rejected on B file");
    Check(!Address.TryParse("T4:0.XX", out _), "unknown qualifier rejected");
    Check(!Address.TryParse("I:0.1/16", out _), "bit within a word must be 0-15");
    Check(!Address.TryParse("N7:15:3", out _), "malformed address rejected");

    // DataModel: linearized I/O bit maps into the input image word.
    var p = NewProject();   // ML1200: I file = 1 word
    SetBit(p, "I:0/5", true);
    Check(GetBit(p, "I:0.0/5") && GetBit(p, "I:0/5"), "I:0/5 reads back via I:0.0/5 form");
    Check(!GetBit(p, "I:0/4"), "adjacent bit untouched");

    // Word qualifiers read timer PRE/ACC words.
    p.Data.GetFile("T4").SetWord(0, 1, 250);      // PRE
    p.Data.GetFile("T4").SetWord(0, 2, 120);      // ACC
    Check(GetWord(p, "T4:0.PRE") == 250 && GetWord(p, "T4:0.ACC") == 120,
        "word qualifiers read PRE/ACC", $"pre={GetWord(p, "T4:0.PRE")} acc={GetWord(p, "T4:0.ACC")}");

    // Expansion slots are rejected cleanly in v1.
    bool slotRejected = false;
    try { GetBit(p, "I:1/0"); } catch (ArgumentOutOfRangeException) { slotRejected = true; }
    Check(slotRejected, "expansion slot address rejected (v1: base unit only)");
}

// ============================================================================
Section("Contacts & coils");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/3"), Ins("OTE", "B3:0/0")));
    main.Rungs.Add(MkRung(1, Ins("XIO", "I:0/3"), Ins("OTE", "B3:0/1")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/3", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/0") && !GetBit(p, "B3:0/1"), "XIC true -> OTE on; XIO -> off");

    SetBit(p, "I:0/3", false);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/0") && GetBit(p, "B3:0/1"), "XIC false -> OTE off (always written); XIO -> on");
    Check(sc.ScanWarnings.Count == 0, "no warnings", string.Join(" | ", sc.ScanWarnings));
}

Section("Branches");
{
    var p = NewProject();
    var main = p.MainProgram;
    // (I:0/0 OR I:0/1) AND I:0/2 -> OTE
    main.Rungs.Add(MkRung(0, "BST", Ins("XIC", "I:0/0"), Ins("XIC", "I:0/2"), "NXB", Ins("XIC", "I:0/1"),
        Ins("XIC", "I:0/2"), "BND", Ins("OTE", "B3:1/2")));
    var sc = NewScanner(p);

    void Set(bool b0, bool b1, bool b2)
    {
        SetBit(p, "I:0/0", b0); SetBit(p, "I:0/1", b1); SetBit(p, "I:0/2", b2);
        sc.ScanOnce();
    }

    Set(true, false, true);  Check(GetBit(p, "B3:1/2"), "branch: left OR-branch true");
    Set(false, true, true);  Check(GetBit(p, "B3:1/2"), "branch: right OR-branch true");
    Set(false, false, true); Check(!GetBit(p, "B3:1/2"), "branch: both OR legs false -> off");
    Set(true, true, false);  Check(!GetBit(p, "B3:1/2"), "branch: series condition false -> off");
}

Section("First scan (S:1/15)");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "S:1/15"), Ins("OTE", "B3:1/4")));
    var sc = NewScanner(p);
    sc.ScanOnce();
    Check(GetBit(p, "B3:1/4"), "first scan sees S:1/15 set");
    sc.ScanOnce();
    Check(!GetBit(p, "B3:1/4"), "subsequent scans see S:1/15 clear");
}

Section("TON timer");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("TON", "T4:0", ".01", "5")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    var (en, tt, dn) = TimerBits(p, 4, 0);
    Check(en == 1 && tt == 1 && dn == 0 && TimerAcc(p, 4, 0) == 0,
        "TON first scan: EN+TT set, acc 0", $"en={en} tt={tt} dn={dn} acc={TimerAcc(p, 4, 0)}");

    Thread.Sleep(70);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 0);
    Check(en == 1 && tt == 0 && dn == 1 && TimerAcc(p, 4, 0) == 5,
        "TON done: acc clamped at preset 5, DN set", $"acc={TimerAcc(p, 4, 0)} tt={tt} dn={dn}");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 0);
    Check(en == 0 && tt == 0 && dn == 0 && TimerAcc(p, 4, 0) == 0,
        "TON rung false: acc and all bits reset");
    Check(sc.ScanWarnings.Count == 0, "TON no warnings", string.Join(" | ", sc.ScanWarnings));
}

Section("TOF timer");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("TOF", "T4:1", ".01", "5")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    var (en, tt, dn) = TimerBits(p, 4, 1);
    Check(en == 1 && dn == 1 && tt == 0 && TimerAcc(p, 4, 1) == 0,
        "TOF rung true: EN+DN set, acc 0", $"en={en} tt={tt} dn={dn}");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 1);
    Check(tt == 1 && dn == 0 && TimerAcc(p, 4, 1) < 5,
        "TOF rung false: timing, DN cleared", $"tt={tt} dn={dn} acc={TimerAcc(p, 4, 1)}");

    Thread.Sleep(70);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 1);
    Check(tt == 0 && dn == 0 && TimerAcc(p, 4, 1) == 5,
        "TOF complete: acc=preset, TT and DN clear");

    sc.ScanOnce();
    Check(TimerAcc(p, 4, 1) == 5, "TOF holds acc while rung stays false");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 1);
    Check(en == 1 && dn == 1 && TimerAcc(p, 4, 1) == 0,
        "TOF rung true again: re-arms (acc 0, EN+DN)");
}

Section("RTO retentive timer");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("RTO", "T4:2", ".01", "5")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    var (en, tt, dn) = TimerBits(p, 4, 2);
    Check(en == 1 && tt == 1 && TimerAcc(p, 4, 2) == 0, "RTO first scan: EN+TT");

    Thread.Sleep(70);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 2);
    int accAfter = TimerAcc(p, 4, 2);
    Check(en == 1 && tt == 0 && dn == 1 && accAfter >= 5,
        "RTO done: DN set, acc >= preset (not clamped)", $"acc={accAfter}");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    (en, tt, dn) = TimerBits(p, 4, 2);
    Check(en == 0 && tt == 0 && dn == 1 && TimerAcc(p, 4, 2) == accAfter,
        "RTO rung false: EN/TT clear, ACC+DN RETAINED", $"acc={TimerAcc(p, 4, 2)}");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Thread.Sleep(70);
    sc.ScanOnce();
    Check(TimerAcc(p, 4, 2) > accAfter, "RTO keeps accumulating after re-arm");
}

Section("RES reset");
{
    var p = NewProject();
    p.Data.GetFile("T4").SetTimerPreset(3, 100);
    p.Data.GetFile("T4").SetTimerAccum(3, 50);
    p.Data.GetFile("T4").SetWord(3, 0, 0xC000);   // EN|TT
    p.Data.GetFile("C5").SetCounterPreset(2, 7);
    p.Data.GetFile("C5").SetCounterAccum(2, 4);
    p.Data.GetFile("C5").SetWord(2, 0, 0x8000);   // CU

    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("RES", "T4:3"), Ins("RES", "C5:2")));
    var sc = NewScanner(p);
    SetBit(p, "I:0/0", true);
    sc.ScanOnce();

    Check(TimerBits(p, 4, 3) == (0, 0, 0) && TimerAcc(p, 4, 3) == 0 && TimerPre(p, 4, 3) == 100,
        "RES timer: control+acc cleared, PRESET retained", $"acc={TimerAcc(p, 4, 3)} pre={TimerPre(p, 4, 3)}");
    Check(CounterBits(p, 5, 2) == (0, 0, 0, 0, 0) && CounterAcc(p, 5, 2) == 0 &&
          p.Data.GetFile("C5").CounterPreset(2) == 7,
        "RES counter: control+acc cleared, preset retained");

    // RES must not act when its rung is false, and must reject qualified-bit operands.
    SetBit(p, "I:0/0", false);
    p.Data.GetFile("T4").SetTimerAccum(3, 9);
    p.MainProgram.Rungs.Add(MkRung(1, Ins("RES", "T4:3.DN")));
    sc.ScanOnce();
    Check(TimerAcc(p, 4, 3) == 9, "RES with false rung does not reset");
    Check(sc.ScanWarnings.Any(w => w.Contains("not a timer or counter element")),
        "RES on qualified bit warns");
}

Section("CTU counter");
{
    var p = NewProject();
    p.Data.GetFile("C5").SetCounterPreset(0, 3);
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("CTU", "C5:0", "3")));
    var sc = NewScanner(p);

    sc.ScanOnce();   // rung false
    Check(CounterAcc(p, 5, 0) == 0 && CounterBits(p, 5, 0).cu == 1, "CTU idle: acc 0, CU set");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(CounterAcc(p, 5, 0) == 1, "CTU rising edge -> acc 1");

    sc.ScanOnce();   // still true — no second count
    Check(CounterAcc(p, 5, 0) == 1, "CTU no count while rung stays true");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(CounterAcc(p, 5, 0) == 2, "CTU second rising edge -> acc 2");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    var (cu, cd, dn, ov, un) = CounterBits(p, 5, 0);
    Check(CounterAcc(p, 5, 0) == 3 && dn == 1 && cu == 1,
        "CTU acc reaches preset -> DN set", $"acc={CounterAcc(p, 5, 0)} dn={dn}");
}

Section("CTD counter");
{
    var p = NewProject();
    p.Data.GetFile("C5").SetCounterPreset(1, 0);
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("CTD", "C5:1", "0")));
    var sc = NewScanner(p);

    sc.ScanOnce();   // false
    var bits = CounterBits(p, 5, 1);
    Check(CounterAcc(p, 5, 1) == 0 && bits.cd == 1 && bits.dn == 1 && bits.un == 0,
        "CTD idle: acc 0, CD set, DN set (acc<=pre)");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    bits = CounterBits(p, 5, 1);
    Check(CounterAcc(p, 5, 1) == -1 && bits.un == 1 && bits.dn == 1,
        "CTD rising edge -> acc -1, UN set", $"acc={CounterAcc(p, 5, 1)}");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    Check(CounterAcc(p, 5, 1) == -1, "CTD acc retained while rung false");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(CounterAcc(p, 5, 1) == -2, "CTD second rising edge -> acc -2");
}

Section("ONS one shot (contact form)");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("ONS", "B3:0/5"), Ins("OTE", "B3:0/6")));
    var sc = NewScanner(p);

    sc.ScanOnce();   // rung false
    Check(!GetBit(p, "B3:0/6") && !GetBit(p, "B3:0/5"), "ONS idle: output off, storage clear");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/6") && GetBit(p, "B3:0/5"), "ONS rising edge: one-scan pulse, storage set");

    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/6") && GetBit(p, "B3:0/5"), "ONS staying true: output off, storage held");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/6") && !GetBit(p, "B3:0/5"), "ONS rung false: storage resets");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/6"), "ONS fires again on next rising edge");
}

Section("OSR one shot (ML1200 output form)");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("OSR", "B3:0/7", "B3:0/8")));
    var sc = NewScanner(p);

    sc.ScanOnce();   // false
    Check(!GetBit(p, "B3:0/7") && !GetBit(p, "B3:0/8"), "OSR idle: both clear");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/8") && GetBit(p, "B3:0/7"), "OSR rising edge: output pulses, storage set");

    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/8") && GetBit(p, "B3:0/7"), "OSR staying true: output resets, storage held");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/8") && !GetBit(p, "B3:0/7"), "OSR rung false: both reset");

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/8"), "OSR fires again");
}

Section("OSF one shot (falling)");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("OSF", "B3:0/9", "B3:0/10")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/0", true);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/10") && GetBit(p, "B3:0/9"), "OSF rung true: output off, storage set");

    SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/10") && !GetBit(p, "B3:0/9"), "OSF falling edge: one-scan output pulse");

    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/10"), "OSF pulse lasts one scan");
}

Section("JMP / LBL");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("JMP", "7")));
    main.Rungs.Add(MkRung(1, Ins("XIC", "I:0/1"), Ins("OTE", "B3:0/11")));
    main.Rungs.Add(MkRung(2, Ins("LBL", "7"), Ins("XIC", "I:0/2"), Ins("OTE", "B3:0/12")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/1", true); SetBit(p, "I:0/2", false); SetBit(p, "I:0/0", false);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/11") && !GetBit(p, "B3:0/12"), "no jump: both rungs execute");

    SetBit(p, "I:0/1", false);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/11"), "no jump: rung 1 output follows input");

    SetBit(p, "I:0/0", true); SetBit(p, "I:0/1", true); SetBit(p, "I:0/2", true);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/11") && GetBit(p, "B3:0/12"),
        "jump active: rung 1 skipped (stale 0), target rung executed");
    Check(sc.ScanWarnings.Count == 0, "JMP no warnings", string.Join(" | ", sc.ScanWarnings));

    // Jump to an undefined label warns and continues normally.
    p.MainProgram.Rungs.Add(MkRung(3, Ins("JMP", "99")));
    sc.ScanOnce();
    Check(sc.ScanWarnings.Any(w => w.Contains("undefined label 99")), "JMP to missing label warns");
}

Section("JSR / SBR / RET");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/2"), Ins("JSR", "3")));
    var sbr = new LadderProgram { Name = "SBR3" };
    sbr.Rungs.Add(MkRung(0, Ins("XIC", "I:0/3"), Ins("ADD", "N7:1", "1", "N7:1")));
    p.Programs.Add(sbr);
    var sc = NewScanner(p);

    SetBit(p, "I:0/2", true); SetBit(p, "I:0/3", true);
    sc.ScanOnce();
    Check(GetWord(p, "N7:1") == 1, "JSR calls subroutine (N7:1 = 1)");
    sc.ScanOnce();
    Check(GetWord(p, "N7:1") == 2, "JSR calls every scan while rung true");

    SetBit(p, "I:0/2", false);
    sc.ScanOnce();
    Check(GetWord(p, "N7:1") == 2, "call stops when rung false");
    Check(sc.ScanWarnings.Count == 0, "JSR found SBR3, no warnings", string.Join(" | ", sc.ScanWarnings));

    // Missing subroutine warns instead of crashing.
    p.MainProgram.Rungs.Add(MkRung(1, Ins("JSR", "77")));
    sc.ScanOnce();
    Check(sc.ScanWarnings.Any(w => w.Contains("subroutine file 77 not found")), "JSR missing SBR warns");
}

Section("MCR zone control");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/4"), Ins("MCR")));
    main.Rungs.Add(MkRung(1, Ins("XIC", "I:0/5"), Ins("OTE", "B3:0/13")));
    main.Rungs.Add(MkRung(2, Ins("XIC", "I:0/6"), Ins("OTL", "B3:0/14")));
    main.Rungs.Add(MkRung(3, Ins("MCR")));
    var sc = NewScanner(p);

    SetBit(p, "I:0/4", false); SetBit(p, "I:0/5", true); SetBit(p, "I:0/6", true);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/13"), "zone disabled: OTE forced off");
    Check(GetBit(p, "B3:0/14"), "zone disabled: OTL (retentive) unaffected");

    SetBit(p, "I:0/4", true);
    sc.ScanOnce();
    Check(GetBit(p, "B3:0/13"), "zone enabled: OTE follows rung");
    Check(sc.McrZoneEnabled, "MCR zone exposed as active while enabled");

    SetBit(p, "I:0/4", false);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:0/13") && GetBit(p, "B3:0/14"), "zone off again: OTE off, OTL held");
    Check(!sc.McrZoneEnabled, "MCR zone exposed as inactive when disabled");
}

Section("Element states (online monitoring)");
{
    var p = NewProject();
    var r = MkRung(0, Ins("XIC", "I:0/0"), Ins("XIO", "I:0/1"), Ins("OTE", "B3:0/0"));
    p.MainProgram.Rungs.Add(r);
    var sc = NewScanner(p);

    SetBit(p, "I:0/0", true); SetBit(p, "I:0/1", false);
    sc.ScanOnce();
    Check(sc.ElementStates.TryGetValue(r.Elements[0], out var s0) && s0
       && sc.ElementStates.TryGetValue(r.Elements[1], out var s1) && s1
       && sc.ElementStates.TryGetValue(r.Elements[2], out var s2) && s2,
        "true series: every element reports continuity");
    Check(r.RungTrue, "rung reports true");

    SetBit(p, "I:0/1", true);   // XIO opens the series
    sc.ScanOnce();
    Check(sc.ElementStates[r.Elements[0]] && !sc.ElementStates[r.Elements[1]] && !sc.ElementStates[r.Elements[2]],
        "open XIO breaks series: per-element states reflect it");
    Check(!r.RungTrue, "rung reports false");
}

Section("Comparators");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("EQU", "N7:20", "20"), Ins("OTE", "B3:1/0")));
    main.Rungs.Add(MkRung(1, Ins("MEQ", "N7:21", "0x1234", "0xFF00"), Ins("OTE", "B3:1/1")));
    // LIM operand order is (Test, Low, High) per Help p201003: N7:23=15 tested
    // against the range N7:22=10 .. N7:24=20.
    main.Rungs.Add(MkRung(2, Ins("LIM", "N7:23", "N7:22", "N7:24"), Ins("OTE", "B3:1/2")));
    var sc = NewScanner(p);

    SetWord(p, "N7:20", 20); SetWord(p, "N7:21", 0x1234);
    SetWord(p, "N7:22", 10); SetWord(p, "N7:23", 15); SetWord(p, "N7:24", 20);
    sc.ScanOnce();
    Check(GetBit(p, "B3:1/0"), "EQU true");
    Check(GetBit(p, "B3:1/1"), "MEQ true within mask");
    Check(GetBit(p, "B3:1/2"), "LIM in range");

    SetWord(p, "N7:20", 21); SetWord(p, "N7:21", 0x9934); SetWord(p, "N7:23", 25);
    sc.ScanOnce();
    Check(!GetBit(p, "B3:1/0") && !GetBit(p, "B3:1/1") && !GetBit(p, "B3:1/2"),
        "all three now false");
}

Section("Math & move");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("MOV", "N7:60", "N7:62")));
    main.Rungs.Add(MkRung(1, Ins("ADD", "N7:60", "N7:61", "N7:63")));
    main.Rungs.Add(MkRung(2, Ins("SUB", "N7:60", "N7:61", "N7:64")));
    main.Rungs.Add(MkRung(3, Ins("MUL", "N7:60", "N7:61", "N7:65")));
    main.Rungs.Add(MkRung(4, Ins("DIV", "N7:60", "N7:61", "N7:66")));
    main.Rungs.Add(MkRung(5, Ins("ABS", "N7:67", "N7:68")));
    main.Rungs.Add(MkRung(6, Ins("NEG", "N7:67", "N7:69")));
    main.Rungs.Add(MkRung(7, Ins("SWP", "N7:70")));
    main.Rungs.Add(MkRung(8, Ins("GCD", "N7:71", "N7:72", "N7:73")));
    main.Rungs.Add(MkRung(9, Ins("MVM", "N7:74", "0x00FF", "N7:75")));
    var sc = NewScanner(p);

    SetWord(p, "N7:60", 10); SetWord(p, "N7:61", 3);
    SetWord(p, "N7:67", -5); SetWord(p, "N7:70", 0x1234);
    SetWord(p, "N7:71", 12); SetWord(p, "N7:72", 18);
    SetWord(p, "N7:74", 0xFFFF); SetWord(p, "N7:75", 0xAAAA);
    sc.ScanOnce();

    Check(GetWord(p, "N7:62") == 10, "MOV");
    Check(GetWord(p, "N7:63") == 13, "ADD 10+3");
    Check(GetWord(p, "N7:64") == 7, "SUB 10-3");
    Check(GetWord(p, "N7:65") == 30, "MUL 10*3");
    Check(GetWord(p, "N7:66") == 3, "DIV 10/3");
    Check(GetWord(p, "N7:68") == 5, "ABS -5");
    Check(GetWord(p, "N7:69") == 5, "NEG -5 -> 5");
    Check(GetWord(p, "N7:70") == 0x3412, "SWP 0x1234 -> 0x3412", $"got {GetWord(p, "N7:70"):X4}");
    Check(GetWord(p, "N7:73") == 6, "GCD 12,18");
    Check(GetWord(p, "N7:75") == 0xAAFF, "MVM mask 0x00FF", $"got {GetWord(p, "N7:75"):X4}");
    Check(sc.ScanWarnings.Count == 0, "math no warnings", string.Join(" | ", sc.ScanWarnings));
}

Section("Division by zero faults");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("DIV", "N7:60", "0", "N7:80")));
    var sc = NewScanner(p);
    sc.ScanOnce();
    Check(sc.State == ScanState.Faulted && sc.FaultCode == 0006,
        "DIV by 0 faults with code 0006", $"state={sc.State} code={sc.FaultCode}");
    sc.ResetFault();
    Check(sc.State == ScanState.Running, "ResetFault returns to running");
}

Section("Math status semantics (Help p201038-201042)");
{
    // MUL: 32-bit product to math register; positive overflow clamps dest + sets S:0/1.
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("MUL", "300", "200", "N7:80")));
    var sc = NewScanner(p);
    sc.ScanOnce();
    Check(GetWord(p, "N7:80") == 32767, "MUL overflow clamps dest to 32767", $"got {GetWord(p, "N7:80")}");
    Check(GetWord(p, "S:13") == 0 && GetWord(p, "S:14") == 60000, "MUL math register = 32-bit product",
        $"S:13={GetWord(p, "S:13")} S:14={GetWord(p, "S:14")}");
    Check((GetWord(p, "S:0") & 2) != 0, "MUL overflow sets S:0/1 overflow bit");

    // S:2/14 (math overflow selection bit) keeps the truncated low 16 bits instead.
    var p2 = NewProject();
    SetWord(p2, "S:2", 1 << 14);
    p2.MainProgram.Rungs.Add(MkRung(0, Ins("MUL", "300", "200", "N7:80")));
    var sc2 = NewScanner(p2);
    sc2.ScanOnce();
    Check(GetWord(p2, "N7:80") == 60000, "S:2/14 keeps truncated low 16 bits", $"got {GetWord(p2, "N7:80")}");

    // DIV: rounded destination; math register = unrounded quotient + remainder.
    var p3 = NewProject();
    p3.MainProgram.Rungs.Add(MkRung(0, Ins("DIV", "18", "5", "N7:81")));
    var sc3 = NewScanner(p3);
    sc3.ScanOnce();
    Check(GetWord(p3, "N7:81") == 4 && GetWord(p3, "S:13") == 3 && GetWord(p3, "S:14") == 3,
        "DIV 18/5 rounds to 4; math register q3 r3",
        $"q={GetWord(p3, "N7:81")} S:13={GetWord(p3, "S:13")} S:14={GetWord(p3, "S:14")}");

    var p5 = NewProject();
    p5.MainProgram.Rungs.Add(MkRung(0, Ins("DIV", "17", "5", "N7:82")));
    var sc5 = NewScanner(p5);
    sc5.ScanOnce();
    Check(GetWord(p5, "N7:82") == 3 && GetWord(p5, "S:13") == 3 && GetWord(p5, "S:14") == 2,
        "DIV 17/5 rounds to 3; math register q3 r2",
        $"q={GetWord(p5, "N7:82")} S:13={GetWord(p5, "S:13")} S:14={GetWord(p5, "S:14")}");

    // DDV consumes the math register as its dividend (p201042) — in a shared project the
    // preceding MUL/DIV rungs would have overwritten it, so test it in isolation.
    var p6 = NewProject();
    SetWord(p6, "S:14", 17); SetWord(p6, "N7:77", 5);
    p6.MainProgram.Rungs.Add(MkRung(0, Ins("DDV", "N7:77", "N7:78")));
    var sc6 = NewScanner(p6);
    sc6.ScanOnce();
    Check(GetWord(p6, "N7:78") == 3 && GetWord(p6, "S:13") == 3 && GetWord(p6, "S:14") == 2,
        "DDV 17/5 -> q3 dest, math register q3 r2",
        $"q={GetWord(p6, "N7:78")} S:13={GetWord(p6, "S:13")} S:14={GetWord(p6, "S:14")}");

    // ADD overflow sets S:0/1 and wraps the destination (major 0020 trap not modeled).
    var p4 = NewProject();
    p4.MainProgram.Rungs.Add(MkRung(0, Ins("ADD", "30000", "30000", "N7:83")));
    var sc4 = NewScanner(p4);
    sc4.ScanOnce();
    Check((GetWord(p4, "S:0") & 2) != 0 && GetWord(p4, "N7:83") == 60000,
        "ADD overflow sets S:0/1 and wraps dest", $"S:0={GetWord(p4, "S:0")} dest={GetWord(p4, "N7:83")}");
}

Section("CPT expression");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/7"), Ins("CPT", "N7:2", "N7:3 + N7:4 * 2")));
    main.Rungs.Add(MkRung(1, Ins("XIC", "I:0/8"), Ins("CPT", "N7:5", "((N7:3 + 1) * 3) - 2")));
    main.Rungs.Add(MkRung(2, Ins("XIC", "I:0/9"), Ins("CPT", "N7:6", "-N7:3 + 100")));
    var sc = NewScanner(p);

    SetWord(p, "N7:3", 5); SetWord(p, "N7:4", 10);
    SetBit(p, "I:0/7", true); SetBit(p, "I:0/8", true); SetBit(p, "I:0/9", true);
    sc.ScanOnce();

    Check(GetWord(p, "N7:2") == 25, "CPT precedence: 5 + 10*2 = 25", $"got {GetWord(p, "N7:2")}");
    Check(GetWord(p, "N7:5") == 16, "CPT parens: ((5+1)*3)-2 = 16", $"got {GetWord(p, "N7:5")}");
    Check(GetWord(p, "N7:6") == 95, "CPT unary minus: -5+100 = 95", $"got {GetWord(p, "N7:6")}");
    Check(sc.ScanWarnings.Count == 0, "CPT no warnings", string.Join(" | ", sc.ScanWarnings));

    // Bad expression warns, does not crash.
    p.MainProgram.Rungs.Add(MkRung(3, Ins("CPT", "N7:9", "N7:3 +")));
    sc.ScanOnce();
    Check(sc.ScanWarnings.Any(w => w.Contains("CPT")), "CPT bad expression warns");
}

Section("SCL / SCP scaling");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/9"), Ins("SCL", "N7:10", "15000", "10", "N7:11")));
    main.Rungs.Add(MkRung(1, Ins("XIC", "I:0/9"), Ins("SCP", "N7:12", "0", "1000", "0", "32767", "N7:13")));
    var sc = NewScanner(p);

    SetWord(p, "N7:10", 100); SetWord(p, "N7:12", 500);
    SetBit(p, "I:0/9", true);
    sc.ScanOnce();
    Check(GetWord(p, "N7:11") == 160, "SCL (100*15000)/10000+10 = 160", $"got {GetWord(p, "N7:11")}");
    Check(GetWord(p, "N7:13") == 16384, "SCP 500/1000*32767 = 16384", $"got {GetWord(p, "N7:13")}");
}

Section("File instructions");
{
    var p = NewProject();
    var main = p.MainProgram;
    main.Rungs.Add(MkRung(0, Ins("XIC", "I:0/12"), Ins("COP", "#N7:30", "#N7:40", "3")));
    main.Rungs.Add(MkRung(1, Ins("XIC", "I:0/13"), Ins("FLL", "7", "#N7:50", "3")));
    var sc = NewScanner(p);

    SetWord(p, "N7:30", 1); SetWord(p, "N7:31", 2); SetWord(p, "N7:32", 3);
    SetBit(p, "I:0/12", true); SetBit(p, "I:0/13", true);
    sc.ScanOnce();

    Check(GetWord(p, "N7:40") == 1 && GetWord(p, "N7:41") == 2 && GetWord(p, "N7:42") == 3,
        "COP copied 3 words");
    Check(GetWord(p, "N7:50") == 7 && GetWord(p, "N7:51") == 7 && GetWord(p, "N7:52") == 7,
        "FLL filled 3 words");
    Check(sc.ScanWarnings.Count == 0, "file ops no warnings", string.Join(" | ", sc.ScanWarnings));
}

Section("Scan guard");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("LBL", "0"), Ins("JMP", "0")));   // infinite jump loop
    var sc = NewScanner(p);
    sc.ScanOnce();
    Check(sc.State == ScanState.Faulted && sc.FaultMessage?.Contains("guard") == true,
        "infinite JMP trips scan guard", $"state={sc.State} msg={sc.FaultMessage} warns=[{string.Join(" | ", sc.ScanWarnings)}]");
}

Section("Stopped scanner");
{
    var p = NewProject();
    p.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("OTE", "B3:0/0")));
    var sc = new Scanner(p);          // not started
    sc.ScanOnce();
    Check(sc.ScanCount == 0 && !GetBit(p, "B3:0/0"), "ScanOnce is a no-op when stopped");
    sc.StartScan();
    sc.ScanOnce();
    Check(sc.ScanCount == 1, "StartScan enables scanning");
}

// ============================================================================
Section("Project persistence (.olx)");
{
    // Build a rich project: name/comments, data values (including a negative counter
    // accum and a timer preset), a branch rung, two program files, rung comments.
    var p = NewProject();
    p.Name = "Persistence Test";
    p.Comments = "round-trip check";

    var r0 = MkRung(0, Ins("XIC", "I:0/0"), Ins("OTE", "B3:0/0"));
    r0.Comment = "Start";
    var r1 = MkRung(1, "BST", Ins("XIC", "B3:0/1"), "NXB", Ins("XIO", "I:0/1"), "BND",
                    Ins("OTE", "B3:0/2"));
    r1.Comment = "Branch";
    var r2 = MkRung(2, Ins("XIC", "B3:0/0"), Ins("TON", "T4:7", ".01", "5"));
    r2.Comment = "Timer";
    p.MainProgram.Rungs.AddRange(new[] { r0, r1, r2 });

    var sbr = new LadderProgram { Name = "SBR3", Comment = "helper" };
    sbr.Rungs.Add(MkRung(0, Ins("XIC", "B3:0/2"), Ins("OTE", "B3:0/3")));
    p.Programs.Add(sbr);

    SetWord(p, "N7:3", 25);
    SetBit(p, "B3:1/5", true);
    p.Data.GetFile("T4").SetTimerPreset(7, 100);
    p.Data.GetFile("T4").SetTimerAccum(3, 4242);
    p.Data.GetFile("C5").SetCounterAccum(2, -2);   // stored unsigned 65534

    var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_smoke_{Guid.NewGuid():N}.olx");
    try
    {
        ProjectStore.Save(p, path);
        Check(File.Exists(path), "save writes a file");

        var xml = File.ReadAllText(path);
        Check(xml.Contains("TON") && xml.Contains("MicroLogix1200") && xml.Contains("<W i="),
            "saved .olx is human-readable XML");

        var q = ProjectStore.Load(path);
        Check(DiffProject(p, q) == "", "round-trip is identical", DiffProject(p, q));
        Check(q.Name == "Persistence Test" && q.Comments == "round-trip check",
            "project name and comments survive");
        Check(q.Processor.Model == ProcessorModel.MicroLogix1200, "processor model survives");
        Check(q.Data.GetFile("C5").CounterAccum(2) == -2, "negative counter accum survives (unsigned storage)");
        Check(q.Data.GetFile("T4").TimerPreset(7) == 100 && q.Data.GetFile("T4").TimerAccum(3) == 4242,
            "timer preset/accum survive");

        // The loaded project must be executable by the scanner.
        SetBit(q, "I:0/0", true);
        SetBit(q, "B3:0/1", true);
        var scq = NewScanner(q);
        scq.ScanOnce();
        Check(GetBit(q, "B3:0/0"), "loaded ladder executes (rung 0 output)");
        Check(GetBit(q, "B3:0/2"), "loaded ladder executes (branch rung output)");
        Check(scq.ScanWarnings.Count == 0, "loaded scan runs clean", string.Join(" | ", scq.ScanWarnings));

        // --- negative tests: malformed files must be rejected loudly -------------------
        var bad1 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_bad1_{Guid.NewGuid():N}.olx");
        File.WriteAllText(bad1, "this is not an olx file at all");
        Check(Throws<InvalidDataException>(() => ProjectStore.Load(bad1)), "garbage file rejected");

        var bad2 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_bad2_{Guid.NewGuid():N}.olx");
        File.WriteAllText(bad2, xml.Replace("format=\"1\"", "format=\"99\""));
        Check(Throws<InvalidDataException>(() => ProjectStore.Load(bad2)), "future format version rejected");

        var bad3 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_bad3_{Guid.NewGuid():N}.olx");
        File.WriteAllText(bad3, xml.Replace("mnemonic=\"TON\"", "mnemonic=\"XYZ\""));
        Check(Throws<InvalidDataException>(() => ProjectStore.Load(bad3)), "unknown instruction rejected");

        var bad4 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_bad4_{Guid.NewGuid():N}.olx");
        File.WriteAllText(bad4, xml.Replace("i=\"22\"", "i=\"99999\""));
        Check(Throws<InvalidDataException>(() => ProjectStore.Load(bad4)), "out-of-range word index rejected");

        var bad5 = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"olx_bad5_{Guid.NewGuid():N}.olx");
        File.WriteAllText(bad5, xml.Replace("name=\"SBR3\"", "name=\"LAD2\""));
        Check(Throws<InvalidDataException>(() => ProjectStore.Load(bad5)), "duplicate program name rejected");

        File.Delete(bad1); File.Delete(bad2); File.Delete(bad3); File.Delete(bad4); File.Delete(bad5);
    }
    finally
    {
        try { File.Delete(path); } catch { /* best effort */ }
    }
}

// ============================================================================
Section("DF1 comm stack (RM516-verified wire profile)");
{
    var cfg = new DriverConfig { StationAddress = 0, MaxDf1Retries = 2, ResponseTimeoutMs = 200 };
    var profile = Df1WireProfile.TestProfile();

    // CRC engine against the published check vector (CRC-16/ARC over "123456789"; ARC is
    // polynomial 0x8005, init 0, reflected — the same parameters RM516 prescribes).
    var arc = new Crc16(0xA001, 0x0000);
    ushort crcCheck = arc.Compute(System.Text.Encoding.ASCII.GetBytes("123456789"));
    Check(crcCheck == 0xBB3D, "CRC-16/ARC check vector 0xBB3D", $"got 0x{crcCheck:X4}");
    var rm = new Crc16(profile.CrcPolynomial, profile.CrcInitial);
    Check(rm.Compute(System.Text.Encoding.ASCII.GetBytes("123456789")) == 0xBB3D,
          "profile CRC (reflected constant 0xA001, init 0) reproduces the ARC vector");

    // RM516 ch. 5-4 full-duplex BCC worked example: app data 08 09 06 00 02 04 03 transmits
    // as 10 02 <data> 10 03 E0.
    var bccCfg = new DriverConfig
    {
        StationAddress = 0, MaxDf1Retries = 1, ResponseTimeoutMs = 200,
        ErrorCheck = Df1ErrorCheck.Bcc,
    };
    byte[] examplePacket = { 0x08, 0x09, 0x06, 0x00, 0x02, 0x04, 0x03 };
    byte[] bccFrame = Df1FrameCodec.BuildFrame(profile, bccCfg, examplePacket);
    byte[] expectedBccFrame = { 0x10, 0x02, 0x08, 0x09, 0x06, 0x00, 0x02, 0x04, 0x03, 0x10, 0x03, 0xE0 };
    Check(bccFrame.SequenceEqual(expectedBccFrame), "RM516 BCC worked example reproduces byte-for-byte",
          $"got [{BitConverter.ToString(bccFrame)}]");

    // Frame codec: DLE double-stuffing, round-trip, CRC tamper rejection.
    byte[] packet = { 0, 0, 0x0F, 0xA2, 0, 1, 0, 0x10, 0x89, 0, 0, 4, 0 };  // contains a 0x10 data byte
    byte[] frame = Df1FrameCodec.BuildFrame(profile, cfg, packet);
    Check(ContainsDlePair(frame, profile.Dle), "0x10 data byte is double-stuffed on the wire");
    Check(Df1FrameCodec.TryParseFrame(profile, cfg, frame, frame.Length, 0, out var pf, out var consumed)
          && consumed == frame.Length
          && pf.Cmd == 0x0F && pf.Fnc == 0xA2 && pf.Sts == 0 && pf.Tns == 1
          && pf.Data.SequenceEqual(packet[7..]),
          "frame round-trip preserves packet fields incl. stuffed byte");
    byte[] bad = (byte[])frame.Clone();
    bad[^1] ^= 0xFF;
    Check(!Df1FrameCodec.TryParseFrame(profile, cfg, bad, bad.Length, 0, out _, out _),
          "frame with corrupted CRC is rejected");

    // BCC-mode frame round-trips; a CRC-mode parser rejects it.
    byte[] bccRoundTrip = Df1FrameCodec.BuildFrame(profile, bccCfg, packet);
    Check(Df1FrameCodec.TryParseFrame(profile, bccCfg, bccRoundTrip, bccRoundTrip.Length, 0, out var bpf, out _)
          && bpf.Cmd == 0x0F,
          "BCC-mode frame round-trips");
    Check(!Df1FrameCodec.TryParseFrame(profile, cfg, bccRoundTrip, bccRoundTrip.Length, 0, out _, out _),
          "CRC-mode parser rejects a BCC frame");

    // Session over the simulated PLC: typed-logical read and write words.
    var plc = new Df1SimulatedPlc(profile);
    plc.Seed(7, 0, new short[] { 10, 20, 30, 40 });
    using (var st = new SimulatedTransport(cfg, plc))
    {
        using var session = new Df1Session(profile, cfg, st);
        session.Connect();
        short[] read = session.ReadWords(7, 0, 4);
        Check(read.SequenceEqual(new short[] { 10, 20, 30, 40 }), "simulated read returns seeded words");
        session.WriteWords(7, 0, new short[] { -1, 2, -3, 4 });
        short[] read2 = session.ReadWords(7, 0, 4);
        Check(read2.SequenceEqual(new short[] { -1, 2, -3, 4 }), "simulated write then read round-trips");
    }

    // Retry on DLE NAK, then success.
    using (var nakTransport = new FaultyTransport(cfg, plc, nakFirst: true))
    {
        using var session = new Df1Session(profile, cfg, nakTransport);
        session.Connect();
        short[] read = session.ReadWords(7, 0, 2);
        Check(read.SequenceEqual(new short[] { -1, 2 }) && nakTransport.ReadsAfterNak == 1,
              "session retries once after a DLE NAK and then succeeds",
              $"read=[{string.Join(",", read)}] readsAfterNak={nakTransport.ReadsAfterNak} trace={string.Join(" | ", nakTransport.Trace)}");
    }

    // Retries exhausted -> CommException.
    using (var deadTransport = new FaultyTransport(cfg, plc, nakFirst: false))
    {
        using var session = new Df1Session(profile, cfg, deadTransport);
        session.Connect();
        bool threw = false;
        try { session.ReadWords(7, 0, 2); }
        catch (CommException) { threw = true; }
        Check(threw && deadTransport.ReadCount == cfg.MaxDf1Retries + 1,
              "timeouts exhaust MaxDf1Retries+1 attempts then throw", $"reads={deadTransport.ReadCount}");
    }

    // Gate: the RM516-verified profile connects without override; a synthetic unverified
    // profile still refuses real-ish transports unless the override is explicit.
    // (StubTransport stands in for SerialTransport: the smoke TFM is plain net8.0 where
    // System.IO.Ports throws PlatformNotSupportedException by design; the App is net8.0-windows.)
    using (var stub = new StubTransport())
    using (var verifiedSession = new Df1Session(profile, cfg, stub))
    {
        verifiedSession.Connect();
        Check(verifiedSession.IsConnected && !verifiedSession.Description.Contains("UNVERIFIED"),
              "verified profile connects without override and is not labelled");
    }
    using (var stub2 = new StubTransport())
    using (var gated = new Df1Session(new Df1WireProfile { Verified = false }, cfg, stub2))
    {
        bool threw = false;
        try { gated.Connect(); }
        catch (NotSupportedException) { threw = true; }
        Check(threw, "unverified profile refuses real-port connect without override");
    }
    using (var stub3 = new StubTransport())
    using (var over = new Df1Session(new Df1WireProfile { Verified = false }, cfg, stub3))
    {
        over.Connect(allowUnverified: true);
        Check(over.IsConnected && over.Description.Contains("UNVERIFIED"),
              "override connects and labels the session unverified");
    }

    static bool ContainsDlePair(byte[] buf, byte dle)
    {
        for (int i = 0; i + 1 < buf.Length; i++)
            if (buf[i] == dle && buf[i + 1] == dle) return true;
        return false;
    }
}

// ============================================================================
Section("EtherNet/IP encapsulation + TCP transport (loopback)");
{
    // Header codec round-trip.
    byte[] payload = { 1, 2, 3, 4 };
    byte[] wire = CipEncapsulation.Build(CipEncapsulation.SendRRData, 0x1234, 0, payload);
    Check(wire.Length == CipEncapsulation.HeaderSize + payload.Length, "encapsulation frame length");
    Check(CipEncapsulation.TryParseHeader(wire, wire.Length, out ushort cmd, out ushort len,
              out uint session, out uint status)
          && cmd == CipEncapsulation.SendRRData && len == payload.Length
          && session == 0x1234 && status == 0,
          "encapsulation header round-trips");
    Check(!CipEncapsulation.TryParseHeader(wire, 10, out _, out _, out _, out _),
          "short buffer rejected");

    // TcpTransport over real loopback TCP: write an encapsulated request, read the echo back.
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    var echoTask = System.Threading.Tasks.Task.Run(() =>
    {
        using System.Net.Sockets.TcpClient client = listener.AcceptTcpClient();
        using System.Net.Sockets.NetworkStream stream = client.GetStream();
        var buf = new byte[256];
        int n = stream.Read(buf, 0, buf.Length);
        stream.Write(buf, 0, n);
    });

    var cfg = new CipDriverConfig { HostName = "127.0.0.1", Port = port, TimeoutMs = 2000 };
    using (var transport = new TcpTransport(cfg))
    {
        transport.Open();
        Check(transport.IsOpen, "TCP transport opens to loopback listener");
        byte[] request = CipEncapsulation.Build(CipEncapsulation.SendRRData, 7, 0, payload);
        transport.Write(request);
        var buf = new byte[256];
        int n = transport.Read(buf, 0, buf.Length, 2000);
        Check(n == request.Length
              && CipEncapsulation.TryParseHeader(buf, n, out ushort ecmd, out ushort elen,
                  out uint esession, out _)
              && ecmd == CipEncapsulation.SendRRData && elen == payload.Length && esession == 7
              && buf[CipEncapsulation.HeaderSize] == payload[0],
              "TCP transport round-trips an encapsulated frame");
        transport.Close();
    }
    listener.Stop();
    echoTask.Wait(2000);
}

// ============================================================================
Section("EtherNet/IP CIP message layer (PCCC over SendRRData, loopback)");
{
    // Command codes pinned to ODVA Vol 2 Table 2-4.2 (the draft's recalled 0x0064 was wrong).
    Check(CipEncapsulation.SendRRData == 0x006F && CipEncapsulation.SendUnitData == 0x0070
          && CipEncapsulation.RegisterSession == 0x0065 && CipEncapsulation.UnRegisterSession == 0x0066
          && CipEncapsulation.ListInterfaces == 0x0064,
          "encapsulation command codes match Vol 2 Table 2-4.2");

    // Common packet format round-trip.
    byte[] cipMsg = { 0x4B, 1, 2, 3 };
    byte[] cpf = CipCpf.BuildUnconnected(cipMsg);
    Check(cpf.Length == 6 + 2 + 4 + 4 + cipMsg.Length
          && CipCpf.TryParseUnconnected(cpf, cpf.Length, out byte[] parsed)
          && parsed.SequenceEqual(cipMsg),
          "CPF wraps and unwraps an unconnected CIP message");

    // Execute PCCC read request layout: service 4B, path size 2, path 20 67 24 01, requester
    // 07 3D F3 45 43 50 21, PCCC 0F 00 tnsLE A2, transfer size, then file/type/element/sub.
    byte[] readReq = CipPccc.BuildReadRequest(1, 7, 0, 4);
    byte[] expectedRead = {
        0x4B, 0x02, 0x20, 0x67, 0x24, 0x01, 0x07, 0x3D, 0xF3, 0x45, 0x43, 0x50, 0x21,
        0x0F, 0x00, 0x01, 0x00, 0xA2, 0x04, 0x07, 0x89, 0x00, 0x00 };
    Check(readReq.SequenceEqual(expectedRead), "Execute PCCC read request matches the verified layout",
          $"got [{BitConverter.ToString(readReq)}]");

    // Address fields over 254 use 0xFF + 16-bit LE.
    byte[] wideReq = CipPccc.BuildReadRequest(2, 7, 300, 2);
    Check(wideReq.Length == expectedRead.Length + 2 && wideReq[^6] == 0x07 && wideReq[^5] == 0x89
          && wideReq[^4] == 0xFF && wideReq[^3] == 0x2C && wideReq[^2] == 0x01 && wideReq[^1] == 0x00,
          "wide address field encodes as FF + 16-bit LE", $"tail [{BitConverter.ToString(wideReq[^8..])}]");

    // Session over the simulated target: register, read, write, read.
    var plc = new CipSimulatedPlc();
    plc.Seed(7, 0, new short[] { 10, 20, 30, 40 });
    var cfg = new CipDriverConfig { HostName = "sim", Port = 44818, TimeoutMs = 500 };
    using (var transport = new CipLoopbackTransport(plc))
    using (var session = new CipSession(cfg, transport))
    {
        session.Connect();
        Check(session.IsConnected, "session registers an encapsulation session");
        short[] read = session.ReadWords(7, 0, 4);
        Check(read.SequenceEqual(new short[] { 10, 20, 30, 40 }), "CIP read returns seeded words");
        session.WriteWords(7, 0, new short[] { -1, 2, -3, 4 });
        short[] read2 = session.ReadWords(7, 0, 4);
        Check(read2.SequenceEqual(new short[] { -1, 2, -3, 4 }), "CIP write then read round-trips");
        bool threw = false;
        try { session.ReadWords(9, 0, 2); }
        catch (CommException) { threw = true; }
        Check(threw, "read of an unknown file raises CommException");
    }

    Check(CipProtocol.Verified && CipProtocol.PendingHardwareConfirmation.Count > 0,
          "CIP profile carries provenance and pending-hardware notes");
}

// ============================================================================
Section("RSLogix-500-compatible CPU catalog + wide DF1 addresses");
{
    var names = PlcCatalog.Models.Select(m => m.Name).ToList();
    string[] expected =
    {
        "SLC 500", "SLC 5/01", "SLC 5/02", "SLC 5/03", "SLC 5/04", "SLC 505",
        "MicroLogix 1000", "MicroLogix 1100", "MicroLogix 1200",
        "MicroLogix 1400", "MicroLogix 1500",
    };
    Check(expected.All(n => names.Contains(n)), "catalog covers every RSLogix-500-era CPU family",
          $"missing: {string.Join(", ", expected.Except(names))}");

    var slc501 = PlcCatalog.ByName("SLC 5/01");
    var slc503 = PlcCatalog.ByName("SLC 5/03");
    var slc500 = PlcCatalog.ByName("SLC 500");
    Check(slc501 is { TypedLogicalReadMaxBytes: 82, TypedLogicalWriteMaxBytes: 82 }
          && slc503 is { TypedLogicalReadMaxBytes: 236, TypedLogicalWriteMaxBytes: 234 }
          && slc500 is { TypedLogicalReadMaxBytes: null },
          "typed-logical DATA limits match RM516 7-17/7-18 (82 / 236+234 / unstated)");
    Check(slc503!.Dh485Channel0 && !slc501!.Dh485Channel0,
          "channel-0 DH-485 flag follows RM516 1-6 (5/03+ yes, 5/01 no)");

    Check(PlcFileType.Integer == 0x89 && PlcFileType.Status == 0x84 && PlcFileType.Bcd == 0x8F
          && PlcFileType.IsValid(0x89) && !PlcFileType.IsValid(0x83) && !PlcFileType.IsValid(0x90),
          "file-type codes match RM516 7-17 table");

    Check(PlcCatalog.IdentifyFamilyFromProductName("1763-L16BWB") == PlcFamily.MicroLogix
          && PlcCatalog.IdentifyFamilyFromProductName("1747-L543") == PlcFamily.Slc500
          && PlcCatalog.IdentifyFamilyFromProductName("1761-NET-ENI") == null
          && PlcCatalog.IdentifyFamilyFromProductName("1756-L71") == null,
          "identification prefixes follow the libplctag table");

    // Wide address fields (RM516: 0xFF + 16-bit LE above 254) round-trip through the DF1 link.
    var profile = Df1WireProfile.TestProfile();
    var cfg = new DriverConfig { StationAddress = 0, MaxDf1Retries = 1, ResponseTimeoutMs = 200 };
    var plc = new Df1SimulatedPlc(profile);
    plc.Seed(300, 5, new short[] { 11, 22 });
    plc.Seed(7, 300, new short[] { -3, 44 });
    using (var st = new SimulatedTransport(cfg, plc))
    {
        using var session = new Df1Session(profile, cfg, st);
        session.Connect();
        Check(session.ReadWords(300, 5, 2).SequenceEqual(new short[] { 11, 22 }),
              "wide file number round-trips");
        Check(session.ReadWords(7, 300, 2).SequenceEqual(new short[] { -3, 44 }),
              "wide element number round-trips");
        session.WriteWords(300, 5, new short[] { 99, -99 });
        Check(session.ReadWords(300, 5, 2).SequenceEqual(new short[] { 99, -99 }),
              "wide-address write round-trips");
    }
}

// ============================================================================
Section("Editor productivity layer: snapshot/undo, search, cross-reference, clipboard");
{
    // A representative program: two rungs, a branch group, comments, a timer.
    var prog = new LadderProgram { Name = "LAD2", Comment = "main" };
    var r0 = new Rung(0, "start motor");
    r0.Add(Ins("XIC", "B3:0/0"));
    r0.Add(Ins("OTE", "B3:0/1"));
    var r1 = new Rung(1, "");
    r1.Elements.Add(RungElement.Bst());
    r1.Add(Ins("XIC", "N7:5"));
    r1.Elements.Add(RungElement.Nxb());
    r1.Add(Ins("TON", "T4:0", ".1", "100"));
    r1.Elements.Add(RungElement.Bnd());
    prog.Rungs.Add(r0);
    prog.Rungs.Add(r1);

    // -- Snapshot captures structure by value.
    var snap = LadderSnapshot.Capture(prog);
    Check(snap.Rungs.Count == 2 && snap.Rungs[0].Comment == "start motor"
          && snap.Rungs[1].Elements.Count == 5,
          "snapshot captures rungs, comments and branch tokens",
          $"rungs={snap.Rungs.Count}");
    Check(snap.Rungs[1].Elements[3].Mnemonic == "TON"
          && snap.Rungs[1].Elements[3].Operands.SequenceEqual(new[] { "T4:0", ".1", "100" }),
          "snapshot captures instruction mnemonic + operands");

    // Mutate the program, then restore — the captured structure must come back exactly.
    r0.Add(Ins("XIO", "B3:0/2"));
    r1.Comment = "changed";
    prog.Rungs.RemoveAt(0);
    snap.Restore(prog);
    Check(prog.Rungs.Count == 2
          && prog.Rungs[0].Comment == "start motor"
          && prog.Rungs[0].Elements.Count == 2
          && prog.Rungs[1].Comment == ""
          && prog.Rungs[1].Elements.Count == 5,
          "restore rebuilds the captured structure in place");
    Check(prog.Rungs[0].Elements[0].Instruction!.Def.Mnemonic == "XIC"
          && prog.Rungs[0].Elements[0].Instruction!.Operand(0) == "B3:0/0",
          "restored instruction keeps its def and operands");

    // Signature is stable for identical structure and change-sensitive.
    var sigA = LadderSnapshot.Capture(prog).Signature();
    var sigB = LadderSnapshot.Capture(prog).Signature();
    prog.Rungs[0].Add(Ins("OTE", "B3:0/3"));
    var sigC = LadderSnapshot.Capture(prog).Signature();
    Check(sigA == sigB && sigA != sigC, "snapshot signature is stable and change-sensitive");

    // -- Undo manager: record → undo → redo round-trips the model.
    var undo = new LadderUndoManager();
    undo.Bind(() => LadderSnapshot.Capture(prog), s => s.Restore(prog));
    var before = LadderSnapshot.Capture(prog);
    prog.Rungs[0].Add(Ins("OTE", "B3:0/9"));
    undo.Record(before);
    Check(undo.CanUndo && !undo.CanRedo, "record enables undo and clears redo");
    undo.Undo();
    Check(!prog.Rungs[0].Elements.Any(e => e.Instruction?.Operand(0) == "B3:0/9") && undo.CanRedo,
          "undo reverts the edit");
    undo.Redo();
    Check(prog.Rungs[0].Elements.Any(e => e.Instruction?.Operand(0) == "B3:0/9") && undo.CanUndo,
          "redo reapplies the edit");

    // -- Search: operand, mnemonic, comment, and absence.
    var matches = LadderSearch.Find(new[] { prog }, "B3:0/0", SearchScope.All);
    Check(matches.Count == 1 && matches[0].Field == SearchField.Operand && matches[0].RungIndex == 0,
          "search finds an operand match", $"count={matches.Count}");
    matches = LadderSearch.Find(new[] { prog }, "TON", SearchScope.Instructions);
    Check(matches.Count == 1 && matches[0].Field == SearchField.Mnemonic,
          "search finds a mnemonic match");
    matches = LadderSearch.Find(new[] { prog }, "start motor", SearchScope.Comments);
    Check(matches.Count == 1 && matches[0].Field == SearchField.RungComment,
          "search finds a rung-comment match");
    Check(LadderSearch.Find(new[] { prog }, "zzz-not-present", SearchScope.All).Count == 0,
          "search returns nothing for absent text");

    // -- Replace rewrites operand text.
    int replaced = LadderSearch.ReplaceOperands(new[] { prog }, "B3:0/9", "B3:0/8");
    Check(replaced == 1 && prog.Rungs[0].Elements.Any(e => e.Instruction?.Operand(0) == "B3:0/8"),
          "replace rewrites the operand");

    // -- Cross-reference extracts addresses and their locations.
    var xref = CrossReference.Build(new[] { prog });
    var n7 = xref.FirstOrDefault(e => e.Address == "N7:5");
    Check(n7 is not null && n7.Count == 1 && n7.Usages[0].RungIndex == 1,
          "cross-reference maps N7:5 to its use", $"found={n7?.Count}");
    Check(xref.FirstOrDefault(e => e.Address == "T4:0") is not null,
          "cross-reference extracts T4:0 from a timer operand");

    // -- Clipboard: copy is a deep clone; paste inserts an independent copy.
    LadderClipboard.Copy(prog.Rungs, 0, 1);
    Check(LadderClipboard.HasContents && LadderClipboard.Count == 1, "clipboard holds the copied rung");
    int rungsBefore = prog.Rungs.Count;
    int pasted = LadderClipboard.Paste(prog, prog.Rungs.Count);
    Check(pasted == 1 && prog.Rungs.Count == rungsBefore + 1, "paste appends the rung");
    prog.Rungs[^1].Add(Ins("OTE", "B3:0/15"));   // mutate the paste, not the source
    Check(!prog.Rungs[0].Elements.Any(e => e.Instruction?.Operand(0) == "B3:0/15"),
          "pasted rung is an independent clone");
    LadderClipboard.Clear();
    Check(!LadderClipboard.HasContents, "clipboard clears");
}

// ============================================================================
Section("Data file management + instruction clipboard");
{
    // -- Resize preserves values up to the smaller size and zero-fills growth.
    var f = new DataFile("N", 7, 3);
    f.SetWord(0, 0, 10); f.SetWord(1, 0, 20); f.SetWord(2, 0, 30);
    f.Resize(5);
    Check(f.ElementCount == 5 && f.GetWord(0, 0) == 10 && f.GetWord(1, 0) == 20
          && f.GetWord(2, 0) == 30 && f.GetWord(3, 0) == 0,
          "resize grow preserves values and zero-fills");
    f.Resize(2);
    Check(f.ElementCount == 2 && f.GetWord(0, 0) == 10 && f.GetWord(1, 0) == 20,
          "resize shrink keeps leading values");
    bool threw = false;
    try { f.Resize(-1); } catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "resize rejects a negative size");

    // -- Data model create + remove.
    var model = DataModel.CreateForProcessor(ProcessorType.ML1200);
    int before = model.Files.Count;
    model.GetOrCreateFile("N", 20, 4);   // N20 is never a default table (defaults stop at N11)
    Check(model.FindFile("N20") is not null && model.Files.Count == before + 1, "data model creates a file");
    model.RemoveFile("N20");
    Check(model.FindFile("N20") is null, "data model removes a file");

    // -- Instruction clipboard: copies are independent of the source and of each other.
    var inst = Ins("OTE", "B3:0/0");
    LadderClipboard.CopyInstruction(inst);
    Check(LadderClipboard.HasInstruction, "instruction clipboard holds a copy");
    var clone = LadderClipboard.GetInstructionClone();
    clone!.Operands[0] = "B3:0/5";
    Check(inst.Operand(0) == "B3:0/0" && LadderClipboard.GetInstructionClone()!.Operand(0) == "B3:0/0",
          "instruction clipboard clones are independent");
    LadderClipboard.ClearInstruction();
    Check(!LadderClipboard.HasInstruction, "instruction clipboard clears");
}

// ============================================================================
Section("ASCII data file exchange");
{
    // -- word file round-trip.
    var n7 = new DataFile("N", 7, 4);
    n7.SetWord(0, 0, 10); n7.SetWord(1, 0, 20); n7.SetWord(3, 0, 65535);
    string txt = AsciiDataFile.Export(n7);
    var n7b = new DataFile("N", 7, 4);
    int applied = AsciiDataFile.Import(n7b, txt);
    Check(applied == 4 && n7b.GetWord(0) == 10 && n7b.GetWord(1) == 20 && n7b.GetWord(3) == 65535,
          "ASCII word round-trip preserves values");

    // -- bit file round-trip.
    var b3 = new DataFile("B", 3, 2, 1, true);
    b3.SetBit(0, 3, true); b3.SetBit(1, 15, true);
    string btxt = AsciiDataFile.Export(b3);
    var b3b = new DataFile("B", 3, 2, 1, true);
    int bApplied = AsciiDataFile.Import(b3b, btxt);
    Check(bApplied == 32 && b3b.GetBit(0, 3) && b3b.GetBit(1, 15) && !b3b.GetBit(0, 0),
          "ASCII bit round-trip preserves bits");

    // -- comments and blanks are ignored.
    int c = AsciiDataFile.Import(n7b, "# header\n\nN7:0 99\n");
    Check(c == 1 && n7b.GetWord(0) == 99, "ASCII import skips comments and blanks");

    // -- malformed input is rejected.
    bool threw = false;
    try { AsciiDataFile.Import(n7b, "N7:0 notanumber\n"); } catch (FormatException) { threw = true; }
    Check(threw, "ASCII import rejects a bad value");

    // -- multi-word (timer) files are refused.
    bool notSup = false;
    try { AsciiDataFile.Export(new DataFile("T", 4, 2, 3)); } catch (NotSupportedException) { notSup = true; }
    Check(notSup, "ASCII export rejects a multi-word (timer) file");
}

// ============================================================================
Section("Program management (add / rename / delete)");
{
    var proj = NewProject();
    Check(proj.Programs.Count == 1 && proj.MainProgram.Name == "LAD2", "new project has one main program");

    var sbr = proj.AddProgram("LAD1");
    Check(proj.Programs.Count == 2 && !sbr.IsMain, "add program creates a subroutine");

    bool dup = false;
    try { proj.AddProgram("LAD1"); } catch (InvalidOperationException) { dup = true; }
    Check(dup, "duplicate program name refused");

    bool reserved = false;
    try { proj.AddProgram("LAD2"); } catch (InvalidOperationException) { reserved = true; }
    Check(reserved, "reserved main name refused for a new program");

    proj.RenameProgram(sbr, "LAD3");
    Check(sbr.Name == "LAD3", "rename subroutine works");

    bool mainRename = false;
    try { proj.RenameProgram(proj.MainProgram, "X"); } catch (InvalidOperationException) { mainRename = true; }
    Check(mainRename, "main program cannot be renamed");

    proj.RemoveProgram(sbr);
    Check(proj.Programs.Count == 1, "delete subroutine works");

    bool mainDel = false;
    try { proj.RemoveProgram(proj.MainProgram); } catch (InvalidOperationException) { mainDel = true; }
    Check(mainDel, "main program cannot be deleted");
}

// ============================================================================
Section("Indexed and indirect addressing (help 199356 / 199357)");
{
    // -- parsing: '#' marks indexed; brackets carry substitute addresses.
    Check(Address.TryParse("#N7:2", out var idx) && idx.IsIndexed && idx.Element == 2
          && idx.ToString() == "#N7:2",
          "indexed parse keeps '#' and the base element");
    Check(Address.TryParse("B3:[N7:1]/[N7:12]", out var ind) && ind.IsBit
          && ind.ElementSub is not null && ind.BitSub is not null,
          "indirect parse captures element and bit substitutes");
    Check(Address.TryParse("N7:2", out var plain) && !plain.IsIndexed && plain.ElementSub is null,
          "plain parse unchanged");

    var p = NewProject();
    SetWord(p, "N7:7", 4242);
    SetWord(p, "S:24", 5);
    Check(GetWord(p, "#N7:2") == 4242, "indexed read applies the S:24 offset");
    SetWord(p, "#N7:2", 99);
    Check(GetWord(p, "N7:7") == 99, "indexed write lands on the offset element");
    SetWord(p, "N7:2", 111);
    SetWord(p, "S:24", 65536 - 5);   // -5 interpreted as signed 16-bit
    Check(GetWord(p, "#N7:7") == 111, "negative index reads below the base element");

    // -- indirect: substitutes supply element/bit numbers at access time.
    SetWord(p, "N7:1", 3);
    SetWord(p, "N7:3", 777);
    Check(GetWord(p, "N7:[N7:1]") == 777, "indirect element substitutes N7:3");
    SetBit(p, "B3:3/2", true);
    SetBit(p, "B3:0/2", true);
    SetWord(p, "N7:12", 2);
    Check(GetBit(p, "B3:0/[N7:12]"), "indirect bit substitutes bit 2");
    Check(GetBit(p, "B3:[N7:1]/[N7:12]"), "full indirect address reads the substituted element/bit");

    SetWord(p, "N7:1", 5000);
    bool threw = false;
    try { GetWord(p, "N7:[N7:1]"); } catch (ArgumentOutOfRangeException) { threw = true; }
    Check(threw, "out-of-range indirect element throws");

    // -- scan integration: an OTE drives the indirect address.
    var p2 = NewProject();
    p2.MainProgram.Rungs.Add(MkRung(0, Ins("XIC", "I:0/0"), Ins("OTE", "N7:[N7:1]")));
    var sc = NewScanner(p2);
    SetWord(p2, "N7:1", 4);
    SetBit(p2, "I:0/0", true);
    sc.ScanOnce();
    Check(GetWord(p2, "N7:4") != 0, "scan drives an indirect OTE");
}

// ============================================================================
Section("SLC 500 catalog + program-file caps");
{
    Check(ProcessorType.All.Count == 11 && ProcessorType.ByModel(ProcessorModel.SLC503).Name == "SLC 5/03",
          "catalog lists the SLC 500 series");
    Check(!ProcessorType.SLC501_1K.SupportsIndexed && !ProcessorType.SLC501_1K.SupportsIndirect,
          "SLC 5/01 lacks indexed + indirect (help 199356/199357)");
    Check(ProcessorType.SLC502.SupportsIndexed && !ProcessorType.SLC502.SupportsIndirect,
          "SLC 5/02 has indexed but not indirect");
    Check(ProcessorType.SLC503.SupportsIndexed && ProcessorType.SLC503.SupportsIndirect,
          "SLC 5/03 has both");
    Check(!ProcessorType.ML1000.SupportsIndirect && ProcessorType.ML1000.MaxProgramFiles == 16,
          "MicroLogix 1000 capability flags (help 199327/199357)");

    var ml1000 = new Project(ProcessorType.ML1000);
    for (int i = 0; i < 15; i++) ml1000.AddProgram($"SUB{i}");   // main + 15 = 16 files
    bool capped = false;
    try { ml1000.AddProgram("SUB99"); } catch (InvalidOperationException) { capped = true; }
    Check(ml1000.Programs.Count == 16 && capped, "program-file cap enforced (help 199327)");
}

// ============================================================================
Section("Program verification (offline checks)");
{
    Check(ProgramVerifier.Verify(NewProject()).Count == 0, "clean project verifies");

    var p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("XIC", "Z9:0")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Severity == VerifySeverity.Error && i.Message.Contains("unknown data file")),
          "unknown data file is an error");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("XIC", "N7:500")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("out of range")), "out-of-range element is an error");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("JMP", "7")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("undefined label")), "JMP to undefined label is an error");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("JMP", "3")));
    p.Programs[0].Rungs.Add(MkRung(2, Ins("LBL", "3")));
    Check(ProgramVerifier.Verify(p).Count == 0, "paired JMP/LBL verifies clean");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("LBL", "4")));
    p.Programs[0].Rungs.Add(MkRung(2, Ins("LBL", "4")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("Duplicate label")), "duplicate label is an error");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("JSR", "3")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("missing subroutine")), "JSR to missing subroutine is an error");

    p = NewProject();
    p.AddProgram("SBR3");
    p.Programs[0].Rungs.Add(MkRung(1, Ins("JSR", "3")));
    Check(!ProgramVerifier.Verify(p).Any(i => i.Message.Contains("missing subroutine")), "JSR to existing subroutine verifies clean");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("XIC", "#T4:0")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Severity == VerifySeverity.Warning && i.Message.Contains("multi-word")),
          "indexed on timer file is a warning");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("OTE", "B3:[Z9:0]")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("unknown data file")), "indirect substitute file is checked");

    p = NewProject();
    p.Programs[0].Rungs.Add(MkRung(1, Ins("XIC", "I:2/0")));
    Check(ProgramVerifier.Verify(p).Any(i => i.Message.Contains("expansion slot")), "expansion I/O slot is a warning");
}

// ============================================================================
Section("Symbol / description database");
{
    var p = NewProject();
    Check(p.Symbols.Set("N7:2", "Conveyor run request"), "symbol set accepts a plain address");
    Check(p.Symbols.Set(" n7:2 ", "Conveyor run request v2"), "symbol set normalises case/whitespace");
    Check(p.Symbols.Describe("N7:2") == "Conveyor run request v2", "symbol describe after update");
    Check(p.Symbols.Set("B3:0/4", "Home sensor"), "symbol set accepts a bit address");
    Check(p.Symbols.Describe("B3:0/4") == "Home sensor", "bit address described");
    Check(!p.Symbols.Set("not an address", "x"), "symbol set rejects non-address");
    Check(p.Symbols.Set("N7:2", ""), "empty description deletes entry");
    Check(p.Symbols.Describe("N7:2") is null, "deleted symbol no longer described");

    var path = Path.Combine(Path.GetTempPath(), $"olx-sym-{Guid.NewGuid():N}.olx");
    ProjectStore.Save(p, path);
    var q = ProjectStore.Load(path);
    Check(q.Symbols.Describe("B3:0/4") == "Home sensor", "symbols survive save/load");
    Check(q.Symbols.Entries.Count == 1, "deleted symbol stays deleted");
    File.Delete(path);

    var p2 = NewProject();
    int changes = 0;
    p2.Symbols.Changed += (_, _) => changes++;
    p2.Symbols.Set("N7:0", "a");
    p2.Symbols.Remove("N7:0");
    Check(changes == 2, "Changed event fires on set/remove");
}

// ============================================================================
Section("Radix format/parse (data-table display)");
{
    Check(Radix.Format(255, WordRadix.Dec) == "255", "dec format");
    Check(Radix.Format(255, WordRadix.Hex) == "00FF", "hex format zero-padded");
    Check(Radix.Format(-1, WordRadix.Hex) == "FFFF", "hex shows the 16-bit pattern");
    Check(Radix.Format(5, WordRadix.Bin) == "0000000000000101", "bin format is 16 bits");
    Check(Radix.TryParse("FF", WordRadix.Hex, out var h) && h == 255, "hex parse");
    Check(Radix.TryParse("1010", WordRadix.Bin, out var b) && b == 10, "bin parse");
    Check(Radix.TryParse("-32768", WordRadix.Dec, out var n) && n == -32768, "dec signed parse");
    Check(!Radix.TryParse("GG", WordRadix.Hex, out _), "bad hex rejected");
    Check(!Radix.TryParse("102", WordRadix.Bin, out _), "non-binary digit rejected");
    Check(!Radix.TryParse("70000", WordRadix.Hex, out _), "hex out of range rejected");
    Check(Radix.TryParse("65535", WordRadix.Dec, out var mx) && mx == 65535, "dec max accepted");
}

// ============================================================================
Section("Logic trace (scan-time rung history)");
{
    var p = NewProject();
    var sc = NewScanner(p);
    p.MainProgram.Rungs.Add(MkRung(1, Ins("XIC", "N7:0")));

    sc.TraceEnabled = true;
    sc.ScanOnce();
    Check(sc.TraceLog.Count == 1 && sc.TraceLog[0].Program == "LAD2"
          && sc.TraceLog[0].Rung == 1 && !sc.TraceLog[0].True,
          "trace records a false rung");

    SetWord(p, "N7:0", 1);
    sc.ScanOnce();
    Check(sc.TraceLog.Count == 2 && sc.TraceLog[^1].True, "trace records a true rung");

    sc.TraceEnabled = false;
    sc.ScanOnce();
    Check(sc.TraceLog.Count == 2, "trace stops when disabled");

    sc.ClearTrace();
    Check(sc.TraceLog.Count == 0, "ClearTrace empties the log");
}

// ============================================================================
Section("Program text + page title");
{
    var p = NewProject();
    p.MainProgram.Title = "Conveyor logic";
    p.MainProgram.Rungs.Add(MkRung(1, Ins("XIC", "N7:0"), "BST",
        Ins("XIC", "B3:0/1"), "NXB", Ins("XIC", "B3:0/2"), "BND", Ins("OTE", "B3:0/0")));

    var text = ProgramText.FormatProgram(p.MainProgram);
    Check(text.Contains("Rung 1:") && text.Contains("XIC N7:0") && text.Contains("BST")
          && text.Contains("NXB") && text.Contains("BND") && text.Contains("OTE B3:0/0"),
          "program text lists rungs, branches and operands");

    var header = ProgramText.FormatHeader("P", "MicroLogix 1200", p.MainProgram, new DateTime(2026, 1, 2, 3, 4, 0));
    Check(header[2].Contains("Conveyor logic"), "header includes the page title");

    p.MainProgram.Title = "";
    header = ProgramText.FormatHeader("P", "X", p.MainProgram, DateTime.Now);
    Check(!header[2].Contains("—"), "header without a title shows the file only");

    var path = Path.Combine(Path.GetTempPath(), $"olx-title-{Guid.NewGuid():N}.olx");
    p.MainProgram.Title = "Persisted title";
    ProjectStore.Save(p, path);
    var q = ProjectStore.Load(path);
    Check(q.MainProgram.Title == "Persisted title", "program title survives save/load");
    File.Delete(path);
}

// ============================================================================
Section("ASCII symbol exchange");
{
    var s = new SymbolStore();
    s.Set("N7:2", "Conveyor run request");
    s.Set("B3:0/4", "Home sensor");
    var text = AsciiSymbols.Export(s);
    var s2 = new SymbolStore();
    Check(AsciiSymbols.Import(s2, text) == 2, "ascii symbols import applies entries");
    Check(s2.Describe("N7:2") == "Conveyor run request" && s2.Describe("B3:0/4") == "Home sensor",
          "ascii symbols round-trip descriptions");

    Check(AsciiSymbols.Import(s2, "# comment\n\nN7:3 multi word desc here\n") == 1,
          "comments/blank lines skipped");
    Check(s2.Describe("N7:3") == "multi word desc here", "description keeps inner spaces");

    bool threw = false;
    try { AsciiSymbols.Import(s2, "not an address desc"); } catch (FormatException) { threw = true; }
    Check(threw, "invalid address line throws FormatException");
}

// ============================================================================
Console.WriteLine();
Console.WriteLine($"RESULT: {passed} passed, {failed} failed");
if (failed > 0)
{
    Console.WriteLine("Failed tests:");
    foreach (var f in failures) Console.WriteLine($"  - {f}");
}
return failed == 0 ? 0 : 1;

/// <summary>Test transport: delegates writes to a simulated PLC but injects link faults on
/// the read side — a single NAK (nakFirst: true) or permanent silence (false) — to exercise
/// the session's retry and exhaustion paths.</summary>
sealed class FaultyTransport : ICommTransport
{
    private readonly SimulatedTransport _inner;
    private readonly bool _nakFirst;
    private readonly byte[] _nak;
    public int ReadCount { get; private set; }
    public int ReadsAfterNak { get; private set; }
    private bool _nakSent;

    public FaultyTransport(DriverConfig cfg, Df1SimulatedPlc plc, bool nakFirst)
    {
        _inner = new SimulatedTransport(cfg, plc);
        _nakFirst = nakFirst;
        _nak = new byte[] { 0x10, 0x15 };   // DLE NAK (RM516 ch. 4)
        _inner.Open();
    }

    public string Description => "faulty test transport";
    public bool IsOpen => _inner.IsOpen;
    public void Open() => _inner.Open();
    public void Close() => _inner.Close();

    public List<string> Trace { get; } = new();

    public int Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        ReadCount++;
        if (!_nakFirst)
            return 0;   // permanent silence: the session must exhaust its retries
        if (!_nakSent)
        {
            // A NAK on a real link means the request was rejected and nothing is pending;
            // drop the simulated response for the rejected request so the retry sees one frame.
            _inner.DiscardPending();
            _nakSent = true; _nak.CopyTo(buffer, 0); Trace.Add("nak"); return _nak.Length;
        }
        int n = _inner.Read(buffer, offset, count, timeoutMs);
        ReadsAfterNak++;
        Trace.Add($"n={n} b0={(n > 0 ? buffer[offset].ToString("X2") : "--")}");
        return n;
    }

    public void Write(byte[] data) => _inner.Write(data);
    public void Dispose() => _inner.Dispose();
}

/// <summary>Inert transport stand-in for gate tests (real SerialPort is Windows-TFM-only).</summary>
sealed class StubTransport : ICommTransport
{
    public string Description => "stub";
    public bool IsOpen { get; private set; }
    public void Open() => IsOpen = true;
    public void Close() => IsOpen = false;
    public int Read(byte[] buffer, int offset, int count, int timeoutMs) => 0;
    public void Write(byte[] data) { }
    public void Dispose() { }
}