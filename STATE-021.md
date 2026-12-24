# STATE-021 — SLC 500 CPU catalog + program-file caps (Tier 1 item 2)

Second Tier-1 item from STATE-019. The catalog now covers the SLC 500 series alongside the
MicroLogix family.

## Sourcing (extracted RSLogix help, `ref\msi\...\Help\RSLX500\`)
- **Model families**: help 199635 names the SLC 5/01 in 1K and 4K variants plus 5/02–5/04; the
  status pages name the 5/05. Catalog entries added for all of them.
- **Indexed / indirect availability**: 199356 (indexed: 5/02+) and 199357 (indirect: 5/03 OS302+).
  Encoded as per-model flags; the smoke suite asserts them.
- **Program-file limits**: 199327 — SLC and ML1200/1500 allow 256 program files, ML1000 allows 16
  (main ladder is file 2, subroutines 3–255). Encoded as `ProcessorType.MaxProgramFiles` and
  enforced in `Project.AddProgram` with a clear message.
- **Memory sizes**: only the 5/01 1K/4K figures are stated in the help (199635). The 5/02–5/05
  sizes are **not** in the extracted corpus; they are series-consistent estimates and are flagged
  with `// estimate — not stated in extracted help; verify` comments so a later install/hardware
  pass can confirm or correct them.

## What was coded
- `ProcessorType.cs`: enum renamed `MicroLogixModel` → `ProcessorModel` (member names unchanged, so
  existing `.olx` files still parse); SLC 501_1K/4K, 502, 503, 504, 505 entries; `MaxProgramFiles`;
  capability flags per model; `All` and `ByModel` extended.
- `ProjectStore.cs`: `Enum.TryParse<ProcessorModel>`.
- `Project.AddProgram`: enforces the per-model program-file cap.
- `Project.cs`/`ProcessorType.cs` doc comments carry the help-page provenance.

## Verification
- Build 0W/0E; smoke **236/236** (+6: catalog listing, per-model capability flags, cap enforcement).

## Notes / next
- The UI still creates new projects as MicroLogix 1200; a processor-picker dialog is the natural
  next step to surface the full catalog (not yet coded).
- Remaining Tier 1: symbols/database editor, verify results. Tier 2 follows (radix, page titles,
  logic trace, print, quick keys, drag-and-drop instruction toolbar #10).