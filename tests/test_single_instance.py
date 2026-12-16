from __future__ import annotations

import importlib.util
import time
import unittest
import uuid


@unittest.skipUnless(
    importlib.util.find_spec("PySide6"),
    "PySide6 is required for local-server lifecycle tests",
)
class SingleInstanceTests(unittest.TestCase):
    def test_second_instance_requests_primary_window_without_owning_server(self):
        from PySide6.QtCore import QCoreApplication

        from app.core.single_instance import SingleInstance

        app = QCoreApplication.instance() or QCoreApplication([])
        app_id = f"CPUBoostSwitchTest-{uuid.uuid4().hex}"
        primary = SingleInstance(app_id)
        secondary = SingleInstance(app_id)
        requests = []
        primary.showRequested.connect(lambda: requests.append(True))
        try:
            self.assertTrue(primary.start())
            self.assertFalse(secondary.start())
            deadline = time.monotonic() + 2
            while not requests and time.monotonic() < deadline:
                app.processEvents()
                time.sleep(0.01)
            self.assertEqual(requests, [True])

            secondary.close()
            another_secondary = SingleInstance(app_id)
            try:
                self.assertFalse(another_secondary.start())
            finally:
                another_secondary.close()
        finally:
            secondary.close()
            primary.close()


if __name__ == "__main__":
    unittest.main()
