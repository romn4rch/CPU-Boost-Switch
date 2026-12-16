from __future__ import annotations

import getpass
import hashlib
import logging
import tempfile
from pathlib import Path

from PySide6.QtCore import QLockFile, QObject, Signal
from PySide6.QtNetwork import QLocalServer, QLocalSocket

from app.version import __version__

logger = logging.getLogger(__name__)

HELLO_PREFIX = b"hello "
YIELD_REPLY = b"yield"
SHOWN_PREFIX = b"shown "
REPLY_TIMEOUT_MS = 1500
TAKEOVER_TIMEOUT_MS = 10000


def parse_version(value: str) -> tuple[int, ...]:
    parts: list[int] = []
    for chunk in value.strip().lstrip("vV").split("."):
        digits = ""
        for char in chunk:
            if not char.isdigit():
                break
            digits += char
        parts.append(int(digits) if digits else 0)
    while parts and parts[-1] == 0:
        parts.pop()
    return tuple(parts)


def is_newer(candidate: str, current: str) -> bool:
    return parse_version(candidate) > parse_version(current)


class SingleInstance(QObject):
    """Single-instance guard with a version-aware hand-off.

    A second launch sends ``hello <version>`` to the running instance. When the
    newcomer is a newer release, the running instance replies ``yield`` and
    emits ``takeoverRequested`` so it can quit and let the newer build start;
    otherwise it shows its window. Instances older than 1.0.2 only understand
    ``show`` and never answer, which is reported through ``legacy_instance``.
    """

    showRequested = Signal()
    takeoverRequested = Signal(str)

    def __init__(self, app_id: str = "CPUBoostSwitch", version: str = __version__) -> None:
        super().__init__()
        username = getpass.getuser().casefold().encode("utf-8")
        suffix = hashlib.sha256(username).hexdigest()[:12]
        self.server_name = f"{app_id}-{suffix}"
        self.version = version
        lock_path = Path(tempfile.gettempdir()) / f"{self.server_name}.lock"
        self.lock_file = QLockFile(str(lock_path))
        self.server = QLocalServer(self)
        self.server.newConnection.connect(self._accept_connection)
        self._sockets: list[QLocalSocket] = []
        self._buffers: dict[QLocalSocket, bytearray] = {}
        self._owns_server = False
        self._owns_lock = False
        self.legacy_instance = False
        self.existing_version: str | None = None
        self.took_over_from: str | None = None

    def start(self) -> bool:
        self.legacy_instance = False
        self.existing_version = None
        if not self.lock_file.tryLock(0):
            reply = self._negotiate_with_existing()
            if reply == "yield":
                if not self.lock_file.tryLock(TAKEOVER_TIMEOUT_MS):
                    raise RuntimeError(
                        "An older CPU Boost Switch instance agreed to close, "
                        "but it did not exit in time. Please try again."
                    )
                self.took_over_from = self.existing_version
            elif reply in ("shown", "legacy"):
                return False
            else:
                raise RuntimeError(
                    "The app is already running, but its window could not be reached."
                )
        self._owns_lock = True

        if self.server.listen(self.server_name):
            self._owns_server = True
            return True

        QLocalServer.removeServer(self.server_name)
        if self.server.listen(self.server_name):
            self._owns_server = True
            return True
        self.lock_file.unlock()
        self._owns_lock = False
        raise RuntimeError(
            f"Could not create the single-instance server "
            f"'{self.server_name}': {self.server.errorString()}"
        )

    def close(self) -> None:
        if self._owns_server:
            for socket in self._sockets:
                try:
                    socket.disconnected.disconnect()
                except (RuntimeError, TypeError):
                    pass
            self._sockets.clear()
            self._buffers.clear()
            self.server.close()
            QLocalServer.removeServer(self.server_name)
            self._owns_server = False
        if self._owns_lock:
            self.lock_file.unlock()
            self._owns_lock = False

    def _accept_connection(self) -> None:
        while self.server.hasPendingConnections():
            socket = self.server.nextPendingConnection()
            if socket is None:
                continue
            self._sockets.append(socket)
            self._buffers[socket] = bytearray()
            socket.readyRead.connect(lambda current=socket: self._read_request(current))
            socket.disconnected.connect(
                lambda current=socket: self._discard_socket(current)
            )

    def _connect(self) -> QLocalSocket | None:
        client = QLocalSocket(self)
        client.connectToServer(self.server_name)
        if not client.waitForConnected(500):
            client.deleteLater()
            return None
        return client

    def _send(self, client: QLocalSocket, payload: bytes) -> None:
        if client.write(payload) != len(payload):
            error = client.errorString()
            client.disconnectFromServer()
            client.deleteLater()
            raise RuntimeError(f"Could not send the request to the running window: {error}")
        client.flush()

    def _negotiate_with_existing(self) -> str | None:
        """Return ``yield``, ``shown``, ``legacy`` or ``None`` if unreachable."""
        client = self._connect()
        if client is None:
            return None
        self._send(client, HELLO_PREFIX + self.version.encode("ascii", "ignore") + b"\n")
        reply = bytearray()
        while b"\n" not in reply and client.waitForReadyRead(REPLY_TIMEOUT_MS):
            reply.extend(bytes(client.readAll()))
        client.disconnectFromServer()
        client.deleteLater()

        line = bytes(reply).split(b"\n", 1)[0].strip()
        if line == YIELD_REPLY:
            logger.info("Running instance yielded to newer version %s", self.version)
            return "yield"
        if line.startswith(SHOWN_PREFIX):
            self.existing_version = line[len(SHOWN_PREFIX):].decode("ascii", "ignore")
            return "shown"

        # Pre-1.0.2 instances ignore the hello message; fall back to "show".
        self.legacy_instance = True
        legacy = self._connect()
        if legacy is None:
            return None
        self._send(legacy, b"show")
        legacy.disconnectFromServer()
        legacy.deleteLater()
        return "legacy"

    def _read_request(self, socket: QLocalSocket) -> None:
        buffer = self._buffers.get(socket)
        if buffer is None:
            return
        buffer.extend(bytes(socket.readAll()))
        if bytes(buffer).strip().lower() == b"show":
            self._buffers.pop(socket, None)
            self.showRequested.emit()
            return
        if b"\n" not in buffer:
            return
        line = bytes(buffer).split(b"\n", 1)[0].strip()
        self._buffers.pop(socket, None)
        if not line.startswith(HELLO_PREFIX):
            return
        requester = line[len(HELLO_PREFIX):].decode("ascii", "ignore")
        if is_newer(requester, self.version):
            socket.write(YIELD_REPLY + b"\n")
            socket.flush()
            logger.info(
                "Newer version %s started; yielding from %s", requester, self.version
            )
            self.takeoverRequested.emit(requester)
            return
        socket.write(SHOWN_PREFIX + self.version.encode("ascii", "ignore") + b"\n")
        socket.flush()
        self.showRequested.emit()

    def _discard_socket(self, socket: QLocalSocket) -> None:
        if socket in self._sockets:
            self._sockets.remove(socket)
        self._buffers.pop(socket, None)
        socket.deleteLater()
