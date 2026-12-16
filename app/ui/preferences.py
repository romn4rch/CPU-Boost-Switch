from __future__ import annotations

from PySide6.QtCore import QSettings
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QFormLayout,
    QLabel,
    QLineEdit,
    QPlainTextEdit,
    QTabWidget,
    QVBoxLayout,
    QWidget,
)

from app.core.user_profiles import ProfileConfig, ProfileStore
from app.core.windows_integration import parse_hotkey
from app.ui.constants import MODE_LABELS


class PreferencesDialog(QDialog):
    def __init__(
        self,
        settings: QSettings,
        profile_store: ProfileStore,
        profile_config: ProfileConfig,
        parent=None,
    ) -> None:
        super().__init__(parent)
        self.settings = settings
        self.profile_store = profile_store
        self.profile_config = profile_config
        self.setWindowTitle("Настройки CPU Boost Switch")
        self.resize(620, 540)

        tabs = QTabWidget(self)
        tabs.addTab(self._general_tab(), "Общие")
        tabs.addTab(self._hotkeys_tab(), "Горячие клавиши")
        tabs.addTab(self._telemetry_tab(), "Телеметрия")
        tabs.addTab(self._profiles_tab(), "Профили")
        self.validation_label = QLabel()
        self.validation_label.setWordWrap(True)

        buttons = QDialogButtonBox(
            QDialogButtonBox.StandardButton.Save
            | QDialogButtonBox.StandardButton.Cancel
        )
        buttons.accepted.connect(self._save)
        buttons.rejected.connect(self.reject)
        layout = QVBoxLayout(self)
        layout.addWidget(tabs)
        layout.addWidget(self.validation_label)
        layout.addWidget(buttons)

    def _general_tab(self):
        tab = QWidget(self)
        self.quick_toggle = self._checkbox("tray/quickToggle", True)
        self.mode_a = self._mode_combo("tray/modeA", 0)
        self.mode_b = self._mode_combo("tray/modeB", 2)
        self.toast_on_toggle = self._checkbox("tray/toastOnToggle", True)
        self.notifications = self._checkbox("notifications/enabled", True)
        form = QFormLayout(tab)
        form.addRow(self.quick_toggle)
        form.addRow("Режим A при щелчке:", self.mode_a)
        form.addRow("Режим B при щелчке:", self.mode_b)
        form.addRow(self.toast_on_toggle)
        form.addRow(self.notifications)
        form.addRow(
            QLabel(
                "Один щелчок по значку переключает A/B; двойной щелчок открывает окно."
            )
        )
        return tab

    def _hotkeys_tab(self):
        tab = QWidget(self)
        self.favorite_enabled = self._checkbox("hotkey/enabled", False)
        self.favorite_shortcut = self._line_edit(
            "hotkey/favoriteShortcut", "Ctrl+Alt+F12"
        )
        self.cycle_enabled = self._checkbox("hotkey/cycleEnabled", False)
        self.cycle_shortcut = self._line_edit(
            "hotkey/cycleShortcut", "Ctrl+Alt+F11"
        )
        self.off_enabled = self._checkbox("hotkey/offEnabled", False)
        self.off_shortcut = self._line_edit("hotkey/offShortcut", "Ctrl+Alt+F10")
        form = QFormLayout(tab)
        form.addRow(self.favorite_enabled)
        form.addRow("Любимый режим (переключение 0 ↔ 2):", self.favorite_shortcut)
        form.addRow(self.cycle_enabled)
        form.addRow("Цикл режимов 0–6:", self.cycle_shortcut)
        form.addRow(self.off_enabled)
        form.addRow("Выключить boost (режим 0):", self.off_shortcut)
        form.addRow(
            QLabel("Используйте формат Ctrl+Alt+F12. Конфликт Windows будет показан.")
        )
        return tab

    def _telemetry_tab(self):
        tab = QWidget(self)
        self.telemetry_enabled = self._checkbox("telemetry/enabled", False)
        self.telemetry_interval = QComboBox(tab)
        for seconds in (1, 2, 3):
            self.telemetry_interval.addItem(f"{seconds} с", seconds)
        self.telemetry_interval.setCurrentIndex(
            max(0, self.telemetry_interval.findData(
                self.settings.value("telemetry/interval", 2, type=int)
            ))
        )
        self.pause_hidden = self._checkbox("telemetry/pauseWhenHidden", True)
        form = QFormLayout(tab)
        form.addRow(self.telemetry_enabled)
        form.addRow("Интервал:", self.telemetry_interval)
        form.addRow(self.pause_hidden)
        form.addRow(
            QLabel(
                "Частота — оценка Windows, а не гарантия фактической частоты ядер. "
                "Опрос выполняется в worker-потоке."
            )
        )
        return tab

    def _profiles_tab(self):
        tab = QWidget(self)
        config = self.profile_config
        self.profiles_enabled = QCheckBox("Включить автоматические профили", tab)
        self.profiles_enabled.setChecked(config.enabled)
        self.source_enabled = QCheckBox("Режимы при переходе AC/DC", tab)
        self.source_enabled.setChecked(config.power_source_enabled)
        self.profile_ac_mode = self._mode_combo_value(config.ac_mode)
        self.profile_dc_mode = self._mode_combo_value(config.dc_mode)
        self.process_enabled = QCheckBox("Правила по запущенным процессам", tab)
        self.process_enabled.setChecked(config.process_rules_enabled)
        rules = "\n".join(f"{name}={mode}" for name, mode in config.process_rules)
        exclusions = "\n".join(config.exclusions)
        self.process_rules = QPlainTextEdit(rules, tab)
        self.process_rules.setPlaceholderText("game.exe=2\neditor.exe=1")
        self.process_exclusions = QPlainTextEdit(exclusions, tab)
        self.process_exclusions.setPlaceholderText("never-override.exe")
        self.process_interval = QComboBox(tab)
        for seconds in (5, 10, 15, 30, 60):
            self.process_interval.addItem(f"{seconds} с", seconds)
        self.process_interval.setCurrentIndex(
            max(
                0,
                self.process_interval.findData(config.process_interval_seconds),
            )
        )
        form = QFormLayout(tab)
        form.addRow(self.profiles_enabled)
        form.addRow(self.source_enabled)
        form.addRow("При сети (AC):", self.profile_ac_mode)
        form.addRow("При батарее (DC):", self.profile_dc_mode)
        form.addRow(self.process_enabled)
        form.addRow("Правила exe=режим:", self.process_rules)
        form.addRow("Исключения (.exe):", self.process_exclusions)
        form.addRow("Период поиска процессов:", self.process_interval)
        form.addRow(
            QLabel(
                f"Файл: {self.profile_store.path}\n"
                "Правила по умолчанию выключены. Применённые значения "
                "восстанавливаются только если их не менял пользователь."
            )
        )
        return tab

    def _checkbox(self, key: str, default: bool) -> QCheckBox:
        checkbox = QCheckBox(self._checkbox_label(key), self)
        checkbox.setChecked(self.settings.value(key, default, type=bool))
        return checkbox

    @staticmethod
    def _checkbox_label(key: str) -> str:
        return {
            "tray/quickToggle": "Включить быстрый щелчок по значку трея",
            "tray/toastOnToggle": "Уведомлять при быстром переключении",
            "notifications/enabled": "Разрешить всплывающие уведомления",
            "hotkey/enabled": "Включить горячую клавишу любимого режима",
            "hotkey/cycleEnabled": "Включить горячую клавишу цикла режимов",
            "hotkey/offEnabled": "Включить горячую клавишу отключения boost",
            "telemetry/enabled": "Показывать живую телеметрию",
            "telemetry/pauseWhenHidden": "Приостанавливать опрос, когда окно скрыто",
        }[key]

    def _line_edit(self, key: str, default: str) -> QLineEdit:
        value = self.settings.value(key, default, type=str)
        edit = QLineEdit(value, self)
        edit.setPlaceholderText(default)
        return edit

    def _mode_combo(self, key: str, default: int) -> QComboBox:
        return self._mode_combo_value(self.settings.value(key, default, type=int))

    def _mode_combo_value(self, value: int) -> QComboBox:
        combo = QComboBox(self)
        for mode, label in MODE_LABELS.items():
            combo.addItem(label, mode)
        combo.setCurrentIndex(max(0, combo.findData(value)))
        return combo

    def _save(self) -> None:
        try:
            self._validate_hotkeys()
            profile = self._read_profile()
            self.profile_store.save(profile)
        except (OSError, TypeError, ValueError) as exc:
            self.validation_label.setText(str(exc))
            return
        values = {
            "tray/quickToggle": self.quick_toggle.isChecked(),
            "tray/modeA": self.mode_a.currentData(),
            "tray/modeB": self.mode_b.currentData(),
            "tray/toastOnToggle": self.toast_on_toggle.isChecked(),
            "notifications/enabled": self.notifications.isChecked(),
            "hotkey/enabled": self.favorite_enabled.isChecked(),
            "hotkey/favoriteShortcut": self.favorite_shortcut.text().strip(),
            "hotkey/cycleEnabled": self.cycle_enabled.isChecked(),
            "hotkey/cycleShortcut": self.cycle_shortcut.text().strip(),
            "hotkey/offEnabled": self.off_enabled.isChecked(),
            "hotkey/offShortcut": self.off_shortcut.text().strip(),
            "telemetry/enabled": self.telemetry_enabled.isChecked(),
            "telemetry/interval": self.telemetry_interval.currentData(),
            "telemetry/pauseWhenHidden": self.pause_hidden.isChecked(),
        }
        for key, value in values.items():
            self.settings.setValue(key, value)
        self.profile_config = profile
        self.accept()

    def _validate_hotkeys(self) -> None:
        active = []
        for enabled, edit in (
            (self.favorite_enabled, self.favorite_shortcut),
            (self.cycle_enabled, self.cycle_shortcut),
            (self.off_enabled, self.off_shortcut),
        ):
            if enabled.isChecked():
                active.append(parse_hotkey(edit.text()))
        if len(active) != len(set(active)):
            raise ValueError("Включённые горячие клавиши не должны повторяться.")

    def _read_profile(self) -> ProfileConfig:
        rules = []
        for line_number, line in enumerate(self.process_rules.toPlainText().splitlines(), 1):
            line = line.strip()
            if not line:
                continue
            name, separator, mode = line.partition("=")
            if not separator or not mode.strip().isdigit():
                raise ValueError(f"Строка правила {line_number}: используйте exe=0–6.")
            rules.append({"exe": name.strip(), "mode": int(mode.strip())})
        exclusions = [
            line.strip()
            for line in self.process_exclusions.toPlainText().splitlines()
            if line.strip()
        ]
        return ProfileConfig.from_json(
            {
                "enabled": self.profiles_enabled.isChecked(),
                "power_source": {
                    "enabled": self.source_enabled.isChecked(),
                    "ac_mode": self.profile_ac_mode.currentData(),
                    "dc_mode": self.profile_dc_mode.currentData(),
                },
                "processes": {
                    "enabled": self.process_enabled.isChecked(),
                    "rules": rules,
                    "exclusions": exclusions,
                },
                "process_interval_seconds": self.process_interval.currentData(),
            }
        )
