"""CPU package temperature sensor provider.

This module isolates the optional, heavier dependency needed to read CPU
temperature sensors (LibreHardwareMonitorLib via pythonnet) from the
lightweight, pure-``ctypes`` telemetry in :mod:`app.core.telemetry`.

Temperature sensors are not guaranteed to be available: the required
library may not be installed, the host may be a VM without exposed
sensors, or the current user may lack permission to read them. This
module never raises for those situations -- :func:`read_package_temperature_c`
always returns ``float | None`` and logs initialization/read problems at
most once per distinct error, instead of on every poll.
"""

from __future__ import annotations

import logging
import threading

logger = logging.getLogger(__name__)

_init_lock = threading.Lock()
_computer = None
_init_attempted = False
_last_logged_error = ""


def _log_once(message: str) -> None:
    global _last_logged_error
    if message != _last_logged_error:
        logger.warning("CPU temperature sensor: %s", message)
    _last_logged_error = message


def _ensure_computer():
    """Lazily create and open the LibreHardwareMonitorLib ``Computer``.

    Returns ``None`` if the optional dependency is unavailable or
    initialization fails for any reason. Only attempted once per process;
    subsequent calls reuse the cached result (which may be ``None``).
    """
    global _computer, _init_attempted
    with _init_lock:
        if _init_attempted:
            return _computer
        _init_attempted = True
        try:
            import clr  # type: ignore[import-not-found]

            clr.AddReference("LibreHardwareMonitorLib")
            from LibreHardwareMonitor.Hardware import (  # type: ignore[import-not-found]
                Computer,
            )

            computer = Computer()
            computer.IsCpuEnabled = True
            computer.Open()
            _computer = computer
        except Exception as exc:  # noqa: BLE001 - never crash the app
            _log_once(f"недоступен ({exc})")
            _computer = None
    return _computer


def read_package_temperature_c() -> float | None:
    """Return the current CPU package temperature in Celsius, if available.

    Returns ``None`` (without raising) when the sensor library is not
    installed, no CPU hardware/sensor is found, or any error occurs while
    reading it.
    """
    computer = _ensure_computer()
    if computer is None:
        return None
    try:
        best: float | None = None
        for hardware in computer.Hardware:
            if str(hardware.HardwareType) != "Cpu":
                continue
            hardware.Update()
            for sensor in hardware.Sensors:
                if str(sensor.SensorType) != "Temperature":
                    continue
                value = sensor.Value
                if value is None:
                    continue
                name = (sensor.Name or "").lower()
                if "package" in name or "tctl" in name or "tdie" in name:
                    return float(value)
                if best is None:
                    best = float(value)
        return best
    except Exception as exc:  # noqa: BLE001 - sensors must never crash the UI
        _log_once(f"ошибка чтения ({exc})")
        return None


def reset_temperature_state() -> None:
    """Reset cached sensor state (primarily for tests)."""
    global _computer, _init_attempted, _last_logged_error
    with _init_lock:
        if _computer is not None:
            try:
                _computer.Close()
            except Exception:  # noqa: BLE001, S110 - best-effort cleanup
                pass
        _computer = None
        _init_attempted = False
        _last_logged_error = ""
