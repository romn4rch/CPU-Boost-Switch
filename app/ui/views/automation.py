"""Automation page: power-source rules and per-application (.exe) rules."""

from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QListWidget,
    QListWidgetItem,
    QPushButton,
    QScrollArea,
    QVBoxLayout,
    QWidget,
)

from app.ui.constants import MODE_LABELS
from app.ui.widgets import (
    MODE_SEGMENTS,
    MODE_SEGMENTS_WITH_OFF,
    SegmentedControl,
    ToggleSwitch,
    make_card,
    make_divider,
    make_pill,
    mode_variant,
    setting_row,
)

_SHORT_MODE_LABELS = {value: label for value, label, _variant in MODE_SEGMENTS_WITH_OFF}
_PROCESS_INTERVALS = (5, 10, 15, 30, 60)


def _mode_segments(with_off: bool = False) -> SegmentedControl:
    control = SegmentedControl()
    for value, label, variant in MODE_SEGMENTS_WITH_OFF if with_off else MODE_SEGMENTS:
        control.addItem(label, value, variant)
    return control


def _mode_text(mode: int) -> str:
    return _SHORT_MODE_LABELS.get(mode) or MODE_LABELS.get(mode, f"Mode {mode}")


class AutomationView(QWidget):
    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        scroll = QScrollArea()
        scroll.setObjectName("ContentScroll")
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QScrollArea.Shape.NoFrame)
        outer.addWidget(scroll)
        body = QWidget()
        body.setObjectName("ContentArea")
        scroll.setWidget(body)
        layout = QVBoxLayout(body)
        layout.setContentsMargins(28, 24, 28, 24)
        layout.setSpacing(16)

        title = QLabel("Automation")
        title.setObjectName("PageTitle")
        layout.addWidget(title)

        # Power Source Rules
        source_card, source_layout = make_card(
            "Power Source Rules",
            "Switch boost mode automatically when the power source changes.",
        )
        self.profiles_enabled = ToggleSwitch()
        self.profiles_enabled.setToolTip("Enable background automation")
        source_layout.addWidget(
            setting_row(
                "Background automation",
                "Master switch for all automatic rules.",
                self.profiles_enabled,
            )
        )
        source_layout.addWidget(make_divider())
        self.source_enabled = ToggleSwitch()
        self.ac_mode_combo = _mode_segments()
        self.dc_mode_combo = _mode_segments()
        source_layout.addWidget(
            setting_row(
                "AC (Power Adapter)",
                "Mode applied when plugged in.",
                self.ac_mode_combo,
                self.source_enabled,
            )
        )
        source_layout.addWidget(make_divider())
        source_layout.addWidget(
            setting_row("DC (Battery)", "Mode applied on battery.", self.dc_mode_combo)
        )
        source_layout.addWidget(make_divider())
        self.respect_manual = ToggleSwitch()
        source_layout.addWidget(
            setting_row(
                "Respect manual overrides",
                "Don't override a mode you selected manually until the power source changes.",
                self.respect_manual,
            )
        )
        layout.addWidget(source_card)

        # Application Rules
        apps_card, apps_layout = make_card(
            "Application Rules",
            "Apply a boost mode while a specific .exe is running.",
        )
        self.process_enabled = ToggleSwitch()
        apps_layout.addWidget(
            setting_row(
                "Process rules",
                "Rules take priority over power source rules.",
                self.process_enabled,
            )
        )
        apps_layout.addWidget(make_divider())

        self.process_list = QListWidget()
        self.process_list.setObjectName("RuleList")
        self.process_list.setSpacing(2)
        self.process_list.setMinimumHeight(132)
        self.process_list.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        apps_layout.addWidget(self.process_list)

        self.empty_label = QLabel("No application rules yet - add an .exe below (e.g. cs2.exe, blender.exe).")
        self.empty_label.setObjectName("RowDescription")
        apps_layout.addWidget(self.empty_label)

        add_row = QHBoxLayout()
        add_row.setSpacing(10)
        self.process_name_edit = QLineEdit()
        self.process_name_edit.setPlaceholderText("e.g. cs2.exe")
        add_row.addWidget(self.process_name_edit, 1)
        self.process_mode_combo = _mode_segments(with_off=True)
        self.process_mode_combo.setCurrentIndex(self.process_mode_combo.findData(2))
        add_row.addWidget(self.process_mode_combo)
        self.add_rule_button = QPushButton("+ Add .exe")
        self.add_rule_button.setObjectName("Primary")
        add_row.addWidget(self.add_rule_button)
        apps_layout.addLayout(add_row)
        self.remove_rule_button = QPushButton("Remove selected")
        self.remove_rule_button.setVisible(False)
        apps_layout.addWidget(self.remove_rule_button)

        apps_layout.addWidget(make_divider())
        self.process_exclusions_edit = QLineEdit()
        self.process_exclusions_edit.setPlaceholderText("explorer.exe, svchost.exe")
        self.process_exclusions_edit.setMinimumWidth(260)
        apps_layout.addWidget(
            setting_row("Excluded processes", "Comma-separated names to ignore.", self.process_exclusions_edit)
        )
        self.process_interval_combo = SegmentedControl()
        for seconds in _PROCESS_INTERVALS:
            self.process_interval_combo.addItem(f"{seconds}s", seconds)
        self.process_interval_combo.setCurrentIndex(0)
        apps_layout.addWidget(setting_row("Polling interval", None, self.process_interval_combo))

        footer = QHBoxLayout()
        self.footer_note = QLabel()
        self.footer_note.setObjectName("FooterNote")
        footer.addWidget(self.footer_note, 1)
        self.save_button = QPushButton("Save automation")
        self.save_button.setObjectName("Primary")
        footer.addWidget(self.save_button)
        apps_layout.addLayout(footer)
        layout.addWidget(apps_card)
        layout.addStretch(1)

        self.process_interval_combo.currentIndexChanged.connect(self._update_footer)
        self._update_footer()
        self._update_empty_state()

    def _update_footer(self, *_args) -> None:
        seconds = self.process_interval_combo.currentData() or _PROCESS_INTERVALS[0]
        self.footer_note.setText(f"Processes are polled every {seconds} s in a background thread.")

    def _update_empty_state(self) -> None:
        empty = self.process_list.count() == 0
        self.empty_label.setVisible(empty)
        self.process_list.setVisible(not empty)

    def _make_row_widget(self, item: QListWidgetItem, name: str, mode: int) -> QWidget:
        row = QWidget()
        row.setObjectName("RuleRow")
        row_layout = QHBoxLayout(row)
        row_layout.setContentsMargins(12, 6, 8, 6)
        row_layout.setSpacing(10)
        name_label = QLabel(name)
        name_label.setObjectName("RuleName")
        row_layout.addWidget(name_label, 1)
        row_layout.addWidget(make_pill(_mode_text(mode), mode_variant(mode)))
        enabled = ToggleSwitch()
        enabled.setChecked(True)
        enabled.setEnabled(False)
        enabled.setToolTip("Rule active")
        row_layout.addWidget(enabled)
        delete_button = QPushButton("✕")
        delete_button.setObjectName("DeleteButton")
        delete_button.setToolTip(f"Remove {name}")
        delete_button.setFixedSize(28, 28)
        delete_button.clicked.connect(lambda: self._delete_item(item))
        row_layout.addWidget(delete_button)
        return row

    def _delete_item(self, item: QListWidgetItem) -> None:
        row = self.process_list.row(item)
        if row < 0:
            return
        self.process_list.setCurrentRow(row)
        self.remove_rule_button.click()
        self._update_empty_state()

    def add_rule_row(self, name: str, mode: int) -> None:
        item = QListWidgetItem()
        item.setData(Qt.ItemDataRole.UserRole, (name, mode))
        item.setToolTip(f"{name} -> {MODE_LABELS.get(mode, mode)}")
        self.process_list.addItem(item)
        widget = self._make_row_widget(item, name, mode)
        item.setSizeHint(widget.sizeHint())
        self.process_list.setItemWidget(item, widget)
        self._update_empty_state()

    def rules(self) -> list[tuple[str, int]]:
        result: list[tuple[str, int]] = []
        for index in range(self.process_list.count()):
            data = self.process_list.item(index).data(Qt.ItemDataRole.UserRole)
            if data:
                result.append((str(data[0]), int(data[1])))
        return result
