# CPU Boost Switch v1.0.1

Interface update for the first stable Windows release line.

## What's new

- Rebuilt dark interface with four views: **Overview**, **Automation**,
  **Shortcuts & Tray**, and **Telemetry & Logs** (#16).
- New sidebar navigation, header status pills (`Admin Active`, active power
  plan), and an automation summary card.
- Segmented `Efficient` / `Balanced` / `Aggressive` mode selectors and toggle
  switches replace the legacy drop-down lists and buttons.
- Application Rules are shown as editable `.exe` rows wired to the existing
  process-rule configuration.
- The whole user interface, including the tray menu, is now in English.
- Telemetry cards show CPU clock, CPU load, and package temperature with a
  safe `--` fallback when sensors are unavailable.

Backend behavior from v1.0.0 (#14) is unchanged: `PERFBOOSTMODE` control for AC
and DC, tray quick toggle, global hotkeys, process rules, and power-plan
backup/restore.

## System requirements

- 64-bit Windows 10 or Windows 11.
- The standalone `CPU-Boost-Switch.exe` does not require Python to be installed.

## Limitations

- Available power settings and write permissions depend on the Windows edition,
  active power plan, device firmware, and account privileges.
- CPU package temperature is best-effort. `LibreHardwareMonitorLib` and a
  compatible sensor must be available; neither the library nor the .NET runtime
  is bundled. Unsupported, inaccessible, or absent sensors display `-- °C`.
- CPU frequency is a Windows estimate, not a guarantee of actual per-core clocks.
- Global hotkeys and physical power-source transitions require Windows desktop
  integration and are not exercised by the automated test suite.
