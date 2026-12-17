# CPU Boost Switch v3.0.1

A bug-fix release for CPU Boost Switch 3.0 (WPF / .NET 10), based on live testing.

## Fixes
- **No UI freeze when switching modes or applying profiles.** `powercfg` calls now run in the background. A guard ignores overlapping clicks and double-clicks, and the status bar reports success or failure.
- **Smooth page transitions.** Pages fade in with a short easing animation instead of jumping.
- **No translucent film over Настройки → Автоматизация и запуск.** The Mica backdrop no longer shows through the page, so cards and toggles render sharply.
- **Telemetry every 500 ms, with an immediate first read** at startup and when you open Monitoring, so values don't stay on "Ожидание...".
- **Date and time in Журнал событий.** Entries are timestamped as `dd.MM.yyyy HH:mm:ss`.

## Downloads
- `CPUBoostSwitch_Setup_3.0.1.exe`: the installer.
- `CPUBoostSwitch.exe`: portable, self-contained single-file build (win-x64).

## Requirements
Windows 10/11 x64. Administrator rights are required to manage power plans and boost mode.

Full changes: PR #26 (fixes Issue #25).
