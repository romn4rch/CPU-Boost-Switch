from __future__ import annotations

import ctypes
import logging
from collections.abc import Callable
from datetime import datetime
from pathlib import Path

from PySide6.QtCore import QSettings, QThreadPool, QTimer, Signal
from PySide6.QtGui import QFont, QGuiApplication
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QFileDialog,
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
from app.core.telemetry import TelemetrySample, read_telemetry
from app.core.user_profiles import (
    ProfileApplicator,
    ProfileConfig,
    ProfileStore,
    desired_profile_modes,
)
from app.ui.constants import MODE_LABELS
from app.ui.preferences import PreferencesDialog
from app.ui.worker import Worker
from app.utils.logger import recent_power_commands

logger = logging.getLogger(__name__)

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
    notificationRequested = Signal(str, str)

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
        self._registered_hotkeys: set[int] = set()
        self._hotkey_error = ""
        self._notification_pending: tuple[str, str] | None = None
        self.telemetry_sample: TelemetrySample | None = None
        self._telemetry_error = ""
        self._telemetry_workers: set[Worker] = set()
        self.current_status: PowerStatus | None = None
        self.current_state = "loading"
        self.settings = QSettings("CPUBoostSwitch", "CPU Boost Switch")
        self.profile_store = ProfileStore()
        self.profile_applicator = ProfileApplicator()
        try:
            self.profile_config = self.profile_store.load()
            self._profile_load_error = ""
        except (OSError, TypeError, ValueError) as exc:
            self.profile_config = ProfileConfig()
            self._profile_load_error = str(exc)

        self.setWindowTitle("CPU Boost Switch")
        self.setMinimumWidth(470)
        self._build_ui()
        self.apply_theme(self.settings.value("theme", "dark") == "light")
        self._power_source_timer = QTimer(self)
        self._power_source_timer.setInterval(15_000)
        self._power_source_timer.timeout.connect(self._poll_power_source)
        self._telemetry_timer = QTimer(self)
        self._telemetry_timer.timeout.connect(self._poll_telemetry)
        self._profile_timer = QTimer(self)
        self._profile_timer.timeout.connect(self._poll_profile)
        self._initialize_optional_features()
        self.set_admin_status()
        self.refresh_status()
        if admin.is_windows():
            self._power_source_timer.start()
            self._poll_power_source()
            self._configure_telemetry()
            self._configure_profile_monitor()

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
        self.telemetry_label = QLabel("Телеметрия выключена")
        self.telemetry_label.setWordWrap(True)
        layout.addWidget(self.telemetry_label)
        self.package_temp_label = QLabel("Температура процессора: -- °C")
        self.package_temp_label.setObjectName("card")
        temp_font = QFont("Consolas")
        temp_font.setStyleHint(QFont.StyleHint.Monospace)
        self.package_temp_label.setFont(temp_font)
        self.package_temp_label.hide()
        layout.addWidget(self.package_temp_label)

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
        self.preferences_button = QPushButton("Настройки…")
        self.preferences_button.clicked.connect(self._open_preferences)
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
        self.hotkey_checkbox = QCheckBox("Горячая клавиша любимого режима")
        self.hotkey_checkbox.toggled.connect(self._set_hotkey_enabled)
        options.addWidget(self.autostart_checkbox)
        options.addWidget(self.hotkey_checkbox)
        options.addWidget(self.preferences_button)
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
        self.hotkey_checkbox.blockSignals(True)
        self.hotkey_checkbox.setChecked(hotkey_enabled)
        self.hotkey_checkbox.blockSignals(False)
        if admin.is_windows():
            error = self._sync_hotkeys()
            if error:
                self.status_label.setText(error)
        if self._profile_load_error:
            self.status_label.setText(
                f"Ошибка загрузки профилей: {self._profile_load_error}"
            )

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

    def _run_job(
        self,
        function: Callable,
        on_success: Callable,
        on_error: Callable | None = None,
    ) -> None:
        if self._shutting_down or self._busy:
            return
        self._busy = True
        self._set_controls_enabled(False)
        worker = Worker(function)
        self._workers.add(worker)
        worker.signals.result.connect(on_success)
        worker.signals.error.connect(on_error or self._handle_error)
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
        self.status_label.setText(
            self._hotkey_error or "Статус обновлён"
        )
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
        if (
            self._notification_pending
            and self.settings.value("notifications/enabled", True, type=bool)
        ):
            self.notificationRequested.emit(*self._notification_pending)
        self._notification_pending = None
        QTimer.singleShot(0, self.refresh_status)

    def _handle_error(self, error: Exception) -> None:
        self._notification_pending = None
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
        telemetry = ""
        if self.settings.value("telemetry/enabled", False, type=bool):
            if self._telemetry_error:
                telemetry = " | CPU: ошибка"
            elif self.telemetry_sample is None:
                telemetry = " | CPU: ожидание"
            else:
                frequency = (
                    f"{self.telemetry_sample.frequency_mhz:.0f} MHz"
                    if self.telemetry_sample.frequency_mhz is not None
                    else "? MHz"
                )
                usage = (
                    f"{self.telemetry_sample.usage_percent:.0f}%"
                    if self.telemetry_sample.usage_percent is not None
                    else "?%"
                )
                telemetry = f" | CPU {usage} · {frequency}"
        return f"{values} | {source}{telemetry} | {rights}"

    def show_window(self) -> None:
        self.showNormal()
        self.raise_()
        self.activateWindow()

    def show_diagnostics(self) -> None:
        self._show_diagnostics()

    def toggle_favorite_mode(self) -> None:
        # Mirrors toggle_tray_mode()'s quick-toggle pair (tray/modeA ↔
        # tray/modeB) so the hotkey and the tray left-click switch between
        # the same two user-selected modes (see issue #8).
        first = self.settings.value("tray/modeA", 0, type=int)
        second = self.settings.value("tray/modeB", 2, type=int)
        status = self.current_status
        mode = (
            second
            if status is not None
            and status.ac_value == first
            and status.dc_value == first
            else first
        )
        self._apply_with_notification(
            mode, "Горячая клавиша", MODE_LABELS.get(mode, str(mode))
        )

    def cycle_mode(self) -> None:
        status = self.current_status
        current = status.ac_value if status is not None else 0
        next_mode = (current + 1) % 7
        self._apply_with_notification(
            next_mode, "Режим PERFBOOSTMODE", MODE_LABELS[next_mode]
        )

    def turn_boost_off(self) -> None:
        self._apply_with_notification(0, "Boost выключен", "PERFBOOSTMODE 0")

    def toggle_tray_mode(self) -> None:
        if not self.settings.value("tray/quickToggle", True, type=bool):
            self.show_window()
            return
        first = self.settings.value("tray/modeA", 0, type=int)
        second = self.settings.value("tray/modeB", 2, type=int)
        current = self.current_status
        mode = (
            second
            if current is not None
            and current.ac_value == first
            and current.dc_value == first
            else first
        )
        self._apply_with_notification(
            mode, "Быстрое переключение", MODE_LABELS.get(mode, str(mode))
        )

    def _apply_with_notification(self, mode: int, title: str, message: str) -> None:
        if self._busy or self._shutting_down:
            return
        self._notification_pending = (title, message)
        self.apply_mode(mode, "sync")

    def nativeEvent(self, event_type, message):
        if admin.is_windows():
            from ctypes import wintypes

            native_message = ctypes.cast(
                int(message), ctypes.POINTER(wintypes.MSG)
            ).contents
            if native_message.message == windows_integration.WM_HOTKEY:
                if native_message.wParam == windows_integration.HOTKEY_ID:
                    self.toggle_favorite_mode()
                elif native_message.wParam == windows_integration.HOTKEY_CYCLE_ID:
                    self.cycle_mode()
                elif native_message.wParam == windows_integration.HOTKEY_OFF_ID:
                    self.turn_boost_off()
                return True, 0
            if (
                native_message.message == windows_integration.WM_POWERBROADCAST
                and native_message.wParam
                == windows_integration.PBT_APMPOWERSTATUSCHANGE
                # PBT_POWERSETTINGCHANGE is intentionally not handled here: it is
                # only delivered after RegisterPowerSettingNotification(), which
                # this app never calls. AC/DC transitions are already detected
                # via PBT_APMPOWERSTATUSCHANGE, which Windows broadcasts without
                # any registration (see issue #10).
            ):
                QTimer.singleShot(0, self._poll_power_source)
                QTimer.singleShot(0, self._poll_profile)
        return super().nativeEvent(event_type, message)

    def shutdown(self) -> None:
        if self._shutting_down:
            return
        self._shutting_down = True
        self._power_source_timer.stop()
        self._telemetry_timer.stop()
        self._profile_timer.stop()
        if self._registered_hotkeys:
            if not windows_integration.unregister_hotkeys(
                int(self.winId()), tuple(sorted(self._registered_hotkeys))
            ):
                logger.warning("Windows did not unregister all global hotkeys")
            self._registered_hotkeys.clear()
            self._hotkey_registered = False
        self._set_controls_enabled(False)
        self.pool.waitForDone(-1)
        self._source_pool.waitForDone(-1)
        if self.profile_applicator.has_state:
            try:
                status = self.controller.get_status()
                self.profile_applicator.reconcile(
                    status, (None, None), self.controller.apply
                )
            except Exception:
                logger.exception("Unable to restore power values on shutdown")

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
            self.preferences_button,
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
        self.settings.setValue("hotkey/enabled", enabled)
        error = self._sync_hotkeys()
        if error:
            self.settings.setValue("hotkey/enabled", not enabled)
            self.hotkey_checkbox.blockSignals(True)
            self.hotkey_checkbox.setChecked(not enabled)
            self.hotkey_checkbox.blockSignals(False)
            if enabled:
                self._sync_hotkeys()
            self.status_label.setText(error)
            return
        self.status_label.setText(
            "Глобальные горячие клавиши обновлены."
            if self._registered_hotkeys
            else "Глобальные горячие клавиши отключены."
        )

    def _sync_hotkeys(self) -> str | None:
        if self._registered_hotkeys:
            if not windows_integration.unregister_hotkeys(
                int(self.winId()), tuple(sorted(self._registered_hotkeys))
            ):
                self._hotkey_error = (
                    "Windows не сняла ранее зарегистрированные горячие клавиши."
                )
                return self._hotkey_error
            self._registered_hotkeys.clear()
        self._hotkey_registered = False
        if not admin.is_windows():
            return None
        shortcuts = (
            (
                windows_integration.HOTKEY_ID,
                self.settings.value(
                    "hotkey/favoriteShortcut", "Ctrl+Alt+F12", type=str
                ),
                self.settings.value("hotkey/enabled", False, type=bool),
            ),
            (
                windows_integration.HOTKEY_CYCLE_ID,
                self.settings.value(
                    "hotkey/cycleShortcut", "Ctrl+Alt+F11", type=str
                ),
                self.settings.value("hotkey/cycleEnabled", False, type=bool),
            ),
            (
                windows_integration.HOTKEY_OFF_ID,
                self.settings.value("hotkey/offShortcut", "Ctrl+Alt+F10", type=str),
                self.settings.value("hotkey/offEnabled", False, type=bool),
            ),
        )
        for hotkey_id, shortcut, enabled in shortcuts:
            if not enabled:
                continue
            try:
                registered = windows_integration.register_hotkey(
                    int(self.winId()), hotkey_id, shortcut
                )
            except ValueError as exc:
                registered = False
                error = str(exc)
            else:
                error = f"Сочетание {shortcut} занято или не зарегистрировано Windows."
            if not registered:
                if self._registered_hotkeys:
                    windows_integration.unregister_hotkeys(
                        int(self.winId()), tuple(sorted(self._registered_hotkeys))
                    )
                    self._registered_hotkeys.clear()
                self._hotkey_error = error
                return error
            self._registered_hotkeys.add(hotkey_id)
        self._hotkey_registered = windows_integration.HOTKEY_ID in self._registered_hotkeys
        self._hotkey_error = ""
        return None

    def _open_preferences(self) -> None:
        try:
            config = self.profile_store.load()
        except (OSError, TypeError, ValueError) as exc:
            self._show_warning(f"Не удалось загрузить профили: {exc}")
            return
        dialog = PreferencesDialog(
            self.settings, self.profile_store, config, self
        )
        if dialog.exec() != QDialog.DialogCode.Accepted:
            return
        self.profile_config = dialog.profile_config
        self.hotkey_checkbox.blockSignals(True)
        self.hotkey_checkbox.setChecked(
            self.settings.value("hotkey/enabled", False, type=bool)
        )
        self.hotkey_checkbox.blockSignals(False)
        error = self._sync_hotkeys()
        self._configure_telemetry()
        self._configure_profile_monitor()
        self._emit_status()
        if error:
            self.status_label.setText(error)
            self._show_warning(error)
        else:
            self.status_label.setText("Настройки сохранены.")
        self._poll_profile()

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
        dialog.resize(860, 500)
        layout = QVBoxLayout(dialog)
        output = QPlainTextEdit(dialog)
        output.setReadOnly(True)
        commands = recent_power_commands(self.log_path)
        report = (
            "CPU Boost Switch — отчёт диагностики\n"
            f"Создано: {datetime.now().astimezone().isoformat(timespec='seconds')}\n"
            f"Журнал: {self.log_path}\n\n"
            + ("\n".join(commands) if commands else "Команды powercfg ещё не выполнялись.")
        )
        output.setPlainText(report)
        layout.addWidget(output)
        actions = QHBoxLayout()
        copy_button = QPushButton("Копировать отчёт")
        copy_button.clicked.connect(lambda: self._copy_report(report))
        export_button = QPushButton("Экспорт схемы…")
        export_button.clicked.connect(self._export_power_scheme)
        import_button = QPushButton("Восстановить схему…")
        import_button.clicked.connect(self._import_power_scheme)
        actions.addWidget(copy_button)
        actions.addWidget(export_button)
        actions.addWidget(import_button)
        layout.addLayout(actions)
        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Close)
        buttons.rejected.connect(dialog.reject)
        buttons.accepted.connect(dialog.accept)
        layout.addWidget(buttons)
        dialog.exec()

    def _copy_report(self, report: str) -> None:
        QGuiApplication.clipboard().setText(report)
        self.status_label.setText("Отчёт диагностики скопирован.")

    def _export_power_scheme(self) -> None:
        file_path, _ = QFileDialog.getSaveFileName(
            self,
            "Экспортировать активную схему питания",
            "power-scheme-backup.pow",
            "Схема электропитания (*.pow)",
        )
        if not file_path:
            return
        self._run_job(
            lambda: self.controller.export_active_scheme(file_path),
            self._power_scheme_exported,
        )

    def _power_scheme_exported(self, file_path: Path) -> None:
        QMessageBox.information(
            self, "Резервная копия создана", f"Схема сохранена:\n{file_path}"
        )

    def _import_power_scheme(self) -> None:
        file_path, _ = QFileDialog.getOpenFileName(
            self,
            "Выбрать резервную копию схемы",
            "",
            "Схема электропитания (*.pow)",
        )
        if not file_path:
            return
        answer = QMessageBox.warning(
            self,
            "Восстановить схему питания?",
            "Схема будет импортирована как отдельная схема и активирована. "
            "Продолжить?",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.Cancel,
            QMessageBox.StandardButton.Cancel,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self._run_job(
            lambda: self.controller.import_power_scheme(file_path),
            self._power_scheme_imported,
        )

    def _power_scheme_imported(self, scheme_guid: str) -> None:
        QMessageBox.information(
            self,
            "Схема восстановлена",
            f"Импортированная схема активирована:\n{scheme_guid}",
        )
        self.refresh_status()

    def _configure_telemetry(self) -> None:
        enabled = self.settings.value("telemetry/enabled", False, type=bool)
        interval = self.settings.value("telemetry/interval", 2, type=int)
        self._telemetry_timer.setInterval(interval * 1000)
        if enabled and admin.is_windows():
            self.telemetry_label.setText(
                "Телеметрия включена. Частота — оценка, не гарантия фактических тактов."
            )
            self.package_temp_label.setText("Температура процессора: -- °C")
            self.package_temp_label.show()
            self._telemetry_timer.start()
            self._poll_telemetry()
        else:
            self._telemetry_timer.stop()
            self.telemetry_sample = None
            self._telemetry_error = ""
            self.telemetry_label.setText("Телеметрия выключена")
            self.package_temp_label.hide()
        self._emit_status()

    def _poll_telemetry(self) -> None:
        if self._shutting_down or self._telemetry_workers:
            return
        if (
            self.settings.value("telemetry/pauseWhenHidden", True, type=bool)
            and not self.isVisible()
        ):
            self.telemetry_label.setText("Телеметрия приостановлена: окно скрыто")
            return
        worker = Worker(read_telemetry)
        self._telemetry_workers.add(worker)
        worker.signals.result.connect(self._telemetry_updated)
        worker.signals.error.connect(self._telemetry_failed)
        worker.signals.finished.connect(
            lambda current=worker: self._telemetry_workers.discard(current)
        )
        self._source_pool.start(worker)

    def _telemetry_updated(self, sample: TelemetrySample) -> None:
        self.telemetry_sample = sample
        self._telemetry_error = ""
        frequency = (
            f"{sample.frequency_mhz:.0f} MHz"
            if sample.frequency_mhz is not None
            else "неизвестна"
        )
        usage = (
            f"{sample.usage_percent:.0f}%"
            if sample.usage_percent is not None
            else "сбор данных…"
        )
        self.telemetry_label.setText(
            f"Оценка частоты CPU: {frequency} · загрузка: {usage}. "
            "Частота не гарантирует фактические такты."
        )
        self.package_temp_label.setText(self._format_package_temp(sample.package_temp_c))
        self._emit_status()

    @staticmethod
    def _format_package_temp(value: float | None) -> str:
        if value is None:
            return "Температура процессора: -- °C (нет данных)"
        return f"Температура процессора: {value:5.1f} °C"

    def _telemetry_failed(self, error: Exception) -> None:
        message = str(error)
        if message != self._telemetry_error:
            logger.warning("CPU telemetry read failed: %s", error)
        self._telemetry_error = message
        self.telemetry_label.setText(f"Ошибка телеметрии: {error}")
        self.package_temp_label.setText(self._format_package_temp(None))
        self._emit_status()

    def _configure_profile_monitor(self) -> None:
        self._profile_timer.stop()
        if admin.is_windows() and (
            self.profile_config.enabled or self.profile_applicator.has_state
        ):
            self._profile_timer.setInterval(
                self.profile_config.process_interval_seconds * 1000
            )
            self._profile_timer.start()

    def _poll_profile(self) -> None:
        if (
            self._shutting_down
            or self._busy
            or not admin.is_windows()
            or (
                not self.profile_config.enabled
                and not self.profile_applicator.has_state
            )
        ):
            return
        self._run_job(
            self._run_profile_cycle,
            self._profile_cycle_completed,
            self._profile_cycle_failed,
        )

    def _run_profile_cycle(self) -> PowerStatus:
        status = self.controller.get_status()
        source = windows_integration.get_power_source()
        processes = (
            windows_integration.running_process_names()
            if self.profile_config.enabled
            and self.profile_config.process_rules_enabled
            else set()
        )
        desired = desired_profile_modes(self.profile_config, source, processes)
        changed = self.profile_applicator.reconcile(
            status, desired, self.controller.apply
        )
        return self.controller.get_status() if changed else status

    def _profile_cycle_completed(self, status: PowerStatus) -> None:
        self._show_status(status)

    def _profile_cycle_failed(self, error: Exception) -> None:
        logger.error("Automatic profile update failed: %s", error)
        self.status_label.setText(f"Ошибка автоматического профиля: {error}")
        self._set_state("error")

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
            if self.profile_config.enabled or self.profile_applicator.has_state:
                self._poll_profile()
            else:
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
