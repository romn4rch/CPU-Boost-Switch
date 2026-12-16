from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QComboBox,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.constants import MODE_LABELS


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


class OverviewView(QWidget):
    """Status strip + AC/DC boost cards + live telemetry row.

    This widget only builds layout and exposes public attributes; all
    backend wiring (signals, polling, apply logic) stays in MainWindow.
    """

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(24, 20, 24, 20)
        layout.setSpacing(16)

        strip = QHBoxLayout()
        self.power_source_label = QLabel("Источник питания: определяется…")
        self.scheme_label = QLabel("Схема питания: загружается…")
        self.automation_label = QLabel("Автопрофили: выключены")
        for widget in (self.power_source_label, self.scheme_label, self.automation_label):
            widget.setObjectName("StatusPill")
            strip.addWidget(widget)
        strip.addStretch(1)
        layout.addLayout(strip)

        cards_row = QHBoxLayout()
        cards_row.setSpacing(16)
        self.ac_combo, self.ac_apply_button, ac_card = self._boost_card("От сети (AC)")
        self.dc_combo, self.dc_apply_button, dc_card = self._boost_card("От батареи (DC)")
        cards_row.addWidget(ac_card, 1)
        cards_row.addWidget(dc_card, 1)
        layout.addLayout(cards_row)

        actions = QHBoxLayout()
        self.apply_sync_button = QPushButton("Применить AC + DC")
        self.apply_sync_button.setObjectName("Primary")
        self.refresh_button = QPushButton("Обновить статус")
        actions.addWidget(self.apply_sync_button)
        actions.addWidget(self.refresh_button)
        actions.addStretch(1)
        layout.addLayout(actions)

        self.current_values_label = QLabel("Текущие AC/DC: загружаются…")
        layout.addWidget(self.current_values_label)

        telemetry_row = QHBoxLayout()
        telemetry_row.setSpacing(16)
        clock_card, self.clock_value_label = _metric_card("CPU CLOCK, MHz")
        load_card, self.load_value_label = _metric_card("CPU LOAD, %")
        temp_card, self.temp_value_label = _metric_card("PACKAGE TEMP, °C")
        telemetry_row.addWidget(clock_card)
        telemetry_row.addWidget(load_card)
        telemetry_row.addWidget(temp_card)
        layout.addLayout(telemetry_row)
        layout.addStretch(1)

    @staticmethod
    def _boost_card(title: str) -> tuple[QComboBox, QPushButton, QFrame]:
        card = QFrame()
        card.setObjectName("Card")
        card_layout = QVBoxLayout(card)
        card_layout.setContentsMargins(16, 14, 16, 14)
        card_layout.setSpacing(10)
        title_label = QLabel(title)
        title_label.setObjectName("CardTitle")
        card_layout.addWidget(title_label)
        combo = QComboBox()
        combo.setPlaceholderText("Выберите режим")
        for value, mode_label in MODE_LABELS.items():
            combo.addItem(mode_label, value)
        combo.setCurrentIndex(-1)
        card_layout.addWidget(combo)
        apply_button = QPushButton("Применить")
        card_layout.addWidget(apply_button, 0, Qt.AlignmentFlag.AlignLeft)
        return combo, apply_button, card
