from __future__ import annotations

from PySide6.QtCore import QObject
from PySide6.QtGui import QColor, QIcon, QPainter, QPixmap
from PySide6.QtWidgets import QMenu, QSystemTrayIcon

from app.ui.main_window import MODE_LABELS, MainWindow
from app.utils.resources import resource_path


class TrayController(QObject):
    def __init__(self, window: MainWindow) -> None:
        super().__init__(window)
        self.window = window
        self.status = {"tooltip": "CPU Boost Switch", "state": "loading"}
        self._mode_actions = []
        self.tray = QSystemTrayIcon(self)
        self.tray.setIcon(self._make_icon("loading"))
        self.tray.setToolTip(self.status["tooltip"])
        self.tray.setContextMenu(self._build_menu())
        self.menu = self.tray.contextMenu()
        self.tray.activated.connect(self._activated)
        self.tray.show()
        self.window.statusChanged.connect(self._update_status)
        self.window.stateChanged.connect(self._update_state)
        self.window.notificationRequested.connect(self._show_notification)
        self.window.set_tray_available(
            QSystemTrayIcon.isSystemTrayAvailable() and self.tray.isVisible()
        )

    def shutdown(self) -> None:
        self.tray.hide()
        self.tray.setContextMenu(None)

    def _build_menu(self) -> QMenu:
        menu = QMenu()
        mode_menu = menu.addMenu("Быстрый выбор PERFBOOSTMODE")
        for mode, label in MODE_LABELS.items():
            status = self._mode_status(mode)
            mode_submenu = mode_menu.addMenu(f"{label}  ·  {status}")
            mode_action = mode_submenu.menuAction()
            mode_action.setCheckable(True)
            mode_action.setChecked(self._mode_is_current(mode))
            self._mode_actions.append((mode, mode_action))
            for target, target_label in (
                ("ac", "Применить только AC"),
                ("dc", "Применить только DC"),
                ("sync", "Применить AC + DC"),
            ):
                action = mode_submenu.addAction(target_label)
                action.triggered.connect(
                    lambda checked=False, selected=mode, source=target: self.window.apply_mode(
                        selected, source
                    )
                )
        menu.addSeparator()
        open_action = menu.addAction("Открыть окно")
        open_action.triggered.connect(self.window.show_window)
        refresh_action = menu.addAction("Обновить статус")
        refresh_action.triggered.connect(self.window.refresh_status)
        diagnostics_action = menu.addAction("Последние команды")
        diagnostics_action.triggered.connect(self.window.show_diagnostics)
        theme_action = menu.addAction("Сменить тему")
        theme_action.triggered.connect(self.window.toggle_theme)
        menu.addSeparator()
        exit_action = menu.addAction("Выход")
        exit_action.triggered.connect(self._exit)
        menu.aboutToShow.connect(self._refresh_menu)
        return menu

    def _refresh_menu(self) -> None:
        for mode, action in self._mode_actions:
            action.setText(f"{MODE_LABELS[mode]}  ·  {self._mode_status(mode)}")
            action.setChecked(self._mode_is_current(mode))

    def _update_status(self, status: dict) -> None:
        self.status = status
        self.tray.setToolTip(status["tooltip"])
        self.tray.setIcon(self._make_icon(status["state"]))

    def _update_state(self, state: str) -> None:
        self.status["state"] = state
        self.tray.setIcon(self._make_icon(state))

    def _mode_status(self, mode: int) -> str:
        status = self.window.current_status
        if status is None:
            return "статус не загружен"
        ac = "AC ✓" if status.ac_value == mode else "AC —"
        dc = "DC ✓" if status.dc_value == mode else "DC —"
        return f"{ac}, {dc}"

    def _mode_is_current(self, mode: int) -> bool:
        status = self.window.current_status
        return (
            status is not None
            and status.ac_value == mode
            and status.dc_value == mode
        )

    def _activated(self, reason: QSystemTrayIcon.ActivationReason) -> None:
        if reason == QSystemTrayIcon.ActivationReason.Trigger:
            self.window.toggle_tray_mode()
        elif reason == QSystemTrayIcon.ActivationReason.DoubleClick:
            self.window.show_window()

    def _show_notification(self, title: str, message: str) -> None:
        if not self.window.settings.value(
            "notifications/enabled", True, type=bool
        ):
            return
        if title == "Быстрое переключение" and not self.window.settings.value(
            "tray/toastOnToggle", True, type=bool
        ):
            return
        self.tray.showMessage(
            title,
            message,
            QSystemTrayIcon.MessageIcon.Information,
            2500,
        )

    def _exit(self) -> None:
        self.window.shutdown()
        self.shutdown()
        from PySide6.QtWidgets import QApplication

        QApplication.quit()

    @staticmethod
    def _make_icon(state: str) -> QIcon:
        colors = {
            "loading": QColor("#9ca3af"),
            "ready": QColor("#22c55e"),
            "applying": QColor("#f59e0b"),
            "error": QColor("#ef4444"),
        }
        logo = QIcon(str(resource_path("assets/cpu-boost-switch.ico")))
        pixmap = logo.pixmap(32, 32)
        if pixmap.isNull():
            pixmap = QPixmap(32, 32)
            pixmap.fill(QColor(0, 0, 0, 0))
        painter = QPainter(pixmap)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        painter.setPen(QColor("#ffffff"))
        painter.setBrush(colors.get(state, colors["loading"]))
        painter.drawEllipse(20, 20, 11, 11)
        painter.end()
        return QIcon(pixmap)
