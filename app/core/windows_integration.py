from __future__ import annotations

import csv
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
HOTKEY_CYCLE_ID = 2
HOTKEY_OFF_ID = 3
WM_POWERBROADCAST = 0x0218
PBT_APMPOWERSTATUSCHANGE = 0x000A
PBT_POWERSETTINGCHANGE = 0x8013
MOD_SHIFT = 0x0004
MOD_WIN = 0x0008
MOD_NOREPEAT = 0x4000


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


def parse_hotkey(shortcut: str) -> tuple[int, int]:
    if not isinstance(shortcut, str) or not shortcut.strip():
        raise ValueError("Введите сочетание клавиш.")
    parts = [part.strip().casefold() for part in shortcut.split("+")]
    if len(parts) < 2 or any(not part for part in parts):
        raise ValueError("Сочетание должно содержать модификатор и клавишу.")
    modifiers = 0
    modifier_bits = {
        "ctrl": MOD_CONTROL,
        "control": MOD_CONTROL,
        "alt": MOD_ALT,
        "shift": MOD_SHIFT,
        "win": MOD_WIN,
        "windows": MOD_WIN,
    }
    key_parts = []
    for part in parts:
        if part in modifier_bits:
            if modifiers & modifier_bits[part]:
                raise ValueError("Модификатор указан дважды.")
            modifiers |= modifier_bits[part]
        else:
            key_parts.append(part)
    if not modifiers or len(key_parts) != 1:
        raise ValueError("Нужно указать модификатор(ы) и ровно одну клавишу.")
    key = key_parts[0].upper()
    if len(key) == 1 and key.isascii() and key.isalnum():
        virtual_key = ord(key)
    elif key.startswith("F") and key[1:].isdigit() and 1 <= int(key[1:]) <= 24:
        virtual_key = 0x70 + int(key[1:]) - 1
    else:
        virtual_key = {
            "SPACE": 0x20,
            "INSERT": 0x2D,
            "DELETE": 0x2E,
            "HOME": 0x24,
            "END": 0x23,
            "PAGEUP": 0x21,
            "PAGEDOWN": 0x22,
        }.get(key)
        if virtual_key is None:
            raise ValueError(f"Неподдерживаемая клавиша: {key}.")
    return modifiers, virtual_key


def register_hotkey(hwnd: int, hotkey_id: int, shortcut: str) -> bool:
    if os.name != "nt":
        return False
    modifiers, virtual_key = parse_hotkey(shortcut)
    register = ctypes.windll.user32.RegisterHotKey
    register.argtypes = (
        ctypes.c_void_p,
        ctypes.c_int,
        ctypes.c_uint,
        ctypes.c_uint,
    )
    register.restype = ctypes.c_int
    return bool(
        register(hwnd, hotkey_id, modifiers | MOD_NOREPEAT, virtual_key)
    )


def unregister_hotkeys(hwnd: int, hotkey_ids: tuple[int, ...]) -> bool:
    if os.name != "nt":
        return False
    unregister = ctypes.windll.user32.UnregisterHotKey
    unregister.argtypes = (ctypes.c_void_p, ctypes.c_int)
    unregister.restype = ctypes.c_int
    succeeded = True
    for hotkey_id in hotkey_ids:
        succeeded = bool(unregister(hwnd, hotkey_id)) and succeeded
    return succeeded


def running_process_names() -> set[str]:
    if os.name != "nt":
        return set()
    result = subprocess.run(
        ["tasklist", "/fo", "csv", "/nh"],
        capture_output=True,
        check=False,
        timeout=10,
        shell=False,
    )
    if result.returncode:
        detail = result.stderr.decode(errors="replace").strip()
        raise OSError(f"Не удалось получить список процессов: {detail}")
    output = result.stdout.decode(errors="replace")
    return {row[0].casefold() for row in csv.reader(output.splitlines()) if row}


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
