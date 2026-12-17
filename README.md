# CPU Boost Switch 3.1

CPU Boost Switch is a small Windows 10/11 utility that controls the processor
boost mode (`PERFBOOSTMODE`) of the active Windows power scheme. Version 3.x is
a native WPF/.NET 10 application with a Segoe UI sidebar layout, toggles and
cards, and rounded window corners on Windows 11.

> **Note:** The PySide6/Python 1.x line (v1.0.0–v1.0.2) is retired. Its
> releases and git history remain available for reference, but it is no longer
> developed.

## Features

- Three profiles: **Economy**, **Balanced** and **Maximum**.
- Separate boost settings for AC (power adapter) and DC (battery).
- Instant switching through the Windows power API (`powrprof.dll`) — no
  `powercfg.exe` processes; `powercfg` is used only as a fallback.
- Global hotkeys that work in games: `Ctrl+Alt+1` Economy, `Ctrl+Alt+2`
  Balanced, `Ctrl+Alt+3` Maximum, `Ctrl+Alt+B` toggles boost (returns to the
  last boost profile).
- Small on-screen display (OSD) when a hotkey or the game profile changes the mode.
- Colored system tray icon with a context menu; minimize to tray.
- Automation: switch profile on power-source change, temperature protection,
  and a per-game `.exe` profile.
- Accurate CPU temperature (CPU Package on Intel, Tctl/Tdie on AMD) through
  LibreHardwareMonitorLib and the signed PawnIO driver, with ACPI as a fallback.
- Monitoring of CPU load, real clock speed (including boost), temperature and
  the active power scheme.
- Autostart at sign-in without a UAC prompt (Task Scheduler, highest
  privileges, works on battery); the app starts straight to the tray.
- One-click updates from GitHub Releases, verified with SHA-256.
- Backup and restore of the original power scheme, plus an event log.
- Light/dark theme and a shortcut to Windows power settings.
- Only one instance runs at a time; launching it again brings the existing
  window to the front.

## Requirements

- Windows 10 or Windows 11, x64.
- Administrator rights (required to change power schemes).
- No .NET runtime is needed: the installer and the portable exe are
  self-contained.
- Optional: the PawnIO driver for accurate temperature. Install it from
  **Settings → Temperature sensors → Install PawnIO driver** or manually:
  `winget install --id namazso.PawnIO -e`.

## Installation

Download from the [Releases](../../releases) page:

- `CPUBoostSwitch_Setup_<version>.exe` — installer (recommended).
- `CPUBoostSwitch_Portable_<version>.exe` — single-file portable build.
- `SHA256SUMS.txt` — checksums of both files.

Silent install:

```
CPUBoostSwitch_Setup_3.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

## Updates

**About → Check for updates** queries the latest GitHub release. The file is
downloaded to `%TEMP%`, checked against `SHA256SUMS.txt` and applied after the
app exits:

- installed copy — the new installer runs silently, then the app restarts;
- portable copy — the running exe is replaced with the new portable build.

## Usage

Launch the app (it requests administrator rights), pick a profile for AC and
battery, and optionally enable the automation rules. The app keeps running in
the tray when minimized. Settings are stored in
`%LOCALAPPDATA%\CPUBoostSwitch\settings.json`; unexpected errors are logged to
`%LOCALAPPDATA%\CPUBoostSwitch\crash.log`.

## Limitations

- Without the PawnIO driver, temperature comes from the ACPI thermal zone and
  may differ from the real CPU temperature (or be missing).
- The OSD may not appear over games running in exclusive full-screen mode.
- Automation works only while the app is running.

## Building from source

Requirements: .NET 10 SDK and (for the installer) Inno Setup 6.

The version is defined once, in `<Version>` of `wpf\CPUBoostSwitch.Wpf.csproj`.

```
dotnet build wpf\CPUBoostSwitch.Wpf.csproj -c Release
build_exe.bat                                   :: produces dist\CPUBoostSwitch.exe
ISCC.exe /DAppVer=3.1.0 CPUBoostSwitch.iss      :: produces Output\CPUBoostSwitch_Setup_3.1.0.exe
```

## Releases

The release workflow publishes the portable exe, the installer and
`SHA256SUMS.txt` as GitHub Release assets. It runs when:

- a `v*` tag is pushed, or
- a change of `<Version>` in `wpf\CPUBoostSwitch.Wpf.csproj` reaches `main` —
  if release `v<Version>` does not exist yet, the workflow builds it and creates
  the tag and the release automatically.

Release notes are taken from `RELEASE_NOTES_v<version>.md` when that file exists.

## Third-party components

- LibreHardwareMonitorLib (MPL-2.0) — CPU temperature sensors.
- PawnIO by namazso — signed kernel driver, installed separately by the user.
