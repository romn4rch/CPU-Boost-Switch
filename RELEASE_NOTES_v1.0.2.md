# CPU Boost Switch v1.0.2

Bug-fix release for the v1.0 line.

## Fixes

- **No more console flashes.** Every `powercfg`, `schtasks`, and other helper
  process now starts through one hidden-subprocess helper
  (`CREATE_NO_WINDOW` + `SW_HIDE`), so switching boost modes is fully silent.
- **The new version replaces a running older one.** Launching a newer EXE
  now asks the running instance to quit and takes over, instead of only
  focusing the old window.
- **Live telemetry on Overview.** CPU clock and CPU load use `psutil`, need no
  admin rights, and start automatically when the app opens. Only Package temp
  may show `--`; a tooltip explains why.
- **Sidebar labels.** `Shortcuts & Tray` and `Telemetry & Logs` now show the
  `&`, with correct icon/text spacing.
- **Fully English UI.** Built-in Windows power plans (Balanced, High
  performance, Power saver, Ultimate Performance) show English names. Custom
  plans keep their own names. The remaining Russian strings were translated.

## Upgrading from v1.0.0 / v1.0.1

Older versions cannot hand over to a new instance. If v1.0.0 or v1.0.1 is
still running (check the tray), v1.0.2 shows a prompt: quit the old instance
from its tray menu, then start v1.0.2 again. This is needed once.

## System requirements

- 64-bit Windows 10 or Windows 11.
- The standalone `CPU-Boost-Switch.exe` does not require Python to be installed.

## Limitations

- Available power settings and write permissions depend on the Windows edition,
  active power plan, device firmware, and account privileges.
- CPU package temperature is best-effort. It needs `LibreHardwareMonitorLib`, a
  compatible sensor, and usually admin rights; otherwise it shows `-- °C`.
- CPU frequency is a Windows estimate, not a guarantee of actual per-core clocks.
