from __future__ import annotations

import ctypes
import logging
from collections.abc import Callable
from datetime import datetime
from pathlib import Path

from PySide6.QtCore import QSettings, QThreadPool, QTimer, Signal
from PySide6.QtGui import QGuiApplication, QIcon
from PySide6.QtWidgets import (
    QApplication,
    QButtonGroup,
    QFileDialog,
    QHBoxLayout,
    QLabel,
    QMainWindow,
    QMessageBox,
    QPushButton,
    QStackedWidget,
    QVBoxLayout,
    QWidget,
)

from app.core import admin, windows_integration
from app.core.power_controller import (
    ApplyError,
    ApplyResult,
    PowerController,
    PowerStatus,
    friendly_scheme_name,
)
from app.core.telemetry import TelemetrySample, read_telemetry
from app.core.user_profiles import (
    ProfileApplicator,
    ProfileConfig,
    ProfileStore,
    desired_profile_modes,
)
from app.ui.constants import MODE_LABELS
from app.ui.theme import load_stylesheet
from app.ui.views.automation import AutomationView
from app.ui.views.overview import OverviewView
from app.ui.views.shortcuts import ShortcutsTrayView
from app.ui.views.telemetry import TelemetryLogsView
from app.ui.widgets import SegmentedControl
from app.ui.worker import Worker
from app.utils.logger import recent_power_commands
from app.utils.resources import resource_path
from app.version import __version__

logger = logging.getLogger(__name__)

_NAV_ITEMS = ("Overview", "Automation", "Shortcuts & Tray", "Telemetry & Logs")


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

        self.setWindowTitle(f"CPU Boost Switch v{__version__}")
        self.resize(1200, 780)
        self.setMinimumSize(760, 540)
        self._build_ui()
        app = QApplication.instance()
        if app is not None:
            app.setStyleSheet(load_stylesheet())
        self._power_source_timer = QTimer(self)
        self._power_source_timer.setInterval(15_000)
        self._power_source_timer.timeout.connect(self._poll_power_source)
        self._telemetry_timer = QTimer(self)
        self._telemetry_timer.timeout.connect(self._poll_telemetry)
        self._profile_timer = QTimer(self)
        self._profile_timer.timeout.connect(self._poll_profile)
        self._load_settings_into_views()
        self._initialize_optional_features()
        self.set_admin_status()
        self.refresh_status()
        if admin.is_windows():
            self._power_source_timer.start()
            self._poll_power_source()
            self._configure_telemetry()
            self._configure_profile_monitor()

    # ------------------------------------------------------------------
    # UI construction
    # ------------------------------------------------------------------
    def _build_ui(self) -> None:
        root = QWidget(self)
        root_layout = QVBoxLayout(root)
        root_layout.setContentsMargins(0, 0, 0, 0)
        root_layout.setSpacing(0)
        root_layout.addWidget(self._build_top_bar())

        body = QHBoxLayout()
        body.setContentsMargins(0, 0, 0, 0)
        body.setSpacing(0)
        body.addWidget(self._build_sidebar())

        self.overview_view = OverviewView()
        self.automation_view = AutomationView()
        self.shortcuts_view = ShortcutsTrayView()
        self.telemetry_view = TelemetryLogsView()

        self.stacked_widget = QStackedWidget()
        for view in (
            self.overview_view,
            self.automation_view,
            self.shortcuts_view,
            self.telemetry_view,
        ):
            self.stacked_widget.addWidget(view)
        body.addWidget(self.stacked_widget, 1)
        root_layout.addLayout(body, 1)

        self.setCentralWidget(root)
        self._wire_overview()
        self._wire_automation()
        self._wire_shortcuts()
        self._wire_telemetry()

        self.unhide_button = self._make_unhide_button()

    def _build_top_bar(self) -> QWidget:
        bar = QWidget()
        bar.setObjectName("TopBar")
        layout = QHBoxLayout(bar)
        layout.setContentsMargins(20, 12, 20, 12)
        layout.setSpacing(10)

        icon_label = QLabel()
        icon = QIcon(str(resource_path("assets/cpu-boost-switch.ico")))
        if not icon.isNull():
            icon_label.setPixmap(icon.pixmap(20, 20))
        layout.addWidget(icon_label)

        title = QLabel("CPU Boost Switch")
        title.setObjectName("AppTitle")
        layout.addWidget(title)
        layout.addStretch(1)

        self.admin_pill = QLabel("Standard user")
        self.admin_pill.setObjectName("StatusPill")
        self.scheme_pill = QLabel("Loading plan…")
        self.scheme_pill.setObjectName("StatusPill")
        self.admin_button = QPushButton("Restart as Admin")
        self.admin_button.clicked.connect(self._restart_as_admin)
        layout.addWidget(self.scheme_pill)
        layout.addWidget(self.admin_pill)
        layout.addWidget(self.admin_button)
        return bar

    def _build_sidebar(self) -> QWidget:
        sidebar = QWidget()
        sidebar.setObjectName("Sidebar")
        sidebar.setFixedWidth(210)
        layout = QVBoxLayout(sidebar)
        layout.setContentsMargins(10, 16, 10, 16)
        layout.setSpacing(4)

        section = QLabel("GENERAL")
        section.setObjectName("SidebarSection")
        layout.addWidget(section)

        self.nav_group = QButtonGroup(self)
        self.nav_group.setExclusive(True)
        self.nav_buttons: list[QPushButton] = []
        for index, name in enumerate(_NAV_ITEMS):
            button = QPushButton(name.replace("&", "&&"))
            button.setObjectName("NavItem")
            button.setCheckable(True)
            button.setFlat(True)
            if index == 0:
                button.setChecked(True)
            self.nav_group.addButton(button, index)
            layout.addWidget(button)
            self.nav_buttons.append(button)
        self.nav_group.idClicked.connect(self._navigate_to)

        layout.addStretch(1)

        status_card = QWidget()
        status_card.setObjectName("SidebarStatusCard")
        status_layout = QVBoxLayout(status_card)
        status_layout.setContentsMargins(12, 10, 12, 10)
        status_layout.setSpacing(4)
        self.sidebar_status_title = QLabel("Automation off")
        self.sidebar_status_title.setObjectName("SidebarStatusTitle")
        self.sidebar_status_title.setWordWrap(True)
        self.sidebar_status_detail = QLabel("Ready")
        self.sidebar_status_detail.setObjectName("SidebarStatusDetail")
        self.sidebar_status_detail.setWordWrap(True)
        status_layout.addWidget(self.sidebar_status_title)
        status_layout.addWidget(self.sidebar_status_detail)
        layout.addWidget(status_card)

        return sidebar

    def _navigate_to(self, index: int) -> None:
        self.stacked_widget.setCurrentIndex(index)

    def _make_unhide_button(self) -> QPushButton:
        # Surfaced inline on the Overview view only when PERFBOOSTMODE is
        # hidden by Windows; kept as a MainWindow attribute (not parented
        # into a visible layout slot by default) and shown/hidden on demand.
        button = QPushButton("Unhide PERFBOOSTMODE…", self.overview_view)
        button.clicked.connect(self._unhide_perfboostmode)
        button.hide()
        self.overview_view.layout().addWidget(button)
        return button

    # ------------------------------------------------------------------
    # View wiring
    # ------------------------------------------------------------------
    def _wire_overview(self) -> None:
        view = self.overview_view
        view.ac_apply_button.clicked.connect(lambda: self.apply_selected("ac"))
        view.dc_apply_button.clicked.connect(lambda: self.apply_selected("dc"))
        view.apply_sync_button.clicked.connect(lambda: self.apply_selected("sync"))
        view.refresh_button.clicked.connect(self.refresh_status)

    def _wire_automation(self) -> None:
        view = self.automation_view
        view.add_rule_button.clicked.connect(self._add_process_rule)
        view.remove_rule_button.clicked.connect(self._remove_process_rule)
        view.save_button.clicked.connect(self._save_automation_settings)

    def _wire_shortcuts(self) -> None:
        view = self.shortcuts_view
        view.save_button.clicked.connect(self._save_shortcuts_settings)

    def _wire_telemetry(self) -> None:
        view = self.telemetry_view
        view.telemetry_enabled_checkbox.toggled.connect(
            self._on_telemetry_settings_changed
        )
        view.interval_combo.currentIndexChanged.connect(
            self._on_telemetry_settings_changed
        )
        view.pause_in_tray_checkbox.toggled.connect(
            self._on_telemetry_settings_changed
        )
        view.copy_report_button.clicked.connect(self._copy_report)
        view.export_scheme_button.clicked.connect(self._export_power_scheme)
        view.import_scheme_button.clicked.connect(self._import_power_scheme)

    def _load_settings_into_views(self) -> None:
        shortcuts = self.shortcuts_view
        shortcuts.quick_toggle_checkbox.setChecked(
            self.settings.value("tray/quickToggle", True, type=bool)
        )
        shortcuts.toast_checkbox.setChecked(
            self.settings.value("tray/toastOnToggle", True, type=bool)
        )
        shortcuts.notifications_checkbox.setChecked(
            self.settings.value("notifications/enabled", True, type=bool)
        )
        shortcuts.start_minimized_checkbox.setChecked(
            windows_integration.is_autostart_enabled()
        )
        self._select_combo_value(
            shortcuts.mode_a_combo, self.settings.value("tray/modeA", 0, type=int)
        )
        self._select_combo_value(
            shortcuts.mode_b_combo, self.settings.value("tray/modeB", 2, type=int)
        )
        shortcuts.hotkey_toggle_enabled.setChecked(
            self.settings.value("hotkey/enabled", False, type=bool)
        )
        shortcuts.hotkey_toggle_edit.setText(
            self.settings.value("hotkey/favoriteShortcut", "Ctrl+Alt+F12", type=str)
        )
        shortcuts.hotkey_cycle_enabled.setChecked(
            self.settings.value("hotkey/cycleEnabled", False, type=bool)
        )
        shortcuts.hotkey_cycle_edit.setText(
            self.settings.value("hotkey/cycleShortcut", "Ctrl+Alt+F11", type=str)
        )
        shortcuts.hotkey_off_enabled.setChecked(
            self.settings.value("hotkey/offEnabled", False, type=bool)
        )
        shortcuts.hotkey_off_edit.setText(
            self.settings.value("hotkey/offShortcut", "Ctrl+Alt+F10", type=str)
        )
        if not admin.is_windows():
            shortcuts.start_minimized_checkbox.setEnabled(False)

        telemetry = self.telemetry_view
        telemetry.telemetry_enabled_checkbox.blockSignals(True)
        telemetry.telemetry_enabled_checkbox.setChecked(
            self.settings.value("telemetry/enabled", True, type=bool)
        )
        telemetry.telemetry_enabled_checkbox.blockSignals(False)
        telemetry.interval_combo.blockSignals(True)
        self._select_combo_value(
            telemetry.interval_combo,
            self.settings.value("telemetry/interval", 2, type=int),
        )
        telemetry.interval_combo.blockSignals(False)
        telemetry.pause_in_tray_checkbox.blockSignals(True)
        telemetry.pause_in_tray_checkbox.setChecked(
            self.settings.value("telemetry/pauseWhenHidden", True, type=bool)
        )
        telemetry.pause_in_tray_checkbox.blockSignals(False)

        config = self.profile_config
        automation = self.automation_view
        automation.profiles_enabled.setChecked(config.enabled)
        automation.source_enabled.setChecked(config.power_source_enabled)
        automation.respect_manual.setChecked(
            self.settings.value("profiles/respectManual", True, type=bool)
        )
        self._select_combo_value(automation.ac_mode_combo, config.ac_mode)
        self._select_combo_value(automation.dc_mode_combo, config.dc_mode)
        automation.process_enabled.setChecked(config.process_rules_enabled)
        for name, mode in config.process_rules:
            automation.add_rule_row(name, mode)
        automation.process_exclusions_edit.setText(", ".join(config.exclusions))
        self._select_combo_value(
            automation.process_interval_combo, config.process_interval_seconds
        )
        if self._profile_load_error:
            self._show_status_text(
                f"Profile load error: {self._profile_load_error}"
            )

    @staticmethod
    def _select_combo_value(combo: SegmentedControl, value: int) -> None:
        index = combo.findData(value)
        combo.setCurrentIndex(max(index, 0))

    def set_tray_available(self, available: bool) -> None:
        self._tray_available = available

    def set_admin_status(self) -> None:
        elevated = admin.is_admin()
        self.admin_pill.setText("Admin Active" if elevated else "Standard user")
        self.admin_pill.setProperty("state", "active" if elevated else None)
        self.admin_pill.style().unpolish(self.admin_pill)
        self.admin_pill.style().polish(self.admin_pill)
        self._emit_status()

    def _initialize_optional_features(self) -> None:
        if not admin.is_windows():
            self.shortcuts_view.hotkey_toggle_enabled.setEnabled(False)
            self.shortcuts_view.hotkey_cycle_enabled.setEnabled(False)
            self.shortcuts_view.hotkey_off_enabled.setEnabled(False)
        if admin.is_windows():
            error = self._sync_hotkeys()
            if error:
                self._show_status_text(error)

    def refresh_status(self) -> None:
        self._run_job(self.controller.get_status, self._show_status)

    def apply_selected(self, target: str) -> None:
        ac_value = (
            self._selected_value(self.overview_view.ac_combo)
            if target in {"ac", "sync"}
            else None
        )
        dc_value = (
            self._selected_value(self.overview_view.dc_combo)
            if target in {"dc", "sync"}
            else None
        )
        if target == "ac":
            dc_value = None
        elif target == "dc":
            ac_value = None
        if (target == "ac" and ac_value is None) or (target == "dc" and dc_value is None):
            self._show_warning("Select a mode for the selected power source first.")
            return
        if target == "sync" and (ac_value is None or dc_value is None):
            self._show_warning("Select AC and DC modes to apply both.")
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
        self._show_status_text("Applying settings…")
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
        plan_name = friendly_scheme_name(status.scheme_guid, status.scheme_name)
        self.scheme_pill.setText(plan_name)
        self.overview_view.scheme_label.setText(
            f"Power plan: {plan_name}\n{status.scheme_guid}"
        )
        self.overview_view.current_values_label.setText(
            f"Current values: AC {self._format_value(status.ac_value)}"
            f"   ·   DC {self._format_value(status.dc_value)}"
        )
        self._select_if_supported(self.overview_view.ac_combo, status.ac_value)
        self._select_if_supported(self.overview_view.dc_combo, status.dc_value)
        self._show_status_text(self._hotkey_error or "Status refreshed")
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
        self._show_status_text("Applied: " + " · ".join(parts))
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
        self._show_status_text(f"Error: {error}")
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
                    f"AC {'written' if result.ac_written else 'not written'} "
                    f"(now {actual})"
                )
            if result.requested_dc is not None:
                actual = self._format_value(result.actual_dc)
                parts.append(
                    f"DC {'written' if result.dc_written else 'not written'} "
                    f"(now {actual})"
                )
            self.overview_view.current_values_label.setText(
                "Partial result: " + "; ".join(parts)
            )
        QMessageBox.critical(self, "CPU Boost Switch error", str(error))

    def tray_status_text(self) -> str:
        if self.current_status is None:
            values = "AC — / DC —"
        else:
            values = (
                f"AC {self._format_tooltip_value(self.current_status.ac_value)} / "
                f"DC {self._format_tooltip_value(self.current_status.dc_value)}"
            )
        rights = "admin" if admin.is_admin() else "standard user"
        source = "source: error" if self._power_source_error else (
            "AC"
            if self._last_power_source is True
            else "battery"
            if self._last_power_source is False
            else "source unknown"
        )
        telemetry = ""
        if self.settings.value("telemetry/enabled", True, type=bool):
            if self._telemetry_error:
                telemetry = " | CPU: error"
            elif self.telemetry_sample is None:
                telemetry = " | CPU: waiting"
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
        self._navigate_to(3)
        self.nav_buttons[3].setChecked(True)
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
            mode, "Hotkey", MODE_LABELS.get(mode, str(mode))
        )

    def cycle_mode(self) -> None:
        status = self.current_status
        current = status.ac_value if status is not None else 0
        next_mode = (current + 1) % 7
        self._apply_with_notification(
            next_mode, "PERFBOOSTMODE mode", MODE_LABELS[next_mode]
        )

    def turn_boost_off(self) -> None:
        self._apply_with_notification(0, "Boost disabled", "PERFBOOSTMODE 0")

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
            mode, "Quick toggle", MODE_LABELS.get(mode, str(mode))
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
            self._show_warning("Wait for the current operation to finish.")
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

    def _show_status_text(self, text: str) -> None:
        self.sidebar_status_detail.setText(text)

    def _set_controls_enabled(self, enabled: bool) -> None:
        overview = self.overview_view
        for widget in (
            overview.ac_combo,
            overview.dc_combo,
            overview.apply_sync_button,
            overview.ac_apply_button,
            overview.dc_apply_button,
            overview.refresh_button,
            self.unhide_button,
        ):
            widget.setEnabled(enabled)

    def _set_autostart(self, enabled: bool) -> None:
        checkbox = self.shortcuts_view.start_minimized_checkbox
        if enabled and not self._tray_available:
            checkbox.blockSignals(True)
            checkbox.setChecked(False)
            checkbox.blockSignals(False)
            self._show_warning(
                "Start minimized is unavailable: no system tray detected."
            )
            return
        try:
            windows_integration.set_autostart(enabled)
            self._show_status_text(
                "Autostart enabled: the app will start minimized to tray."
                if enabled
                else "Autostart disabled."
            )
        except OSError as exc:
            checkbox.blockSignals(True)
            checkbox.setChecked(not enabled)
            checkbox.blockSignals(False)
            self._show_warning(f"Could not change autostart: {exc}")

    def _add_process_rule(self) -> None:
        view = self.automation_view
        name = view.process_name_edit.text().strip()
        if not name:
            return
        mode = view.process_mode_combo.currentData()
        if not isinstance(mode, int):
            return
        view.add_rule_row(name, mode)
        view.process_name_edit.clear()

    def _remove_process_rule(self) -> None:
        view = self.automation_view
        row = view.process_list.currentRow()
        if row >= 0:
            view.process_list.takeItem(row)
            view._update_empty_state()

    def _save_shortcuts_settings(self) -> None:
        view = self.shortcuts_view
        shortcuts = (
            (view.hotkey_toggle_enabled, view.hotkey_toggle_edit),
            (view.hotkey_cycle_enabled, view.hotkey_cycle_edit),
            (view.hotkey_off_enabled, view.hotkey_off_edit),
        )
        active = []
        for enabled, edit in shortcuts:
            if enabled.isChecked():
                try:
                    active.append(windows_integration.parse_hotkey(edit.text()))
                except ValueError as exc:
                    view.hotkey_conflict_label.setText(str(exc))
                    return
        if len(active) != len(set(active)):
            view.hotkey_conflict_label.setText(
                "Enabled hotkeys must be unique."
            )
            return
        view.hotkey_conflict_label.setText("")

        values = {
            "tray/quickToggle": view.quick_toggle_checkbox.isChecked(),
            "tray/modeA": view.mode_a_combo.currentData(),
            "tray/modeB": view.mode_b_combo.currentData(),
            "tray/toastOnToggle": view.toast_checkbox.isChecked(),
            "notifications/enabled": view.notifications_checkbox.isChecked(),
            "hotkey/enabled": view.hotkey_toggle_enabled.isChecked(),
            "hotkey/favoriteShortcut": view.hotkey_toggle_edit.text().strip(),
            "hotkey/cycleEnabled": view.hotkey_cycle_enabled.isChecked(),
            "hotkey/cycleShortcut": view.hotkey_cycle_edit.text().strip(),
            "hotkey/offEnabled": view.hotkey_off_enabled.isChecked(),
            "hotkey/offShortcut": view.hotkey_off_edit.text().strip(),
        }
        for key, value in values.items():
            self.settings.setValue(key, value)

        if admin.is_windows():
            self._set_autostart(view.start_minimized_checkbox.isChecked())

        error = self._sync_hotkeys()
        self._emit_status()
        if error:
            view.hotkey_conflict_label.setText(error)
            self._show_status_text(error)
        else:
            self._show_status_text("Tray and hotkey settings saved.")

    def _save_automation_settings(self) -> None:
        view = self.automation_view
        try:
            profile = ProfileConfig.from_json(
                {
                    "enabled": view.profiles_enabled.isChecked(),
                    "power_source": {
                        "enabled": view.source_enabled.isChecked(),
                        "ac_mode": view.ac_mode_combo.currentData(),
                        "dc_mode": view.dc_mode_combo.currentData(),
                    },
                    "processes": {
                        "enabled": view.process_enabled.isChecked(),
                        "rules": [
                            {"exe": name, "mode": mode}
                            for name, mode in view.rules()
                        ],
                        "exclusions": [
                            item.strip()
                            for item in view.process_exclusions_edit.text().split(",")
                            if item.strip()
                        ],
                    },
                    "process_interval_seconds": view.process_interval_combo.currentData(),
                }
            )
            self.profile_store.save(profile)
        except (OSError, TypeError, ValueError) as exc:
            self._show_warning(f"Could not save profiles: {exc}")
            return
        self.profile_config = profile
        # "Respect manual overrides" is currently a soft, UI-only preference:
        # it is persisted and read back, but ProfileApplicator.reconcile()
        # already avoids overwriting user changes via baseline tracking, so
        # no additional enforcement is implemented yet.
        self.settings.setValue(
            "profiles/respectManual", view.respect_manual.isChecked()
        )
        self._configure_profile_monitor()
        self.sidebar_status_title.setText(
            "Automation on" if profile.enabled else "Automation off"
        )
        self._show_status_text("Automation settings saved.")
        self._poll_profile()

    def _on_telemetry_settings_changed(self, *_args) -> None:
        view = self.telemetry_view
        self.settings.setValue(
            "telemetry/enabled", view.telemetry_enabled_checkbox.isChecked()
        )
        interval = view.interval_combo.currentData()
        if isinstance(interval, int):
            self.settings.setValue("telemetry/interval", interval)
        self.settings.setValue(
            "telemetry/pauseWhenHidden", view.pause_in_tray_checkbox.isChecked()
        )
        self._configure_telemetry()

    def _unhide_perfboostmode(self) -> None:
        if self._busy:
            self._show_warning("Wait for the current operation to finish.")
            return
        if not admin.is_admin():
            self._show_warning(
                "Changing visibility requires administrator rights. "
                "Use the Restart as Admin button, then confirm the action again."
            )
            return
        answer = QMessageBox.warning(
            self,
            "Unhide PERFBOOSTMODE?",
            "Windows hides this setting by default. Continuing will explicitly "
            "change its visibility in powercfg; nothing changes automatically.\n\n"
            "Revert command: powercfg /attributes "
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
        self._show_status_text(
            "Visibility changed. Refreshing PERFBOOSTMODE…"
        )
        self.refresh_status()

    def _show_diagnostics(self) -> None:
        commands = recent_power_commands(self.log_path)
        report = (
            "CPU Boost Switch — diagnostic report\n"
            f"Created: {datetime.now().astimezone().isoformat(timespec='seconds')}\n"
            f"Log: {self.log_path}\n\n"
            + ("\n".join(commands) if commands else "No powercfg commands run yet.")
        )
        self.telemetry_view.log_view.setPlainText(report)
        self._last_report = report

    def _copy_report(self) -> None:
        self._show_diagnostics()
        QGuiApplication.clipboard().setText(getattr(self, "_last_report", ""))
        self._show_status_text("Diagnostic report copied.")

    def _export_power_scheme(self) -> None:
        file_path, _ = QFileDialog.getSaveFileName(
            self,
            "Export active power plan",
            "power-scheme-backup.pow",
            "Power plan (*.pow)",
        )
        if not file_path:
            return
        self._run_job(
            lambda: self.controller.export_active_scheme(file_path),
            self._power_scheme_exported,
        )

    def _power_scheme_exported(self, file_path: Path) -> None:
        QMessageBox.information(
            self, "Backup created", f"Power plan saved:\n{file_path}"
        )

    def _import_power_scheme(self) -> None:
        file_path, _ = QFileDialog.getOpenFileName(
            self,
            "Select power plan backup",
            "",
            "Power plan (*.pow)",
        )
        if not file_path:
            return
        answer = QMessageBox.warning(
            self,
            "Restore power plan?",
            "The plan will be imported as a separate plan and activated. "
            "Continue?",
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
            "Plan restored",
            f"Imported plan activated:\n{scheme_guid}",
        )
        self.refresh_status()

    def _configure_telemetry(self) -> None:
        enabled = self.settings.value("telemetry/enabled", True, type=bool)
        interval = self.settings.value("telemetry/interval", 2, type=int)
        self._telemetry_timer.setInterval(interval * 1000)
        if enabled and admin.is_windows():
            self._set_telemetry_cards("--", "--", "--")
            self._telemetry_timer.start()
            self._poll_telemetry()
        else:
            self._telemetry_timer.stop()
            self.telemetry_sample = None
            self._telemetry_error = ""
            self._set_telemetry_cards("--", "--", "--")
        self._emit_status()

    def _set_telemetry_cards(self, clock: str, load: str, temp: str) -> None:
        for view in (self.overview_view, self.telemetry_view):
            view.clock_value_label.setText(clock)
            view.load_value_label.setText(load)
            view.temp_value_label.setText(temp)

    def _poll_telemetry(self) -> None:
        if self._shutting_down or self._telemetry_workers:
            return
        if (
            self.settings.value("telemetry/pauseWhenHidden", True, type=bool)
            and not self.isVisible()
        ):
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
            f"{sample.frequency_mhz:.0f}"
            if sample.frequency_mhz is not None
            else "--"
        )
        usage = (
            f"{sample.usage_percent:.0f}"
            if sample.usage_percent is not None
            else "--"
        )
        self._set_telemetry_cards(
            frequency, usage, self._format_package_temp(sample.package_temp_c)
        )
        self._emit_status()

    @staticmethod
    def _format_package_temp(value: float | None) -> str:
        if value is None:
            return "--"
        return f"{value:.0f}"

    def _telemetry_failed(self, error: Exception) -> None:
        message = str(error)
        if message != self._telemetry_error:
            logger.warning("CPU telemetry read failed: %s", error)
        self._telemetry_error = message
        sample = self.telemetry_sample
        clock = "--"
        load = "--"
        if sample is not None:
            if sample.frequency_mhz is not None:
                clock = f"{sample.frequency_mhz:.0f}"
            if sample.usage_percent is not None:
                load = f"{sample.usage_percent:.0f}"
        self._set_telemetry_cards(clock, load, "--")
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
        self._show_status_text(f"Automation profile error: {error}")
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
            self.overview_view.power_source_label.setText("Unknown")
            self._emit_status()
            return
        self.overview_view.power_source_label.setText(
            "AC (Power Adapter)" if source_is_ac else "DC (Battery)"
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
        self.overview_view.power_source_label.setText(
            "Read error; the last value may be stale"
        )
        self._emit_status()

    @staticmethod
    def _selected_value(combo: SegmentedControl) -> int | None:
        value = combo.currentData()
        return value if isinstance(value, int) else None

    @staticmethod
    def _select_if_supported(combo: SegmentedControl, value: int) -> None:
        if value in MODE_LABELS:
            combo.setCurrentIndex(combo.findData(value))
        else:
            combo.setCurrentIndex(-1)

    @staticmethod
    def _format_value(value: int | None) -> str:
        if value is None:
            return "unknown"
        if value in MODE_LABELS:
            return MODE_LABELS[value]
        return f"unknown ({value}, 0x{value:08X})"

    @staticmethod
    def _format_tooltip_value(value: int | None) -> str:
        short_labels = {
            0: "off",
            1: "on",
            2: "aggressive",
            3: "efficient",
            4: "eff+aggr",
            5: "aggr+guar",
            6: "eff+aggr+guar",
        }
        if value is None:
            return "?"
        return f"{value} {short_labels.get(value, 'unknown')}"

    def _show_warning(self, message: str) -> None:
        QMessageBox.warning(self, "CPU Boost Switch", message)

    def _sync_hotkeys(self) -> str | None:
        if self._registered_hotkeys:
            if not windows_integration.unregister_hotkeys(
                int(self.winId()), tuple(sorted(self._registered_hotkeys))
            ):
                self._hotkey_error = (
                    "Windows did not release previously registered hotkeys."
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
                error = f"Shortcut {shortcut} is in use or was not registered by Windows."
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

    def closeEvent(self, event) -> None:
        if self._shutting_down or not self._tray_available:
            event.accept()
            if not self._shutting_down:
                self.shutdown()
                QApplication.quit()
            return
        event.ignore()
        self.hide()
