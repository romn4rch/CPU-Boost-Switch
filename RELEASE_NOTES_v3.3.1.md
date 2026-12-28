# CPU Boost Switch v3.3.1

## Updating from 3.3.0 or earlier

Older clients cannot authenticate the new update signature. For this first
upgrade, download the matching file below and verify its SHA-256 digest
through an independent trusted channel before running it.

- Installed copy — run `CPUBoostSwitch_Setup_3.3.1.exe`.
- Portable copy — exit the app and replace it with `CPUBoostSwitch_Portable_3.3.1.exe`.

## Changes

- The updater checks GitHub release metadata and verifies a signed checksum
  file before applying updates. Portable updates keep a backup until startup
  is confirmed.
- Settings are saved atomically. If restoring a game profile fails, the saved
  snapshot remains available for retry.
- Power plan changes use the Windows system copy of powercfg. Sensor setup
  checks the package manager before offering automatic PawnIO installation.
- Improved handling of crash logs, conflicting instances, stalled pipe clients
  and invalid input.

`SHA256SUMS.txt.sig` is the detached RSA-PSS signature of `SHA256SUMS.txt`.
