"""Shortcuts & Tray page: tray behaviour and global hotkeys."""

from __future__ import annotations

from PySide6.QtWidgets import (
    QCheckBox,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.widgets import (
    MODE_SEGMENTS_WITH_OFF,
    SegmentedControl,
    ToggleSwitch,
    make_card,
    make_divider,
    make_pill,
    setting_row,
)


def _mode_selector() -> SegmentedControl:
    control = SegmentedControl()
    for value, text, variant in MODE_SEGMENTS_WITH_OFF:
        control.addItem(text, value, variant)
    return control


def _keycap(placeholder: str) -> QLineEdit:
    edit = QLineEdit()
    edit.setObjectName("Keycap")
    edit.setPlaceholderText(placeholder)
    edit.setFixedWidth(140)
    return edit


class ShortcutsTrayView(QWidget):
    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(28, 24, 28, 24)
        layout.setSpacing(16)

        title = QLabel("Shortcuts & Tray")
        title.setObjectName("PageTitle")
        layout.addWidget(title)

        tray_card, tray_layout = make_card(
            "System Tray Behavior", "Control how the tray icon reacts and notifies you."
        )
        self.quick_toggle_checkbox = ToggleSwitch()
        self.quick_toggle_pill = make_pill("Efficient <-> Aggressive", "accent")
        tray_layout.addWidget(
            setting_row(
                "Left-click quick toggle",
                "Switch between two favorite boost modes with a single tray click.",
                self.quick_toggle_pill,
                self.quick_toggle_checkbox,
            )
        )
        modes = QHBoxLayout()
        modes.setContentsMargins(0, 0, 0, 0)
        modes.setSpacing(8)
        self.mode_a_combo = _mode_selector()
        self.mode_b_combo = _mode_selector()
        mode_a_label = QLabel("From")
        mode_a_label.setObjectName("RowDescription")
        mode_b_label = QLabel("To")
        mode_b_label.setObjectName("RowDescription")
        modes.addWidget(mode_a_label)
        modes.addWidget(self.mode_a_combo)
        modes.addSpacing(12)
        modes.addWidget(mode_b_label)
        modes.addWidget(self.mode_b_combo)
        modes.addStretch(1)
        tray_layout.addLayout(modes)
        tray_layout.addWidget(make_divider())

        self.toast_checkbox = ToggleSwitch()
        tray_layout.addWidget(
            setting_row(
                "Toast notifications",
                "Show a Windows notification when the boost mode changes.",
                self.toast_checkbox,
            )
        )
        tray_layout.addWidget(make_divider())

        self.start_minimized_checkbox = ToggleSwitch()
        tray_layout.addWidget(
            setting_row(
                "Start minimized to tray",
                "Launch quietly in the background at sign-in.",
                self.start_minimized_checkbox,
            )
        )
        # Kept for settings compatibility; mirrors toast notifications.
        self.notifications_checkbox = QCheckBox()
        self.notifications_checkbox.setVisible(False)
        layout.addWidget(tray_card)

        keys_card, keys_layout = make_card(
            "Keyboard Shortcuts", "Global hotkeys work even when the window is hidden."
        )
        header = QHBoxLayout()
        header.addStretch(1)
        self.hotkey_status_pill = make_pill("Active - No conflicts", "success")
        header.addWidget(self.hotkey_status_pill)
        keys_layout.insertLayout(0, header)

        self.hotkey_toggle_enabled = ToggleSwitch()
        self.hotkey_toggle_edit = _keycap("Ctrl+Alt+F12")
        keys_layout.addWidget(
            setting_row(
                "Toggle favorite boost mode",
                "Swap between the two quick-toggle modes.",
                self.hotkey_toggle_edit,
                self.hotkey_toggle_enabled,
            )
        )
        keys_layout.addWidget(make_divider())

        self.hotkey_cycle_enabled = ToggleSwitch()
        self.hotkey_cycle_edit = _keycap("Ctrl+Alt+F11")
        keys_layout.addWidget(
            setting_row(
                "Cycle all boost modes",
                "Step through Efficient, Balanced and Aggressive.",
                self.hotkey_cycle_edit,
                self.hotkey_cycle_enabled,
            )
        )
        keys_layout.addWidget(make_divider())

        self.hotkey_off_enabled = ToggleSwitch()
        self.hotkey_off_edit = _keycap("Ctrl+Alt+F10")
        keys_layout.addWidget(
            setting_row(
                "Disable CPU boost immediately",
                "Turn boost off on both AC and battery.",
                self.hotkey_off_edit,
                self.hotkey_off_enabled,
            )
        )

        self.hotkey_conflict_label = QLabel("")
        self.hotkey_conflict_label.setObjectName("FooterNote")
        self.hotkey_conflict_label.setWordWrap(True)
        keys_layout.addWidget(self.hotkey_conflict_label)
        layout.addWidget(keys_card)

        actions = QHBoxLayout()
        actions.addStretch(1)
        self.save_button = QPushButton("Save Settings")
        self.save_button.setObjectName("Primary")
        actions.addWidget(self.save_button)
        layout.addLayout(actions)
        layout.addStretch(1)
