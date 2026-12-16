from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import textwrap
import unittest
import uuid
from pathlib import Path

from PySide6.QtCore import QCoreApplication

from app.core.single_instance import SingleInstance, is_newer, parse_version

REPO_ROOT = Path(__file__).resolve().parents[1]

PRIMARY_SCRIPT = textwrap.dedent(
    """
    import sys
    sys.path.insert(0, sys.argv[1])
    from PySide6.QtCore import QCoreApplication, QTimer
    from PySide6.QtNetwork import QLocalServer
    from app.core.single_instance import SingleInstance

    app = QCoreApplication(sys.argv)
    app_id, version, mode = sys.argv[2], sys.argv[3], sys.argv[4]
    guard = SingleInstance(app_id, version=version)
    if mode == "silent":
        # Emulate a pre-1.0.2 instance: hold the lock, accept, never reply.
        assert guard.lock_file.tryLock(0)
        server = QLocalServer()
        server.listen(guard.server_name)
        kept = []

        def accept():
            while server.hasPendingConnections():
                sock = server.nextPendingConnection()
                kept.append(sock)
                sock.readyRead.connect(
                    lambda s=sock: print("got:" + bytes(s.readAll()).decode().strip(), flush=True)
                )

        server.newConnection.connect(accept)
    else:
        assert guard.start()

        def takeover(requester):
            print("takeover " + requester, flush=True)
            QTimer.singleShot(50, lambda: (guard.close(), app.quit()))

        guard.takeoverRequested.connect(takeover)
        guard.showRequested.connect(lambda: print("shown", flush=True))
    QTimer.singleShot(15000, app.quit)
    print("ready", flush=True)
    app.exec()
    guard.close()
    """
)


class VersionCompareTests(unittest.TestCase):
    def test_parse_version_ignores_prefix_and_trailing_zeros(self) -> None:
        self.assertEqual(parse_version("v1.0.2"), (1, 0, 2))
        self.assertEqual(parse_version("1.0.0"), (1,))
        self.assertEqual(parse_version("1.2rc1"), (1, 2))

    def test_is_newer(self) -> None:
        self.assertTrue(is_newer("1.0.2", "1.0.1"))
        self.assertTrue(is_newer("1.1", "1.0.9"))
        self.assertFalse(is_newer("1.0.1", "1.0.1"))
        self.assertFalse(is_newer("1.0.0", "1.0.2"))


class SingleInstanceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.app = QCoreApplication.instance() or QCoreApplication([])
        cls.tmp = tempfile.TemporaryDirectory()
        cls.script = Path(cls.tmp.name) / "primary.py"
        cls.script.write_text(PRIMARY_SCRIPT, encoding="utf-8")

    @classmethod
    def tearDownClass(cls) -> None:
        cls.tmp.cleanup()

    def _spawn_primary(self, version: str, mode: str = "normal"):
        app_id = f"CPUBoostSwitchTest-{uuid.uuid4().hex}"
        env = dict(os.environ, QT_QPA_PLATFORM="offscreen")
        proc = subprocess.Popen(
            [sys.executable, str(self.script), str(REPO_ROOT), app_id, version, mode],
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            env=env,
        )
        self.addCleanup(self._stop, proc)
        line = proc.stdout.readline().strip()
        self.assertEqual(line, "ready")
        return app_id, proc

    @staticmethod
    def _stop(proc: subprocess.Popen) -> None:
        if proc.poll() is None:
            proc.kill()
        proc.wait(timeout=10)
        if proc.stdout:
            proc.stdout.close()

    def test_same_version_shows_existing_window(self) -> None:
        app_id, proc = self._spawn_primary("1.0.2")
        secondary = SingleInstance(app_id, version="1.0.2")
        self.assertFalse(secondary.start())
        self.assertEqual(secondary.existing_version, "1.0.2")
        self.assertFalse(secondary.legacy_instance)
        self.assertEqual(proc.stdout.readline().strip(), "shown")

    def test_newer_version_takes_over(self) -> None:
        app_id, proc = self._spawn_primary("1.0.2")
        secondary = SingleInstance(app_id, version="1.0.3")
        try:
            self.assertTrue(secondary.start())
            self.assertEqual(proc.stdout.readline().strip(), "takeover 1.0.3")
            self.assertEqual(proc.wait(timeout=10), 0)
        finally:
            secondary.close()

    def test_legacy_instance_receives_show(self) -> None:
        app_id, proc = self._spawn_primary("1.0.1", mode="silent")
        secondary = SingleInstance(app_id, version="1.0.2")
        self.assertFalse(secondary.start())
        self.assertTrue(secondary.legacy_instance)
        received = proc.stdout.readline().strip()
        self.assertTrue(received.startswith("got:hello 1.0.2"))
        self.assertEqual(proc.stdout.readline().strip(), "got:show")


if __name__ == "__main__":
    unittest.main()
