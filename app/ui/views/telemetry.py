from __future__ import annotations

from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPlainTextEdit,
    QPushButton,
    QVBoxLayout,
    QWidget,
)


def _metric_card(label_text: str) -> tuple[QFrame, QLabel]:
    card = QFrame()
    card.setObjectName("Card")
    layout = QVBoxLayout(card)
    layout.setContentsMargins(16, 14, 16, 14)
    layout.setSpacing(4)
    value_label = QLabel("--")
    value_label.setObjectName("MetricValue")
    label = QLabel(label_text)
    label.setObjectName("MetricLabel")
    layout.addWidget(value_label)
    layout.addWidget(label)
    return card, value_label


class TelemetryLogsView(QWidget):
    """Live telemetry controls/cards + diagnostics/backup actions + log view.

    Pure layout; MainWindow drives polling/log population through the
    public attributes defined here.
    """

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(24, 20, 24, 20)
        layout.setSpacing(16)

        controls_card = QFrame()
        controls_card.setObjectName("Card")
        controls_layout = QHBoxLayout(controls_card)
        controls_layout.setContentsMargins(16, 14, 16, 14)
        controls_layout.setSpacing(12)

        self.telemetry_enabled_checkbox = QCheckBox("Включить телеметрию")
        controls_layout.addWidget(self.telemetry_enabled_checkbox)

        controls_layout.addWidget(QLabel("Интервал опроса:"))
        self.interval_combo = QComboBox()
        for seconds in (1, 2, 3):
            self.interval_combo.addItem(f"{seconds} с", seconds)
        controls_layout.addWidget(self.interval_combo)

        self.pause_in_tray_checkbox = QCheckBox("Приостанавливать при сворачивании в трей")
        controls_layout.addWidget(self.pause_in_tray_checkbox)
        controls_layout.addStretch(1)
        layout.addWidget(controls_card)

        sensors_row = QHBoxLayout()
        sensors_row.setSpacing(16)
        clock_card, self.clock_value_label = _metric_card("CPU CLOCK, MHz")
        load_card, self.load_value_label = _metric_card("CPU LOAD, %")
        temp_card, self.temp_value_label = _metric_card("PACKAGE TEMP, °C")
        sensors_row.addWidget(clock_card)
        sensors_row.addWidget(load_card)
        sensors_row.addWidget(temp_card)
        layout.addLayout(sensors_row)

        actions_card = QFrame()
        actions_card.setObjectName("Card")
        actions_layout = QVBoxLayout(actions_card)
        actions_layout.setContentsMargins(16, 14, 16, 14)
        actions_layout.setSpacing(10)
        actions_title = QLabel("Диагностика и резервное копирование")
        actions_title.setObjectName("CardTitle")
        actions_layout.addWidget(actions_title)

        actions_row = QHBoxLayout()
        self.copy_report_button = QPushButton("Копировать отчёт")
        self.export_scheme_button = QPushButton("Экспорт схемы…")
        self.import_scheme_button = QPushButton("Восстановить схему…")
        actions_row.addWidget(self.copy_report_button)
        actions_row.addWidget(self.export_scheme_button)
        actions_row.addWidget(self.import_scheme_button)
        actions_row.addStretch(1)
        actions_layout.addLayout(actions_row)

        self.log_view = QPlainTextEdit()
        self.log_view.setObjectName("LogView")
        self.log_view.setReadOnly(True)
        actions_layout.addWidget(self.log_view)

        layout.addWidget(actions_card, 1)
