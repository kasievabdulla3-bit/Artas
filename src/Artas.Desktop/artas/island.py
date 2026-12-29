"""One translucent Qt surface. Screen coordinates depend on the dock, never on gaze."""

from __future__ import annotations

import math
import time
from datetime import datetime

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QTimer, Signal
from PySide6.QtGui import (
    QColor,
    QCursor,
    QFont,
    QLinearGradient,
    QPainter,
    QPainterPath,
    QPen,
    QPixmap,
    QRegion,
)
from PySide6.QtWidgets import QApplication, QGraphicsOpacityEffect, QWidget

from .companions import Pose
from .controls import button, icon
from .island_panel import IslandPanel
from .motion import channel, motion
from .ornaments import inside, meter, trim
from .picker import Menu
from .sticker import Sticker

STYLE = """
QWidget { color: #f1f3fc; font: 13px "Segoe UI"; }
QPlainTextEdit { background: transparent; padding: 5px; selection-background-color: #37507b; }
QPushButton, QComboBox, QLineEdit { background: #232633; border: 1px solid transparent;
    border-radius: 10px; min-height: 28px; padding: 1px 9px; }
QLineEdit { padding: 5px 12px; background: #262937; }
QPushButton[bar="true"] { padding: 0; min-height: 0; background: transparent; border-radius: 12px; }
QPushButton:hover, QPushButton[bar="true"]:hover, QComboBox:hover {background: #363b4c;}
QPushButton:checked, QPushButton[bar="true"]:checked { background: #3a4155; }
QPushButton:focus, QLineEdit:focus, QComboBox:focus { border-color: #8dafe7; }
QPushButton:disabled {color: #868c99;}
QPushButton#primary {background: #4163c9; min-height: 36px; border-radius: 13px;}
QPushButton#danger {background: #943d55;}
QSlider::groove:horizontal { height:4px; background:#3a4155; border-radius:2px; }
QSlider::sub-page:horizontal { background:#74d6ac; border-radius:2px; }
QSlider::handle:horizontal { width:12px; margin:-4px 0; border-radius:6px; background:#edfff8; }
QSlider::handle:horizontal:disabled {background:transparent;}
QComboBox {padding-right:26px;}
QComboBox::drop-down {width:23px;border:none;}
QComboBox::down-arrow {image:url(artas:down-dark.svg);width:12px;height:12px;}
QComboBox QAbstractItemView, QMenu { background: #20232f; color: #f5f7ff; selection-background-color: #3a4155; }
QMenu::item {padding: 6px 15px;}
QMenu::item:selected {background: #343c50;}
QLabel#song {font-size: 19px; font-weight: 600;}
QLabel#muted {color:#b4bfd6; font-size:12px;}
QCheckBox {spacing:10px;}
QCheckBox::indicator {width:12px; height:12px; border-radius:6px; border:2px solid #6c7993; background:#222736;}
QCheckBox::indicator:checked {width:10px; height:10px; border:3px solid #305849; background:#74d6ac;}
QCheckBox::indicator:hover, QCheckBox::indicator:focus {border-color:#9bb8f4;}
QProgressBar {background:#292c35; border:0;}
QProgressBar::chunk {background:#74d6ac;}
QScrollBar:vertical {background:transparent; width:6px;}
QScrollBar::handle:vertical {background:#595e70; min-height:20px; border-radius:3px;}
QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical {height:0;}
"""


class Island(QWidget):
    is_island = True
    mainRequested = Signal(str)

    def __init__(self, bridge, prefs, player):
        super().__init__(
            None, Qt.Tool | Qt.FramelessWindowHint | Qt.WindowStaysOnTopHint | Qt.NoDropShadowWindowHint
        )
        self.bridge, self.prefs, self.player = bridge, prefs, player
        self.setWindowTitle("Остров Artas")
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setAttribute(Qt.WA_ShowWithoutActivating)
        self.setMouseTracking(True)
        self.setStyleSheet(STYLE)
        self.mode = "rest"
        self.pose = Pose()
        self.sticker = Sticker(prefs)
        self.sticker.changed.connect(self.update)
        self.audio = 0.0
        self.cpu = self.ram = None
        self.fullscreen = False
        self.sleeping = False
        self.sleep_cursor = None
        self.manual_sleep = False
        self.flow = motion().create(self, "IslandMotion")
        self.fade = channel(self, self.reveal_panel)
        self.outgoing = None
        self.refresh_rate()

        self._hover_since = self._left_since = self._notify_until = 0.0
        self._inside = False
        self._last_input = self._last_tick = time.monotonic()
        self._signature = None
        self._lock_hover = False
        self._voice = False
        self._bounds = QRectF()
        self._actor = QRectF()
        self._available = QApplication.primaryScreen().availableGeometry()
        self._anchor = 0
        self.w = self.h = self.vw = self.vh = 0.0
        self.goal = (0.0, 0.0)
        self._last_layout = None
        self._motion = True
        self._strength = 0.75
        self._prev_cursor = QCursor.pos()
        self._gaze_until = 0.0
        self._backdrop_key = self._rest_key = None
        self.panel = IslandPanel(bridge, prefs, player, self)
        self.panel.mainRequested.connect(self.show_main)
        self.panel.hide()
        self.opacity = QGraphicsOpacityEffect(self.panel)
        self.panel.setGraphicsEffect(self.opacity)
        self.opacity.setEnabled(False)
        self.buttons = {}
        for name, symbol, tip, handler in [
            ("talk", "mic", "Голосовая команда", lambda: bridge.send("mic")),
            ("main", "main", "Открыть Artas", lambda: self.show_main("home")),
            ("close", "collapse", "Свернуть · Esc", lambda: self.change("rest")),
            ("stop", "stop", "Остановить", self.stop_action),
            ("player", "play", "Пауза или воспроизведение", lambda: player.request("toggle")),
            ("pin", "pin", "Оставить открытым", None),
        ]:
            b = button("", handler, symbol, tooltip=tip)
            b.setParent(self)
            b.setProperty("bar", True)
            b.hide()
            self.buttons[name] = b
        self.buttons["pin"].setCheckable(True)
        self.buttons["stop"].setStyleSheet("background:#9e3a53;")
        self.panel.stack.currentChanged.connect(self.tab_changed)
        self.timer = QTimer(self)
        self.timer.setTimerType(Qt.PreciseTimer)
        self.timer.timeout.connect(self.tick)
        self.watch = QTimer(self, interval=180)
        self.watch.timeout.connect(self.visibility)
        self.watch.start()
        self.prefs.changed.connect(self.configure)
        player.changed.connect(self.track)
        bridge.stateChanged.connect(self.apply_state)
        bridge.meter.connect(self.meter)
        app = QApplication.instance()
        app.primaryScreenChanged.connect(self.realign)
        app.primaryScreen().availableGeometryChanged.connect(self.realign)
        self.configure()
        self.apply_state(bridge.state)

    @property
    def floating(self):
        return self.prefs["kind"] == "companion"

    @property
    def active(self):
        s = self.bridge.state
        return bool(
            s.get("isBusy")
            or s.get("responding")
            or s.get("liveUntil")
            or s.get("isConfirmationRequired")
            or s.get("isAutonomousPaused")
            or s.get("phase") in ("Recording", "Transcribing")
        )

    def refresh_rate(self):
        hz = QApplication.primaryScreen().refreshRate()
        self.frame_ms = max(6, min(12, round(1000 / max(60, hz))))

    def reveal_panel(self):
        value = self.fade.property("value")
        if not self.panel.isHidden():
            self.opacity.setOpacity(value)
            self.opacity.setEnabled(value < 1)
        if value <= 0:
            self.outgoing = None
        self.update()

    def realign(self, *_):
        self.refresh_rate()
        self._available = QApplication.primaryScreen().availableGeometry()
        self._last_layout = None
        self.retarget()

    def track(self, track):
        self.buttons["player"].setIcon(icon("pause" if track.playing else "play", self.prefs["ink"]))
        self.retarget()

    def configure(self, key=""):
        p = self.prefs
        if key in ("gx", "gy", "gs", "px", "py", "ps", "behind", "pbehind", "cutout"):
            self.update()
            return
        self._strength = p["intensity"] / 100
        self._motion = bool(self._strength and self.bridge.state.get("companionMotionEnabled", True))
        self.setWindowOpacity(p["opacity"] / 100)
        if key in ("", "ink"):
            for name, glyph in [("talk", "mic"), ("main", "main"), ("pin", "pin"), ("close", "collapse")]:
                self.buttons[name].setIcon(icon(glyph, p["ink"]))
        if key in ("", "music", "kind", "sleep", "intensity", "full"):
            self.manual_sleep = False
            self.audio = 0.0
            self.visibility()
        self._last_layout = None
        self.retarget()
        self.update()

    def apply_state(self, s):
        self._motion = bool(self._strength and s.get("companionMotionEnabled", True))
        self._voice = s.get("phase") == "Recording"
        sig = (s.get("companionActivityTitle"), s.get("companionActivityProgressText"), s.get("phase"))
        if (
            sig != self._signature
            and self._signature is not None
            and self.prefs["notify"]
            and (self.active or s.get("isCompanionActivityVisible"))
            and self.mode != "open"
        ):
            self._notify_until = time.monotonic() + 4
            self.change("peek")
        self._signature = sig
        if self.mode == "open":
            self.panel.apply_state(s)
        self.visibility()
        self.retarget()

    def meter(self, level, cpu, ram, fullscreen):
        self.audio = level / 100 if self.prefs["music"] else 0
        self.cpu, self.ram = cpu, ram
        if self.fullscreen != fullscreen:
            self.fullscreen = fullscreen
            self.visibility()
        if level and self.isVisible() and self._motion and self.timer.interval() > 16:
            self.timer.setInterval(12)

    def visibility(self):
        p, s = self.prefs, self.bridge.state
        now = time.monotonic()
        was_asleep = self.sleeping
        enabled = s.get("companionEnabled", False)
        if (
            self.active
            or self.floating
            or not enabled
            or self.mode != "rest"
            or (not self.manual_sleep and not p["sleep"])
        ):
            self.sleeping = self.manual_sleep = False
        elif self.sleeping:
            pos = QCursor.pos()
            if (
                pos != self.sleep_cursor
                and abs(pos.x() - self._anchor) < 54
                and self._available.top() <= pos.y() <= self._available.top() + 23
            ):
                self.sleeping = self.manual_sleep = False
                self._last_input = now
        elif self.manual_sleep or (
            now - self._last_input > 15 and not self._inside and not self.panel.command.text().strip()
        ):
            self.sleep_cursor = QCursor.pos()
            self.sleeping = True
        if was_asleep != self.sleeping:
            self._last_tick = now
            self.retarget()
        visible = enabled and not (self.fullscreen and p["full"])
        if visible != self.isVisible():
            if visible:
                self._last_tick = now
                self.retarget(True)
                self.show()
                self.timer.start(16)
            else:
                self.timer.stop()
                self.hide()
                self.change("rest")
        monitor = bool(enabled and p["music"] and not self.sleeping and visible)
        self.sticker.animate(self._motion and visible and not self.sleeping)
        self.player.enable(monitor)
        self.bridge.monitor(monitor and self._motion)

    def tuck(self):
        if self.active or self.floating or self.panel.command.text().strip():
            return
        self.change("rest")
        self.manual_sleep = True
        self.visibility()

    def wake(self):
        self.manual_sleep = self.sleeping = False
        self._last_input = self._last_tick = time.monotonic()
        self.retarget()
        self.visibility()

    def enterEvent(self, e):
        if self.sleeping and self._bounds.height() <= 7:
            self.wake()
        super().enterEvent(e)

    def dimensions(self):
        if self.sleeping:
            return (76, 6)
        zoom = self.prefs["zoom"] / 100
        if self.mode == "open":
            return (
                min(self._available.width() - 26, max(510, round(546 * zoom))),
                min(self._available.height() - 40, max(408, round(426 * zoom))),
            )
        if self.mode == "peek":
            return (round(420 * zoom), round(62 * zoom))
        if self.floating:
            return (round(74 * zoom) + self.gif_space(), round(74 * zoom))
        width = 315 if self.active or self.player.track.playing else 288 if self.prefs["sensors"] else 177
        logical = round(width * max(0.98 if self.prefs["sensors"] else 0.92, zoom))
        return logical + self.gif_space(), round(44 * zoom)

    def gif_space(self):
        return 48 if self.prefs["gif"] else 0

    def retarget(self, snap=False):
        self.goal = self.dimensions()
        if snap or not self.w or not self._motion:
            self.w, self.h = self.goal
            self.vw = self.vh = 0.0
        if self.isVisible() and (self.w, self.h) != self.goal:
            if not self.timer.isActive() or self.timer.interval() != self.frame_ms:
                self.timer.start(self.frame_ms)
        elif self.isVisible() and not self.sleeping and not self.timer.isActive():
            self.timer.start(16)
        self.layout_surface()

    def layout_surface(self):
        area = self._available
        # Reserve the larger rectangle only while morphing. No per-frame native window resizing.
        outer_w = math.ceil(max(self.goal[0], self.w)) + 28
        outer_h = math.ceil(max(self.goal[1], self.h)) + 28
        in_motion = (self.w, self.h) != self.goal
        if in_motion and self.width() > outer_w:
            outer_w = self.width()
        if in_motion and self.height() > outer_h:
            outer_h = self.height()
        dock = self.prefs["dock"]
        margin = round(area.width() * 0.036)
        left = (
            area.left() + margin
            if dock == "left"
            else area.right() - margin - outer_w + 1
            if dock == "right"
            else area.center().x() - outer_w // 2 + 1
        )
        left = max(area.left(), min(left, area.right() - outer_w + 1))
        top = area.top() + (10 if self.floating else 0)
        bounds = (left, top, outer_w, outer_h)
        if self._last_layout != bounds:
            self._last_layout = bounds
            self.setGeometry(*bounds)
        offset = (
            14 if dock == "left" else outer_w - self.w - 14 if dock == "right" else (outer_w - self.w) / 2
        )
        y = 12 if self.floating or self.prefs["trim"] == "lights" else 6
        self._bounds = QRectF(offset, y, self.w, self.h)
        self._anchor = left + self._bounds.center().x()
        self.place_buttons()
        ready = self.mode == "open" and self.w >= self.goal[0] - 14 and self.h >= self.goal[1] - 22
        if ready:
            # Final layout once. Reveal the portion which already fits inside the surface.
            width, height = self.goal
            panel_left = round(offset + (self.w - width) / 2)
            self.panel.setGeometry(panel_left, y + 53, width, height - 53)
            if in_motion:
                self.panel.setMask(
                    QRegion(
                        round(offset) - panel_left + 4, 0, round(self.w) - 8, max(1, round(self.h) - 59)
                    )
                )
            else:
                self.panel.clearMask()
        if ready == self.panel.isHidden():
            self.panel.setVisible(ready)
            if ready:
                self.reveal_panel()
                self.fade.travel(1.0, 150 if self._motion else 0)
                self.panel.command.setFocus()
            elif self.outgoing is None:
                self.fade.seek(0.0)
        self.update()

    def tab_changed(self):
        self.place_buttons()
        self.update()

    def place_buttons(self):
        s = self.bridge.state
        open_ = self.mode == "open"
        small = (self.floating and self.mode == "rest") or self.sleeping or self.h < 32
        keys = [] if small else ["talk"]
        if open_ and not small:
            keys[:0] = ["close", "pin", "main"]
        elif self.mode == "peek" and not small:
            keys.insert(0, "main")
        if not small and (s.get("liveUntil") or (not open_ and (s.get("canStop") or s.get("responding")))):
            keys.append("stop")
        elif (
            not small
            and self.player.track.toggle
            and not self.active
            and not (open_ and self.panel.stack.currentIndex() == 2)
        ):
            keys.append("player")
        size = max(18, min(32, round(self._bounds.height()) - 8))
        x = self._bounds.right() - 9
        y = self._bounds.top() + min(26, self.h / 2) if open_ or self.h > 65 else self._bounds.center().y()
        for key in keys:
            x -= size
            self.buttons[key].setGeometry(round(x), round(y - size / 2), size, size)
            x -= 4
        self.text_end = x
        for key, b in self.buttons.items():
            if (key in keys) == b.isHidden():
                b.setVisible(key in keys)
        self.buttons["stop"].setToolTip("Выключить Live" if s.get("liveUntil") else "Остановить")

    def change(self, mode):
        if mode == self.mode:
            return
        if self.sleeping:
            self.wake()
        if self.mode == "open" and self.panel.isVisible() and self._motion:
            self.outgoing = QPixmap(self.panel.size() * self.devicePixelRatioF())
            self.outgoing.setDevicePixelRatio(self.devicePixelRatioF())
            self.outgoing.fill(Qt.transparent)
            self.panel.render(self.outgoing, QPoint(), QRegion(), QWidget.DrawChildren)
            self.fade.travel(0.0, 125)
        self.mode = mode
        if mode == "open":
            self.outgoing = None
            self.panel.apply_state(self.bridge.state)
            self.panel.model.refresh()
            self.activateWindow()
            self.raise_()
        elif mode == "rest":
            self._lock_hover = self._inside
            self._notify_until = 0
        self.retarget()

    def show_main(self, page):
        self.change("rest")
        self.mainRequested.emit(page)

    def stop_action(self):
        s = self.bridge.state
        self.bridge.send(
            "live.exit" if s.get("liveUntil") else "chat.stop" if s.get("responding") else "stop"
        )

    def tick(self):
        now = time.monotonic()
        dt = min(0.055, now - self._last_tick)
        self._last_tick = now
        pos = QCursor.pos()
        mouse = self.mapFromGlobal(pos)
        over = self._bounds.contains(QPointF(mouse))
        if over != self._inside:
            self._inside = over
            if over:
                self._hover_since = now
            else:
                self._lock_hover = False
                self._left_since = now
        if over and not self.sleeping:
            self._last_input = now
            if (
                self.mode == "rest"
                and self.prefs["hover"]
                and not self._lock_hover
                and now - self._hover_since > 0.22
            ):
                self.change("peek")
        elif self.mode == "peek" and now > self._notify_until and now - self._left_since > 0.34:
            self.change("rest")
        center = self._actor.center()
        dx, dy = (mouse.x() - center.x(), mouse.y() - center.y()) if self.prefs["gaze"] else (0.0, 0.0)
        amp = float(self.bridge.state.get("voiceInputLevel") or 0) if self._voice else self.audio
        self.pose.advance(dt, dx, dy, amp, self._strength if self._motion else 0)
        if self.prefs["gaze"] and pos != self._prev_cursor:
            self._gaze_until = now + 0.22
        self._prev_cursor = pos
        moving = (self.w, self.h) != self.goal
        if moving:
            self._rest_key = None
            self.w, self.vw = self.flow.step(self.w, self.goal[0], self.vw, dt).toTuple()
            self.h, self.vh = self.flow.step(self.h, self.goal[1], self.vh, dt).toTuple()
            self.layout_surface()
        else:
            quiet = (
                self.mode == "rest"
                and not self.active
                and not self._inside
                and self.prefs["trim"] == "none"
                and self.prefs["weather"] == "none"
                and not self.player.track.playing
                and self.pose.volume < 0.015
                and self.pose.beat < 0.01
                and not self.prefs["gif"]
            )
            rest_key = (self.cpu, self.ram, int(time.time() // 60), self._bounds) if quiet else None
            if quiet and self._rest_key == rest_key:
                if self._motion:
                    self.update(self._actor.adjusted(-9, -12, 5, 9).toAlignedRect())
            else:
                dirty = self._bounds.adjusted(-14, -14, 14, 14)
                if self.mode == "open" and self.prefs["trim"] == "none" and self.prefs["weather"] == "none":
                    dirty.setHeight(67)
                self.update(dirty.toAlignedRect())
            self._rest_key = rest_key
        animating = self._motion and (
            now < self._gaze_until or amp or self.pose.beat > 0.01 or self.pose.reaction or self._inside
        )
        if self.sleeping and (self.w, self.h) == self.goal:
            self.timer.stop()
            return
        interval = (
            self.frame_ms
            if moving
            else max(9, self.frame_ms)
            if animating or (self._motion and self.player.track.playing)
            else 16
            if self._motion and (self.prefs["weather"] != "none" or self.prefs["trim"] != "none")
            else 36
        )
        if self.timer.interval() != interval:
            self.timer.setInterval(interval)

    def mousePressEvent(self, event):
        if self.sleeping:
            self.wake()
            return
        if self.mode == "open" and event.position().y() > self._bounds.top() + 52:
            return
        if event.button() == Qt.LeftButton and self._bounds.contains(event.position()):
            self._last_input = time.monotonic()
            if self.bridge.state.get("isConfirmationRequired"):
                self.show_main("chat")
            elif self._actor.contains(event.position()):
                self.pose.reaction = 0.65
                self.change("open")
                self.panel.tab(0)
            elif self.mode != "open" or (self.player.track.playing and not self.active):
                self.change("open")
                self.panel.tab(2 if self.player.track.playing and not self.active else 0)

    def wheelEvent(self, e):
        if self.mode == "open":
            super().wheelEvent(e)
            return
        if e.angleDelta().y() < 0 and self.mode == "rest":
            self.change("peek")
        elif e.angleDelta().y() > 0:
            if self.mode == "rest":
                self.tuck()
            else:
                self.change("rest")
        e.accept()

    def keyPressEvent(self, e):
        if e.key() == Qt.Key_Escape:
            self.change("rest")
            return
        super().keyPressEvent(e)

    def contextMenuEvent(self, e):
        menu = Menu(self)
        menu.addAction("Открыть Artas", lambda: self.show_main("home"))
        menu.addAction("Внешний вид", lambda: self.show_main("island"))
        if not self.floating and not self.active and not self.panel.command.text().strip():
            menu.addAction("Свернуть в полоску", self.tuck)
        menu.addAction("Погладить", lambda: setattr(self.pose, "reaction", 0.8))
        menu.addAction(
            "Показать остров" if self.floating else "Показать персонажа",
            lambda: self.prefs.set("kind", "island" if self.floating else "companion"),
        )
        menu.exec(e.globalPos())
        menu.deleteLater()

    def changeEvent(self, e):
        super().changeEvent(e)
        if (
            e.type() == e.Type.ActivationChange
            and not self.isActiveWindow()
            and hasattr(self, "buttons")
            and self.mode == "open"
            and not self.buttons["pin"].isChecked()
            and not QApplication.activePopupWidget()
            and not self.panel.command.text().strip()
        ):
            self.change("rest")

    def paintEvent(self, event):
        p = QPainter(self)
        try:
            self.paint(p, event.rect().right())
        finally:
            p.end()

    @staticmethod
    def backdrop(p, r, radius, bg):
        for i in range(5, 0, -1):
            p.setPen(Qt.NoPen)
            p.setBrush(QColor(0, 0, 0, 8))
            p.drawRoundedRect(r.adjusted(-i, 0, i, i * 1.65), radius + i, radius + i)
        path = QPainterPath()
        path.addRoundedRect(r, radius, radius)
        wash = QLinearGradient(r.topLeft(), r.bottomRight())
        wash.setColorAt(0, bg.lighter(124))
        wash.setColorAt(0.5, bg)
        wash.setColorAt(1, bg.darker(110))
        p.fillPath(path, wash)
        p.setPen(QPen(QColor("#39414e"), 0.85))
        p.setBrush(Qt.NoBrush)
        p.drawPath(path)

    def paint(self, p, right=None):
        p.setRenderHint(QPainter.Antialiasing)
        r = self._bounds
        s, opts = self.bridge.state, self.prefs
        floating = self.floating and self.mode == "rest"
        opened = self.mode == "open"
        radius = min(24, r.height() / 2)
        bg = QColor(opts["background"])
        ink = opts["ink"]
        accent = opts["accent"]
        if opts["night"] and (datetime.now().hour >= 22 or datetime.now().hour < 7):
            bg = bg.darker(150)
        if not floating:
            if (self.w, self.h) != self.goal:
                self.backdrop(p, r, radius, bg)
            else:
                # The glow and rounded surface remain static while eyes and audio move.
                ratio = self.devicePixelRatioF()
                key = (r, bg.rgba(), ratio, self.size())
                if self._backdrop_key != key:
                    self._backdrop = QPixmap(self.size() * ratio)
                    self._backdrop.setDevicePixelRatio(ratio)
                    self._backdrop.fill(Qt.transparent)
                    with QPainter(self._backdrop) as layer:
                        layer.setRenderHint(QPainter.Antialiasing)
                        self.backdrop(layer, r, radius, bg)
                    self._backdrop_key = key
                p.drawPixmap(0, 0, self._backdrop)
            if r.height() < 32:
                gleam = QLinearGradient(r.topLeft(), r.topRight())
                for place, alpha in ((0, 0), (0.5, 230), (1, 0)):
                    hue = QColor(accent)
                    hue.setAlpha(alpha)
                    gleam.setColorAt(place, hue)
                p.setPen(QPen(gleam, 2, Qt.SolidLine, Qt.RoundCap))
                p.drawLine(r.left() + 6, r.center().y(), r.right() - 6, r.center().y())
                return
            inside(p, r, opts["weather"], self.flow, self.pose.phase, radius)
            if self.outgoing is not None and r.height() > 65:
                p.save()
                p.setClipRect(r.adjusted(6, 53, -6, -10))
                p.setOpacity(self.fade.property("value"))
                p.drawPixmap(
                    QPointF(
                        r.center().x() - self.outgoing.deviceIndependentSize().width() / 2, r.top() + 53
                    ),
                    self.outgoing,
                )
                p.restore()
            if opts["fluid"] and self._motion and (self._inside or self.pose.volume > 0.018 or self.active):
                wave = QPainterPath()
                extent = r.width() - 2 * radius
                for index in range(49):
                    u = index / 48
                    amp = math.sin(math.pi * u) * (1.0 + self.pose.volume * 4.5)
                    x = r.left() + radius + extent * u
                    y = r.bottom() - 1 - amp * (0.76 + 0.66 * math.sin(23 * u - 7 * self.pose.phase))
                    if index == 0:
                        wave.moveTo(x, y)
                    else:
                        wave.lineTo(x, y)
                gradient = QLinearGradient(r.bottomLeft(), r.bottomRight())
                for frac, alpha in ((0, 0), (0.38, 190), (0.65, 245), (1, 0)):
                    hue = QColor(accent)
                    hue.setAlpha(alpha)
                    gradient.setColorAt(frac, hue)
                p.setPen(QPen(gradient, 1.4))
                p.drawPath(wave)
        trim(p, r, opts["trim"], self.pose, accent, r.width() / 2 if floating else radius)
        row_height = min(52, r.height()) if opened or r.height() > 65 else r.height()
        cy = r.top() + row_height / 2
        h = min(42.0, row_height - 4)
        self._actor = (
            QRectF(r.left() + 6, cy - h / 2, h, h)
            if not floating
            else QRectF(r.left() + 1, r.top() + 1, r.height() - 2, r.height() - 2)
        )
        mood = (
            "voice"
            if self._voice
            else "thinking"
            if s.get("isBusy") or s.get("responding")
            else "error"
            if s.get("isCompanionActivityError")
            else "success"
            if s.get("isCompanionActivityVisible") and s.get("isCompanionActivitySuccess")
            else "rest"
        )
        self.sticker.draw(p, self._actor, opts["face"], self.pose, mood)
        if floating:
            return
        start = self._actor.right() + 7 + self.gif_space()
        if right is not None and right < start:
            return
        end = self.text_end - 4
        if end - start < 24:
            return

        def text(value, x, w, y, size=13, bold=False, tint=ink):
            if w <= 0:
                return
            font = QFont("Segoe UI")
            font.setPixelSize(size)
            font.setWeight(QFont.DemiBold if bold else QFont.Normal)
            p.setFont(font)
            p.setPen(QColor(tint))
            elided = p.fontMetrics().elidedText(str(value), Qt.ElideRight, int(w))
            p.drawText(QRectF(x, y - 11, w, 22), Qt.AlignVCenter | Qt.AlignLeft, elided)

        if s.get("liveUntil"):
            seconds = max(0, math.ceil(s["liveUntil"] / 1000 - time.time()))
            title = f"Live  {seconds // 60}:{seconds % 60:02}"
        elif s.get("isConfirmationRequired"):
            title = "Проверить действие"
        elif self._voice:
            title = "Слушаю…"
        elif self.active or (s.get("isCompanionActivityVisible") and self.mode == "peek"):
            title = s.get("companionActivityTitle") or s.get("statusText") or "Работаю…"
        else:
            title = ""
        track = self.player.track
        sound = self.pose.volume > 0.025 and not title and self.prefs["music"]
        if (
            title
            or ((track.playing or sound) and not (opened and self.panel.stack.currentIndex() == 2))
            or self.mode == "peek"
        ):
            subtitle = (
                s.get("companionActivityProgressText") or s.get("statusText") if title else track.artist
            )
            if not title and not track.playing and not sound:
                title = "Artas"
                subtitle = "Нажмите, чтобы дать команду"
            meters = self._voice or (not title and (track.playing or sound))
            room = end - start - (52 if meters else 0)
            two_lines = bool(subtitle and row_height >= 43)
            text(
                title or track.title or datetime.now().strftime("%H:%M"),
                start,
                room,
                cy - (8 if two_lines else 0),
                13,
                True,
            )
            if two_lines:
                text(subtitle, start, room, cy + 9, 11, False, "#a4b2cb")
            if meters:
                meter(p, end - 41, cy, self.flow, self.pose, accent)
        else:
            text(datetime.now().strftime("%H:%M"), start, 54, cy, 15, True)
            if opts["sensors"] and end - start > 140:
                values = f"CPU {self.cpu if self.cpu is not None else '–'}%   RAM {self.ram if self.ram is not None else '–'}%"
                if end - start - 56 < 116:
                    values = values.replace("CPU ", "ЦП ").replace("RAM ", "ОЗУ ").replace("   ", "  ")
                text(values, start + 56, end - start - 56, cy, 11, False, "#aabbda")
