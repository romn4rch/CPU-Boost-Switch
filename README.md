# CPU Boost Switch 3.3

CPU Boost Switch is a small Windows 10/11 utility that controls the processor
boost mode (`PERFBOOSTMODE`) of the active Windows power plan. It is a native
WPF/.NET 10 application with a sidebar layout, light/dark themes and an English
or Russian interface.

> **Note:** The PySide6/Python 1.x line (v1.0.0–v1.0.2) is retired. Its
> releases and git history remain available for reference, but it is no longer
> developed.

## Screenshots

<p align="center">
  <img src="assets/747650052-0523bdd4-e2aa-431f-ae45-37f9f7df93b6.png" alt="CPU Boost Switch" width="860" />
</p>

<table>
  <tr>
    <td><img src="assets/747650538-4ca173ad-70a8-4009-8f3c-c70b664d98ad.png" alt="CPU Boost Switch" /></td>
    <td><img src="assets/747650981-d27c1c81-1ff3-49c9-a843-c83157695bd5.png" alt="CPU Boost Switch" /></td>
  </tr>
  <tr>
    <td><img src="assets/747651285-12d188c4-75fc-4a8a-909b-26fd185f0251.png" alt="CPU Boost Switch" /></td>
    <td><img src="assets/747651524-8ac837fc-de90-4e55-92be-dd726fd2f281.png" alt="CPU Boost Switch" /></td>
  </tr>
</table>

## Features

- Three profiles: **Economy**, **Balanced** and **Maximum**. Each profile can use
  any of the seven Windows boost modes (0–6), separately for AC (plugged in) and
  DC (battery); changes to the active profile apply immediately.
- Instant switching through the Windows power API (`powrprof.dll`);
  `powercfg` is used only as a fallback.
- Advanced power management: maximum processor state (`PROCTHROTTLEMAX`) for
  Economy and system cooling policy (`SYSCOOLPOL`) per profile — both are
  backed up and restored by **Restore Windows settings**.
- Automation:
  - profile by power source;
  - thermal protection with two thresholds (turn off / return) against flip-flopping;
  - game profile for a list of games, with an optional boost mode per game
    (2, 4 or 5) and a scanner for Steam, Epic Games and GOG libraries;
  - optional “Maximum” for any full-screen app, with an editable exclusion list
    (browsers and video players by default);
  - configurable return delay after a game is closed.
- Command line: `--profile`, `--boost`, `--boost-ac`, `--boost-dc` (see below).
- Monitoring: 60-second charts of temperature and clock speed with markers for
  profile changes and thermal protection, session min / avg / max, CPU package
  power and a possible-throttling indicator.
- Accurate CPU temperature (CPU Package on Intel, Tctl/Tdie on AMD) through
  LibreHardwareMonitorLib and the signed PawnIO driver, with ACPI as a fallback.
- Global hotkeys (remappable; defaults `Ctrl+Alt+1/2/3` and `Ctrl+Alt+B`, plus an
  optional “cycle profiles” key) and an on-screen display with configurable
  corner and duration.
- English and Russian interface, switchable on the fly.
- Export / import of settings and a “Copy diagnostics” button for bug reports.
- Autostart at sign-in without a UAC prompt (Task Scheduler, works on battery);
  the app starts straight to the tray.
- One-click updates from GitHub Releases, verified with SHA-256.
- Only one instance runs at a time.

## Requirements

- Windows 10 or Windows 11, x64.
- Administrator rights (required to change power plans).
- No .NET runtime is needed: the installer and the portable exe are
  self-contained.
- Optional: the PawnIO driver for accurate temperature and CPU power. Install it
  from **Settings → Temperature sensors → Install PawnIO driver** or manually:
  `winget install --id namazso.PawnIO -e`.

## Installation

Download from the [Releases](../../releases) page:

- `CPUBoostSwitch_Setup_<version>.exe` — installer (recommended).
- `CPUBoostSwitch_Portable_<version>.exe` — single-file portable build.
- `SHA256SUMS.txt` — checksums of both files.
- `SHA256SUMS.txt.sig` — detached RSA-PSS signature of the checksum file.

Silent install:

```
CPUBoostSwitch_Setup_3.3.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

## Usage

Launch the app (it requests administrator rights), pick a profile and
optionally enable the automation rules. The app keeps running in the tray when
minimized. Settings are stored in `%LOCALAPPDATA%\CPUBoostSwitch\settings.json`;
unexpected errors are logged to `%LOCALAPPDATA%\CPUBoostSwitch\crash.log`.

### Command line

```
CPUBoostSwitch.exe --profile eco|balance|max     (also economy, balanced, maximum)
CPUBoostSwitch.exe --boost 4                     (AC and DC)
CPUBoostSwitch.exe --boost-ac 2 --boost-dc 3     (separately; either one is enough)
```

If the app is already running, the command is passed to it; otherwise the app
starts in the tray and runs the command. Exit codes: `0` — applied,
`1` — invalid arguments (nothing is changed), `2` — not applied. `--boost` is a
manual override that takes priority over the game mode; `--profile` clears it.
Each call shows the UAC prompt because the app requires administrator rights.

## Translations

Russian is the source language: user-visible strings are written in Russian in
the code and serve as keys in `wpf/Localization/Strings.<culture>.json`.

To add a language, copy `Strings.en-US.json` to `Strings.<culture>.json`
(for example `Strings.de-DE.json`), translate the values and set `_language` to
the language name. The file is embedded automatically and appears in
**Settings → Language**. `tools/check_l10n.py` runs in CI and reports missing,
empty or inconsistent translations. While the app runs in a non-Russian
language, strings without a translation are collected in
`%LOCALAPPDATA%\CPUBoostSwitch\missing-translations.<culture>.json`.

## Limitations

- Without the PawnIO driver, temperature comes from the ACPI thermal zone and
  may differ from the real CPU temperature (or be missing); CPU power is not
  available.
- Boost modes 3–6 depend on HWP/CPPC support and may have no effect on older CPUs.
- The throttling indicator is an estimate; power limits (PL1/PL2) are not detected.
- The cooling policy is hidden or ignored by the firmware on many laptops.
- The OSD may not appear over games running in exclusive full-screen mode.
- Automation works only while the app is running.

## Building from source

Requirements: .NET 10 SDK and (for the installer) Inno Setup 6.

The version is defined once, in `<Version>` of `wpf\CPUBoostSwitch.Wpf.csproj`.

```
dotnet build wpf\CPUBoostSwitch.Wpf.csproj -c Release
python tools\check_l10n.py                      :: localization check
build_exe.bat                                   :: produces dist\CPUBoostSwitch.exe
ISCC.exe /DAppVer=3.3.0 CPUBoostSwitch.iss      :: produces Output\CPUBoostSwitch_Setup_3.3.0.exe
```

## Releases

The release workflow publishes the portable exe, the installer and
the signed checksums as GitHub Release assets. It runs when a `v*` tag is pushed or
when a change of `<Version>` in `wpf\CPUBoostSwitch.Wpf.csproj` reaches `main`
(if release `v<Version>` does not exist yet, the workflow creates the tag and the
release). Release notes are taken from `RELEASE_NOTES_v<version>.md`.

See [release signing, manual bootstrap and rollback](docs/updates.md) before
publishing. In-app updates require a configured public key and a protected
installation directory. Portable copies in user-writable directories require a
manual update. Run `./tests/Updater/Run.ps1` with PowerShell 7 and .NET 10 on Windows.

## Third-party components

- LibreHardwareMonitorLib (MPL-2.0) — CPU temperature and power sensors.
- PawnIO by namazso — signed kernel driver, installed separately by the user.
