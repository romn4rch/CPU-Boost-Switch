from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from app.utils.logger import recent_power_commands


class RecentPowerCommandTests(unittest.TestCase):
    def test_returns_only_the_bounded_recent_powercfg_records(self):
        with tempfile.TemporaryDirectory() as directory:
            log_path = Path(directory) / "app.log"
            log_path.write_text(
                "2026 INFO app: powercfg first\n"
                "2026 INFO app: other record\n"
                "2026 ERROR app: powercfg second\n",
                encoding="utf-8",
            )
            self.assertEqual(
                recent_power_commands(log_path, limit=1),
                ["2026 ERROR app: powercfg second"],
            )

    def test_rejects_an_unbounded_history_size(self):
        with self.assertRaises(ValueError):
            recent_power_commands(Path("missing.log"), limit=101)


if __name__ == "__main__":
    unittest.main()
