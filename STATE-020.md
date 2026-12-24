# STATE-020 — Indexed + indirect addressing (Tier 1 item 1)

First Tier-1 item from the STATE-019 roadmap. Both features were sourced from the extracted
RSLogix Micro help (found under `ref\msi\...\Help\RSMicro\` and `...\RSLX500\`), not guessed:

- **Indexed** (help 199356): '#' prefix before the file type (`#N7:2`); the offset lives in status
  word **S:24** and may be negative.
- **Indirect** (help 199357): bracketed substitute addresses — `B3:[N7:1]` takes the element number
  from N7:1; `B3:0/[N7:12]` takes the bit from N7:12; combined form `B3:[N7:1]/[N7:12]`.

## What was coded

**Core — `Addressing\Address.cs`**
- '#' is now semantic (`IsIndexed`), not stripped-and-ignored as before.
- New grammar accepts `[substitute]` tokens in the element and bit positions; substitutes must be
  plain word addresses (no nested '#'/bits, no I/O slot-word combos).
- New properties `IsIndexed`, `ElementSub`, `BitSub` (wrapped in the new reference class
  `AddressSub` — a struct cannot hold `Address?` fields: CS0523 layout cycle).
- `ToString()` reproduces `#` and brackets; equality/hash include the new state.

**Core — `DataModel.cs`**
- New `Resolve(Address)` runs at the top of `GetWord/SetWord/GetBit/SetBit`: substitutes are read
  from their source words, the signed S:24 offset is added for '#', out-of-range indirect bits and
  elements raise clear exceptions. Plain addresses pass through untouched, so nothing else changed.

**Core — `ProcessorType.cs`**
- Status file default size 16 → **26** so S:24 exists (sourced from help 199356).
- New capability flags `SupportsIndexed` (all models) / `SupportsIndirect` (help 199357:
  MicroLogix 1100+; the 1000 is `false`) for the upcoming verify step.

## Verification
- Build 0W/0E; smoke **230/230** (+12): parse/round-trip of '#', element/bit substitutes, indexed
  read/write, negative offset, indirect element/bit/combined, out-of-range throw, and a scan-level
  OTE driving an indirect address.
- Two smoke-setup bugs found and fixed during the pass (wrong element/bit prepared), not model bugs.
- App launches cleanly (`--demo` screenshot).

## Notes / next
- The extracted help corpus also contains the **RSLX500** help tree — the sourcing path for the
  SLC 500 catalog entries (Tier 1 item 2).
- Remaining Tier 1: SLC catalog, symbols/database, verify results. Then Tier 2 (radix, page titles,
  logic trace, print, quick keys, and the user-requested drag-and-drop instruction toolbar, #10).