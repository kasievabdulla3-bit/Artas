from __future__ import annotations

from PySide6.QtCore import QSignalBlocker
from PySide6.QtWidgets import QVBoxLayout, QWidget

from .appearance import Page
from .controls import arrange, button, label
from .motion import capture
from .widgets import clear


def options(data):
    return {entry["value"]: entry.get("label") or entry["value"] for entry in data}


def check(w, value):
    with QSignalBlocker(w):
        w.setChecked(bool(value))


def combo(w, value):
    with QSignalBlocker(w):
        w.setCurrentIndex(w.findData(value))


class Sections(Page):
    def __init__(self, host, title, tabs=(), tools=()):
        super().__init__()
        self.host = host
        self.bridge = host.bridge
        self.prefs = host.prefs
        self.add(arrange(label(title, "heading"), None, *tools))
        self.tabs = []
        self.index = -1
        self.pages = []
        if tabs:
            for i, text in enumerate(tabs):
                b = button(text, lambda n=i: self.switch(n))
                b.setCheckable(True)
                self.tabs.append(b)
            self.add(arrange(*self.tabs, None))
        for _ in tabs or [None]:
            p = QWidget()
            p.setObjectName("blank")
            box = QVBoxLayout(p)
            box.setContentsMargins(0, 0, 0, 0)
            box.setSpacing(12)
            self.pages.append(box)
            self.add(p)
        self.switch(0)

    @property
    def state(self):
        return self.bridge.state

    def switch(self, n):
        if self.index == n:
            if self.tabs:
                self.tabs[n].setChecked(True)
            return
        self.stop_scroll()
        reveal = capture(self.viewport()) if self.index >= 0 else None
        self.index = n
        for i, b in enumerate(self.tabs):
            b.setChecked(i == n)
        for i, p in enumerate(self.pages):
            p.parentWidget().setVisible(i == n)
        self.verticalScrollBar().setValue(0)
        if self.isVisible():
            self.activate()
        if reveal:
            reveal()

    def replace(self, n, *widgets):
        clear(self.pages[n])
        for w in widgets:
            self.pages[n].addWidget(w)
            self.host.color_icons(w)

    def report(self, result):
        if result is False:
            self.host.notice("Изменение не применено.")
        elif isinstance(result, dict) and result.get("message"):
            self.host.notice(result["message"])

    def toggle(self, action):
        return lambda value: self.bridge.send(action, self.report, value=value)

    def activate(self):
        pass
