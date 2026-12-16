"""Custom controls for the dark macOS-style UI (segmented selector, toggle, pills)."""

from __future__ import annotations

from typing import Any

from PySide6.QtCore import QPoint, QRectF, QSize, Qt, Signal
from PySide6.QtGui import QColor, QPainter
from PySide6.QtWidgets import (
    QButtonGroup,
    QCheckBox,
    QFrame,
    QHBoxLayout,
    QLabel,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.theme import TOKENS

# (value, label, variant) used for the AC/DC mode selectors in the mockup.
MODE_SEGMENTS: tuple[tuple[int, str, str], ...] = (
    (3, "Efficient", "efficient"),
    (1, "Balanced", "balanced"),
    (2, "Aggressive", "aggressive"),
)
MODE_SEGMENTS_WITH_OFF: tuple[tuple[int, str, str], ...] = ((0, "Off", "off"), *MODE_SEGMENTS)

MODE_VARIANTS: dict[int, str] = {
    0: "off",
    1: "balanced",
    2: "aggressive",
    3: "efficient",
    4: "efficient",
    5: "aggressive",
    6: "efficient",
}


def mode_variant(mode: int | None) -> str:
    return MODE_VARIANTS.get(mode if mode is not None else -1, "neutral")


def repolish(widget: QWidget) -> None:
    style = widget.style()
    style.unpolish(widget)
    style.polish(widget)
    widget.update()


class SegmentedControl(QWidget):
    """Segmented selector with a QComboBox-compatible subset of the API."""

    currentIndexChanged = Signal(int)

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("Segmented")
        self.setAttribute(Qt.WidgetAttribute.WA_StyledBackground, True)
        self._layout = QHBoxLayout(self)
        self._layout.setContentsMargins(3, 3, 3, 3)
        self._layout.setSpacing(2)
        self._group = QButtonGroup(self)
        self._group.setExclusive(True)
        self._buttons: list[QPushButton] = []
        self._data: list[Any] = []
        self._index = -1
        self._group.idClicked.connect(self._on_clicked)

    def addItem(self, text: str, data: Any = None, variant: str | None = None) -> None:
        button = QPushButton(text)
        button.setObjectName("Segment")
        button.setCheckable(True)
        button.setCursor(Qt.CursorShape.PointingHandCursor)
        button.setProperty("variant", variant or "accent")
        self._group.addButton(button, len(self._buttons))
        self._layout.addWidget(button, 1)
        self._buttons.append(button)
        self._data.append(data)

    def count(self) -> int:
        return len(self._buttons)

    def itemData(self, index: int) -> Any:
        if 0 <= index < len(self._data):
            return self._data[index]
        return None

    def itemText(self, index: int) -> str:
        if 0 <= index < len(self._buttons):
            return self._buttons[index].text()
        return ""

    def findData(self, data: Any) -> int:
        for index, value in enumerate(self._data):
            if value == data:
                return index
        return -1

    def currentIndex(self) -> int:
        return self._index

    def currentData(self) -> Any:
        return self.itemData(self._index)

    def currentText(self) -> str:
        return self.itemText(self._index)

    def setCurrentIndex(self, index: int) -> None:
        if index >= len(self._buttons):
            index = -1
        if index < 0:
            self._group.setExclusive(False)
            for button in self._buttons:
                button.setChecked(False)
            self._group.setExclusive(True)
        else:
            self._buttons[index].setChecked(True)
        if index != self._index:
            self._index = index
            self.currentIndexChanged.emit(index)

    def _on_clicked(self, index: int) -> None:
        if index != self._index:
            self._index = index
            self.currentIndexChanged.emit(index)


class ToggleSwitch(QCheckBox):
    """iOS/macOS-style painted on/off switch; behaves like a QCheckBox."""

    _WIDTH = 36
    _HEIGHT = 20

    def __init__(self, text: str = "", parent: QWidget | None = None) -> None:
        super().__init__(text, parent)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setObjectName("ToggleSwitch")

    def sizeHint(self) -> QSize:
        return QSize(self._WIDTH + 2, self._HEIGHT + 2)

    def minimumSizeHint(self) -> QSize:
        return self.sizeHint()

    def hitButton(self, pos: QPoint) -> bool:
        return self.rect().contains(pos)

    def paintEvent(self, event) -> None:
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        track = QRectF(1, (self.height() - self._HEIGHT) / 2, self._WIDTH, self._HEIGHT)
        on = self.isChecked()
        track_color = QColor(TOKENS["accent"] if on else TOKENS["panel_hover"])
        if not self.isEnabled():
            track_color.setAlpha(110)
        painter.setPen(QColor(TOKENS["accent"] if on else TOKENS["border"]))
        painter.setBrush(track_color)
        radius = self._HEIGHT / 2
        painter.drawRoundedRect(track, radius, radius)
        knob = self._HEIGHT - 4
        x = track.right() - knob - 2 if on else track.left() + 2
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor("#FFFFFF"))
        painter.drawEllipse(QRectF(x, track.top() + 2, knob, knob))
        painter.end()


def make_pill(text: str, variant: str = "neutral") -> QLabel:
    pill = QLabel(text)
    pill.setObjectName("Pill")
    pill.setProperty("variant", variant)
    pill.setAlignment(Qt.AlignmentFlag.AlignCenter)
    return pill


def set_pill(pill: QLabel, text: str, variant: str) -> None:
    pill.setText(text)
    if pill.property("variant") != variant:
        pill.setProperty("variant", variant)
        repolish(pill)


def make_card(title: str | None = None, subtitle: str | None = None) -> tuple[QFrame, QVBoxLayout]:
    card = QFrame()
    card.setObjectName("Card")
    layout = QVBoxLayout(card)
    layout.setContentsMargins(20, 18, 20, 18)
    layout.setSpacing(12)
    if title:
        header = QVBoxLayout()
        header.setSpacing(2)
        title_label = QLabel(title)
        title_label.setObjectName("CardTitle")
        header.addWidget(title_label)
        if subtitle:
            subtitle_label = QLabel(subtitle)
            subtitle_label.setObjectName("CardSubtitle")
            subtitle_label.setWordWrap(True)
            header.addWidget(subtitle_label)
        layout.addLayout(header)
    return card, layout


def make_divider() -> QFrame:
    line = QFrame()
    line.setObjectName("Divider")
    line.setFixedHeight(1)
    return line


def setting_row(
    title: str,
    description: str | None,
    *trailing: QWidget,
) -> QWidget:
    """A list row: title/description on the left, controls aligned right."""
    row = QWidget()
    row.setObjectName("SettingRow")
    layout = QHBoxLayout(row)
    layout.setContentsMargins(0, 4, 0, 4)
    layout.setSpacing(12)
    text_box = QVBoxLayout()
    text_box.setSpacing(2)
    title_label = QLabel(title)
    title_label.setObjectName("RowTitle")
    text_box.addWidget(title_label)
    if description:
        desc_label = QLabel(description)
        desc_label.setObjectName("RowDescription")
        desc_label.setWordWrap(True)
        text_box.addWidget(desc_label)
    layout.addLayout(text_box, 1)
    for widget in trailing:
        layout.addWidget(widget, 0, Qt.AlignmentFlag.AlignVCenter)
    return row


def metric_card(label_text: str, unit: str, accent: str | None = None) -> tuple[QFrame, QLabel]:
    """Telemetry card: small uppercase label, big monospace figure, unit."""
    card = QFrame()
    card.setObjectName("MetricCard")
    layout = QVBoxLayout(card)
    layout.setContentsMargins(18, 14, 18, 14)
    layout.setSpacing(6)
    label = QLabel(label_text)
    label.setObjectName("MetricLabel")
    if accent:
        label.setProperty("variant", accent)
    layout.addWidget(label)
    value_row = QHBoxLayout()
    value_row.setSpacing(6)
    value_label = QLabel("--")
    value_label.setObjectName("MetricValue")
    if accent:
        value_label.setProperty("variant", accent)
    unit_label = QLabel(unit)
    unit_label.setObjectName("MetricUnit")
    value_row.addWidget(value_label, 0, Qt.AlignmentFlag.AlignBottom)
    value_row.addWidget(unit_label, 0, Qt.AlignmentFlag.AlignBottom)
    value_row.addStretch(1)
    layout.addLayout(value_row)
    return card, value_label
