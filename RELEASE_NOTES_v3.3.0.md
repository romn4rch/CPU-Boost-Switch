# CPU Boost Switch v3.3.0

**Advanced Boost Control:** every official Windows boost mode (`PERFBOOSTMODE` 0–6)
is now available per profile, per game and from the command line.

## Boost modes
- **All seven modes (0–6)** for each profile, separately for AC and battery, on the
  **Profiles** page: Disabled, Enabled, Aggressive, Efficient enabled, Efficient
  aggressive, Aggressive at guaranteed and Efficient aggressive at guaranteed.
  Each mode has a short hint in the list.
- **Defaults are unchanged** from 3.2 (Economy 0/0, Balanced 2/0, Maximum 2/2), so
  nothing changes after the update until you edit a profile.
- **Instant apply:** changing the active profile applies the new value right away.
  During a game or thermal protection the value is saved and applied afterwards.
- Modes 3–6 depend on HWP/CPPC support and may have no effect on older CPUs.

## Games
- **Boost mode per game:** “Maximum” profile (default), 2, 4 or 5, for both AC and
  battery. Stored in the new `game_boost_modes` field; `game_paths` is unchanged.
- With several games running, the one started last wins; when it closes, the mode
  of the remaining game is applied.
- After a game the previous mode is restored only if you did not change it yourself.
  Games without their own mode now use your “Maximum” values instead of a fixed 2/2.

## Command line
```
CPUBoostSwitch.exe --profile eco|balance|max
CPUBoostSwitch.exe --boost 4
CPUBoostSwitch.exe --boost-ac 2 --boost-dc 3
```
- A running instance receives the command through a named pipe (current user only);
  otherwise the app starts in the tray and runs it.
- Exit codes: `0` success, `1` invalid arguments (nothing changes), `2` not applied.
- `--boost` is a manual override and has priority over the game mode until the mode
  is changed another way; `--profile` clears it.
- Each call shows the UAC prompt, because the app requires administrator rights.

## Hotkeys
- **Cycle profiles** (Economy → Balanced → Maximum → …) with OSD. Not assigned by
  default; set it in **Settings → Hotkeys**.

## Monitoring
- **CPU power** (CPU Package, W) from LibreHardwareMonitor; requires the PawnIO
  driver, otherwise “n/a”.
- **Possible throttling** indicator: an estimate based on load, distance to TjMax
  and clock speed. Power limits (PL1/PL2) are not detected.
- Both are polled every 1.5 s and only while the Monitoring page is open.

## Downloads
- `CPUBoostSwitch_Setup_3.3.0.exe`: the installer.
- `CPUBoostSwitch_Portable_3.3.0.exe`: portable, self-contained single-file build (win-x64).
- `SHA256SUMS.txt`: SHA-256 checksums.

Installed copies of 3.2.x can update from **About → Check for updates**.

## Requirements
Windows 10/11 x64. Administrator rights are required to manage power plans and
boost mode. The PawnIO driver is optional and needed only for accurate temperature
and CPU power.
