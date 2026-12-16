from __future__ import annotations

import importlib.util
import tempfile
import unittest
import uuid
from pathlib import Path
from unittest.mock import MagicMock, patch

_PYSIDE6_AVAILABLE = importlib.util.find_spec("PySide6") is not None


@unittest.skipUnless(
    _PYSIDE6_AVAILABLE, "PySide6 is required for MainWindow integration tests"
)
class MainWindowHotkeyTrayModeTests(unittest.TestCase):
    """Regression tests for issue #8: the favorite-mode hotkey must honor the
    same user-configured tray/modeA and tray/modeB pair as the tray left-click
    quick-toggle, instead of a hardcoded 0/2 pair."""

    def setUp(self):
        from PySide6.QtWidgets import QApplication

        self.app = QApplication.instance() or QApplication([])
        self.controller = MagicMock()

        from app.core.power_controller import PowerStatus

        self.controller.get_status.return_value = PowerStatus(
            "guid", "Balanced", 0, 0
        )

        from app.ui.main_window import MainWindow

        self._log_path = Path(tempfile.gettempdir()) / "cpu-boost-switch-test.log"
        self.window = MainWindow(self.controller, lambda: None, self._log_path)
        # Use a dedicated settings namespace so the test never touches the
        # real application's persisted configuration.
        self.window.settings.clear()
        self.window.settings.setValue(
            "_test_scope", f"cpu-boost-switch-test-{uuid.uuid4().hex}"
        )

    def tearDown(self):
        self.window.settings.clear()
        self.window._shutting_down = True
        self.window.deleteLater()

    def test_toggle_favorite_mode_uses_configured_mode_pair(self):
        from app.core.power_controller import PowerStatus

        self.window.settings.setValue("tray/modeA", 1)
        self.window.settings.setValue("tray/modeB", 4)
        self.window.current_status = PowerStatus("guid", "Balanced", 1, 1)

        applied: list[tuple[int, str]] = []
        self.window._apply_with_notification = lambda mode, title, message: (
            applied.append((mode, message))
        )

        self.window.toggle_favorite_mode()

        self.assertEqual(len(applied), 1)
        self.assertEqual(applied[0][0], 4)

    def test_toggle_favorite_mode_matches_tray_toggle_with_custom_pair(self):
        from app.core.power_controller import PowerStatus

        self.window.settings.setValue("tray/modeA", 3)
        self.window.settings.setValue("tray/modeB", 6)
        self.window.settings.setValue("tray/quickToggle", True)
        self.window.current_status = PowerStatus("guid", "Balanced", 3, 3)

        hotkey_applied: list[int] = []
        tray_applied: list[int] = []
        self.window._apply_with_notification = lambda mode, title, message: (
            hotkey_applied.append(mode)
        )
        self.window.toggle_favorite_mode()

        self.window._apply_with_notification = lambda mode, title, message: (
            tray_applied.append(mode)
        )
        self.window.toggle_tray_mode()

        self.assertEqual(hotkey_applied, tray_applied)
        self.assertEqual(hotkey_applied, [6])

    def test_toggle_favorite_mode_defaults_without_configured_settings(self):
        from app.core.power_controller import PowerStatus

        self.window.current_status = PowerStatus("guid", "Balanced", 0, 0)
        applied: list[int] = []
        self.window._apply_with_notification = lambda mode, title, message: (
            applied.append(mode)
        )

        self.window.toggle_favorite_mode()

        self.assertEqual(applied, [2])

    def test_all_views_are_navigable_and_missing_temperature_is_safe(self):
        from app.core.telemetry import TelemetrySample

        views = (
            self.window.overview_view,
            self.window.automation_view,
            self.window.shortcuts_view,
            self.window.telemetry_view,
        )
        self.assertEqual(self.window.stacked_widget.count(), 4)
        for index, view in enumerate(views):
            self.window._navigate_to(index)
            self.assertIs(self.window.stacked_widget.currentWidget(), view)

        self.window._telemetry_updated(TelemetrySample(None, None, None))
        self.assertEqual(self.window.overview_view.temp_value_label.text(), "--")
        self.assertEqual(self.window.telemetry_view.temp_value_label.text(), "--")

        from app.version import __version__

        self.assertIn(f"v{__version__}", self.window.windowTitle())
        with patch("app.ui.main_window.admin.is_admin", return_value=False):
            self.window.set_admin_status()
            self.assertEqual(self.window.admin_pill.text(), "Standard user")
        with patch("app.ui.main_window.admin.is_admin", return_value=True):
            self.window.set_admin_status()
            self.assertEqual(self.window.admin_pill.text(), "Admin Active")

    def test_telemetry_autostarts_and_feeds_overview(self):
        from app.core.telemetry import TelemetrySample
        from app.ui.constants import TEMP_HINT
        from app.ui.main_window import MainWindow

        with (
            patch("app.ui.main_window.admin.is_windows", return_value=True),
            patch.object(MainWindow, "_poll_telemetry") as poll,
        ):
            window = MainWindow(self.controller, lambda: None, self._log_path)
        try:
            self.assertTrue(window._telemetry_timer.isActive())
            poll.assert_called()
            window._telemetry_updated(
                TelemetrySample(
                    frequency_mhz=3412.0, usage_percent=27.0, package_temp_c=None
                )
            )
            self.assertEqual(window.overview_view.clock_value_label.text(), "3412")
            self.assertEqual(window.overview_view.load_value_label.text(), "27")
            self.assertEqual(window.overview_view.temp_value_label.text(), "--")
            self.assertEqual(window.overview_view.temp_value_label.toolTip(), TEMP_HINT)

            window._telemetry_failed(RuntimeError("sensor unavailable"))
            self.assertEqual(window.overview_view.clock_value_label.text(), "3412")
            self.assertEqual(window.overview_view.load_value_label.text(), "27")
            self.assertEqual(window.overview_view.temp_value_label.text(), "--")
        finally:
            window._telemetry_timer.stop()
            window._shutting_down = True
            window.deleteLater()


if __name__ == "__main__":
    unittest.main()
