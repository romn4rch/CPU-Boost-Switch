# CPU Boost Switch 3.0

CPU Boost Switch is a small Windows 10/11 utility that controls the processor
boost mode (`PERFBOOSTMODE`) of the active Windows power scheme. Version 3.0 is
a native WPF/.NET 10 application with a Segoe UI sidebar layout, toggles and
cards, and Mica backdrop with rounded corners on Windows 11.

> **Note:** The PySide6/Python 1.x line (v1.0.0–v1.0.2) is retired. Its
> releases and git history remain available for reference, but it is no longer
> developed.

## Features

- Three profiles: **Economy**, **Balanced** and **Maximum**.
- Separate boost settings for AC (power adapter) and DC (battery).
- Colored system tray icon with a context menu; minimize to tray.
- Automation: switch profile on power-source change, temperature protection,
  and a per-game `.exe` profile.
- Monitoring of CPU load, clock, temperature and the active power scheme.
- Backup and restore of the original power scheme, plus an event log.
- Autostart, light/dark theme, and a shortcut to Windows power settings.

## Requirements

- Windows 10 or Windows 11, x64.
- Administrator rights (required to change power schemes via `powercfg`).
- No .NET runtime is needed: the installer and the portable exe are
  self-contained.

## Installation

Download from the [Releases](https://github.com/romn4rch/CPU-Boost-Switch/releases) page:

- `CPUBoostSwitch_Setup_<version>.exe` — installer (recommended).
- `CPUBoostSwitch_Portable_<version>.exe` — single-file portable build.

Silent install:

```
CPUBoostSwitch_Setup_3.0.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

## Usage

Launch the app (it requests administrator rights), pick a profile for AC and
battery, and optionally enable the automation rules. The app keeps running in
the tray when minimized. Settings are stored in
`%LOCALAPPDATA%\CPUBoostSwitch\settings.json`.

## Limitations

- Temperature is shown only when an ACPI thermal sensor is available and may
  differ from the CPU package temperature.
- Automation works only while the app is running.
- Notifications are shown through the tray icon.

## Building from source

Requirements: .NET 10 SDK and (for the installer) Inno Setup 6.

```
dotnet build wpf\CPUBoostSwitch.Wpf.csproj -c Release
build_exe.bat                       :: produces dist\CPUBoostSwitch.exe
ISCC.exe CPUBoostSwitch.iss         :: produces Output\CPUBoostSwitch_Setup_3.0.1.exe
```

Pushing a `v*` tag runs the release workflow, which publishes the portable exe
and the installer as GitHub Release assets.
