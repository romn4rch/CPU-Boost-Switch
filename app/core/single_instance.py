from __future__ import annotations

import hashlib
import getpass

from PySide6.QtCore import QObject, Signal
from PySide6.QtNetwork import QLocalServer, QLocalSocket


class SingleInstance(QObject):
    showRequested = Signal()

    def __init__(self, app_id: str = "CPUBoostSwitch") -> None:
        super().__init__()
        username = getpass.getuser().casefold().encode("utf-8")
        suffix = hashlib.sha256(username).hexdigest()[:12]
        self.server_name = f"{app_id}-{suffix}"
        self.server = QLocalServer(self)
        self.server.newConnection.connect(self._accept_connection)
        self._sockets: list[QLocalSocket] = []
        self._buffers: dict[QLocalSocket, bytearray] = {}
        self._owns_server = False

    def start(self) -> bool:
        if self.server.listen(self.server_name):
            self._owns_server = True
            return True

        if self._notify_existing():
            return False

        QLocalServer.removeServer(self.server_name)
        if self.server.listen(self.server_name):
            self._owns_server = True
            return True
        if self._notify_existing():
            return False
        raise RuntimeError(
            f"Не удалось создать сервер единственного экземпляра "
            f"'{self.server_name}': {self.server.errorString()}"
        )

    def close(self) -> None:
        if self._owns_server:
            self.server.close()
            QLocalServer.removeServer(self.server_name)
            self._owns_server = False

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

    def _notify_existing(self) -> bool:
        client = QLocalSocket(self)
        client.connectToServer(self.server_name)
        if not client.waitForConnected(500):
            client.deleteLater()
            return False
        client.write(b"show")
        if not client.waitForBytesWritten(500):
            error = client.errorString()
            client.disconnectFromServer()
            client.deleteLater()
            raise RuntimeError(f"Не удалось отправить запрос уже запущенному окну: {error}")
        client.disconnectFromServer()
        client.deleteLater()
        return True

    def _read_request(self, socket: QLocalSocket) -> None:
        buffer = self._buffers.get(socket)
        if buffer is None:
            return
        buffer.extend(bytes(socket.readAll()))
        if buffer.strip().lower() == b"show":
            self._buffers.pop(socket, None)
            self.showRequested.emit()

    def _discard_socket(self, socket: QLocalSocket) -> None:
        if socket in self._sockets:
            self._sockets.remove(socket)
        self._buffers.pop(socket, None)
        socket.deleteLater()
