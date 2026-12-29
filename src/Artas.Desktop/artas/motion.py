"""One QML engine for native widget feedback and transitions."""

import os
from pathlib import Path

from PySide6.QtCore import QEvent, QObject, QPoint, QRect, QRectF, Qt, QUrl
from PySide6.QtGui import QColor, QPainter, QShortcutEvent
from PySide6.QtQml import QQmlComponent, QQmlEngine
from PySide6.QtQuick import QQuickWindow
from PySide6.QtWidgets import (
    QApplication,
    QPushButton,
    QStyle,
    QStyleOptionButton,
    QWidget,
)

from .theme import palette


class Motion(QObject):
    def __init__(self, app):
        super().__init__(app)
        # Only the small selector uses a scene graph. Avoid creating a new
        # graphics device for every popup, particularly over Remote Desktop.
        if not os.getenv("QT_QUICK_BACKEND") and not os.getenv("QSG_RHI_BACKEND"):
            QQuickWindow.setSceneGraphBackend("software")
        self.engine = QQmlEngine(self)
        self.components = {}
        self.keyboard = False
        self.touch = False
        self.enabled = True
        app.installEventFilter(self)

    def eventFilter(self, obj, e):
        # Widget construction and layout emit thousands of non-input events.
        # Route input once and keep window-specific filters on those windows.
        if not e.isInputEvent():
            if isinstance(e, QShortcutEvent):
                self.keyboard = True
            return False
        kind = e.type()
        if kind == QEvent.KeyPress:
            self.keyboard = True
        elif kind in (QEvent.MouseButtonPress, QEvent.MouseMove, QEvent.Wheel):
            self.keyboard = False
            self.touch = kind != QEvent.Wheel and e.source() != Qt.MouseEventNotSynthesized
        elif kind == QEvent.TouchBegin:
            self.touch = True
        if kind in (QEvent.MouseMove, QEvent.MouseButtonPress, QEvent.MouseButtonRelease) and isinstance(
            obj, QWidget
        ):
            route = getattr(obj.window(), "route_pointer", None)
            if route:
                return route(obj, e)
        return False

    def create(self, owner, name):
        if name not in self.components:
            path = Path(__file__).with_name("qml") / (name + ".qml")
            c = QQmlComponent(self.engine, QUrl.fromLocalFile(str(path.resolve())))
            if not c.isReady():
                raise RuntimeError(c.errorString())
            self.components[name] = c
        c = self.components[name]
        obj = c.create()
        if obj is None:
            raise RuntimeError(c.errorString())
        obj.setParent(owner)
        return obj


def motion():
    app = QApplication.instance()
    if not hasattr(app, "artasMotion"):
        app.artasMotion = Motion(app)
    return app.artasMotion


def animated():
    m = motion()
    return m.enabled and not m.keyboard


def channel(owner, change):
    obj = motion().create(owner, "TransitionValue")
    obj.valueChanged.connect(change)
    return obj


def colors(widget):
    window = widget.window()
    prefs = getattr(window, "prefs", None)
    if prefs is not None and not getattr(window, "is_island", False):
        return palette(prefs)
    return {
        "base": "#11131b",
        "card": "#20232f",
        "fill": "#2a2e3b",
        "dim": "#b4bfd6",
        "ink": "#f5f7ff",
        "accent": "#91c5ff",
        "primary": "#4163c9",
        "onPrimary": "#ffffff",
        "danger": "#ff98ad",
        "positive": "#74d6ac",
    }


class Button(QPushButton):
    """Keep the native focus, accessible name, click cancellation and key handling."""

    feedback = None

    def interact(self, key, value):
        if not self.isVisible() or not self.isEnabled():
            return
        engine = motion()
        if key == "inside" and value and (engine.touch or engine.keyboard):
            return
        if self.feedback is None:
            if not value:
                return
            self.feedback = engine.create(self, "ControlFeedback")
            self.feedback.tintChanged.connect(self.update)
        self.feedback.setProperty("motion", animated())
        self.feedback.setProperty(key, value)

    def enterEvent(self, e):
        super().enterEvent(e)
        self.interact("inside", True)

    def leaveEvent(self, e):
        super().leaveEvent(e)
        self.interact("inside", False)

    def mousePressEvent(self, e):
        if e.button() == Qt.LeftButton:
            self.interact("held", True)
        super().mousePressEvent(e)

    def mouseReleaseEvent(self, e):
        self.interact("held", False)
        super().mouseReleaseEvent(e)

    def hideEvent(self, e):
        if self.feedback:
            self.feedback.setProperty("motion", False)
            self.feedback.setProperty("inside", False)
            self.feedback.setProperty("held", False)
        super().hideEvent(e)

    def begin_paint(self, painter):
        obj = self.feedback
        if obj is not None and motion().enabled:
            scale = obj.property("factor")
            mid = self.rect().center()
            painter.translate(mid)
            painter.scale(scale, scale)
            painter.translate(-mid)

    def finish_paint(self, p):
        p.setRenderHint(QPainter.Antialiasing)
        hover = self.feedback.property("tint") if self.feedback else 0
        if self.isEnabled() and (hover or self.isDown()):
            c = colors(self)
            tint = QColor(
                c["onPrimary"]
                if self.objectName() == "primary"
                else c["danger"]
                if self.objectName() == "hide"
                else c["accent"]
            )
            tint.setAlphaF(min(0.28, 0.19 * hover + (0.08 if self.isDown() else 0)))
            p.setBrush(tint)
            p.setPen(Qt.NoPen)
            p.drawRoundedRect(QRectF(self.rect()), 11, 11)
        if self.hasFocus() and motion().keyboard:
            p.setPen(QColor(colors(self)["accent"]))
            p.setBrush(Qt.NoBrush)
            p.drawRoundedRect(QRectF(self.rect()).adjusted(1, 1, -1, -1), 10, 10)

    def paintEvent(self, e):
        option = QStyleOptionButton()
        self.initStyleOption(option)
        if option.text and not option.icon.isNull():
            option.text = " " + option.text
        flags = QStyle.StateFlag
        option.state &= ~(flags.State_MouseOver | flags.State_Sunken)
        if not motion().keyboard:
            option.state &= ~flags.State_HasFocus
        with QPainter(self) as p:
            self.begin_paint(p)
            self.style().drawControl(QStyle.CE_PushButton, option, p, self)
            self.finish_paint(p)


class Cover(QWidget):
    """The outgoing page is painted once. The live page accepts input immediately."""

    def __init__(self, parent):
        super().__init__(parent)
        self.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.setAttribute(Qt.WA_NoSystemBackground)
        self.fade = channel(self, self.update)
        self.fade.settled.connect(self.clear)
        self.hide()

    def clear(self):
        self.hide()
        self.image = None

    def paintEvent(self, e):
        if self.image is None:
            return
        with QPainter(self) as p:
            p.setOpacity(self.fade.property("value"))
            p.drawPixmap(0, 0, self.image)

    def hideEvent(self, e):
        self.fade.seek(0.0)
        self.image = None
        super().hideEvent(e)


def capture(widget):
    if not widget.isVisible() or not animated():
        return None
    cover = getattr(widget, "_transition", None)
    if cover is None:
        cover = widget._transition = Cover(widget)
    # Grabbing a transparent stack alone substitutes the system window color.
    # Include the parent artwork so a dark page cannot flash light gray.
    window = widget.window()
    frame = window.grab(QRect(widget.mapTo(window, QPoint()), widget.size()))

    def reveal():
        if widget.isVisible() and animated():
            cover.setGeometry(widget.rect())
            cover.image = frame
            cover.raise_()
            cover.fade.seek(1.0)
            cover.show()
            cover.fade.travel(0.0, 200)

    return reveal
