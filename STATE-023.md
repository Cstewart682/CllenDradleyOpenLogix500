# STATE-023 — Symbol / description database (Tier 1 item 3, final)

Last Tier-1 item from STATE-019. The project now carries a symbol database: addresses mapped to
free-text descriptions, the RSLogix data-table "Description" idea.

## What was coded

**Core — `SymbolStore.cs` (new)**
- `SymbolEntry` (validated address + description) and `SymbolStore` with `Describe`, `Set`,
  `Remove`, `Load` and a `Changed` event.
- Addresses canonicalise through `Address.ToString()`, so `" n7:2 "` and `"N7:2"` are the same
  entry; bit addresses (`B3:0/4`) and qualifiers (`T4:0.ACC`) are accepted. Empty description
  deletes the entry; non-parsing addresses are rejected by `Set`.

**Core — `Project.cs` / `ProjectStore.cs`**
- `Project.Symbols` property; `.olx` now writes `<Symbols><Symbol addr="…">desc</Symbol>…</Symbols>`
  and tolerantly loads it (missing element = pre-symbols file; invalid addresses skipped).

**App**
- `SymbolsForm` (View → **Symbol Table…**): read-only entry list + add/update/delete panel with
  address validation feedback; edits apply live to the store; caller marks the project dirty.
- `DataMonitorControl`: new trailing **Description** column filled from the store for each element
  (`{file}:{element}`); refreshed after the form closes and on file switch.

## Verification
- Build 0W/0E; smoke **258/258** (+11: set/normalise/update, bit address, reject non-address,
  delete-by-empty, save/load round-trip, deleted-stays-deleted, Changed event).
- One build fix during the pass: `DataGridViewColumnCollection.Add` 3-arg overload doesn't exist
  (CS1501) → 2-arg (name, header).
- App launches cleanly (`--demo` screenshot shows the new Description column).

## Notes / next
- **Tier 1 is complete**: indexed/indirect (020), SLC catalog (021), verify results (022),
  symbols DB (023).
- Tier 2 next: radix display, page titles, logic trace, print, quick keys, and the user-noted
  drag-and-drop instruction toolbar (#10).