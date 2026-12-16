from __future__ import annotations

import ctypes
import os
import subprocess
import sys


def is_windows() -> bool:
    return os.name == "nt"


def is_admin() -> bool:
    if not is_windows():
        return False
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except (AttributeError, OSError):
        return False


def relaunch_as_admin() -> None:
    if not is_windows():
        raise OSError("Restarting with elevated rights is only available on Windows.")
    parameters = subprocess.list2cmdline(sys.argv)
    result = ctypes.windll.shell32.ShellExecuteW(
        None, "runas", sys.executable, parameters, None, 1
    )
    if result <= 32:
        raise OSError(f"Windows could not start the UAC restart (code {result}).")
