"""Shared widgets, no browser or network-backed rich text."""

from __future__ import annotations

from functools import lru_cache
from pathlib import PureWindowsPath

from PySide6.QtCore import QSize, Qt
from PySide6.QtGui import QIcon, QPainter, QPixmap
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import (
    QComboBox,
    QHBoxLayout,
    QLabel,
    QVBoxLayout,
    QWidget,
)

from .motion import Button
from .picker import Choice

PATHS = {
    "flake": "M12 2v20M9 4l3 3 3-3M9 20l3-3 3 3M3.3 7l17.4 10M3.5 10.6l4.2-1.1L6.6 5.3M17.4 18.7l-1.1-4.2 4.2-1.1M3.3 17 20.7 7M3.5 13.4l4.2 1.1-1.1 4.2M17.4 5.3l-1.1 4.2 4.2 1.1",
    "back": "M19 12H5m7-7-7 7 7 7",
    "spark": "M10 3c0 6 3 9 9 9-6 0-9 3-9 9 0-6-3-9-9-9 6 0 9-3 9-9zm9 0v5m-2.5-2.5h5",
    "check": "M5 12l5 5L20 7",
    "view": "M3 5h18v13H3z M9 21h6m-3 0v-3",
    "paw": "M6 13q6-10 12 0c5 7-1 8-6 6-5 2-11 0-6-6zM5 7v1m5-5v2m5-2v2m5 2v1",
    "keyboard": "M2 5h20v14H2zM6 9h.1m3 0h.1m3 0h.1m3 0h.1m3 0h.1M6 12h.1m3 0h.1m3 0h.1m3 0h.1m3 0h.1M9 15h6",
    "file": "M5 3h9l5 5v13H5zM14 3v6h5",
    "save": "M4 3h13l4 4v14H3V3zM8 3v6h8V3M7 21v-8h10v8",
    "diff": "M6 4v14m0-7c9 0 11 0 11-6M4 20a2 2 0 114 0 2 2 0 01-4 0M15 4a2 2 0 114 0 2 2 0 01-4 0",
    "addFolder": "M3 19V5h7l3 3h8v11H3zM9 14h6m-3-3v6",
    "think": "M10 5a3 3 0 00-6 2 4 4 0 00-1 6 4 4 0 001 5 3 3 0 006 1V5Zm0 4H7m3 6H7m7-11v16m0-12h4l2-3m-6 7h7m-7 4h4l2 3",
    "slide": "M3 3h18v18H3zM3 9h18M10 9v12",
    "scan": "M3 8V3h5m8 0h5v5M3 16v5h5m8 0h5v-5M4 12h16",
    "fileSearch": "M5 3h9l5 5v8M5 3v18h9M14 3v6h5M15 14a3 3 0 11-6 0 3 3 0 116 0m-1 2 4 4",
    "launch": "M2 5h20v15H2zM2 10h20M6 7h.1m3 0h.1",
    "command": "M9 9V6a3 3 0 10-3 3h12a3 3 0 10-3-3v12a3 3 0 103-3H6a3 3 0 103 3z",
    "min": "M5 12h14",
    "max": "M5 5h14v14H5Z",
    "sidebar": "M3 4h18v16H3zM10 4v16",
    "cloud": "M6 18a4 4 0 010-8 6 6 0 0112 1 3.5 3.5 0 010 7z",
    "home": "M3 10l9-7 9 7v10H3zM9 20v-7h6v7",
    "folder": "M3 6V4h7l3 3h8v13H3zM3 10h18",
    "project": "M4 5h16v14H4zM8 9l3 3-3 3m5 0h3",
    "private": "M3 3l18 18M6 6l-4 6q6 8 14 6M9 5q7-2 13 7l-3 4M9 10a3 3 0 004 5",
    "search": "M17 10a7 7 0 11-14 0 7 7 0 0114 0m-2 5 6 6",
    "palette": "M12 3a9 9 0 000 18q3 0 2-3t3-3q4 0 4-4a9 9 0 00-9-8zM7 12v.6m3-5v.6m5 0v.6",
    "voice": "M3 10v4m4-8v12m5-15v18m5-14v10m4-7v4",
    "bin": "M3 6h18M9 6V3h6v3m-10 0 1 15h12l1-15m-9 4v7m4-7v7",
    "mic": "M9 5a3 3 0 016 0v7a3 3 0 01-6 0zM5 10v2a7 7 0 0014 0v-2M12 19v3",
    "up": "M12 20V4m-7 7 7-7 7 7",
    "close": "M6 6l12 12M6 18L18 6",
    "collapse": "M5 15l7-7 7 7",
    "expand": "M5 9l7 7 7-7",
    "main": "M14 4h6v6m0-6-10 10M10 5H5a1 1 0 00-1 1v13a1 1 0 001 1h13a1 1 0 001-1v-5",
    "play": "M7 4v16l13-8z",
    "pause": "M8 5v14M16 5v14",
    "stop": "M6 6h12v12H6z",
    "previous": "M5 5v14M19 5v14L8 12z",
    "next": "M19 5v14M5 5v14l11-7z",
    "music": "M9 17V6l11-3v12M9 17a3 3 0 11-6 0 3 3 0 116 0M20 15a3 3 0 11-6 0 3 3 0 116 0",
    "tasks": "M3 6l2 2 4-5M3 14l2 2 4-5m3-5h9m-9 8h9M4 21h17",
    "chat": "M3 4h18v13H9l-6 4zM7 9h10M7 13h6",
    "settings": "M3 7h3m4 0h11M3 17h11m4 0h3M10 7a2 2 0 11-4 0 2 2 0 114 0m8 10a2 2 0 11-4 0 2 2 0 114 0",
    "pin": "M8 3h8l-1 7 4 4H5l4-4zM12 14v7",
    "copy": "M8 8h12v13H8zM4 16V4h11",
    "plus": "M5 12h14M12 5v14",
    "refresh": "M19 5v6h-6M5 19v-6h6M5 8a8 8 0 0114 3M5 13a8 8 0 0014 3",
}


@lru_cache(maxsize=384)
def icon(kind, color="#f3f5ff"):
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">'
        f'<path fill="none" stroke="{color}" stroke-width="1.85" stroke-linecap="round" '
        f'stroke-linejoin="round" d="{PATHS[kind]}"/></svg>'
    )
    img = QPixmap(48, 48)
    img.fill(Qt.transparent)
    with QPainter(img) as painter:
        QSvgRenderer(svg.encode()).render(painter)
    return QIcon(img)


def button(text, callback, symbol=None, *, tooltip=None, color="#f3f5ff"):
    widget = Button(text)
    widget.setAutoDefault(False)
    widget.setCursor(Qt.PointingHandCursor)
    widget.setAccessibleName(tooltip or text)
    if tooltip:
        widget.setToolTip(tooltip)
    if symbol:
        widget.setProperty("symbol", symbol)
        widget.setIcon(icon(symbol, color))
        widget.setIconSize(QSize(17, 17))
    if callback:
        widget.clicked.connect(lambda: callback())
    return widget


def label(text="", name=""):
    w = QLabel(text)
    w.setTextFormat(Qt.PlainText)
    if name:
        w.setObjectName(name)
    return w


def arrange(*items, vertical=False, gap=6, margin=0):
    w = QWidget()
    layout = (QVBoxLayout if vertical else QHBoxLayout)(w)
    layout.setContentsMargins(margin, margin, margin, margin)
    layout.setSpacing(gap)
    for item in items:
        if item is None:
            layout.addStretch()
        elif isinstance(item, tuple):
            layout.addWidget(*item)
        else:
            layout.addWidget(item)
    return w


class ModelPicker(Choice):
    def __init__(self, bridge, prefs):
        super().__init__()
        self.bridge, self.prefs = bridge, prefs
        prefs.changed.connect(self.preference)
        self.setAccessibleName("Модель")
        self.setToolTip("Выбор модели · переключайте колёсиком")
        self.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
        self.setMinimumContentsLength(6)
        self.activated.connect(lambda _: self.choose())

    def preference(self, key):
        if key == "excluded":
            self.refresh()

    def refresh(self):
        self.bridge.send("choices", self.populate)

    def populate(self, data):
        data = data or {}
        self.clear()
        if not data.get("apiOnly"):
            self.addItem("Авто", ("", ""))
            models = (data.get("models") or {}).get("installed", [])
            for item in models:
                if item["path"] not in self.prefs["excluded"]:
                    self.addItem(item["name"], ("", item["path"]))
            for item in data.get("providers", []):
                self.addItem(item["name"], (item["id"], ""))
        if data.get("deep") or data.get("apiOnly"):
            self.addItem("DeepSeek · " + (data.get("deep") or "Настройте API"), ("deepseek", ""))
        self.select_state(data.get("endpoint"), data.get("local"))

    def select_state(self, endpoint, path):
        pair = (endpoint or "", "" if endpoint else (path or ""))
        for i in range(self.count()):
            if self.itemData(i) == pair:
                self.setCurrentIndex(i)
                break
        else:
            if any(pair):
                self.addItem(endpoint or PureWindowsPath(path).name, pair)
                self.setCurrentIndex(self.count() - 1)

    def choose(self):
        if self.currentData():
            provider, path = self.currentData()
            self.bridge.send(
                "choice",
                provider=provider,
                path=path,
                effort=self.bridge.state.get("effort") or 0,
                failed=lambda _: self.refresh(),
            )


def effort_picker(bridge):
    box = Choice()
    box.setAccessibleName("Усилие обдумывания")
    box.addItems(["Без раздумий", "Низкое", "Среднее", "Высокое"])
    box.activated.connect(lambda n: bridge.send("choice", effort=n))
    return box
