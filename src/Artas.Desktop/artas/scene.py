from __future__ import annotations

import math
import time
from pathlib import Path

from PySide6.QtCore import QPointF, QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPen, QPixmap, QRadialGradient
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import QWidget

from .theme import dark, palette

ASSETS = Path(__file__).parent / "assets"
COLORS = {
    "frost": "c7e4f7 e8f4fd ffbf84 edf7ff b7d4ee cfe4f8 99bfdc 5987aa 32567c",
    "mint": "c2e6df dcf4eb ffbf84 e7f6f3 a2d0cb bededb 82b5b2 478887 2b5b5e",
    "rose": "f7d8d0 ffece6 fff1cd fff1f5 e0c3ce edd6e3 c49db3 936680 6c4a60",
    "night": "243852 314762 f6e1bf 687ea0 3a5278 465879 324465 1c304c 152439",
}


class Scene(QWidget):
    def __init__(self, prefs):
        super().__init__()
        self.prefs = prefs
        self.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.timer = QTimer(self, interval=32)
        self.timer.timeout.connect(self.update)
        self.lift = 0
        self.cached = None
        self.art = QSvgRenderer()
        self.timer.setTimerType(Qt.PreciseTimer)
        prefs.changed.connect(self.theme)
        self.theme("scene")

    def theme(self, key):
        if key not in ("theme", "scene", "custom", "fluid"):
            return
        self.cached = None
        self.color = QColor(palette(self.prefs)["accent"])
        if self.prefs["scene"]:
            data = (ASSETS / "valley.svg").read_text(encoding="utf-8")
            colors = COLORS.get("night" if dark(self.prefs) else self.prefs["theme"], COLORS["frost"])
            for a, b in zip(COLORS["frost"].split(), colors.split()):
                data = data.replace("#" + a, "#" + b)
            self.sky = QColor("#" + colors.split()[0])
            self.art.load(data.replace("#f4f8fc", palette(self.prefs)["base"]).encode())
        self.animate()
        self.update()

    def animate(self):
        if self.isVisible() and not self.prefs["scene"] and self.prefs["fluid"]:
            self.timer.start()
        else:
            self.timer.stop()

    def showEvent(self, e):
        self.animate()

    def hideEvent(self, e):
        self.timer.stop()

    def paintEvent(self, e):
        with QPainter(self) as p:
            if self.prefs["scene"]:
                key = (self.size(), self.devicePixelRatioF(), self.lift)
                if self.cached != key:
                    self.picture = QPixmap(self.size() * key[1])
                    self.picture.setDevicePixelRatio(key[1])
                    self.picture.fill(Qt.transparent)
                    with QPainter(self.picture) as image:
                        width = max(self.width(), (self.height() + self.lift) * 1120 / 316)
                        height = width * 316 / 1120
                        y = self.height() - height + self.lift * 0.45
                        if y > 0:
                            image.fillRect(0, 0, width, round(y) + 1, self.sky)
                        self.art.render(image, QRectF((self.width() - width) / 2, y, width, height))
                        if self.lift:
                            from PySide6.QtGui import QLinearGradient

                            mask = QLinearGradient(0, self.height() * 0.80, 0, self.height())
                            mask.setColorAt(0, Qt.white)
                            mask.setColorAt(1, Qt.transparent)
                            image.setCompositionMode(QPainter.CompositionMode_DestinationIn)
                            image.fillRect(self.rect(), mask)
                    self.cached = key
                p.drawPixmap(0, 0, self.picture)
                return
            p.setRenderHint(QPainter.Antialiasing)
            p.translate(self.width() / 2, self.height() * 0.54)
            radius = min(70, self.height() * 0.28)
            t = time.monotonic() if self.prefs["fluid"] else 0
            c = QColor(self.color)
            glow = QRadialGradient(QPointF(), radius * 1.6)
            c.setAlpha(70)
            glow.setColorAt(0.28, c)
            c.setAlpha(0)
            glow.setColorAt(1, c)
            p.setBrush(glow)
            p.setPen(Qt.NoPen)
            p.drawEllipse(QPointF(), radius * 1.6, radius * 1.6)
            p.setBrush(Qt.NoBrush)
            for i in range(24):
                c.setAlpha(65 + i * 4)
                p.setPen(QPen(c, 1.15))
                p.save()
                p.rotate(7.5 * i + 13 * t)
                p.drawEllipse(QPointF(), radius * (0.54 + 0.28 * math.sin(i * 0.22 + t)), radius)
                p.restore()
