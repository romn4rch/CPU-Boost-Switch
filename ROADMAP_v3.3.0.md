# v3.3.0 — Advanced Boost Control

All feature PRs target `release/v3.3.0`, sequentially after their prerequisites pass CI. Do not publish or merge into main before integrated Windows validation.

## PR 1 — Advanced Boost Core
- [ ] PERFBOOSTMODE 0–6, native powrprof API, supported-value detection, readback and rollback on partial failure.
- [ ] Separate AC/DC per Economy, Balanced and Maximum; fresh defaults 0/0, 4/3, 2/4 respectively. Preserve exact legacy behavior and settings during migration, back up settings first.
- [ ] Central controller: thermal protection > manual override > per-game override > gaming Maximum > fullscreen > AC/DC automation > base profile. Recompute on state changes; no stale restoration or competing writers.
- [ ] Profile editor, localized mode descriptions, reset, save with instant apply for active profile. Update tray, OSD, diagnostics, toggle restoring exact last nonzero mode.
- [ ] Tests for modes, migration, controller precedence, rollback and embedded English resources.

## PR 2 — Smart Game Profiles
- [ ] Optional per-game mode 0–6; null means Maximum. Preserve other Maximum settings and legacy game list.
- [ ] Foreground game selection, debounce, restore current underlying request on exit, AC/DC changes and thermal recovery. Localized UI, OSD and journal.
- [ ] Tests for overlapping games, manual override, thermal protection and migration.

## PR 3 — Enhanced Telemetry
- [ ] CPU Package Power via existing CPU-only LibreHardwareMonitor polling; nullable samples, average/peak, bounded graph history, mode-change markers and reset.
- [ ] Hardware thermal throttling only if reliable sensor exposed; otherwise N/A. Distinguish application thermal protection. No new driver or polling loop.
- [ ] Diagnostics, RU/EN UI, DPI 100–200%, missing-sensor tests.

## PR 4 — CLI & Hotkeys
- [ ] --profile economy|balanced|maximum, --boost 0–6, --cycle, --toggle, --status, --help, --version; --ac/--dc/--both and --silent where applicable. Temporary overrides, no implicit profile edits.
- [ ] Single-instance authenticated same-user IPC, bounded messages/timeouts, validate commands, account for UAC, no bypass of thermal protection. Verify WinExe console output and exit codes in CMD/PowerShell.
- [ ] Optional unassigned Cycle Profile hotkey, conflicts, persistence and OSD. README examples and real screenshots if available.
- [ ] CLI parser and IPC tests.

## Release gates
- [ ] Windows CI build, automated tests, localization coverage and embedded dictionary check for every PR.
- [ ] Windows runtime checks: clean install, migration from 3.2.1, all supported modes, AC/DC, games, thermal/manual/CLI interactions, sleep/resume, missing PawnIO/sensors, errors and corrupted settings, RU/EN, DPI, Setup and Portable, auto-update.
- [ ] Version 3.3.0 and release notes only at final release stage; final PR to main, clean CI, tag and workflow artifacts with SHA256 checksums after validation.

No undervolting, overclocking, PL1/PL2/TDP, fan control, GPU monitoring, new drivers, benchmark, cloud sync or redesign. Do not promise temperature/FPS gains or portray modes 5/6 as TDP limits; hardware behavior varies.
