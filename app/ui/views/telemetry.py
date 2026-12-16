"""Telemetry & Logs page: live sensor polling and power scheme backup/diagnostics."""

from __future__ import annotations

from PySide6.QtWidgets import (
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QPlainTextEdit,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.constants import TEMP_HINT
from app.ui.widgets import (
    SegmentedControl,
    ToggleSwitch,
    make_card,
    make_divider,
    metric_card,
    setting_row,
)


class TelemetryLogsView(QWidget):
    def __init__(self, backup_dir: str = "", parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(28, 24, 28, 24)
        layout.setSpacing(16)

        title = QLabel("Telemetry & Logs")
        title.setObjectName("PageTitle")
        layout.addWidget(title)

        sensors_card, sensors_layout = make_card(
            "Live Sensors & Polling",
            "Hardware readings are best-effort; values show -- when a sensor is unavailable.",
        )
        self.telemetry_enabled_checkbox = ToggleSwitch()
        sensors_layout.addWidget(
            setting_row(
                "Live hardware telemetry",
                "Poll CPU clock, load and package temperature while the window is open.",
                self.telemetry_enabled_checkbox,
            )
        )
        sensors_layout.addWidget(make_divider())

        self.interval_combo = SegmentedControl()
        for seconds in (1, 2, 3):
            self.interval_combo.addItem(f"{seconds}s", seconds)
        sensors_layout.addWidget(
            setting_row("Polling interval", "How often sensors are refreshed.", self.interval_combo)
        )
        sensors_layout.addWidget(make_divider())

        self.pause_in_tray_checkbox = ToggleSwitch()
        sensors_layout.addWidget(
            setting_row(
                "Pause in tray",
                "Stop polling while the window is hidden to save power.",
                self.pause_in_tray_checkbox,
            )
        )

        metrics = QGridLayout()
        metrics.setHorizontalSpacing(12)
        clock_card, self.clock_value_label = metric_card("CPU clock", "GHz")
        load_card, self.load_value_label = metric_card("CPU load", "%")
        temp_card, self.temp_value_label = metric_card("Package temp", "°C", accent="teal")
        temp_card.setToolTip(TEMP_HINT)
        self.temp_value_label.setToolTip(TEMP_HINT)
        metrics.addWidget(clock_card, 0, 0)
        metrics.addWidget(load_card, 0, 1)
        metrics.addWidget(temp_card, 0, 2)
        sensors_layout.addSpacing(6)
        sensors_layout.addLayout(metrics)
        layout.addWidget(sensors_card)

        backup_card, backup_layout = make_card(
            "Power Scheme Backup & Diagnostics",
            "Export the active Windows power plan before experimenting and restore it at any time.",
        )
        buttons = QHBoxLayout()
        buttons.setSpacing(8)
        self.export_scheme_button = QPushButton("Export Power Plan")
        self.import_scheme_button = QPushButton("Restore Plan")
        self.copy_report_button = QPushButton("Copy Diagnostic Report")
        for button in (self.export_scheme_button, self.import_scheme_button, self.copy_report_button):
            buttons.addWidget(button)
        buttons.addStretch(1)
        backup_layout.addLayout(buttons)

        self.log_view = QPlainTextEdit()
        self.log_view.setObjectName("LogView")
        self.log_view.setReadOnly(True)
        self.log_view.setMinimumHeight(140)
        self.log_view.setPlaceholderText("Command and sensor log will appear here.")
        backup_layout.addWidget(self.log_view, 1)

        self.backup_path_label = QLabel(
            f"Backups are saved to {backup_dir}" if backup_dir else "Backups are saved next to your settings."
        )
        self.backup_path_label.setObjectName("FooterNote")
        self.backup_path_label.setWordWrap(True)
        backup_layout.addWidget(self.backup_path_label)
        layout.addWidget(backup_card, 1)


TelemetryView = TelemetryLogsView
