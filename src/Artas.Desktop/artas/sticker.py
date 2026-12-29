"""One decoded GIF timeline per desktop. Preview and dock use identical hit geometry."""

from __future__ import annotations

import base64
import binascii
from collections import OrderedDict

from PySide6.QtCore import (
    QBuffer,
    QIODevice,
    QObject,
    QPointF,
    QRectF,
    QSize,
    Qt,
    Signal,
)
from PySide6.QtGui import QColor, QCursor, QImage, QMovie, QPainter, QPen, QPixmap
from PySide6.QtWidgets import QWidget

from .companions import Pose, draw_actor
from .controls import icon
from .motion import motion
from .ornaments import inside, meter, trim
from .scene import ASSETS
from .studio import landscape

LIMIT = 600 * 1024


def dimensions(raw):
    if len(raw) < 14 or len(raw) > LIMIT or raw[:6] not in (b"GIF87a", b"GIF89a"):
        raise ValueError("Выберите GIF до 600 КБ")
    w = int.from_bytes(raw[6:8], "little")
    h = int.from_bytes(raw[8:10], "little")
    if not w or not h or w * h > 2048**2 or max(w, h) > 4096:
        raise ValueError("Слишком большое разрешение GIF")
    return QSize(w, h)


def cut_edges(pixmap):
    """Remove only flat background connected to an outer corner; keep internal details."""
    image = pixmap.toImage().convertToFormat(QImage.Format_RGBA8888)
    w, h = image.width(), image.height()
    if not w or not h:
        return pixmap
    data = image.bits()
    corners = [0, w - 1, w * (h - 1), w * h - 1]
    r, g, b = data[0], data[1], data[2]

    def distance(i):
        j = i * 4
        return abs(data[j] - r) + abs(data[j + 1] - g) + abs(data[j + 2] - b)

    if any(distance(i) > 90 for i in corners):
        return pixmap
    queue = corners.copy()
    visited = bytearray(w * h)
    while queue:
        i = queue.pop()
        if visited[i]:
            continue
        visited[i] = 1
        if distance(i) > 78:
            continue
        data[i * 4 + 3] = 0
        if i >= w:
            queue.append(i - w)
        if i + w < w * h:
            queue.append(i + w)
        if i % w:
            queue.append(i - 1)
        if (i + 1) % w:
            queue.append(i + 1)
    return QPixmap.fromImage(image)


class Sticker(QObject):
    changed = Signal()

    def __init__(self, prefs):
        super().__init__(prefs)
        self.prefs = prefs
        self.movie = None
        self.device = None
        self.frame = QPixmap()
        self.cache = OrderedDict()
        self.enabled = False
        self.prefs.changed.connect(self.refresh)
        self.refresh("gif")

    def refresh(self, key):
        if key == "cutout":
            self.cache.clear()
            if self.movie:
                self.decode(self.movie.currentFrameNumber())
        if key != "gif":
            return
        if self.movie:
            self.movie.stop()
            self.movie.deleteLater()
            self.device.deleteLater()
        self.movie = None
        self.frame = QPixmap()
        self.cache.clear()
        if self.prefs["gif"]:
            try:
                if self.prefs["gif"] == "artas":
                    raw = (ASSETS / "Artas_idle_transparent.gif").read_bytes()
                    size = dimensions(raw[:14])
                else:
                    raw = base64.b64decode(self.prefs["gif"], validate=True)
                    size = dimensions(raw)
            except (OSError, ValueError, binascii.Error):
                self.prefs.error.emit("Файл GIF повреждён")
                self.changed.emit()
                return
            self.device = QBuffer(self)
            self.device.setData(raw)
            self.device.open(QIODevice.ReadOnly)
            self.movie = QMovie(self.device, b"gif", self)
            self.movie.setScaledSize(size.scaled(112, 112, Qt.KeepAspectRatio))
            self.movie.frameChanged.connect(self.decode)
            self.movie.jumpToFrame(0)
            if self.enabled:
                self.movie.start()
        self.changed.emit()

    def animate(self, enabled):
        if self.enabled == enabled:
            return
        self.enabled = enabled
        if self.movie:
            if enabled:
                self.movie.start()
            else:
                self.movie.stop()
                self.movie.jumpToFrame(0)

    def decode(self, index):
        if not self.movie:
            return
        if index not in self.cache:
            frame = self.movie.currentPixmap()
            self.cache[index] = cut_edges(frame) if self.prefs["cutout"] else frame
            if len(self.cache) > 80:
                self.cache.popitem(last=False)
        self.frame = self.cache[index]
        self.changed.emit()

    @property
    def prefix(self):
        return "p" if self.prefs["kind"] == "companion" else "g"

    def rect(self, actor):
        key = self.prefix
        size = self.prefs[key + "s"]
        target = QRectF(0, 0, size, size)
        target.moveCenter(actor.center() + QPointF(self.prefs[key + "x"], self.prefs[key + "y"]))
        return target

    def draw(self, p, actor, face, pose, mood="rest"):
        def image():
            if self.frame.isNull():
                return
            rect = self.rect(actor)
            size = self.frame.size().scaled(rect.size().toSize(), Qt.KeepAspectRatio)
            p.save()
            p.setRenderHint(QPainter.SmoothPixmapTransform)
            actual = QRectF(0, 0, size.width(), size.height())
            actual.moveCenter(rect.center())
            p.drawPixmap(actual, self.frame, QRectF(self.frame.rect()))
            p.restore()

        behind = self.prefs["pbehind" if self.prefix == "p" else "behind"]
        if behind:
            image()
        draw_actor(p, actor, face, pose, mood)
        if not behind:
            image()


class StickerCanvas(QWidget):
    def __init__(self, sticker, island):
        super().__init__()
        self.sticker = sticker
        self.island = island
        self.prefs = sticker.prefs
        self.grab_mode = None
        self.setMinimumHeight(144)
        self.stage = motion().create(self, "IslandMotion")
        self.stage.phaseChanged.connect(self.progress)
        self.island.bridge.stateChanged.connect(self.motion_changed)
        self.last = 0.0
        self.demo = "rest"

        self.setFocusPolicy(Qt.StrongFocus)
        self.setMouseTracking(True)
        self.setAccessibleName("Положение GIF. Стрелки перемещают, плюс и минус меняют размер.")
        self.sticker.changed.connect(self.update)
        self.prefs.changed.connect(lambda _key: self.update())
        self.pose = Pose()

    def motion_changed(self, *args):
        active = (
            self.isVisible()
            and self.island.bridge.state.get("companionMotionEnabled", True)
            and self.prefs["intensity"] > 0
        )
        if self.stage.property("audition") != active:
            self.stage.setProperty("audition", active)
            if not active:
                self.pose = Pose()
                self.update()

    def showEvent(self, e):
        self.motion_changed()

    def hideEvent(self, e):
        self.stage.setProperty("audition", False)

    def simulate(self, mode):
        self.demo = mode
        self.stage.setProperty("playing", mode != "rest")
        self.update()

    def progress(self):
        stamp = self.stage.property("phase")
        dt = stamp - self.last
        self.last = stamp
        _, actor, _ = self.geometry_for()
        pos = self.mapFromGlobal(QCursor.pos()) - actor.center().toPoint()
        power = self.stage.property("demoPower") if self.demo != "rest" else 0
        if not self.prefs["gaze"]:
            pos *= 0
        self.pose.advance(dt, pos.x(), pos.y(), power, self.prefs["intensity"] / 100)
        self.update()

    def geometry_for(self):
        floating = self.sticker.prefix == "p"
        zoom = self.prefs["zoom"] / 100
        height = round((74 if floating else 44) * zoom)
        width = (
            height
            if floating
            else round(
                (315 if self.demo != "rest" else 288 if self.prefs["sensors"] else 177)
                * max(0.98 if self.prefs["sensors"] else 0.92, zoom)
            )
        ) + self.island.gif_space()
        rect = QRectF((self.width() - width) / 2, (self.height() - height) / 2, width, height)
        if self.prefs["dock"] == "left":
            rect.moveLeft(26)
        elif self.prefs["dock"] == "right":
            rect.moveRight(self.width() - 26)
        side = height - 2 if floating else min(42, height - 4)
        actor = QRectF(rect.left() + (1 if floating else 6), rect.center().y() - side / 2, side, side)
        return rect, actor, self.sticker.rect(actor)

    def paintEvent(self, event):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            r, a, gif = self.geometry_for()
            opts = self.prefs
            landscape(p, QRectF(self.rect()), opts["theme"], 16)
            p.save()
            p.setOpacity(opts["opacity"] / 100)
            p.setPen(Qt.NoPen)
            if self.sticker.prefix == "g":
                self.island.backdrop(p, r, min(r.height() / 2, 24), QColor(opts["background"]))
                inside(p, r, opts["weather"], self.stage, self.pose.phase, r.height() / 2)
                ink = opts["ink"]
                p.setPen(QColor(ink))
                font = self.font()
                font.setBold(True)
                font.setPixelSize(13)
                p.setFont(font)
                area = r.adjusted(a.width() + 15 + self.island.gif_space(), 0, -40, 0)
                title = {"rest": "12:45", "music": "Моя музыка", "voice": "Слушаю…"}[self.demo]
                p.drawText(area, Qt.AlignVCenter | Qt.AlignLeft, title)
                if self.demo != "rest":
                    meter(p, r.right() - 90, r.center().y(), self.stage, self.pose, opts["accent"])
                elif opts["sensors"] and area.width() > 165:
                    font.setPixelSize(11)
                    font.setBold(False)
                    p.setFont(font)
                    p.drawText(
                        area.adjusted(52, 0, 0, 0), Qt.AlignVCenter | Qt.AlignLeft, "CPU 12%    RAM 42%"
                    )
                icon("mic", ink).paint(p, round(r.right() - 30), round(r.center().y() - 9), 18, 18)
            trim(p, r, opts["trim"], self.pose, opts["accent"], r.height() / 2)
            self.sticker.draw(p, a, opts["face"], self.pose, self.demo)
            p.restore()
            if not self.sticker.frame.isNull():
                p.setBrush(Qt.NoBrush)
                p.setPen(QPen(QColor("#609cff"), 1.4, Qt.DashLine))
                p.drawRect(gif)
                p.fillRect(QRectF(gif.bottomRight() - QPointF(5, 5), QSize(10, 10)), QColor("#609cff"))

    def adjust(self, axis, value):
        lo, hi = {"x": (-16, 46), "y": (-20, 20), "s": (16, 64)}[axis]
        self.prefs.set(self.sticker.prefix + axis, round(max(lo, min(hi, value))))

    def mousePressEvent(self, e):
        if e.button() != Qt.LeftButton:
            return
        if self.sticker.frame.isNull():
            if self.geometry_for()[1].contains(e.position()):
                self.pose.reaction = 0.65
            return
        g = self.geometry_for()[2]
        self.start = e.position()
        self.start_rect = g
        if (self.start - g.bottomRight()).manhattanLength() < 14:
            self.grab_mode = "size"
        elif g.contains(self.start):
            self.grab_mode = "move"

    def mouseMoveEvent(self, e):
        if not self.grab_mode:
            g = self.geometry_for()[2]
            self.setCursor(
                Qt.SizeFDiagCursor
                if (e.position() - g.bottomRight()).manhattanLength() < 14
                else Qt.OpenHandCursor
                if g.contains(e.position())
                else Qt.ArrowCursor
            )
            return
        d = e.position() - self.start
        if self.grab_mode == "move":
            delta = self.start_rect.center() - self.geometry_for()[1].center() + d
            self.adjust("x", delta.x())
            self.adjust("y", delta.y())
        else:
            self.adjust("s", self.start_rect.width() + d.x() + d.y())

    def mouseReleaseEvent(self, e):
        self.grab_mode = None

    def keyPressEvent(self, e):
        mapping = {
            Qt.Key_Left: ("x", -1),
            Qt.Key_Right: ("x", 1),
            Qt.Key_Up: ("y", -1),
            Qt.Key_Down: ("y", 1),
            Qt.Key_Minus: ("s", -1),
            Qt.Key_Plus: ("s", 1),
            Qt.Key_Equal: ("s", 1),
        }
        if e.key() in mapping:
            key, direction = mapping[e.key()]
            self.adjust(
                key,
                self.prefs[self.sticker.prefix + key]
                + direction * (5 if e.modifiers() & Qt.ShiftModifier else 1),
            )
        else:
            super().keyPressEvent(e)

    def reset(self):
        for axis, value in zip("xys", [29, 0, 32]):
            self.adjust(axis, value)
