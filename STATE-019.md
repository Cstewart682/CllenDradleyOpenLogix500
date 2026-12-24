# STATE-019 — Deep reference audit: complete gap inventory + prioritized coding roadmap

Audit method: walked all 704 lines of the RSLogix Micro 12 help TOC
(`ref\help_toc_RSMicro.txt`) area-by-area and cross-checked each against the actual code
(`ProcessorType.cs`, `Scanner.cs`, `Addressing\`, `DataMonitorControl`, the editing layer, the
STATE-001…018 chain). Verified in code this session: the CPU catalog contains **only MicroLogix
1000–1500** (no SLC entries), `Addressing\` has **no indexed/indirect support**, and there is **no
symbols / page-title / instruction-comment / radix** code anywhere in `src`.

Status key: **D** done · **P** partial · **M** missing · **N/A** out of scope for this tool.

---

## 1. Complete inventory vs the reference

### Project & file management
| Reference feature (help id) | Status |
|---|---|
| Project tree / organizer (215084) · statistics (199776) · program add/rename/delete (199339/215096/199340) | D (015/018) |
| Save / save-as / open / backup project (199338/199782) | D |
| General project information, editable (199332) | P (stats are read-only) |
| Change processor type on a project (199787) | P (catalog done; no change flow) |
| Hide program file (199717) | M |
| Project compare (199331) | M |
| Auto-backup / recovery / compressed backups (199642/199559/204107) | M |
| SLC library import/export (199346/199347) | M |
| Start-up / owner protection (199831/199762) | M (niche) |
| Export to Logix Designer (345189) · VBA (199615) | N/A |

### Ladder editor
| Reference feature | Status |
|---|---|
| Rungs: insert/append/delete/move, branches (199622/199630/212023/199367) | D |
| Instructions + operands, searchable picker (215006) | D |
| Rung comments (199406) · undo/redo (199830/32) · zoom (199299) · cut/copy/paste (199818/19) | D |
| Find/Replace (199566) · cross-ref (199661) · Go To (199716/223) · Goto data table | D |
| Copy rungs between programs (199368) | D (global clipboard) |
| **Indexed addressing (199356)** | **M** |
| **Indirect addressing (199357)** | **M** |
| **Symbols & descriptions (199405/199364) + picker (212021) + drag-from-file (212015)** | **M** |
| Database editor: groups, ASCII/native db import-export, description search (213782 family) | M |
| Page titles (215554) · instruction comments (199403/199694) | M |
| Verify results / program verify (213006 family) | M |
| Logic trace (199732) · single step (199380) | M |
| Quick keys / key mapping (199353/212043) · wildcard search (199570) · quick search (199567) | M |
| Adjust rung offset (199355) | M (niche) |
| Quick print / print view (199606/199825) | M |
| Online edit / edit zones / edit protection (199371/199378) | M (hardware) |

### Data tables & monitoring
| Reference feature | Status |
|---|---|
| Create/delete/resize tables (199541) · ASCII exchange (open format) · monitor page (199542) | D (015/017) |
| Data table monitor w/ status bits + float decode | D |
| Radix switching dec/hex/bin/float/BCD (204425) | M |
| Bit toggle in data file (210708) | P (word edit only) |
| Data file properties incl. protection/labels (199657) | P (size only) |
| Multi-word (T/C) ASCII exchange | M |
| Compare data tables (199587) | M |
| Binary import/export (199877) | M |
| Trends (199579) · histograms (214836) · data log queue (199537) | M |
| Custom graphical/data monitors (209065/214838) · multipoint (214837) · recipe (199581) | M |

### Controllers & channels
| Reference feature | Status |
|---|---|
| MicroLogix 1000–1500 catalog (214367) | D |
| **SLC 5/01–5/05 CPUs (199528 family)** | **M** (stated goal gap) |
| DF1 serial driver (full/half duplex wire layer) | D (untested on HW) |
| EtherNet/IP CIP transport (199417/199422) | D (untested on HW) |
| Channel configuration UI (213002 family) | P (driver params only) |
| I/O configuration: chassis/modules, embedded I/O, power-supply loading (199419/214358/215023/215067) | M (modelable offline) |
| Force tables (215217/199549) | M (hardware-gated) |
| Who Active / system comms (199483/199481) | P (link dialog only) |
| MSG instruction (199746) · routing/pass-thru (199759) | M |
| HSC/PTO/PWM/RTC/BHI/DAT… function files (199531 family) | M |
| Modbus RTU (199453/199753) · DNP3 (199452 family) · DH-485 (199680) | M |
| Controller properties (199411) · S2 status view (199781) · clear memory (199650) · EEPROM (209999/210000) | M |
| Clear processor fault (199551) · Reset Fault | D |
| Passwords / security (213012) | M (niche) |

### Reports
| Cross-Reference (199661) | D |
| Print ladder / reports / report options (199604/199594 family) | M |
| Memory usage report (199823) | P (stats only) |
| Address/symbol report (199634) · instruction-comment report (199728) | M (need symbols/comments) |
| Compare reports (214165 family) | M |

### UI / UX
| Toolbar + status strip | D |
| Drag-and-drop instruction toolbar / palette (199291/199667) · colors/fonts (199302/3) · address display options (199294) | M |
| Window arrange / ActiveX / FactoryTalk / embedded web / source-control utility | N/A |

---

## 2. Prioritized next steps (coding roadmap)

**Tier 1 — language & platform correctness (offline, unit-testable):**
1. **Indexed + indirect addressing** — parse `N7[R6:0]`-style operands and evaluate them in the
   scanner; every address consumer (verify, xref, editor) depends on this.
2. **SLC 500 CPU catalog entries** (5/01, 5/03, 5/04, 5/05) — closes the stated
   "all RSLogix-500-compatible PLCs" goal; memory sizes + default tables.
3. **Symbols & description database** — symbol editor, groups, address/symbol picker, ASCII
   import/export; unlocks symbol search, drag-from-file, symbol reports.
4. **Verify results** — offline validation: unknown data files, out-of-range elements, unpaired
   JMP/LBL, duplicate labels; surface a results window.

**Tier 2 — editor & data depth (offline):**
5. Radix switching + bit-level editing + float/BCD views in the data monitor.
6. Page titles + instruction comments (feeds the database + reports).
7. Logic trace + single-step execution mode in the simulator.
8. Print / print-view (ladder, cross-ref, memory usage).
9. Wildcard + quick search; quick keys.
10. **Drag-and-drop instruction toolbar** (199291/199667): the RSLogix tabbed instruction toolbar
    at the top of the editor — click/drag an instruction onto a rung to place it, with the
    customization dialog for which buttons appear. User-requested 2026-12-24.

**Tier 3 — analysis & monitoring (offline):**
11. Project compare (ladder + tables). 12. Trends/histograms over monitored words.
13. Data log queue. 14. Memory-usage report.
15. I/O configuration model (chassis/module editor + report) — buildable offline now, applied on
    hardware later.

**Tier 4 — online / hardware-gated:**
16. Force tables. 17. Channel-configuration UI (DF1 params, Ethernet/IP, Modbus).
18. MSG instruction. 19. HSC/PTO/PWM/RTC function files. 20. Who Active node browser.
21. Passwords/protection. 22. Clear-memory / EEPROM flows.

**Tier 5 — niche / deferred:** hide program file, adjust rung offset, SLC library files,
device codes, CDM/CGM custom monitors, multipoint & recipe monitors, auto/compressed backups,
edit zones, DH-485 (spec not public), DNP3, source-control utility.

---

## 3. Notes
- Tier 1 items 1–4 are pure logic with no hardware dependency and are directly unit-testable in the
  smoke suite — they are the recommended starting point.
- The SLC catalog entry needs per-model memory sizes and default tables sourced from the MicroLogix
  help pages / install, not guessed; gate with provenance comments per the standing rule.
- I/O configuration (Tier 3 #15) is modelable offline but its *value* (mapping modules to I/O image
  words) only pays off with the hardware session; hence Tier 3, not Tier 1.
- The drag-and-drop instruction toolbar (#10) is queued per the user's 2026-12-24 note; it is
  offline and self-contained, so it slots into Tier 2 once Tier 1 lands.