from __future__ import annotations

import logging
import sys

from PySide6.QtGui import QIcon
from PySide6.QtWidgets import QApplication, QMessageBox

from app.core import admin
from app.core.power_controller import PowerController
from app.core.single_instance import SingleInstance
from app.ui.main_window import MainWindow
from app.ui.tray import TrayController
from app.utils.logger import configure_logging
from app.utils.resources import resource_path
from app.version import __version__

logger = logging.getLogger(__name__)


def build_restart_failure_error(original: OSError) -> OSError:
    """Build the error raised when restarting the single-instance server fails
    after an elevation attempt also failed.

    Preserves and surfaces the original relaunch/UAC error message instead of
    discarding it (see issue #9), while chaining the original exception via
    ``from`` for diagnostics.
    """
    return OSError(
        f"{original} (additionally, the application server could not be restored)"
    )


def main() -> int:
    log_path = configure_logging()
    app = QApplication(sys.argv)
    app.setApplicationName("CPU Boost Switch")
    app.setApplicationVersion(__version__)
    app.setOrganizationName("CPUBoostSwitch")
    app.setQuitOnLastWindowClosed(False)
    app.setWindowIcon(QIcon(str(resource_path("assets/cpu-boost-switch.ico"))))

    instance = SingleInstance()
    try:
        primary = instance.start()
    except RuntimeError as exc:
        QMessageBox.critical(None, "CPU Boost Switch", str(exc))
        logger.exception("Unable to start single-instance server")
        return 1
    if not primary:
        if instance.legacy_instance:
            QMessageBox.information(
                None,
                "CPU Boost Switch",
                "An older version of CPU Boost Switch is already running. "
                "Quit it from the tray icon (Exit), then start this version again.",
            )
        return 0

    def restart_elevated() -> None:
        instance.close()
        try:
            admin.relaunch_as_admin()
        except OSError as exc:
            if not instance.start():
                logger.error(
                    "Failed to restart single-instance server after relaunch "
                    "failure: %s",
                    exc,
                )
                raise build_restart_failure_error(exc) from exc
            raise
        window.shutdown()
        tray.shutdown()
        app.quit()

    controller = PowerController()
    window = MainWindow(controller, restart_elevated, log_path)
    tray = TrayController(window)
    instance.showRequested.connect(window.show_window)

    def yield_to_newer(version: str) -> None:
        logger.info("Newer version %s started; shutting down this instance", version)
        window.shutdown()
        tray.shutdown()
        instance.close()
        app.quit()

    instance.takeoverRequested.connect(yield_to_newer)
    app.aboutToQuit.connect(window.shutdown)
    app.aboutToQuit.connect(tray.shutdown)
    app.aboutToQuit.connect(instance.close)
    if "--minimized" in sys.argv:
        window.hide()
    else:
        window.show()
    logger.info("CPU Boost Switch v%s started; log file: %s", __version__, log_path)
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
