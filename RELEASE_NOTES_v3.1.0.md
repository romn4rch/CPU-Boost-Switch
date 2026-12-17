# CPU Boost Switch v3.1.0

A feature release: accurate CPU temperature, global hotkeys with an on-screen
display, one-click verified updates and instant mode switching through the
Windows power API.

## New
- **Accurate CPU temperature.** CPU Package (Intel) or Tctl/Tdie (AMD) through
  LibreHardwareMonitorLib 0.9.6 and the signed PawnIO driver. Only the CPU is
  initialized, once at startup; each 500 ms tick just updates the CPU sensors.
  - PawnIO is optional: **Settings → Temperature sensors → Install PawnIO
    driver** runs `winget install namazso.PawnIO`. If winget is missing (for
    example on stripped-down Windows builds), the official PawnIO download page
    opens instead. Sensors are re-initialized after installation — no restart needed.
  - Without PawnIO, or with **Standard (ACPI)** selected, the ACPI sensor is
    used as before. The Monitoring page shows which sensor is in use.
- **Global hotkeys:** `Ctrl+Alt+1` Economy, `Ctrl+Alt+2` Balanced,
  `Ctrl+Alt+3` Maximum, `Ctrl+Alt+B` toggles boost and returns to the last
  boost profile. A hotkey taken by another program is logged with its error
  code; the others keep working.
- **OSD:** a small click-through notification in the bottom-right corner for
  1.5 seconds when a hotkey or the game profile changes the mode.
- **Updates from GitHub Releases** (About → Check for updates, plus a quiet
  check at startup at most every 12 hours). Downloads are verified against
  `SHA256SUMS.txt`.
  - Installed copy: the new installer runs silently, then the app restarts.
  - Portable copy: the exe is replaced in place, no second copy in Program Files.

## Improvements
- **Instant mode switching.** Boost values and the active scheme are read and
  written through `powrprof.dll` instead of starting `powercfg.exe` 3–5 times
  per switch. `powercfg` remains a fallback.
- **Quiet autostart.** When started at sign-in the window no longer flashes on
  the screen or the taskbar; the app goes straight to the tray. `--minimized`
  is accepted as an alias of `--tray`.
- Releases now include `SHA256SUMS.txt`.

## Downloads
- `CPUBoostSwitch_Setup_3.1.0.exe`: the installer.
- `CPUBoostSwitch_Portable_3.1.0.exe`: portable, self-contained single-file build (win-x64).
- `SHA256SUMS.txt`: SHA-256 checksums.

## Requirements
Windows 10/11 x64. Administrator rights are required to manage power plans and
boost mode. The PawnIO driver is optional and needed only for accurate temperature.
