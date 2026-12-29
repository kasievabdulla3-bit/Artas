"""Visual selectors use the same palette, scene and characters as the desktop."""

from functools import lru_cache

from PySide6.QtCore import QRectF, Qt
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen, QPixmap
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import QGridLayout, QSizePolicy, QWidget

from .companions import Pose, draw_actor
from .motion import Button, colors
from .scene import ASSETS
from .scene import COLORS as SCENES
from .theme import THEMES, mix


@lru_cache(maxsize=12)
def valley(theme, width, height, ratio):
    image = QPixmap(round(width * ratio), round(height * ratio))
    image.setDevicePixelRatio(ratio)
    colors = SCENES.get(theme, SCENES["night"])
    data = (ASSETS / "valley.svg").read_text(encoding="utf-8")
    for a, b in zip(SCENES["frost"].split(), colors.split()):
        data = data.replace("#" + a, "#" + b)
    svg = QSvgRenderer(data.replace("#f4f8fc", THEMES[theme][1]).encode())
    image.fill(QColor("#" + colors.split()[0]))
    with QPainter(image) as p:
        w = max(width, height * 1120 / 316)
        h = w * 316 / 1120
        svg.render(p, QRectF((width - w) / 2, (height - h) * 0.63, w, h))
    return image


def landscape(p, rect, theme, radius):
    p.save()
    path = QPainterPath()
    path.addRoundedRect(rect, radius, radius)
    p.setClipPath(path, Qt.IntersectClip)
    pix = valley(theme, round(rect.width()), round(rect.height()), p.device().devicePixelRatioF())
    p.drawPixmap(rect.topLeft(), pix)
    p.restore()


class Tile(Button):
    def __init__(self, key, value, title, pick):
        super().__init__()
        self.key = key
        self.value = value
        self.caption = title
        self.setAccessibleName(title)
        self.setCheckable(True)
        self.setToolTip(title)
        self.setCursor(Qt.PointingHandCursor)
        self.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Fixed)
        h = 118 if key == "theme" else 85
        self.setStyleSheet(
            f"QPushButton {{min-height:{h}px;max-height:{h}px;padding:0;border:none;background:transparent;}}"
        )
        self.setFixedHeight(h)
        self.clicked.connect(lambda: pick(value))

    def paintEvent(self, e):
        c = colors(self)
        checked = self.isChecked()
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            self.begin_paint(p)
            r = QRectF(self.rect()).adjusted(1.5, 1.5, -1.5, -1.5)
            p.setPen(
                QPen(QColor(c["accent"]), 1.8) if checked else QPen(QColor(mix(c["card"], c["ink"], 0.09)))
            )
            p.setBrush(QColor(mix(c["card"], c["accent"], 0.1) if checked else c["card"]))
            p.drawRoundedRect(r, 14, 14)
            if self.key == "theme":
                self.miniature(p, r)
            else:
                draw_actor(p, QRectF(self.width() / 2 - 24, 6, 48, 48), self.value, Pose(phase=0.3))
            font = self.font()
            font.setPixelSize(13)
            font.setBold(checked)
            p.setFont(font)
            p.setPen(QColor(c["accent"] if checked else c["ink"]))
            p.drawText(
                r.adjusted(4, r.height() - 30, -4, -4),
                Qt.AlignCenter,
                p.fontMetrics().elidedText(self.caption, Qt.ElideRight, round(r.width() - 8)),
            )
            if checked:
                p.setPen(Qt.NoPen)
                p.setBrush(QColor(c["primary"]))
                p.drawEllipse(QRectF(r.right() - 22, 6, 17, 17))
                p.setPen(QPen(QColor(c["onPrimary"]), 1.8, Qt.SolidLine, Qt.RoundCap))
                x = round(r.right() - 14)
                p.drawLine(x - 3, 14, x - 1, 16)
                p.drawLine(x - 1, 16, x + 4, 11)
            self.finish_paint(p)

    def miniature(self, p, r):
        frame = r.adjusted(7, 7, -7, -32)
        spec = THEMES[self.value]
        p.setPen(Qt.NoPen)
        p.setBrush(QColor(spec[1]))
        p.drawRoundedRect(frame, 9, 9)
        landscape(p, QRectF(frame.x(), frame.y(), frame.width(), 45), self.value, 8)
        x = frame.x() + 9
        y = frame.y() + 40
        p.setBrush(QColor(spec[2]))
        p.drawRoundedRect(QRectF(x, y, frame.width() - 18, 25), 7, 7)
        p.setBrush(QColor(spec[7]))
        p.drawEllipse(QRectF(frame.right() - 27, y + 5, 15, 15))
        p.setBrush(QColor(spec[5]))
        p.drawRoundedRect(QRectF(x + 7, y + 8, (frame.width() - 40) * 0.68, 3), 1.5, 1.5)
        p.drawRoundedRect(QRectF(x + 7, y + 14, (frame.width() - 40) * 0.41, 3), 1.5, 1.5)


class Gallery(QWidget):
    def __init__(self, choices, columns, minimum):
        super().__init__()
        self.buttons = list(choices.values())
        self.columns = columns
        self.minimum = minimum
        self.count = 0
        self.grid = QGridLayout(self)
        self.grid.setContentsMargins(0, 0, 0, 0)
        self.grid.setSpacing(8)
        self.fit()

    def resizeEvent(self, e):
        self.fit()

    def fit(self):
        n = min(self.columns, max(2, (self.width() + 8) // (self.minimum + 8)))
        if n == self.count:
            return
        for i in range(max(n, self.count)):
            self.grid.setColumnStretch(i, int(i < n))
        self.count = n
        for i, b in enumerate(self.buttons):
            self.grid.removeWidget(b)
            self.grid.addWidget(b, i // n, i % n)
