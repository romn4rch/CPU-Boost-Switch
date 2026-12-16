from __future__ import annotations

import unittest

from app.main import build_restart_failure_error


class BuildRestartFailureErrorTests(unittest.TestCase):
    """Regression tests for issue #9: the original UAC/relaunch OSError must
    not be silently discarded when the single-instance server also fails to
    restart; its message must be preserved and the exception chained."""

    def test_preserves_original_message(self):
        original = OSError("ShellExecuteW failed with code 5")

        result = build_restart_failure_error(original)

        self.assertIsInstance(result, OSError)
        self.assertIn(str(original), str(result))

    def test_chains_original_exception(self):
        original = OSError("access denied")

        try:
            try:
                raise original
            except OSError as exc:
                raise build_restart_failure_error(exc) from exc
        except OSError as chained:
            self.assertIs(chained.__cause__, original)
            self.assertIn("access denied", str(chained))
        else:
            self.fail("expected OSError to propagate")


if __name__ == "__main__":
    unittest.main()
