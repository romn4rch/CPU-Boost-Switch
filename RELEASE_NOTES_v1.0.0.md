# CPU Boost Switch v1.0.0

First stable Windows release.

## Highlights

- Manage `PERFBOOSTMODE` for AC and DC power independently or together, with
  verification and clear partial-failure reporting.
- Use the system-tray quick toggle, configurable global hotkeys, and optional
  automatic power-source/process profiles.
- View CPU usage, estimated frequency, and best-effort package temperature;
  inspect recent Powercfg commands and export or restore a power-plan backup.
- Run as a standard user or an already-elevated administrator. Elevation is
  explicit and requested only when the user chooses the restart action.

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
