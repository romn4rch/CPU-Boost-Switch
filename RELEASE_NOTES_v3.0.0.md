# CPU Boost Switch v3.0.0

CPU Boost Switch 3.0 is a full rewrite as a native WPF/.NET 10 application.

## Highlights

- Native WPF UI: Segoe UI, sidebar navigation, toggles and cards; Mica and rounded corners on Windows 11.
- Profiles: Economy, Balanced, Maximum, with separate AC and battery settings.
- Colored tray icon with menu; minimize to tray.
- Automation: profile on power-source change, temperature protection, per-game `.exe` profile.
- Monitoring of CPU load, clock, temperature and active power scheme.
- Power scheme backup/restore, event log, autostart, light/dark theme.

## Downloads

- `CPUBoostSwitch_Setup_3.0.0.exe` — installer (self-contained x64, no .NET runtime required).
- `CPUBoostSwitch_Portable_3.0.0.exe` — portable single-file exe.

## Requirements

Windows 10/11 x64; administrator rights to change power schemes.

## Limitations

- Temperature requires an ACPI sensor and may differ from package temperature.
- Automation runs only while the app is running.

## Legacy

The PySide6/Python 1.x line (v1.0.0–v1.0.2) is retired. Its releases remain available but are no longer maintained.
