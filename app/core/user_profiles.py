from __future__ import annotations

import json
import os
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from app.core.power_controller import PowerStatus

_PROCESS_NAME = re.compile(r"^[A-Za-z0-9_. -]+\.exe$", re.IGNORECASE)
_PROFILE_DIRECTORY = "CPU-Boost-Switch"


@dataclass(frozen=True)
class ProfileConfig:
    enabled: bool = False
    power_source_enabled: bool = False
    ac_mode: int = 2
    dc_mode: int = 0
    process_rules_enabled: bool = False
    process_rules: tuple[tuple[str, int], ...] = ()
    exclusions: tuple[str, ...] = ()
    process_interval_seconds: int = 15

    @classmethod
    def from_json(cls, data: Any) -> ProfileConfig:
        if not isinstance(data, dict):
            raise TypeError("Файл профилей должен содержать JSON-объект.")
        enabled = _boolean(data, "enabled", False)
        source = data.get("power_source", {})
        processes = data.get("processes", {})
        if not isinstance(source, dict) or not isinstance(processes, dict):
            raise TypeError("Разделы power_source и processes должны быть объектами.")

        source_enabled = _boolean(source, "enabled", False)
        process_enabled = _boolean(processes, "enabled", False)
        ac_mode = _mode(source.get("ac_mode", 2), "AC")
        dc_mode = _mode(source.get("dc_mode", 0), "DC")
        interval = data.get("process_interval_seconds", 15)
        if isinstance(interval, bool) or interval not in (5, 10, 15, 30, 60):
            raise ValueError("Интервал проверки процессов должен быть 5–60 секунд.")

        rules_data = processes.get("rules", [])
        excludes_data = processes.get("exclusions", [])
        if not isinstance(rules_data, list) or not isinstance(excludes_data, list):
            raise TypeError("Правила и исключения процессов должны быть списками.")
        rules: list[tuple[str, int]] = []
        seen: set[str] = set()
        for item in rules_data:
            if not isinstance(item, dict):
                raise TypeError("Каждое правило процесса должно быть объектом.")
            name = _process_name(item.get("exe"))
            key = name.casefold()
            if key in seen:
                raise ValueError(f"Повторяется правило для {name}.")
            seen.add(key)
            rules.append((name, _mode(item.get("mode"), name)))
        exclusions = tuple(dict.fromkeys(_process_name(name) for name in excludes_data))
        return cls(
            enabled=enabled,
            power_source_enabled=source_enabled,
            ac_mode=ac_mode,
            dc_mode=dc_mode,
            process_rules_enabled=process_enabled,
            process_rules=tuple(rules),
            exclusions=exclusions,
            process_interval_seconds=interval,
        )

    def to_json(self) -> dict[str, Any]:
        return {
            "enabled": self.enabled,
            "power_source": {
                "enabled": self.power_source_enabled,
                "ac_mode": self.ac_mode,
                "dc_mode": self.dc_mode,
            },
            "processes": {
                "enabled": self.process_rules_enabled,
                "rules": [
                    {"exe": name, "mode": mode}
                    for name, mode in self.process_rules
                ],
                "exclusions": list(self.exclusions),
            },
            "process_interval_seconds": self.process_interval_seconds,
        }


class ProfileStore:
    def __init__(self, path: Path | None = None) -> None:
        if path is None:
            base = os.environ.get("APPDATA")
            root = Path(base) if base else Path.home() / ".config"
            path = root / _PROFILE_DIRECTORY / "profiles.json"
        self.path = path

    def load(self) -> ProfileConfig:
        if not self.path.exists():
            config = ProfileConfig()
            self.save(config)
            return config
        try:
            data = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as exc:
            raise ValueError(f"Не удалось прочитать файл профилей: {exc}") from exc
        return ProfileConfig.from_json(data)

    def save(self, config: ProfileConfig) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        temporary = self.path.with_suffix(self.path.suffix + ".tmp")
        try:
            temporary.write_text(
                json.dumps(config.to_json(), ensure_ascii=False, indent=2) + "\n",
                encoding="utf-8",
            )
            os.replace(temporary, self.path)
        except OSError:
            try:
                temporary.unlink(missing_ok=True)
            except OSError:
                pass
            raise


class ProfileApplicator:
    def __init__(self) -> None:
        self._scheme_guid: str | None = None
        self._baseline: list[int | None] = [None, None]
        self._last_applied: list[int | None] = [None, None]
        self._yielded_target: list[int | None] = [None, None]

    @property
    def has_state(self) -> bool:
        return self._scheme_guid is not None

    def reconcile(
        self,
        status: PowerStatus,
        desired: tuple[int | None, int | None],
        apply,
    ) -> bool:
        if self._scheme_guid != status.scheme_guid:
            self._scheme_guid = status.scheme_guid
            self._baseline = [status.ac_value, status.dc_value]
            self._last_applied = [None, None]
            self._yielded_target = [None, None]
        current_values = [status.ac_value, status.dc_value]
        requested: list[int | None] = [None, None]
        for index, target in enumerate(desired):
            current = current_values[index]
            previous = self._last_applied[index]
            if previous is not None and current != previous:
                self._baseline[index] = current
                self._last_applied[index] = None
                self._yielded_target[index] = target
            if target is None:
                self._yielded_target[index] = None
                if previous is not None and current == previous:
                    if current != self._baseline[index]:
                        requested[index] = self._baseline[index]
                    else:
                        self._last_applied[index] = None
            elif self._yielded_target[index] != target and target != current:
                requested[index] = target
            elif self._yielded_target[index] != target and self._last_applied[index] is None:
                self._last_applied[index] = target
        if requested == [None, None]:
            if desired == (None, None):
                self.reset()
            return False

        result = apply(ac_value=requested[0], dc_value=requested[1])
        actual_values = [result.actual_ac, result.actual_dc]
        for index, requested_value in enumerate(requested):
            if requested_value is not None:
                if requested_value == self._baseline[index]:
                    self._last_applied[index] = None
                else:
                    self._last_applied[index] = actual_values[index]
        if desired == (None, None):
            self.reset()
        return True

    def reset(self) -> None:
        self._scheme_guid = None
        self._baseline = [None, None]
        self._last_applied = [None, None]
        self._yielded_target = [None, None]


def desired_profile_modes(
    config: ProfileConfig,
    source_is_ac: bool | None,
    running_processes: set[str] | frozenset[str],
) -> tuple[int | None, int | None]:
    if not config.enabled:
        return None, None
    ac_mode = config.ac_mode if config.power_source_enabled else None
    dc_mode = config.dc_mode if config.power_source_enabled else None
    if (
        config.process_rules_enabled
        and source_is_ac is not None
        and not {name.casefold() for name in config.exclusions}.intersection(
            name.casefold() for name in running_processes
        )
    ):
        active = {name.casefold() for name in running_processes}
        for name, mode in config.process_rules:
            if name.casefold() in active:
                if source_is_ac:
                    ac_mode = mode
                else:
                    dc_mode = mode
                break
    return ac_mode, dc_mode


def _boolean(data: dict[str, Any], key: str, default: bool) -> bool:
    value = data.get(key, default)
    if not isinstance(value, bool):
        raise TypeError(f"Параметр {key} должен быть логическим.")
    return value


def _mode(value: Any, label: str) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value not in range(7):
        raise ValueError(f"Режим для {label} должен быть целым числом от 0 до 6.")
    return value


def _process_name(value: Any) -> str:
    if not isinstance(value, str) or _PROCESS_NAME.fullmatch(value.strip()) is None:
        raise ValueError(f"Некорректное имя процесса: {value!r}; ожидается имя .exe.")
    return value.strip()
