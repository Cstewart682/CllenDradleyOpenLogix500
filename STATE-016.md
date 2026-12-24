# STATE-016 — Ladder zoom (continuation of STATE-015 §4 item 1)

"Keep going" session. Implemented the top deferred GUI item from STATE-015: **ladder zoom**.

Verification: build **0W/0E**; smoke **206/206** (unchanged — Core-only); runtime screenshots at
100% and 150% (`--demo --shot=… [--zoom=N]`) confirm the ladder scales and the status label tracks.

---

## 1. What was coded

**`LadderCanvas`**
- `_zoom` field (clamped 0.4–3.0) + public `Zoom` property.
- `OnPaint`: `g.ScaleTransform(_zoom, _zoom)` after the scroll translate — all geometry scales.
- `Relayout`: `AutoScrollMinSize` is now the *scaled* on-screen content size.
- `OnMouseDown`: device point → logical point now divides by `_zoom` (hit-testing stays correct).
- `ScrollRungIntoView`: scroll target and max are scaled by `_zoom`.
- `ZoomIn / ZoomOut / ZoomReset / SetZoom`, a `ZoomChanged` event, and `OnMouseWheel`
  (Ctrl+wheel zooms, RSLogix convention; plain wheel leaves scrolling to the scrollbars).

**`MainForm`**
- Toolbar: `Zoom −`, `Zoom +`, `100%` buttons.
- View → Zoom submenu (In / Out / Actual Size).
- Status-bar `%` label (`_lblZoom`) updated via `ZoomChanged`.
- `DevSetZoom(float)` dev hook for the capture harness.

**`Program.cs`**
- The `--demo --shot=` capture now accepts an optional `--zoom=N` so zoomed rendering can be
  checked visually (dev-only, `#if DEBUG`).

## 2. Why the coordinate math is consistent
Paint scales logical→device by `_zoom`; scroll extent is logical×`_zoom`; hit-testing converts
device→logical by ÷`_zoom`; scroll-into-view multiplies the logical rung Y by `_zoom`. The four
mappings are exact inverses, so selection, scrolling and painting agree at any zoom.

## 3. Still missing / deferred (carried from STATE-015 §4)
1. I/O configuration + force tables — hardware-gated.
2. Program add / delete / rename — needs `LadderProgram.Name` settable + RSS re-export guard.
3. Print/reports, ASCII import/export of data tables, symbols/database editor, project compare,
   branch comments, tabbed instruction toolbar.

## 4. Notes
- Zoom is view-only state; it is not persisted with the project (same as RSLogix, which resets it
  per session).
- The `--zoom` flag is dev-only and gated behind `#if DEBUG`, so it never ships in a release build.