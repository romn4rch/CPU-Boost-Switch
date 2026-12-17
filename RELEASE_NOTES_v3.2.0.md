# CPU Boost Switch v3.2.0

A feature release: smarter automation, advanced power settings, live charts,
remappable hotkeys and an English interface.

## Automation
- **Thermal protection with hysteresis.** Two thresholds: Boost turns off at the
  first (default 85 °C) and returns only after cooling down to the second
  (default 75 °C), so it no longer flip-flops around one value.
- **Game list instead of a single game.** The 3.1 game is migrated automatically.
- **Game scanner** for Steam (`libraryfolders.vdf` + app manifests), Epic Games and
  GOG. For Steam the main executable is preselected by size after filtering out
  launchers, crash handlers, installers, redistributables and anti-cheat; you
  confirm each game with a checkbox.
- **“Maximum” for any full-screen app** (optional, off by default), with an editable
  exclusion list. Browsers, video players, PowerPoint and Explorer are excluded by
  default, so full-screen video does not switch the profile.
- **Return delay** (0–30 s, default 5 s) before the previous profile comes back
  after a game is closed or a full-screen app is left.

## Power management
- **Maximum processor state** (`PROCTHROTTLEMAX`) for Economy, separately for AC
  and battery. 100% (default) leaves the setting untouched; a lower value is
  applied in Economy and Balanced/Maximum restore 100%.
- **System cooling policy** (`SYSCOOLPOL`) per profile: unchanged / active / passive.
- Both values are saved in the backup and restored by **Restore Windows settings**.
- The exact `PERFBOOSTMODE` value is shown on the home page and in Monitoring.

## Monitoring and UI
- **60-second charts** of temperature and clock speed, drawn natively without
  extra libraries, with markers for every profile change and thermal protection.
- **Session statistics:** min / avg / max with a reset button.
- **Remappable hotkeys** with capture fields, duplicate and conflict checks and
  “Reset to defaults”.
- **OSD settings:** screen corner and display time (1–3 s).
- **Export / import of settings.** Data tied to this computer (original power plan
  values, log, startup) is not transferred.
- **Copy diagnostics** (About): an English summary for bug reports.

## Localization
- **English and Russian interface**, chosen automatically from the Windows
  language or set in **Settings → Language**, switched without restarting.
- Translations live in `wpf/Localization/Strings.<culture>.json`; adding a
  language needs no code changes. CI checks that every string is translated.

## Downloads
- `CPUBoostSwitch_Setup_3.2.0.exe`: the installer.
- `CPUBoostSwitch_Portable_3.2.0.exe`: portable, self-contained single-file build (win-x64).
- `SHA256SUMS.txt`: SHA-256 checksums.

Installed copies of 3.1.0 can update from **About → Check for updates**.

## Requirements
Windows 10/11 x64. Administrator rights are required to manage power plans and
boost mode. The PawnIO driver is optional and needed only for accurate temperature.
