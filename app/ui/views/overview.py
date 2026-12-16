"""Overview page: power source summary, AC/DC boost mode cards and live metrics."""

from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.constants import TEMP_HINT
from app.ui.widgets import (
    MODE_SEGMENTS,
    SegmentedControl,
    make_card,
    make_pill,
    metric_card,
    mode_variant,
    repolish,
    set_pill,
)

MODE_DESCRIPTIONS = {
    "efficient": "Boost stays conservative to favour battery life, low fan noise and cool temperatures.",
    "balanced": "Windows default behaviour: boost when needed, back off quickly when idle.",
    "aggressive": "Maximum single-core boost for games, rendering and heavy workloads.",
    "neutral": "This boost mode is not one of the presets. Pick a preset to apply it.",
}


def _summary_cell(title: str, value: str) -> tuple[QWidget, QLabel]:
    cell = QWidget()
    layout = QVBoxLayout(cell)
    layout.setContentsMargins(0, 0, 0, 0)
    layout.setSpacing(4)
    label = QLabel(title)
    label.setObjectName("MetricLabel")
    value_label = QLabel(value)
    value_label.setObjectName("SummaryValue")
    value_label.setWordWrap(True)
    layout.addWidget(label)
    layout.addWidget(value_label)
    return cell, value_label


class _ModeCard(QFrame):
    def __init__(self, title: str, apply_text: str, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("Card")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(20, 18, 20, 18)
        layout.setSpacing(10)

        header = QHBoxLayout()
        title_label = QLabel(title)
        title_label.setObjectName("CardTitle")
        self.status_pill = make_pill("Standby", "neutral")
        header.addWidget(title_label)
        header.addStretch(1)
        header.addWidget(self.status_pill)
        layout.addLayout(header)

        eyebrow = QLabel("BOOST MODE")
        eyebrow.setObjectName("ModeEyebrow")
        layout.addWidget(eyebrow)

        self.mode_title = QLabel("--")
        self.mode_title.setObjectName("ModeTitle")
        self.mode_title.setProperty("variant", "neutral")
        layout.addWidget(self.mode_title)

        self.description = QLabel(MODE_DESCRIPTIONS["neutral"])
        self.description.setObjectName("RowDescription")
        self.description.setWordWrap(True)
        self.description.setMinimumHeight(36)
        layout.addWidget(self.description)

        self.selector = SegmentedControl()
        for value, text, variant in MODE_SEGMENTS:
            self.selector.addItem(text, value, variant)
        layout.addWidget(self.selector)

        footer = QHBoxLayout()
        footer.addStretch(1)
        self.apply_button = QPushButton(apply_text)
        footer.addWidget(self.apply_button)
        layout.addLayout(footer)

        self.selector.currentIndexChanged.connect(self._sync_title)
        self._sync_title()

    def _sync_title(self, *_args: object) -> None:
        mode = self.selector.currentData()
        variant = mode_variant(mode)
        text = self.selector.currentText() if self.selector.currentIndex() >= 0 else "Custom"
        self.mode_title.setText(text)
        self.mode_title.setProperty("variant", variant)
        repolish(self.mode_title)
        self.description.setText(MODE_DESCRIPTIONS.get(variant, MODE_DESCRIPTIONS["neutral"]))

    def set_active(self, active: bool) -> None:
        if active:
            set_pill(self.status_pill, "Active", "success")
        else:
            set_pill(self.status_pill, "Standby", "neutral")


class OverviewView(QWidget):
    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        root = QVBoxLayout(self)
        root.setContentsMargins(28, 24, 28, 24)
        root.setSpacing(16)

        page_title = QLabel("Overview")
        page_title.setObjectName("PageTitle")
        root.addWidget(page_title)

        summary, summary_layout = make_card()
        row = QHBoxLayout()
        row.setSpacing(24)
        cell, self.power_source_label = _summary_cell("Power source", "--")
        row.addWidget(cell, 1)
        cell, self.scheme_label = _summary_cell("Windows power plan", "--")
        row.addWidget(cell, 1)
        cell, self.automation_label = _summary_cell("Background automation", "--")
        row.addWidget(cell, 1)
        summary_layout.addLayout(row)
        root.addWidget(summary)

        cards = QHBoxLayout()
        cards.setSpacing(16)
        self.ac_card = _ModeCard("AC (Power Adapter)", "Apply to AC")
        self.dc_card = _ModeCard("DC (Battery)", "Apply to DC")
        cards.addWidget(self.ac_card, 1)
        cards.addWidget(self.dc_card, 1)
        root.addLayout(cards)

        self.ac_combo = self.ac_card.selector
        self.dc_combo = self.dc_card.selector
        self.ac_apply_button = self.ac_card.apply_button
        self.dc_apply_button = self.dc_card.apply_button

        actions = QHBoxLayout()
        self.current_values_label = QLabel("Current values: --")
        self.current_values_label.setObjectName("FooterNote")
        self.current_values_label.setWordWrap(True)
        self.refresh_button = QPushButton("Refresh")
        self.apply_sync_button = QPushButton("Apply AC + DC")
        self.apply_sync_button.setObjectName("PrimaryButton")
        actions.addWidget(self.current_values_label, 1)
        actions.addWidget(self.refresh_button)
        actions.addWidget(self.apply_sync_button)
        root.addLayout(actions)

        metrics = QGridLayout()
        metrics.setHorizontalSpacing(16)
        clock_card, self.clock_value_label = metric_card("CPU clock", "MHz")
        load_card, self.load_value_label = metric_card("CPU load", "%")
        temp_card, self.temp_value_label = metric_card("Package temp", "°C", accent="teal")
        temp_card.setToolTip(TEMP_HINT)
        self.temp_value_label.setToolTip(TEMP_HINT)
        metrics.addWidget(clock_card, 0, 0)
        metrics.addWidget(load_card, 0, 1)
        metrics.addWidget(temp_card, 0, 2)
        root.addLayout(metrics)
        root.addStretch(1)

        for label in (self.clock_value_label, self.load_value_label, self.temp_value_label):
            label.setAlignment(Qt.AlignmentFlag.AlignLeft | Qt.AlignmentFlag.AlignVCenter)

    def set_active_source(self, source: str | None) -> None:
        key = (source or "").lower()
        self.ac_card.set_active(key == "ac")
        self.dc_card.set_active(key == "dc")
