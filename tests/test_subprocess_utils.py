from __future__ import annotations

import os
import re
import subprocess
import unittest
from pathlib import Path
from unittest.mock import patch

from app.core import subprocess_utils
from app.core.power_controller import friendly_scheme_name

APP_DIR = Path(__file__).resolve().parents[1] / "app"


class RunHiddenTests(unittest.TestCase):
    @unittest.skipUnless(os.name == "nt", "Windows-only console flags")
    def test_run_hidden_suppresses_console_window(self) -> None:
        with patch("subprocess.run") as run:
            subprocess_utils.run_hidden(["powercfg", "/getactivescheme"], timeout=5)
        args, kwargs = run.call_args
        self.assertEqual(args[0], ["powercfg", "/getactivescheme"])
        self.assertTrue(kwargs["creationflags"] & subprocess_utils.CREATE_NO_WINDOW)
        startupinfo = kwargs["startupinfo"]
        self.assertTrue(startupinfo.dwFlags & subprocess_utils.STARTF_USESHOWWINDOW)
        self.assertEqual(startupinfo.wShowWindow, subprocess_utils.SW_HIDE)
        self.assertIs(kwargs["stdin"], subprocess.DEVNULL)
        self.assertTrue(kwargs["capture_output"])
        self.assertFalse(kwargs["shell"])
        self.assertEqual(kwargs["timeout"], 5)

    def test_no_subprocess_spawned_outside_helper(self) -> None:
        pattern = re.compile(
            r"subprocess\.(run|Popen|call|check_output|check_call)\b|"
            r"os\.(system|popen|startfile|spawn\w*)\("
        )
        offenders = []
        for path in APP_DIR.rglob("*.py"):
            if path.name == "subprocess_utils.py":
                continue
            for number, line in enumerate(path.read_text("utf-8").splitlines(), 1):
                if pattern.search(line):
                    offenders.append(f"{path.relative_to(APP_DIR)}:{number}")
        self.assertEqual(offenders, [])


class FriendlySchemeNameTests(unittest.TestCase):
    def test_known_guids_map_to_english(self) -> None:
        cases = {
            "381b4222-f694-41f0-9685-ff5bb260df2e": "Balanced",
            "8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C": "High performance",
            "a1841308-3541-4fab-bc81-f71556f20b4a": "Power saver",
            "e9a42b02-d5df-448d-aa00-03f14749eb61": "Ultimate Performance",
        }
        for guid, expected in cases.items():
            self.assertEqual(friendly_scheme_name(guid, "Сбалансированная"), expected)

    def test_custom_plan_keeps_own_name(self) -> None:
        self.assertEqual(friendly_scheme_name("1234", "  Gaming  "), "Gaming")
        self.assertEqual(friendly_scheme_name("1234", ""), "1234")


if __name__ == "__main__":
    unittest.main()
