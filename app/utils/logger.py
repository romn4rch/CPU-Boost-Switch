from __future__ import annotations

import logging
import os
from logging.handlers import RotatingFileHandler
from pathlib import Path


def configure_logging() -> Path:
    app_data = os.environ.get("LOCALAPPDATA")
    base_dir = Path(app_data) if app_data else Path.home() / ".cpu-boost-switch"
    log_dir = base_dir / "CPU Boost Switch" / "logs"
    log_dir.mkdir(parents=True, exist_ok=True)
    log_path = log_dir / "app.log"

    root = logging.getLogger()
    root.setLevel(logging.INFO)
    if not any(
        isinstance(handler, RotatingFileHandler)
        and Path(handler.baseFilename) == log_path
        for handler in root.handlers
    ):
        handler = RotatingFileHandler(
            log_path, maxBytes=2_000_000, backupCount=3, encoding="utf-8"
        )
        handler.setFormatter(
            logging.Formatter("%(asctime)s %(levelname)s %(name)s: %(message)s")
        )
        root.addHandler(handler)
    return log_path


def recent_power_commands(log_path: Path, limit: int = 100) -> list[str]:
    if not 1 <= limit <= 100:
        raise ValueError("limit must be between 1 and 100")
    if not log_path.exists():
        return []
    with log_path.open("r", encoding="utf-8", errors="replace") as log_file:
        return [
            line.rstrip()
            for line in log_file
            if "powercfg " in line
        ][-limit:]
