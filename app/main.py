from __future__ import annotations

import logging
import sys

from PySide6.QtWidgets import QApplication, QMessageBox

from app.core import admin
from app.core.power_controller import PowerController
from app.core.single_instance import SingleInstance
from app.ui.main_window import MainWindow
from app.ui.tray import TrayController
from app.utils.logger import configure_logging

logger = logging.getLogger(__name__)


def main() -> int:
    log_path = configure_logging()
    app = QApplication(sys.argv)
    app.setApplicationName("CPU Boost Switch")
    app.setOrganizationName("CPUBoostSwitch")
    app.setQuitOnLastWindowClosed(False)

    instance = SingleInstance()
    try:
        primary = instance.start()
    except RuntimeError as exc:
        QMessageBox.critical(None, "CPU Boost Switch", str(exc))
        logger.exception("Unable to start single-instance server")
        return 1
    if not primary:
        return 0

    def restart_elevated() -> None:
        instance.close()
        try:
            admin.relaunch_as_admin()
        except OSError:
            if not instance.start():
                raise OSError("Не удалось восстановить сервер приложения.")
            raise
        window.shutdown()
        tray.shutdown()
        app.quit()

    controller = PowerController()
    window = MainWindow(controller, restart_elevated)
    tray = TrayController(window)
    instance.showRequested.connect(window.show_window)
    app.aboutToQuit.connect(window.shutdown)
    app.aboutToQuit.connect(tray.shutdown)
    app.aboutToQuit.connect(instance.close)
    window.show()
    logger.info("CPU Boost Switch started; log file: %s", log_path)
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
