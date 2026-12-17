# CPU Boost Switch v3.0.2

A reliability release for CPU Boost Switch 3.0 (WPF / .NET 10): lower CPU usage
by the app itself, no UI freezes, and fixes for autostart, the game profile and
settings handling.

## Performance
- **Monitoring no longer starts `powershell.exe` every 500 ms.** CPU frequency and
  temperature are read through WMI inside the app, so the utility barely loads
  the processor it measures. The 500 ms refresh interval is unchanged.
- **Real CPU frequency including boost.** The value is calculated like Task
  Manager does (base clock × `% Processor Performance`) instead of
  `CurrentClockSpeed`, which on many PCs always shows the base clock.
- **No UI freezes.** All `powercfg` calls (state refresh, thermal and game
  profile restore, startup profile) run in the background. The "Same as Windows"
  theme no longer redraws the window and calls `powercfg` every 15 seconds — only
  when the Windows theme or accent actually changes.
- **`powercfg` timeout actually works** (8 s), and reading its output can no
  longer deadlock.

## Fixes
- **Autostart works on battery.** The scheduled task is now created from XML:
  it starts on battery, keeps running when the charger is unplugged and is no
  longer killed after 72 hours. Existing tasks are updated automatically on the
  next manual launch.
- **Single instance.** A second launch brings the running window to the front
  instead of starting a second tray icon and a second copy of the automation.
  The installer asks to close a running app.
- **Game profile no longer changes the startup profile.** After a game session
  the app used to start with «Максимум» on the next sign-in.
- **No retry spam from the game profile.** If «Максимум» cannot be applied, the
  next attempt happens in 30 seconds instead of every 0.5 seconds.
- **Game detection by full path only.** A process with the same name but a
  different path is no longer treated as the game.
- **No red tray icon without a temperature sensor.** A missing ACPI sensor is
  reported once as a warning.
- **Autostart checkbox rollback** no longer writes a false entry to the log.
- **Event colors in the log** are kept after restart.
- **Damaged `settings.json` is not lost silently.** A copy is saved as
  `settings.corrupt-<date>.json`, and saved Windows defaults are recovered when
  possible.
- **Unexpected errors don't close the app.** They are shown once and written to
  `%LOCALAPPDATA%\CPUBoostSwitch\crash.log`.
- **Temperature threshold accepts a comma** (`85,5`) as well as a dot.

## Build and release
- One source of the version (`wpf/CPUBoostSwitch.Wpf.csproj`) for the exe,
  manifest, «О программе» page and installer.
- The installer file name follows the release version.
- Removed mentions of the Mica backdrop, which is not used.

## Downloads
- `CPUBoostSwitch_Setup_3.0.2.exe`: the installer.
- `CPUBoostSwitch_Portable_3.0.2.exe`: portable, self-contained single-file build (win-x64).

## Requirements
Windows 10/11 x64. Administrator rights are required to manage power plans and boost mode.
