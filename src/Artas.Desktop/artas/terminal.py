"""Manual Windows ConPTY sessions, kept separate from assistant commands."""

from __future__ import annotations

import base64
from collections import deque
from functools import lru_cache

import pyte
from PySide6.QtCore import QEvent, Qt, QTimer
from PySide6.QtGui import QColor, QKeySequence, QPainter
from PySide6.QtWidgets import (
    QAbstractScrollArea,
    QApplication,
    QStackedWidget,
    QTabBar,
    QVBoxLayout,
    QWidget,
)

from .controls import arrange
from .picker import Choice
from .widgets import Clip, confirm, editor, field, flat

KEYS = {
    Qt.Key_Up: "\x1b[A",
    Qt.Key_Down: "\x1b[B",
    Qt.Key_Right: "\x1b[C",
    Qt.Key_Left: "\x1b[D",
    Qt.Key_Home: "\x1b[H",
    Qt.Key_End: "\x1b[F",
    Qt.Key_PageUp: "\x1b[5~",
    Qt.Key_PageDown: "\x1b[6~",
    Qt.Key_Insert: "\x1b[2~",
    Qt.Key_Delete: "\x1b[3~",
    Qt.Key_Escape: "\x1b",
    Qt.Key_Return: "\r",
    Qt.Key_Enter: "\r",
    Qt.Key_Backspace: "\x7f",
    Qt.Key_Tab: "\t",
    Qt.Key_Backtab: "\x1b[Z",
}
KEYS.update({Qt.Key_F1 + n: "\x1bO" + chr(80 + n) for n in range(4)})
KEYS.update({Qt.Key_F5 + n: f"\x1b[{code}~" for n, code in enumerate((15, 17, 18, 19, 20, 21, 23, 24))})
BG = "#0a0e16"
FG = "#cfd8eb"
ANSI = dict(
    zip(
        ["black", "red", "green", "brown", "blue", "magenta", "cyan", "white"],
        ["#172233", "#ff7778", "#72dda7", "#f9cb69", "#68a6ff", "#d698ff", "#68dbfb", "#e4e9f4"],
    )
)


@lru_cache(maxsize=320)
def color(value, default):
    if value == "default":
        return QColor(default)
    name = value.removeprefix("bright")
    result = QColor(ANSI.get(name, "#" + name))
    return result if result.isValid() else QColor(default)


class Session(QAbstractScrollArea):
    def __init__(self, parent, session, title, columns, rows):
        super().__init__()
        self.owner = parent
        self.bridge = parent.work.bridge
        self.ident = session["id"]
        self.title = title
        self.done = False
        self.after = 0
        self.queue = deque()
        self.selection = None
        self.setAccessibleName(title)
        self.setFocusPolicy(Qt.StrongFocus)
        self.viewport().setCursor(Qt.IBeamCursor)
        self.setStyleSheet('QAbstractScrollArea{background:#0a0e16;font:13px "Consolas";border:none;}')
        self.screen = pyte.HistoryScreen(columns, rows, history=4000)
        self.stream = pyte.ByteStream(self.screen)
        self.resize_timer = QTimer(self, singleShot=True, interval=68)
        self.resize_timer.timeout.connect(self.fit)
        self.verticalScrollBar().valueChanged.connect(self.viewport().update)
        self.read()

    def read(self):
        if not self.done:
            limits = self.owner.limits
            self.bridge.send(
                "terminal.read",
                self.receive,
                failed=self.failed,
                id=self.ident,
                after=self.after,
                waitMs=min(limits["maxReadWaitMs"], 1250),
                maxBytes=min(16384, limits["maxReadBytes"]),
            )

    def receive(self, chunk):
        if self.done:
            return
        snap = chunk["snapshot"]
        if chunk["firstOutputSequence"] > self.after and snap["droppedOutputBytes"]:
            self.feed(b"\r\n[...]\r\n")
        if chunk["outputBase64"]:
            self.feed(base64.b64decode(chunk["outputBase64"]))
        self.after = chunk["nextOutputSequence"]
        if snap["status"] != "running" and self.after >= snap["nextOutputSequence"]:
            self.feed(f"\r\n[Выход · {snap.get('exitCode')}]\r\n".encode())
            self.finish(False)
            self.owner.ended(self)
        else:
            QTimer.singleShot(0, self.read)

    def failed(self, msg):
        if not self.done:
            self.finish()
            self.owner.ended(self)
            self.owner.work.host.notice(msg)

    def finish(self, stop=True):
        if self.done:
            return
        self.done = True
        self.queue.clear()
        self.resize_timer.stop()

        def close(_=None):
            self.bridge.send("terminal.close", id=self.ident)

        if stop:
            self.bridge.send("terminal.stop", close, id=self.ident, failed=close)
        else:
            close()

    def write(self, text):
        if self.done or not text:
            return
        if len(text.encode()) > self.owner.limits["maxInputBytes"]:
            return self.owner.work.host.notice("Вставьте меньший фрагмент.")
        self.selection = None
        self.verticalScrollBar().setValue(self.verticalScrollBar().maximum())
        self.queue.append(text)
        if len(self.queue) == 1:
            self.flush()

    def flush(self):
        def sent(_):
            if not self.done:
                self.queue.popleft()
                if self.queue:
                    self.flush()

        self.bridge.send("terminal.write", sent, id=self.ident, value=self.queue[0], failed=self.failed)

    def feed(self, data):
        bar = self.verticalScrollBar()
        follow = bar.value() == bar.maximum()
        try:
            self.stream.feed(data)
        except (ValueError, TypeError, IndexError, KeyError, OverflowError):
            self.stream = pyte.ByteStream(self.screen)
        bar.setMaximum(len(self.screen.history.top))
        if follow:
            bar.setValue(bar.maximum())
        self.viewport().update()

    def clear(self):
        self.screen.history.top.clear()
        self.screen.erase_in_display(2)
        self.selection = None
        self.verticalScrollBar().setMaximum(0)
        self.viewport().update()

    def metrics(self):
        f = self.fontMetrics()
        return max(1, f.horizontalAdvance("M")), f.height() + 1

    def resizeEvent(self, e):
        super().resizeEvent(e)
        if not self.done:
            self.resize_timer.start()

    def fit(self):
        if self.done or not self.isVisible():
            return
        w, h = self.metrics()
        cols = max(20, min(500, (self.viewport().width() - 12) // w))
        rows = max(5, min(200, (self.viewport().height() - 6) // h))
        if (cols, rows) != (self.screen.columns, self.screen.lines):
            self.screen.resize(lines=rows, columns=cols)
            self.bridge.send("terminal.resize", id=self.ident, columns=cols, rows=rows)
            self.viewport().update()

    def line(self, i):
        history = self.screen.history.top
        if i < len(history):
            return history[i]
        return self.screen.buffer.get(i - len(history), {})

    def paintEvent(self, event):
        w, h = self.metrics()
        y0 = self.verticalScrollBar().value()
        start, end = sorted(self.selection) if self.selection else ((-1, 0), (-1, 0))
        with QPainter(self.viewport()) as p:
            p.fillRect(self.viewport().rect(), QColor(BG))
            p.setFont(self.font())
            baseline = self.fontMetrics().ascent()
            for y in range(self.screen.lines):
                i = y0 + y
                line = self.line(i)
                for x, ch in line.items():
                    if x >= self.screen.columns:
                        continue
                    fg, bg = color(ch.fg, FG), color(ch.bg, BG)
                    if ch.reverse:
                        fg, bg = bg, fg
                    selected = start <= (i, x) < end
                    if ch.bg != "default" or ch.reverse or selected:
                        p.fillRect(6 + x * w, 3 + y * h, w, h, QColor("#355886") if selected else bg)
                    if ch.data.strip():
                        p.setPen(fg)
                        p.drawText(6 + x * w, 3 + y * h + baseline, ch.data)
            cursor = self.screen.cursor
            if (
                not self.done
                and not cursor.hidden
                and self.hasFocus()
                and y0 == len(self.screen.history.top)
            ):
                p.fillRect(6 + cursor.x * w, 3 + cursor.y * h, 2, h, QColor(FG))

    def point(self, e):
        w, h = self.metrics()
        return (
            self.verticalScrollBar().value()
            + max(0, min(self.screen.lines - 1, int((e.position().y() - 3) // h))),
            max(0, min(self.screen.columns, round((e.position().x() - 6) / w))),
        )

    def mousePressEvent(self, e):
        if e.button() == Qt.RightButton:
            if self.selection and self.selection[0] != self.selection[1]:
                self.copy()
            else:
                self.paste()
        else:
            self.selection = (self.point(e), self.point(e))
            self.viewport().update()

    def mouseMoveEvent(self, e):
        if self.selection and e.buttons() & Qt.LeftButton:
            self.selection = (self.selection[0], self.point(e))
            self.viewport().update()

    def copy(self):
        (first, x), (last, z) = sorted(self.selection)
        out = []
        for i in range(first, last + 1):
            line = self.line(i)
            out.append(
                "".join(
                    line[k].data if k in line else " "
                    for k in range(x if i == first else 0, z if i == last else self.screen.columns)
                ).rstrip()
            )
        QApplication.clipboard().setText("\n".join(out))
        self.selection = None
        self.viewport().update()

    def paste(self):
        value = QApplication.clipboard().text()
        if any(c in value for c in "\r\n\x1b") and not confirm(
            self, "Вставить в терминал?", value, "Вставить"
        ):
            return
        self.write(value)

    def event(self, e):
        if e.type() == QEvent.ShortcutOverride and e.key() in (
            Qt.Key_C,
            Qt.Key_V,
            Qt.Key_Tab,
            Qt.Key_Escape,
        ):
            e.accept()
            return True
        if e.type() == QEvent.KeyPress and e.key() in (Qt.Key_Tab, Qt.Key_Backtab):
            self.keyPressEvent(e)
            return True
        return super().event(e)

    def keyPressEvent(self, e):
        ctrl = bool(e.modifiers() & Qt.ControlModifier)
        if ctrl and e.key() == Qt.Key_C and self.selection and self.selection[0] != self.selection[1]:
            return self.copy()
        if e.matches(QKeySequence.Paste) or (ctrl and e.key() == Qt.Key_V):
            return self.paste()
        if ctrl and Qt.Key_A <= e.key() <= Qt.Key_Z:
            return self.write(chr(e.key() - 64))
        self.write(KEYS.get(e.key(), e.text()))


class Terminal(QWidget):
    def __init__(self, work):
        super().__init__()
        self.work = work
        self.creating = False
        self.pending = False
        self.limits = {}
        self.number = 0
        self.mode = Choice()
        self.mode.setAccessibleName("Режим терминала")
        self.mode.addItem("Оператор", "op")
        self.mode.addItem("CMD · разово", "shell")
        self.mode.activated.connect(self.select)
        self.title = Clip()
        self.new = flat("", self.start, "plus", "Новый терминал")
        self.new.setEnabled(False)
        self.kill = flat("", self.remove, "bin", "Закрыть сессию")
        self.clear_btn = flat("", lambda: self.stack.currentWidget().clear(), "refresh", "Очистить вывод")
        self.stack = QStackedWidget()
        self.tabs = QTabBar()
        self.tabs.setExpanding(False)
        self.tabs.setElideMode(Qt.ElideRight)
        self.log = editor("Здесь появится результат команды", readonly=True, mono=True)
        self.log.setMaximumBlockCount(4000)
        self.stack.addWidget(self.log)
        self.tabs.addTab("Команды")
        self.tabs.currentChanged.connect(self.switch)
        self.tabs.hide()
        self.input = field("Команда Artas…")
        self.input.returnPressed.connect(self.execute)
        self.line = arrange((self.input, 1), flat("", self.execute, "up", "Выполнить"))
        head = arrange(
            self.mode,
            (self.title, 1),
            self.new,
            self.kill,
            self.clear_btn,
            flat("", lambda: work.toggle("term"), "close", "Скрыть терминал"),
            gap=2,
        )
        box = QVBoxLayout(self)
        box.setContentsMargins(5, 3, 5, 3)
        box.setSpacing(3)
        for widget in (head, self.tabs, self.stack, self.line):
            box.addWidget(widget, 1 if widget == self.stack else 0)
        self.setMinimumHeight(155)
        work.bridge.send("terminal.capability", self.capability)

    def capability(self, data):
        self.limits = data["limits"]
        for item in data["shells"]:
            if item["available"]:
                shell = item["shell"]
                self.mode.addItem("PowerShell" if shell == "powershell" else shell.upper(), shell)
        self.state_changed(self.work.bridge.state)

    def active(self):
        return (
            self.creating
            or self.pending
            or any(not self.stack.widget(i).done for i in range(1, self.stack.count()))
        )

    def reset(self):
        for i in reversed(range(1, self.stack.count())):
            self.remove(i)
        self.log.clear()
        self.input.clear()
        self.state_changed(self.work.bridge.state)

    def state_changed(self, s):
        limited = bool(s.get("isApiOnlyEnabled"))
        self.line.setEnabled(not limited and not self.pending and bool(self.work.root))
        hint = "Команда CMD…" if self.mode.currentData() == "shell" else "Команда Artas…"
        self.input.setPlaceholderText("Только API" if limited else hint)
        self.title.setText(self.work.root)
        self.kill.setVisible(self.stack.currentIndex() > 0)
        self.new.setEnabled(self.mode.count() > 2 and bool(self.work.root) and not self.creating)
        self.mode.setEnabled(not self.creating)

    def execute(self):
        value = self.input.text().strip()
        if not value or not self.line.isEnabled():
            return
        self.pending = True
        self.input.clear()
        self.log.appendPlainText("› " + value)
        self.state_changed(self.work.bridge.state)

        def done(reply):
            self.pending = False
            self.log.appendPlainText(str(reply or "Готово"))
            self.work.rescan = True
            self.work.state_changed(self.work.bridge.state)
            self.input.setFocus()

        self.work.bridge.send(
            "project.console",
            done,
            failed=done,
            root=self.work.root,
            value=value,
            mode=self.mode.currentData(),
        )

    def focus_input(self):
        (self.stack.currentWidget() if self.stack.currentIndex() else self.input).setFocus()

    def select(self, index):
        if index >= 2:
            self.start()
        else:
            self.tabs.setCurrentIndex(0)
            self.state_changed(self.work.bridge.state)
            self.focus_input()

    def start(self):
        if not self.new.isEnabled():
            return
        if (
            sum(not self.stack.widget(i).done for i in range(1, self.stack.count()))
            >= self.limits["maxActiveSessions"]
        ):
            return self.work.host.notice("Закройте одну из сессий.")
        self.mode.setCurrentIndex(max(2, self.mode.currentIndex()))
        shell = self.mode.currentData()
        self.creating = True
        self.state_changed(self.work.bridge.state)
        cols = max(20, min(500, self.stack.width() // 8))
        rows = max(5, min(200, self.stack.height() // 17))

        def opened(session):
            self.creating = False
            self.number += 1
            pane = Session(self, session, f"{self.mode.currentText()} {self.number}", cols, rows)
            pane.shell = shell
            self.stack.addWidget(pane)
            self.tabs.show()
            self.tabs.setCurrentIndex(self.tabs.addTab(pane.title))

        def failed(message):
            self.creating = False
            self.switch(self.tabs.currentIndex())
            self.work.host.notice(message)

        self.work.bridge.send(
            "terminal.start",
            opened,
            failed=failed,
            root=self.work.root,
            shell=shell,
            columns=cols,
            rows=rows,
        )

    def switch(self, index):
        if index < 0:
            return
        self.stack.setCurrentIndex(index)
        self.line.setVisible(index == 0)
        if index:
            session = self.stack.currentWidget()
            self.mode.setCurrentIndex(self.mode.findData(session.shell))
            session.resize_timer.start()
        elif self.mode.currentIndex() >= 2:
            self.mode.setCurrentIndex(0)
        self.state_changed(self.work.bridge.state)
        self.focus_input()

    def ended(self, session):
        self.tabs.setTabText(self.stack.indexOf(session), session.title + " · завершён")

    def remove(self, index=None):
        index = self.stack.currentIndex() if index is None else index
        if index <= 0:
            return
        pane = self.stack.widget(index)
        pane.finish()
        self.stack.removeWidget(pane)
        self.tabs.removeTab(index)
        pane.deleteLater()
        self.tabs.setVisible(self.tabs.count() > 1)
        self.switch(self.tabs.currentIndex())
