from __future__ import annotations

import ctypes
import os
import subprocess
import sys
from pathlib import Path

RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
APP_RUN_NAME = "CPUBoostSwitch"
HOTKEY_ID = 1
WM_HOTKEY = 0x0312
MOD_ALT = 0x0001
MOD_CONTROL = 0x0002
VK_F12 = 0x7B


def autostart_command() -> str:
    if getattr(sys, "frozen", False):
        arguments = [sys.executable, "--minimized"]
    else:
        project_root = Path(__file__).resolve().parents[2]
        bootstrap = (
            f"import sys; sys.path.insert(0, {str(project_root)!r}); "
            "from app.main import main; raise SystemExit(main())"
        )
        arguments = [sys.executable, "-c", bootstrap, "--minimized"]
    return subprocess.list2cmdline(arguments)


def set_autostart(enabled: bool) -> None:
    if os.name != "nt":
        raise OSError("Автозапуск поддерживается только в Windows.")
    import winreg

    with winreg.OpenKey(
        winreg.HKEY_CURRENT_USER,
        RUN_KEY,
        0,
        winreg.KEY_SET_VALUE | winreg.KEY_QUERY_VALUE,
    ) as key:
        if enabled:
            winreg.SetValueEx(key, APP_RUN_NAME, 0, winreg.REG_SZ, autostart_command())
        else:
            try:
                winreg.DeleteValue(key, APP_RUN_NAME)
            except FileNotFoundError:
                pass


def is_autostart_enabled() -> bool:
    if os.name != "nt":
        return False
    import winreg

    try:
        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER, RUN_KEY, 0, winreg.KEY_QUERY_VALUE
        ) as key:
            winreg.QueryValueEx(key, APP_RUN_NAME)
            return True
    except FileNotFoundError:
        return False


def register_favorite_hotkey(hwnd: int) -> bool:
    if os.name != "nt":
        return False
    register = ctypes.windll.user32.RegisterHotKey
    register.argtypes = (
        ctypes.c_void_p,
        ctypes.c_int,
        ctypes.c_uint,
        ctypes.c_uint,
    )
    register.restype = ctypes.c_int
    return bool(register(hwnd, HOTKEY_ID, MOD_CONTROL | MOD_ALT, VK_F12))


def unregister_favorite_hotkey(hwnd: int) -> bool:
    if os.name == "nt":
        unregister = ctypes.windll.user32.UnregisterHotKey
        unregister.argtypes = (ctypes.c_void_p, ctypes.c_int)
        unregister.restype = ctypes.c_int
        return bool(unregister(hwnd, HOTKEY_ID))
    return False


def get_power_source() -> bool | None:
    """Return True for AC, False for battery, or None when Windows cannot tell."""
    if os.name != "nt":
        return None

    class SystemPowerStatus(ctypes.Structure):
        _fields_ = [
            ("ACLineStatus", ctypes.c_ubyte),
            ("BatteryFlag", ctypes.c_ubyte),
            ("BatteryLifePercent", ctypes.c_ubyte),
            ("SystemStatusFlag", ctypes.c_ubyte),
            ("BatteryLifeTime", ctypes.c_ulong),
            ("BatteryFullLifeTime", ctypes.c_ulong),
        ]

    status = SystemPowerStatus()
    get_status = ctypes.windll.kernel32.GetSystemPowerStatus
    get_status.argtypes = (ctypes.POINTER(SystemPowerStatus),)
    get_status.restype = ctypes.c_int
    if not get_status(ctypes.byref(status)):
        raise ctypes.WinError()
    if status.ACLineStatus == 1:
        return True
    if status.ACLineStatus == 0:
        return False
    return None
