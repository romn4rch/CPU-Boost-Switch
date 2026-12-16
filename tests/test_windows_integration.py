from __future__ import annotations

import ctypes
import sys
import types
import unittest
from unittest.mock import Mock, patch

from app.core import windows_integration


class WindowsIntegrationTests(unittest.TestCase):
    def test_power_source_api_is_mocked_for_ac_battery_and_unknown(self):
        for line_status, expected in ((1, True), (0, False), (255, None)):
            with self.subTest(line_status=line_status):
                kernel32 = types.SimpleNamespace(
                    GetSystemPowerStatus=Mock(
                        side_effect=lambda output, value=line_status: (
                            setattr(output._obj, "ACLineStatus", value) or 1
                        )
                    )
                )
                with (
                    patch("app.core.windows_integration.os.name", "nt"),
                    patch.object(
                        ctypes,
                        "windll",
                        types.SimpleNamespace(kernel32=kernel32),
                        create=True,
                    ),
                ):
                    self.assertEqual(windows_integration.get_power_source(), expected)

    def test_hotkey_conflict_is_reported_from_mocked_windows_api(self):
        user32 = types.SimpleNamespace(RegisterHotKey=Mock(return_value=0))
        with (
            patch("app.core.windows_integration.os.name", "nt"),
            patch.object(
                ctypes, "windll", types.SimpleNamespace(user32=user32), create=True
            ),
        ):
            self.assertFalse(windows_integration.register_favorite_hotkey(123))
        user32.RegisterHotKey.assert_called_once_with(123, 1, 3, 0x7B)

    def test_source_mode_autostart_command_has_a_minimized_python_entrypoint(self):
        command = windows_integration.autostart_command()
        self.assertIn("-c", command)
        self.assertIn("app.main", command)
        self.assertTrue(command.endswith("--minimized"))

    def test_autostart_register_command_is_quoted_and_removed_for_current_user(self):
        key = object()
        registry = types.ModuleType("winreg")
        registry.HKEY_CURRENT_USER = object()
        registry.KEY_SET_VALUE = 2
        registry.KEY_QUERY_VALUE = 1
        registry.REG_SZ = 1
        registry.OpenKey = Mock(return_value=key)
        registry.SetValueEx = Mock()
        registry.DeleteValue = Mock()

        class KeyContext:
            def __enter__(self):
                return key

            def __exit__(self, *_args):
                return False

        registry.OpenKey.return_value = KeyContext()
        with (
            patch("app.core.windows_integration.os.name", "nt"),
            patch.dict(sys.modules, {"winreg": registry}),
            patch("app.core.windows_integration.autostart_command") as command,
        ):
            command.return_value = '"C:\\Program Files\\CPU Boost Switch.exe" --minimized'
            windows_integration.set_autostart(True)
            windows_integration.set_autostart(False)

        registry.SetValueEx.assert_called_once_with(
            key, "CPUBoostSwitch", 0, registry.REG_SZ, command.return_value
        )
        registry.DeleteValue.assert_called_once_with(key, "CPUBoostSwitch")


if __name__ == "__main__":
    unittest.main()
