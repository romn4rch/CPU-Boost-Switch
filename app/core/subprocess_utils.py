"""Single entry point for spawning child processes without console windows.

A windowed PyInstaller build has no console, so every console program
(powercfg, tasklist, ...) would otherwise open a visible conhost window that
flashes briefly. All subprocesses in the app must go through :func:`run_hidden`.
"""

from __future__ import annotations

import os
import subprocess
from collections.abc import Sequence
from typing import Any

CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0x08000000)
STARTF_USESHOWWINDOW = getattr(subprocess, "STARTF_USESHOWWINDOW", 0x00000001)
SW_HIDE = getattr(subprocess, "SW_HIDE", 0)


def hidden_window_kwargs() -> dict[str, Any]:
    """Return Popen keyword arguments that keep a child process invisible."""
    if os.name != "nt":
        return {}
    startupinfo = subprocess.STARTUPINFO()
    startupinfo.dwFlags |= STARTF_USESHOWWINDOW
    startupinfo.wShowWindow = SW_HIDE
    return {"creationflags": CREATE_NO_WINDOW, "startupinfo": startupinfo}


def run_hidden(
    command: Sequence[str], *, timeout: float | None = None
) -> subprocess.CompletedProcess[bytes]:
    """Run ``command`` silently, capturing its output as bytes."""
    return subprocess.run(
        list(command),
        capture_output=True,
        check=False,
        timeout=timeout,
        shell=False,
        stdin=subprocess.DEVNULL,
        **hidden_window_kwargs(),
    )
