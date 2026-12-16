from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QFrame,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QListWidget,
    QListWidgetItem,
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


class AutomationView(QWidget):
    """AC/DC automatic profile rules + per-process (.exe) rules.

    Plain-layout widget; MainWindow reads/writes ProfileConfig through the
    public attributes exposed here (no backend logic lives in this class).
    """

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setObjectName("ContentArea")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(24, 20, 24, 20)
        layout.setSpacing(16)

        source_card = QFrame()
        source_card.setObjectName("Card")
        source_layout = QVBoxLayout(source_card)
        source_layout.setContentsMargins(16, 14, 16, 14)
        source_layout.setSpacing(10)
        title = QLabel("Правила по источнику питания")
        title.setObjectName("CardTitle")
        source_layout.addWidget(title)

        self.profiles_enabled = QCheckBox("Включить автоматические профили")
        self.source_enabled = QCheckBox("Переключать режим при смене AC/DC")
        self.respect_manual = QCheckBox("Уважать ручные изменения пользователя")
        source_layout.addWidget(self.profiles_enabled)
        source_layout.addWidget(self.source_enabled)
        source_layout.addWidget(self.respect_manual)

        ac_row = QHBoxLayout()
        ac_row.addWidget(QLabel("При сети (AC):"))
        self.ac_mode_combo = _mode_combo()
        ac_row.addWidget(self.ac_mode_combo, 1)
        source_layout.addLayout(ac_row)

        dc_row = QHBoxLayout()
        dc_row.addWidget(QLabel("При батарее (DC):"))
        self.dc_mode_combo = _mode_combo()
        dc_row.addWidget(self.dc_mode_combo, 1)
        source_layout.addLayout(dc_row)

        layout.addWidget(source_card)

        process_card = QFrame()
        process_card.setObjectName("Card")
        process_layout = QVBoxLayout(process_card)
        process_layout.setContentsMargins(16, 14, 16, 14)
        process_layout.setSpacing(10)
        process_title = QLabel("Правила по процессам (.exe)")
        process_title.setObjectName("CardTitle")
        process_layout.addWidget(process_title)

        self.process_enabled = QCheckBox("Включить правила по процессам")
        process_layout.addWidget(self.process_enabled)

        self.process_list = QListWidget()
        process_layout.addWidget(self.process_list)

        add_row = QHBoxLayout()
        self.process_name_edit = QLineEdit()
        self.process_name_edit.setPlaceholderText("game.exe")
        self.process_mode_combo = _mode_combo()
        self.add_rule_button = QPushButton("Добавить правило")
        self.remove_rule_button = QPushButton("Удалить выбранное")
        add_row.addWidget(self.process_name_edit, 2)
        add_row.addWidget(self.process_mode_combo, 2)
        add_row.addWidget(self.add_rule_button)
        add_row.addWidget(self.remove_rule_button)
        process_layout.addLayout(add_row)

        exclusions_row = QHBoxLayout()
        exclusions_row.addWidget(QLabel("Исключения (.exe, через запятую):"))
        self.process_exclusions_edit = QLineEdit()
        self.process_exclusions_edit.setPlaceholderText("never-override.exe, launcher.exe")
        exclusions_row.addWidget(self.process_exclusions_edit, 1)
        process_layout.addLayout(exclusions_row)

        interval_row = QHBoxLayout()
        interval_row.addWidget(QLabel("Период опроса процессов:"))
        self.process_interval_combo = QComboBox()
        for seconds in (5, 10, 15, 30, 60):
            self.process_interval_combo.addItem(f"{seconds} с", seconds)
        interval_row.addWidget(self.process_interval_combo)
        interval_row.addStretch(1)
        process_layout.addLayout(interval_row)

        note = QLabel(
            "Правила по умолчанию выключены. Опрос tasklist выполняется в "
            "фоновом потоке и не блокирует интерфейс."
        )
        note.setObjectName("CardDescription")
        note.setWordWrap(True)
        process_layout.addWidget(note)

        layout.addWidget(process_card)
        layout.addStretch(1)

        self.save_button = QPushButton("Сохранить")
        self.save_button.setObjectName("Primary")
        layout.addWidget(self.save_button)

    def add_rule_row(self, name: str, mode: int) -> None:
        item = QListWidgetItem(f"{name}  →  {MODE_LABELS.get(mode, str(mode))}")
        item.setData(Qt.ItemDataRole.UserRole, (name, mode))
        self.process_list.addItem(item)

    def rules(self) -> list[tuple[str, int]]:
        rules = []
        for index in range(self.process_list.count()):
            data = self.process_list.item(index).data(Qt.ItemDataRole.UserRole)
            if data is not None:
                rules.append(tuple(data))
        return rules
