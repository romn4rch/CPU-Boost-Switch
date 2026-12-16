from __future__ import annotations

import ctypes
import os
import threading
import time
from ctypes import wintypes
from dataclasses import dataclass

from app.core.temperature import read_package_temperature_c

_PROCESSOR_INFORMATION = 11
_sample_lock = threading.Lock()
_previous_times: tuple[int, int, int] | None = None


@dataclass(frozen=True)
class TelemetrySample:
    frequency_mhz: float | None
    usage_percent: float | None
    package_temp_c: float | None


class _ProcessorPowerInfo(ctypes.Structure):
    _fields_ = [
        ("number", wintypes.ULONG),
        ("max_mhz", wintypes.ULONG),
        ("current_mhz", wintypes.ULONG),
        ("mhz_limit", wintypes.ULONG),
        ("max_idle_state", wintypes.ULONG),
        ("current_idle_state", wintypes.ULONG),
    ]


def read_telemetry() -> TelemetrySample:
    if os.name != "nt":
        raise OSError("Telemetry is only available on Windows.")
    try:
        frequencies = _read_frequencies()
    except OSError:
        frequencies = []
    usage = _read_cpu_usage()
    if usage is None:
        # The first sample only primes the baseline; take a second one so the
        # very first poll after launch already reports a real load value.
        time.sleep(0.2)
        usage = _read_cpu_usage()
    return TelemetrySample(
        frequency_mhz=(sum(frequencies) / len(frequencies) if frequencies else None),
        usage_percent=usage,
        package_temp_c=_read_package_temperature(),
    )


def _read_package_temperature() -> float | None:
    """Read the CPU package temperature, never raising on failure.

    Temperature sensors are best-effort: unlike frequency/usage (which are
    expected to always work on Windows), the sensor backend may be
    unavailable (missing optional library, VM, permissions). Any failure
    here must not break the rest of telemetry reporting.
    """
    try:
        return read_package_temperature_c()
    except Exception:  # noqa: BLE001 - defensive: provider should not raise
        return None


def _read_frequencies() -> list[int]:
    information = ctypes.windll.powrprof.CallNtPowerInformation
    information.argtypes = (
        wintypes.ULONG,
        ctypes.c_void_p,
        wintypes.ULONG,
        ctypes.c_void_p,
        wintypes.ULONG,
    )
    information.restype = wintypes.LONG
    count = max(1, os.cpu_count() or 1)
    results = (_ProcessorPowerInfo * count)()
    status = information(
        _PROCESSOR_INFORMATION,
        None,
        0,
        ctypes.byref(results),
        ctypes.sizeof(results),
    )
    if status != 0:
        raise OSError(f"NtPowerInformation failed with code {status}.")
    return [int(item.current_mhz) for item in results if item.current_mhz]


def _read_cpu_usage() -> float | None:
    global _previous_times
    idle = wintypes.FILETIME()
    kernel = wintypes.FILETIME()
    user = wintypes.FILETIME()
    get_times = ctypes.windll.kernel32.GetSystemTimes
    get_times.argtypes = (
        ctypes.POINTER(wintypes.FILETIME),
        ctypes.POINTER(wintypes.FILETIME),
        ctypes.POINTER(wintypes.FILETIME),
    )
    get_times.restype = wintypes.BOOL
    if not get_times(ctypes.byref(idle), ctypes.byref(kernel), ctypes.byref(user)):
        raise ctypes.WinError()
    current = tuple(
        _filetime_value(value) for value in (idle, kernel, user)
    )
    with _sample_lock:
        previous, _previous_times = _previous_times, current
    if previous is None:
        return None
    idle_delta = current[0] - previous[0]
    total_delta = (current[1] - previous[1]) + (current[2] - previous[2])
    if total_delta <= 0:
        return None
    return max(0.0, min(100.0, 100.0 * (1.0 - idle_delta / total_delta)))


def _filetime_value(value: wintypes.FILETIME) -> int:
    return (value.dwHighDateTime << 32) | value.dwLowDateTime


def reset_telemetry_state() -> None:
    global _previous_times
    with _sample_lock:
        _previous_times = None
