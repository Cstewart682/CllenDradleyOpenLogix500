# OpenLogix beta — test guide

For testers on a Windows x64 machine. No RSLogix, no PLC and no network access are required
for steps 1-7; steps 8-9 need your real hardware/RSLogix and are the valuable loop-back.

## Running it

Unzip `OpenLogix-beta-win-x64.zip` anywhere and run `OpenLogix.exe` (self-contained; extracts
itself on first launch, ~150 MB, a few seconds). Or build from source: `dotnet build` +
`dotnet run --project src\OpenLogix.App` in the solution folder.

## Test plan

1. **Open a project.** File → Open… with an RSLogix Micro `.RSS` file (the sample
   `DRIVE_CONTROL_ML1100_PF4CLASS-EN-DRV_CTRL-C0_04.RSS` from the RSLogix Micro install is a
   good one), or a previously saved `.olx`. Ladder rungs, operands and the data monitor should
   appear. Note any import warning banners — promoted opcode names (RTO/TON/TOF/CTU/CTD/MEQ)
   produce a deliberate "not yet confirmed against a real project" warning.
2. **Edit.** Insert an instruction (Edit → Insert Instruction…), edit an operand, insert a
   branch (BST/NXB/BND), delete a rung. Undo is not implemented — don't test for it.
3. **Save / reopen.** Ctrl+S or Save As… (`.olx`), close, reopen. Everything you edited should
   survive, including which `.RSS` the project came from (needed for step 5).
4. **Backup Project.** File → Backup Project… → pick a folder. You should get a timestamped
   `.olx` copy plus a `.RSS` export when the project was opened from an `.RSS`.
5. **Export .RSS.** File → Export .RSS Backup… → choose a path. **Loop-back item:** open the
   result in RSLogix Micro and confirm it opens cleanly with your edits. Two reference files
   from development: `OpenLogix/export-test-untouched.rss` (no edits) and
   `OpenLogix/export-test-touched.rss` (one rung edited) — both should open in RSLogix.
6. **Scan simulator.** Online → Go Online (F2). The status bar should show RUN, scan counts and
   times climbing; the data monitor should track values. F4 resets a fault; F3 stops.
7. **Simulated PLC link.** Online → Connect to PLC… → leave "Simulated link" selected → OK.
   The status bar should show `PLC link: … (simulated)`. Real serial port mode connects too:
   the wire profile is verified against publication 1770-RM516, which is in the workspace
   corpus. The override checkbox only matters if a profile is ever unverified, in which case
   the session is labelled "[UNVERIFIED PROFILE]".
8. **RSLogix loop-back.** Beyond step 5: confirm opcode-level fidelity of exported files for
   any project you care about, and tell us any instruction that renders differently than in
   RSLogix.
9. **Hardware session (when ready).** With your MicroLogix 1400 on RS-232/CFC: configure the
   port/baud/parity/error-check to match the processor, connect, and watch the status bar and
   any error dialogs. The wire constants come from RM516, but three details still want a
   capture session: address-field byte order inside typed-logical packets, ACK/reply sequencing,
   and any MicroLogix deviation from the SLC 500 command set. Report exactly what the first
   exchange does and it becomes a fix, not a guess.

## Known gaps (deliberate, not bugs)

- **Export writes PROGRAM FILES only.** DATA FILES (data tables) are not written back into the
  `.RSS`; structural edits (deleted/renumbered rungs vs. the source template) are refused with
  an explanatory error instead of silently corrupting the file.
- **Promoted opcode names** are table-verified but not yet confirmed against real-project
  records; imports that use them warn.
- **Wire profile verified against the manual, not against hardware.** RM516 constants are in
  place; the three residual details in step 9 await the first capture session.
- **No PLC upload/download in the UI yet.** Program transfer rides the same session; the
  change-mode / download-mode command codes exist in the profile but have never run on hardware.
- **EtherNet/IP message layer built, never on hardware.** Encapsulation + TCP + RegisterSession
  + CIP Execute PCCC (typed-logical 0xA2/0xAA over SendRRData 0x006F) are built against the ODVA
  Vol 2 text and cross-checked against libplctag; loopback- and simulator-tested only. A real
  adapter session is the confirmation step. DH-485 native link layer and ControlNet remain
  unbuilt: their full specifications are not in reach (ODVA subscription / blocked mirrors) and
  neither is on the MicroLogix RS-232 path.

## What to send back

- RSLogix verdicts for the exported `.RSS` files (step 5/8).
- Any crash, mis-render or wrong value, with the steps and the project file.
- For the hardware session: processor model, channel (0/1), baud/parity/error-check as set on
  the PLC, and whether a capture can be taken with RSLogix running alongside.