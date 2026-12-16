from __future__ import annotations

from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QFrame,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QPushButton,
    QVBoxLayout,
    QWidget,
)

from app.ui.constants import MODE_LABELS


def _mode_combo() -> QComboBox:
    combo = QComboBox()
    for value, label in MODE_LABELS.items():
        combo.addItem(label, value)
    return combo


class ShortcutsTrayView(QWidget):
    """Tray behavior toggles + global hotkey rows.

    Pure layout/widget class; MainWindow owns all RegisterHotKey/tray
    wiring and reads these widgets' values when saving settings.
    """

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(24, 20, 24, 20)
        layout.setSpacing(16)

        tray_card = QFrame()
        tray_card.setObjectName("Card")
        tray_layout = QVBoxLayout(tray_card)
        tray_layout.setContentsMargins(16, 14, 16, 14)
        tray_layout.setSpacing(10)
        title = QLabel("Поведение трея")
        title.setObjectName("CardTitle")
        tray_layout.addWidget(title)

        self.quick_toggle_checkbox = QCheckBox("Быстрое переключение по левому клику")
        self.toast_checkbox = QCheckBox("Показывать уведомление при переключении")
        self.start_minimized_checkbox = QCheckBox("Запускать свёрнутым в трей")
        self.notifications_checkbox = QCheckBox("Включить уведомления трея")
        tray_layout.addWidget(self.quick_toggle_checkbox)
        tray_layout.addWidget(self.toast_checkbox)
        tray_layout.addWidget(self.start_minimized_checkbox)
        tray_layout.addWidget(self.notifications_checkbox)

        mode_a_row = QHBoxLayout()
        mode_a_row.addWidget(QLabel("Режим A:"))
        self.mode_a_combo = _mode_combo()
        mode_a_row.addWidget(self.mode_a_combo, 1)
        tray_layout.addLayout(mode_a_row)

        mode_b_row = QHBoxLayout()
        mode_b_row.addWidget(QLabel("Режим B:"))
        self.mode_b_combo = _mode_combo()
        mode_b_row.addWidget(self.mode_b_combo, 1)
        tray_layout.addLayout(mode_b_row)

        layout.addWidget(tray_card)

        hotkeys_card = QFrame()
        hotkeys_card.setObjectName("Card")
        hotkeys_layout = QVBoxLayout(hotkeys_card)
        hotkeys_layout.setContentsMargins(16, 14, 16, 14)
        hotkeys_layout.setSpacing(10)
        hotkeys_title = QLabel("Глобальные горячие клавиши")
        hotkeys_title.setObjectName("CardTitle")
        hotkeys_layout.addWidget(hotkeys_title)

        self.hotkey_toggle_enabled = QCheckBox("Включить")
        self.hotkey_toggle_edit = QLineEdit()
        self.hotkey_toggle_edit.setPlaceholderText("Ctrl+Alt+F12")
        toggle_row = self._hotkey_row(
            "Переключить избранный режим",
            self.hotkey_toggle_enabled,
            self.hotkey_toggle_edit,
        )
        hotkeys_layout.addLayout(toggle_row)

        self.hotkey_cycle_enabled = QCheckBox("Включить")
        self.hotkey_cycle_edit = QLineEdit()
        self.hotkey_cycle_edit.setPlaceholderText("Ctrl+Alt+F11")
        cycle_row = self._hotkey_row(
            "Циклически сменить режим",
            self.hotkey_cycle_enabled,
            self.hotkey_cycle_edit,
        )
        hotkeys_layout.addLayout(cycle_row)

        self.hotkey_off_enabled = QCheckBox("Включить")
        self.hotkey_off_edit = QLineEdit()
        self.hotkey_off_edit.setPlaceholderText("Ctrl+Alt+F10")
        off_row = self._hotkey_row(
            "Выключить буст (режим 0)",
            self.hotkey_off_enabled,
            self.hotkey_off_edit,
        )
        hotkeys_layout.addLayout(off_row)

        self.hotkey_conflict_label = QLabel("")
        self.hotkey_conflict_label.setObjectName("CardDescription")
        self.hotkey_conflict_label.setWordWrap(True)
        hotkeys_layout.addWidget(self.hotkey_conflict_label)

        layout.addWidget(hotkeys_card)
        layout.addStretch(1)

        self.save_button = QPushButton("Сохранить")
        self.save_button.setObjectName("Primary")
        layout.addWidget(self.save_button)

    @staticmethod
    def _hotkey_row(label_text: str, checkbox: QCheckBox, edit: QLineEdit) -> QHBoxLayout:
        row = QHBoxLayout()
        keycap = QLabel(label_text)
        keycap.setObjectName("KeycapBadge")
        row.addWidget(keycap, 1)
        row.addWidget(edit, 1)
        row.addWidget(checkbox)
        return row
