from __future__ import annotations

import ctypes
import logging
from collections.abc import Callable
from pathlib import Path

from PySide6.QtCore import QSettings, QThreadPool, QTimer, Signal
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QHBoxLayout,
    QLabel,
    QMainWindow,
    QMessageBox,
    QPlainTextEdit,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.core import admin, windows_integration
from app.core.power_controller import (
    ApplyError,
    ApplyResult,
    PowerController,
    PowerStatus,
)
from app.ui.worker import Worker
from app.utils.logger import recent_power_commands

logger = logging.getLogger(__name__)

MODE_LABELS = {
    0: "0 — Выключено",
    1: "1 — Включено",
    2: "2 — Агрессивный",
    3: "3 — Энергоэффективный",
    4: "4 — Энергоэффективный агрессивный",
    5: "5 — Агрессивный (гарантированная частота)",
    6: "6 — Энергоэффективный агрессивный (гарантированная частота)",
}

DARK_STYLE = """
QWidget { background: #111827; color: #e5e7eb; font-size: 14px; }
QLabel#title { font-size: 23px; font-weight: 700; color: #f9fafb; }
QLabel#card { background: #1f2937; border: 1px solid #374151; border-radius: 10px; padding: 14px; }
QComboBox, QPushButton { background: #1f2937; border: 1px solid #4b5563; border-radius: 7px; padding: 8px 10px; }
QPushButton:hover { background: #374151; }
QPushButton#primary { background: #2563eb; border-color: #2563eb; font-weight: 600; }
QPushButton#primary:hover { background: #1d4ed8; }
QComboBox QAbstractItemView { background: #1f2937; selection-background-color: #2563eb; }
"""

LIGHT_STYLE = """
QWidget { background: #f3f4f6; color: #111827; font-size: 14px; }
QLabel#title { font-size: 23px; font-weight: 700; color: #111827; }
QLabel#card { background: #ffffff; border: 1px solid #d1d5db; border-radius: 10px; padding: 14px; }
QComboBox, QPushButton { background: #ffffff; border: 1px solid #9ca3af; border-radius: 7px; padding: 8px 10px; }
QPushButton:hover { background: #e5e7eb; }
QPushButton#primary { background: #2563eb; color: #ffffff; border-color: #2563eb; font-weight: 600; }
QPushButton#primary:hover { background: #1d4ed8; }
QComboBox QAbstractItemView { background: #ffffff; selection-background-color: #2563eb; }
"""


class MainWindow(QMainWindow):
    statusChanged = Signal(object)
    stateChanged = Signal(str)

    def __init__(
        self,
        controller: PowerController,
        restart_callback: Callable[[], None],
        log_path: Path,
    ) -> None:
        super().__init__()
        self.controller = controller
        self.restart_callback = restart_callback
        self.log_path = log_path
        self.pool = QThreadPool(self)
        self.pool.setMaxThreadCount(1)
        self._source_pool = QThreadPool(self)
        self._source_pool.setMaxThreadCount(1)
        self._workers: set[Worker] = set()
        self._source_workers: set[Worker] = set()
        self._busy = False
        self._shutting_down = False
        self._tray_available = False
        self._last_power_source: bool | None = None
        self._power_source_error = False
        self._hotkey_registered = False
        self.current_status: PowerStatus | None = None
        self.current_state = "loading"
        self.settings = QSettings("CPUBoostSwitch", "CPU Boost Switch")

        self.setWindowTitle("CPU Boost Switch")
        self.setMinimumWidth(470)
        self._build_ui()
        self.apply_theme(self.settings.value("theme", "dark") == "light")
        self._initialize_optional_features()
        self.set_admin_status()
        self.refresh_status()
        self._power_source_timer = QTimer(self)
        self._power_source_timer.setInterval(15_000)
        self._power_source_timer.timeout.connect(self._poll_power_source)
        if admin.is_windows():
            self._power_source_timer.start()
            self._poll_power_source()

    def _build_ui(self) -> None:
        root = QWidget(self)
        layout = QVBoxLayout(root)
        layout.setContentsMargins(24, 22, 24, 22)
        layout.setSpacing(14)

        title = QLabel("CPU Boost Switch")
        title.setObjectName("title")
        layout.addWidget(title)
        self.scheme_label = QLabel("Схема питания: загружается…")
        self.scheme_label.setObjectName("card")
        layout.addWidget(self.scheme_label)

        self.admin_label = QLabel()
        self.admin_label.setObjectName("card")
        layout.addWidget(self.admin_label)
        self.power_source_label = QLabel("Источник питания: определяется…")
        layout.addWidget(self.power_source_label)

        layout.addWidget(QLabel("Желаемые значения PERFBOOSTMODE"))
        self.ac_combo = self._make_mode_combo()
        self.dc_combo = self._make_mode_combo()
        for label, combo in (("От сети (AC)", self.ac_combo), ("От батареи (DC)", self.dc_combo)):
            row = QHBoxLayout()
            row.addWidget(QLabel(label), 1)
            row.addWidget(combo, 2)
            layout.addLayout(row)

        self.current_values_label = QLabel("Текущие AC/DC: загружаются…")
        self.current_values_label.setObjectName("card")
        layout.addWidget(self.current_values_label)

        buttons = QHBoxLayout()
        self.apply_sync_button = QPushButton("Применить AC + DC")
        self.apply_sync_button.setObjectName("primary")
        self.apply_sync_button.clicked.connect(
            lambda: self.apply_selected("sync")
        )
        self.apply_ac_button = QPushButton("Только AC")
        self.apply_ac_button.clicked.connect(lambda: self.apply_selected("ac"))
        self.apply_dc_button = QPushButton("Только DC")
        self.apply_dc_button.clicked.connect(lambda: self.apply_selected("dc"))
        for button in (self.apply_sync_button, self.apply_ac_button, self.apply_dc_button):
            buttons.addWidget(button)
        layout.addLayout(buttons)

        controls = QHBoxLayout()
        self.refresh_button = QPushButton("Обновить статус")
        self.refresh_button.clicked.connect(self.refresh_status)
        self.admin_button = QPushButton("Перезапустить от администратора")
        self.admin_button.clicked.connect(self._restart_as_admin)
        self.diagnostics_button = QPushButton("Последние команды")
        self.diagnostics_button.clicked.connect(self._show_diagnostics)
        self.theme_button = QPushButton()
        self.theme_button.clicked.connect(self.toggle_theme)
        controls.addWidget(self.refresh_button)
        controls.addWidget(self.admin_button)
        controls.addWidget(self.diagnostics_button)
        controls.addWidget(self.theme_button)
        layout.addLayout(controls)

        options = QHBoxLayout()
        self.autostart_checkbox = QCheckBox("Запускать свёрнутым при входе")
        self.autostart_checkbox.toggled.connect(self._set_autostart)
        self.hotkey_checkbox = QCheckBox("Горячая клавиша Ctrl+Alt+F12")
        self.hotkey_checkbox.toggled.connect(self._set_hotkey_enabled)
        options.addWidget(self.autostart_checkbox)
        options.addWidget(self.hotkey_checkbox)
        layout.addLayout(options)

        self.unhide_button = QPushButton("Разблокировать PERFBOOSTMODE…")
        self.unhide_button.clicked.connect(self._unhide_perfboostmode)
        self.unhide_button.hide()
        layout.addWidget(self.unhide_button)

        self.status_label = QLabel("Готово")
        self.status_label.setWordWrap(True)
        layout.addWidget(self.status_label)
        self.setCentralWidget(root)

    @staticmethod
    def _make_mode_combo() -> QComboBox:
        combo = QComboBox()
        combo.setPlaceholderText("Выберите режим")
        for value, label in MODE_LABELS.items():
            combo.addItem(label, value)
        combo.setCurrentIndex(-1)
        return combo

    def set_tray_available(self, available: bool) -> None:
        self._tray_available = available

    def set_admin_status(self) -> None:
        elevated = admin.is_admin()
        self.admin_label.setText(
            "Права администратора: есть" if elevated else "Права администратора: нет"
        )
        self.admin_button.setEnabled(not elevated and admin.is_windows())
        self._emit_status()

    def _initialize_optional_features(self) -> None:
        self.autostart_checkbox.blockSignals(True)
        self.autostart_checkbox.setChecked(windows_integration.is_autostart_enabled())
        self.autostart_checkbox.blockSignals(False)
        if not admin.is_windows():
            self.autostart_checkbox.setEnabled(False)
            self.hotkey_checkbox.setEnabled(False)
        hotkey_enabled = self.settings.value("hotkey/enabled", False, type=bool)
        if hotkey_enabled:
            self.hotkey_checkbox.setChecked(True)

    def refresh_status(self) -> None:
        self._run_job(self.controller.get_status, self._show_status)

    def apply_selected(self, target: str) -> None:
        ac_value = self._selected_value(self.ac_combo) if target in {"ac", "sync"} else None
        dc_value = self._selected_value(self.dc_combo) if target in {"dc", "sync"} else None
        if target == "ac":
            dc_value = None
        elif target == "dc":
            ac_value = None
        if (target == "ac" and ac_value is None) or (target == "dc" and dc_value is None):
            self._show_warning("Сначала выберите режим для выбранного источника питания.")
            return
        if target == "sync" and (ac_value is None or dc_value is None):
            self._show_warning("Для синхронного применения выберите режимы AC и DC.")
            return
        self._apply_values(ac_value, dc_value)

    def apply_mode(self, mode: int, target: str) -> None:
        if mode not in range(7) or target not in {"ac", "dc", "sync"}:
            return
        ac_value = mode if target in {"ac", "sync"} else None
        dc_value = mode if target in {"dc", "sync"} else None
        self._apply_values(ac_value, dc_value)

    def _apply_values(self, ac_value: int | None, dc_value: int | None) -> None:
        if self._busy or self._shutting_down:
            return
        self.status_label.setText("Применение настроек…")
        self._set_state("applying")
        self._run_job(
            lambda: self.controller.apply(ac_value=ac_value, dc_value=dc_value),
            self._show_apply_result,
        )

    def _run_job(self, function: Callable, on_success: Callable) -> None:
        if self._shutting_down or self._busy:
            return
        self._busy = True
        self._set_controls_enabled(False)
        worker = Worker(function)
        self._workers.add(worker)
        worker.signals.result.connect(on_success)
        worker.signals.error.connect(self._handle_error)
        worker.signals.finished.connect(
            lambda current=worker: self._job_finished(current)
        )
        self.pool.start(worker)

    def _job_finished(self, worker: Worker) -> None:
        self._workers.discard(worker)
        self._busy = False
        if not self._shutting_down:
            self._set_controls_enabled(True)

    def _show_status(self, status: PowerStatus) -> None:
        self.current_status = status
        self.scheme_label.setText(
            f"Активная схема: {status.scheme_name}\n{status.scheme_guid}"
        )
        self.current_values_label.setText(
            f"Текущие значения: AC {self._format_value(status.ac_value)}"
            f"   ·   DC {self._format_value(status.dc_value)}"
        )
        self._select_if_supported(self.ac_combo, status.ac_value)
        self._select_if_supported(self.dc_combo, status.dc_value)
        self.status_label.setText("Статус обновлён")
        self._set_state("ready")
        self._emit_status()

    def _show_apply_result(self, result: ApplyResult) -> None:
        parts = []
        if result.requested_ac is not None:
            parts.append(
                f"AC {self._format_value(result.actual_ac)}"
                if result.actual_ac is not None
                else "AC —"
            )
        if result.requested_dc is not None:
            parts.append(
                f"DC {self._format_value(result.actual_dc)}"
                if result.actual_dc is not None
                else "DC —"
            )
        self.status_label.setText("Применено: " + " · ".join(parts))
        self._set_state("ready")
        QTimer.singleShot(0, self.refresh_status)

    def _handle_error(self, error: Exception) -> None:
        logger.error("Operation failed: %s", error)
        self.status_label.setText(f"Ошибка: {error}")
        self._set_state("error")
        self.unhide_button.setVisible(
            isinstance(error, Exception)
            and bool(getattr(error, "setting_hidden", False))
        )
        if isinstance(error, ApplyError):
            result = error.result
            parts = []
            if result.requested_ac is not None:
                actual = self._format_value(result.actual_ac)
                parts.append(
                    f"AC {'записано' if result.ac_written else 'не записано'} "
                    f"(сейчас {actual})"
                )
            if result.requested_dc is not None:
                actual = self._format_value(result.actual_dc)
                parts.append(
                    f"DC {'записано' if result.dc_written else 'не записано'} "
                    f"(сейчас {actual})"
                )
            self.current_values_label.setText("Частичный результат: " + "; ".join(parts))
        QMessageBox.critical(self, "Ошибка CPU Boost Switch", str(error))

    def apply_theme(self, light: bool) -> None:
        from PySide6.QtWidgets import QApplication

        self._light_theme = light
        app = QApplication.instance()
        if app is not None:
            app.setStyleSheet(LIGHT_STYLE if light else DARK_STYLE)
        self.theme_button.setText("Тёмная тема" if light else "Светлая тема")
        self.settings.setValue("theme", "light" if light else "dark")

    def toggle_theme(self) -> None:
        self.apply_theme(not self._light_theme)

    def theme_is_light(self) -> bool:
        return self._light_theme

    def tray_status_text(self) -> str:
        if self.current_status is None:
            values = "AC — / DC —"
        else:
            values = (
                f"AC {self._format_tooltip_value(self.current_status.ac_value)} / "
                f"DC {self._format_tooltip_value(self.current_status.dc_value)}"
            )
        rights = "админ" if admin.is_admin() else "обычный запуск"
        source = "источник: ошибка" if self._power_source_error else (
            "сеть"
            if self._last_power_source is True
            else "батарея"
            if self._last_power_source is False
            else "источник неизвестен"
        )
        return f"{values} | {source} | {rights}"

    def show_window(self) -> None:
        self.showNormal()
        self.raise_()
        self.activateWindow()

    def show_diagnostics(self) -> None:
        self._show_diagnostics()

    def toggle_favorite_mode(self) -> None:
        status = self.current_status
        mode = (
            2
            if status is not None and status.ac_value == 0 and status.dc_value == 0
            else 0
        )
        self.apply_mode(mode, "sync")

    def nativeEvent(self, event_type, message):
        if admin.is_windows():
            from ctypes import wintypes

            native_message = ctypes.cast(
                int(message), ctypes.POINTER(wintypes.MSG)
            ).contents
            if (
                native_message.message == windows_integration.WM_HOTKEY
                and native_message.wParam == windows_integration.HOTKEY_ID
            ):
                self.toggle_favorite_mode()
                return True, 0
        return super().nativeEvent(event_type, message)

    def shutdown(self) -> None:
        if self._shutting_down:
            return
        self._shutting_down = True
        self._power_source_timer.stop()
        if self._hotkey_registered:
            if not windows_integration.unregister_favorite_hotkey(int(self.winId())):
                logger.warning("Windows did not unregister Ctrl+Alt+F12 on shutdown")
            self._hotkey_registered = False
        self._set_controls_enabled(False)
        self.pool.waitForDone(-1)
        self._source_pool.waitForDone(-1)

    def _restart_as_admin(self) -> None:
        if self._busy:
            self._show_warning("Дождитесь завершения текущей операции.")
            return
        try:
            self.restart_callback()
        except OSError as exc:
            self._show_warning(str(exc))

    def _emit_status(self) -> None:
        self.statusChanged.emit(
            {
                "tooltip": self.tray_status_text(),
                "state": self.current_state,
                "ac": self.current_status.ac_value if self.current_status else None,
                "dc": self.current_status.dc_value if self.current_status else None,
                "admin": admin.is_admin(),
            }
        )

    def _set_state(self, state: str) -> None:
        self.current_state = state
        self.stateChanged.emit(state)
        self._emit_status()

    def _set_controls_enabled(self, enabled: bool) -> None:
        for widget in (
            self.ac_combo,
            self.dc_combo,
            self.apply_sync_button,
            self.apply_ac_button,
            self.apply_dc_button,
            self.refresh_button,
            self.theme_button,
            self.diagnostics_button,
            self.unhide_button,
        ):
            widget.setEnabled(enabled)
        self.admin_button.setEnabled(
            enabled and not admin.is_admin() and admin.is_windows()
        )
        self.autostart_checkbox.setEnabled(enabled and admin.is_windows())
        self.hotkey_checkbox.setEnabled(enabled and admin.is_windows())

    def _set_autostart(self, enabled: bool) -> None:
        if enabled and not self._tray_available:
            self.autostart_checkbox.blockSignals(True)
            self.autostart_checkbox.setChecked(False)
            self.autostart_checkbox.blockSignals(False)
            self._show_warning(
                "Автозапуск свёрнутым недоступен: системный трей не обнаружен."
            )
            return
        try:
            windows_integration.set_autostart(enabled)
            self.status_label.setText(
                "Автозапуск включён: приложение будет свёрнуто в трей."
                if enabled
                else "Автозапуск отключён."
            )
        except OSError as exc:
            self.autostart_checkbox.blockSignals(True)
            self.autostart_checkbox.setChecked(not enabled)
            self.autostart_checkbox.blockSignals(False)
            self._show_warning(f"Не удалось изменить автозапуск: {exc}")

    def _set_hotkey_enabled(self, enabled: bool) -> None:
        if enabled:
            registered = windows_integration.register_favorite_hotkey(int(self.winId()))
            if not registered:
                self.hotkey_checkbox.blockSignals(True)
                self.hotkey_checkbox.setChecked(False)
                self.hotkey_checkbox.blockSignals(False)
                self.settings.setValue("hotkey/enabled", False)
                self.status_label.setText(
                    "Не удалось зарегистрировать Ctrl+Alt+F12: сочетание занято."
                )
                return
            self._hotkey_registered = True
            self.settings.setValue("hotkey/enabled", True)
            self.status_label.setText(
                "Ctrl+Alt+F12 переключает Disabled (0) и Aggressive (2)."
            )
            return
        if self._hotkey_registered:
            if not windows_integration.unregister_favorite_hotkey(int(self.winId())):
                self.hotkey_checkbox.blockSignals(True)
                self.hotkey_checkbox.setChecked(True)
                self.hotkey_checkbox.blockSignals(False)
                self.status_label.setText(
                    "Windows не освободила Ctrl+Alt+F12; горячая клавиша оставлена включённой."
                )
                return
            self._hotkey_registered = False
        self.settings.setValue("hotkey/enabled", False)
        self.status_label.setText("Глобальная горячая клавиша отключена.")

    def _unhide_perfboostmode(self) -> None:
        if self._busy:
            self._show_warning("Дождитесь завершения текущей операции.")
            return
        if not admin.is_admin():
            self._show_warning(
                "Изменение видимости требует прав администратора. "
                "Используйте кнопку UAC, затем подтвердите действие повторно."
            )
            return
        answer = QMessageBox.warning(
            self,
            "Разблокировать PERFBOOSTMODE?",
            "Windows скроет этот параметр по умолчанию. Продолжение явно "
            "изменит его видимость в powercfg; автоматически ничего не меняется.\n\n"
            "Обратная команда: powercfg /attributes "
            "54533251-82be-4824-96c1-47b60b740d00 "
            "be337238-0d82-4146-a960-4f3749d470c7 +ATTRIB_HIDE",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.Cancel,
            QMessageBox.StandardButton.Cancel,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self._run_job(
            self.controller.unhide_perfboostmode,
            lambda _result: self._unhide_succeeded(),
        )

    def _unhide_succeeded(self) -> None:
        self.unhide_button.hide()
        self.status_label.setText(
            "Видимость изменена. Обновление параметра PERFBOOSTMODE…"
        )
        self.refresh_status()

    def _show_diagnostics(self) -> None:
        dialog = QDialog(self)
        dialog.setWindowTitle("Последние команды powercfg")
        dialog.resize(780, 420)
        layout = QVBoxLayout(dialog)
        output = QPlainTextEdit(dialog)
        output.setReadOnly(True)
        commands = recent_power_commands(self.log_path)
        output.setPlainText(
            "\n".join(commands) if commands else "Команды powercfg ещё не выполнялись."
        )
        layout.addWidget(output)
        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Close)
        buttons.rejected.connect(dialog.reject)
        buttons.accepted.connect(dialog.accept)
        layout.addWidget(buttons)
        dialog.exec()

    def _poll_power_source(self) -> None:
        if self._shutting_down or self._source_workers:
            return
        worker = Worker(windows_integration.get_power_source)
        self._source_workers.add(worker)
        worker.signals.result.connect(self._power_source_changed)
        worker.signals.error.connect(self._handle_power_source_error)
        worker.signals.finished.connect(
            lambda current=worker: self._source_workers.discard(current)
        )
        self._source_pool.start(worker)

    def _power_source_changed(self, source_is_ac: bool | None) -> None:
        previous = self._last_power_source
        had_error = self._power_source_error
        self._power_source_error = False
        self._last_power_source = source_is_ac
        if source_is_ac is None:
            self.power_source_label.setText("Источник питания: неизвестен")
            self._emit_status()
            return
        self.power_source_label.setText(
            "Источник питания: сеть (AC)"
            if source_is_ac
            else "Источник питания: батарея (DC)"
        )
        self._emit_status()
        if had_error or (previous is not None and previous != source_is_ac):
            logger.info("Power source changed to %s", "AC" if source_is_ac else "DC")
            self.refresh_status()

    def _handle_power_source_error(self, error: Exception) -> None:
        logger.warning("Unable to read Windows power source: %s", error)
        self._power_source_error = True
        self.power_source_label.setText(
            "Источник питания: ошибка чтения; последнее значение может устареть"
        )
        self._emit_status()

    @staticmethod
    def _selected_value(combo: QComboBox) -> int | None:
        value = combo.currentData()
        return value if isinstance(value, int) else None

    @staticmethod
    def _select_if_supported(combo: QComboBox, value: int) -> None:
        if value in MODE_LABELS:
            combo.setCurrentIndex(combo.findData(value))
        else:
            combo.setCurrentIndex(-1)

    @staticmethod
    def _format_value(value: int | None) -> str:
        if value is None:
            return "неизвестно"
        if value in MODE_LABELS:
            return MODE_LABELS[value]
        return f"неизвестно ({value}, 0x{value:08X})"

    @staticmethod
    def _format_tooltip_value(value: int | None) -> str:
        short_labels = {
            0: "выкл",
            1: "вкл",
            2: "агресс",
            3: "эконом",
            4: "эконом+агресс",
            5: "агресс+частота",
            6: "эконом+агресс+частота",
        }
        if value is None:
            return "?"
        return f"{value} {short_labels.get(value, 'неизвестно')}"

    def _show_warning(self, message: str) -> None:
        QMessageBox.warning(self, "CPU Boost Switch", message)

    def closeEvent(self, event) -> None:
        if self._shutting_down or not self._tray_available:
            event.accept()
            if not self._shutting_down:
                self.shutdown()
                from PySide6.QtWidgets import QApplication

                QApplication.quit()
            return
        event.ignore()
        self.hide()
