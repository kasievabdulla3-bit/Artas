"""Supervised local .NET engine. Requests and UI updates run on the Qt event loop."""

from __future__ import annotations

import itertools
import json
import os
import sys
from pathlib import Path

from PySide6.QtCore import QObject, QProcess, Qt, Signal
from PySide6.QtWidgets import QApplication, QFileDialog


def engine_path():
    root = (
        Path(sys.executable).parent
        if getattr(sys, "frozen", False)
        else Path(__file__).resolve().parents[2]
    )
    if getattr(sys, "frozen", False):
        return root / "engine" / "Artas.Engine.exe"
    return root / "Artas.Engine" / "bin" / "Debug" / "net10.0" / "Artas.Engine.exe"


class Engine(QObject):
    delivery = Signal(object)
    ready = Signal(object)
    stateChanged = Signal(dict)
    appearance = Signal(dict)
    window = Signal(str)
    error = Signal(str)
    fatal = Signal(str)
    meter = Signal(int, int, int, bool)
    activated = Signal()

    def __init__(self, parent=None):
        super().__init__(parent)
        self.delivery.connect(self.receive, Qt.QueuedConnection)
        self.state = {}
        self.callbacks = {}
        self._counter = itertools.count(1)
        self._stopping = False
        self._buffer = bytearray()
        self._monitor = None
        self._visibility = None
        self.process = QProcess(self)
        self.process.readyReadStandardOutput.connect(self.read)
        self.process.readyReadStandardError.connect(self.process.readAllStandardError)
        self.process.finished.connect(self.finished)
        self.process.errorOccurred.connect(self.process_error)

    def start(self):
        path = engine_path()
        self.process.setWorkingDirectory(str(path.parent))
        self.process.start(str(path), ["--desktop", str(os.getpid())])

    def process_error(self, error):
        if error == QProcess.FailedToStart:
            self.fatal.emit("Не удалось запустить Artas.Engine.exe. Проверьте комплектность сборки.")

    def finished(self, code, reason):
        if self._stopping:
            return
        self._stopping = True
        for _, fail in list(self.callbacks.values()):
            if fail:
                fail("Ядро остановлено.")
        self.callbacks.clear()
        if code == 0 and not self.state:
            self.activated.emit()
            return
        self.fatal.emit(
            "Не удалось активировать уже открытое окно."
            if code == 2
            else f"Ядро Artas остановлено (код {code})."
        )

    def close(self):
        self._stopping = True
        if self.process.state() == QProcess.NotRunning:
            return
        self.write({"action": "exit"})
        self.process.closeWriteChannel()
        if not self.process.waitForFinished(4500):
            self.process.kill()
            self.process.waitForFinished(1000)

    def write(self, payload):
        raw = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        if len(raw) > 2_500_000 or self.process.state() == QProcess.NotRunning:
            return False
        return self.process.write(raw + b"\n") >= 0

    def send(self, action, callback=None, *, failed=None, **data):
        number = next(self._counter)
        self.callbacks[number] = (callback, failed)
        if not self.write(dict(data, requestId=number, action=action)):
            self.callbacks.pop(number, None)
            (failed or self.error.emit)("Запрос слишком велик или ядро недоступно.")

    def visibility(self, main, island):
        value = (main, island)
        if value != self._visibility:
            self._visibility = value
            self.write({"action": "visibility", "visible": main, "island": island})

    def monitor(self, music):
        screen = QApplication.primaryScreen()
        rect = screen.geometry()
        scale = screen.devicePixelRatio()
        value = (music, rect.x(), rect.y(), round(rect.width() * scale), round(rect.height() * scale))
        if value != self._monitor:
            self._monitor = value
            self.write(
                {
                    "action": "monitor",
                    "music": music,
                    "x": value[1],
                    "y": value[2],
                    "width": value[3],
                    "height": value[4],
                }
            )

    def read(self):
        self._buffer.extend(bytes(self.process.readAllStandardOutput()))
        while True:
            end = self._buffer.find(b"\n")
            if end < 0:
                return
            raw = self._buffer[:end]
            del self._buffer[: end + 1]
            if not raw.strip():
                continue
            try:
                payload = json.loads(raw)
            except ValueError:
                self.error.emit("Неверный формат сообщения от ядра.")
                continue
            # Modal Qt dialogs can run a nested event loop. Drain stdout before dispatch.
            self.delivery.emit(payload)

    def receive(self, msg):
        kind = msg.get("type")
        if kind == "state":
            self.state = msg["state"]
            self.stateChanged.emit(self.state)
        elif kind == "reply":
            cb, fail = self.callbacks.pop(msg["id"], (None, None))
            if msg.get("error"):
                (fail or self.error.emit)(msg["error"])
            elif cb:
                cb(msg.get("value"))
        elif kind == "hello":
            self.ready.emit(Path(msg["dataDirectory"]))
        elif kind == "meter":
            self.meter.emit(msg["level"], msg.get("cpu") or 0, msg.get("ram") or 0, msg["full"])
        elif kind == "window":
            self.window.emit(msg["name"])
        elif kind == "appearance":
            self.appearance.emit(msg)
        elif kind == "request":
            result = self.request(msg["name"], msg["options"])
            if not self.write({"response": msg["id"], "value": result}):
                self.write({"response": msg["id"], "value": None})

    @staticmethod
    def request(name, opts):
        if name == "clipboard.read":
            return QApplication.clipboard().text()
        if name == "clipboard.write":
            QApplication.clipboard().setText(opts["text"])
            return True
        if name != "pick":
            return None
        parent = QApplication.activeWindow()
        title = opts["title"]
        if opts["folder"]:
            paths = []
            while True:
                folder = QFileDialog.getExistingDirectory(
                    parent, title if not paths else "Ещё одна папка · Отмена завершает выбор"
                )
                if not folder:
                    break
                paths.append(folder)
                if not opts["multiple"]:
                    break
            return paths
        if opts["multiple"]:
            return QFileDialog.getOpenFileNames(parent, title, "", opts["filter"])[0]
        path = QFileDialog.getOpenFileName(parent, title, "", opts["filter"])[0]
        return [path] if path else []
