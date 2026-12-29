"""Pointer-driven snow and click-through continuation of throws in screen coordinates."""

from __future__ import annotations

from dataclasses import asdict, replace
from math import ceil, exp, hypot, sin
from random import random, randrange
from time import monotonic

from PySide6.QtCore import (
    QEvent,
    QPoint,
    QPointF,
    QRect,
    Qt,
    QTimer,
)
from PySide6.QtGui import QColor, QCursor, QPainter, QPen, QPixmap, QRegion
from PySide6.QtWidgets import QApplication, QWidget

from .motion import channel
from .physics import Ball, Figure, SnowWorld, burst, clamp
from .snow_paint import ball, bank, dot, fragments, line, sculpture
from .theme import dark


class Flight(QWidget):
    """Small transparent tool window follows the projectile, without a desktop-sized bitmap."""

    def __init__(self, parent, b):
        super().__init__(
            parent,
            Qt.Tool
            | Qt.FramelessWindowHint
            | Qt.WindowStaysOnTopHint
            | Qt.WindowTransparentForInput
            | Qt.WindowDoesNotAcceptFocus
            | Qt.NoDropShadowWindowHint,
        )
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setAttribute(Qt.WA_ShowWithoutActivating)
        self.setAttribute(Qt.WA_TransparentForMouseEvents)
        point = parent.mapToGlobal(QPointF(b.x, b.y))
        self.b = replace(b, x=point.x(), y=point.y())
        self.bounds = (QApplication.screenAt(point.toPoint()) or parent.screen()).availableGeometry()
        self.shards = []
        self.impact = None
        self.fade = channel(self, self.update)
        self.fade.settled.connect(self.deleteLater)
        self.fade.seek(1)
        self.time = monotonic()
        self.timer = QTimer(self, interval=9, timerType=Qt.PreciseTimer)
        self.timer.timeout.connect(self.step)
        self.resize(58, 58)
        self.step()
        self.show()
        self.timer.start()

    def step(self):
        now = monotonic()
        dt = min(0.066, now - self.time)
        self.time = now
        b = self.b
        if self.impact is None:
            b.advance(dt)
            bounds = self.bounds
            x = clamp(b.x, bounds.left() + b.r, bounds.right() - b.r)
            y = clamp(b.y, bounds.top() + b.r, bounds.bottom() - b.r)
            if b.x != x or b.y != y:
                b.x, b.y = x, y
                self.impact = now
                self.shards = list(burst(b, y >= bounds.bottom() - b.r - 1))
                for f in self.shards:
                    if y <= bounds.top() + b.r + 1:
                        f.vy = abs(f.vy)
                    if x <= bounds.left() + b.r + 1:
                        f.vx = abs(f.vx)
                    if x >= bounds.right() - b.r - 1:
                        f.vx = -abs(f.vx)
                self.resize(460, 460)
                self.timer.setInterval(15)
            self.move(round(b.x - self.width() / 2), round(b.y - self.height() / 2))
        else:
            for f in self.shards:
                f.advance(dt)
                f.life -= dt
            self.shards = [f for f in self.shards if f.life > 0]
            if not self.shards:
                self.timer.setInterval(60)
            if now - self.impact >= 1.55:
                self.timer.stop()
                self.fade.travel(0, 450)
        self.update()

    def paintEvent(self, e):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            p.translate(-self.x(), -self.y())
            b = self.b
            if self.impact is not None:
                p.setOpacity(self.fade.property("value"))
                p.translate(b.x, b.y)
                if b.x <= self.bounds.left() + b.r + 1:
                    p.rotate(90)
                elif b.x >= self.bounds.right() - b.r - 1:
                    p.rotate(-90)
                elif b.y <= self.bounds.top() + b.r + 1:
                    p.rotate(180)
                p.translate(0, b.r - 4)
                dot(p, 0, 0, b.r * 1.35, "#50597f9e", 5.2)
                dot(p, 0, -1, b.r * 1.28, "#cfecf7ff", 4)
                dot(p, 0.2, -1.7, b.r * 0.91, "#b2668fae", 2.65)
                dot(p, -1, -1, b.r * 0.78, "#8cb3cce4", 1.4)
                for i in range(12):
                    dot(
                        p,
                        sin(i * 12.23) * b.r * 1.58,
                        -abs(sin(i * 5.7)) * 7,
                        0.55 + i % 3 * 0.42,
                        "#b5f8fcff",
                    )
                p.resetTransform()
                p.translate(-self.x(), -self.y())
                fragments(p, self.shards)
            else:
                ball(p, b.x, b.y, b.r, b.angle, b.grain)


class Ridge(QWidget):
    """The ledge is owned by the window, outside its layout and hit-test region."""

    def __init__(self, snow):
        super().__init__(
            snow.host,
            Qt.Tool
            | Qt.FramelessWindowHint
            | Qt.WindowTransparentForInput
            | Qt.WindowDoesNotAcceptFocus
            | Qt.NoDropShadowWindowHint,
        )
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setAttribute(Qt.WA_ShowWithoutActivating)
        self.snow = snow
        self.world = SnowWorld()
        self.world.max_depth = 21
        self.last = monotonic()
        self.timer = QTimer(self, interval=180)
        self.timer.timeout.connect(self.grow)
        self.next_spill = 0

    def align(self):
        host = self.snow.host
        origin = host.mapToGlobal(QPoint(0, 0))
        y = origin.y()
        above = min(27, max(0, y - host.screen().availableGeometry().top()))
        self.setGeometry(origin.x(), y - above, host.width(), above + 13)
        margin = max(5, host.prefs["radius"] // 2)
        top = above + 2
        self.world.layout(margin, top, host.width() - margin * 2, host.width(), host.height(), True)
        self.world.max_depth = max(4, above - 2)
        self.update()

    def sync(self, active):
        self.timer.stop()
        host = self.snow.host
        if not active or host.isMaximized() or host.isFullScreen():
            self.hide()
            return
        self.align()
        self.show()
        self.last = monotonic()
        if self.snow.motion:
            self.timer.start()

    def grow(self):
        now = monotonic()
        dt = min(0.5, now - self.last)
        self.last = now
        w = self.world
        w.accrete(dt)
        w.deposit(randrange(len(w.depth)), random() * 0.72)
        if now >= self.next_spill:
            for side in (-1, 1):
                i = 4 if side < 0 else len(w.depth) - 5
                if w.depth[i] >= 12 + random() * 5:
                    self.spill(side)
                    self.next_spill = now + 4 + random() * 9
                    break
        self.update()

    def spill(self, side):
        w = self.world
        edge = w.left if side < 0 else w.right
        b = Ball(edge, w.top - 6, 5 + random() * 3, side * (76 + random() * 82), 18, grain=random() * 100)
        for k in range(min(15, len(w.depth))):
            i = k if side < 0 else -1 - k
            w.depth[i] *= 0.15 + 0.85 * (k / 15) ** 2
        view = self.snow
        pt = view.mapFromGlobal(self.mapToGlobal(QPointF(b.x, b.y)))
        view.handoff(replace(b, x=pt.x(), y=pt.y()))
        self.update()

    def paintEvent(self, e):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            bank(p, self.world, self.snow.lit)


class Snow(QWidget):
    def __init__(self, host):
        super().__init__(host)
        self.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.setAttribute(Qt.WA_NoSystemBackground)
        self.host = host
        self.prefs = host.prefs
        self.world = SnowWorld(self.handoff)
        self.restore()
        self.flakes = []
        self.sky = 0
        self.held = None
        self.dragging = self.lifted = False
        self.vx = self.vy = 0
        self.last = self.last_move = monotonic()
        self.hover_stop = 0
        self.prev = None
        self.seen = -1
        self.known = {p: p.count for p in self.world.people}
        self.was_busy = True
        self.bank_key = None
        self.atlas = {}
        self.last_snowfall = 0.0
        self.motion = True
        self.lit = not dark(self.prefs)
        self.timer = QTimer(self, timerType=Qt.PreciseTimer, interval=30)
        self.timer.timeout.connect(self.step)
        self.births = {}
        self.ridge = Ridge(self)
        self.accumulated = 0
        self.prefs.changed.connect(self.preference)
        self.host.bridge.stateChanged.connect(self.state)
        self.host.chat.composer.setMouseTracking(True)
        self.host.chat.column.setMouseTracking(True)
        self.host.chat.setMouseTracking(True)
        self.host.chat.content.setMouseTracking(True)
        host.installEventFilter(self)
        self.hide()

    def restore(self):
        for data in self.prefs["snowFriends"][:12]:
            try:
                p = Figure(**data)
                if p.radii or p.offsets or p.grains:
                    if not all(len(a) == p.count for a in (p.radii, p.offsets, p.grains)):
                        continue
                    if (
                        not all(3 <= v <= 25 for v in p.radii)
                        or not all(-12 <= v <= 12 for v in p.offsets)
                        or not all(0 <= v <= 150 for v in p.grains)
                    ):
                        continue
                if (
                    0 <= p.fraction <= 1
                    and 0.5 <= p.size <= 1.24
                    and type(p.style) is int
                    and 0 <= p.style < 6
                    and type(p.count) is int
                    and p.count in (2, 3)
                ):
                    self.world.people.append(p)
            except (TypeError, ValueError):
                continue
        self.world.serial = len(self.world.people)

    def preference(self, key):
        if key in ("snow", "snowAnchor", "theme", "custom"):
            self.lit = not dark(self.prefs)
            self.refresh()

    def state(self, s):
        if self.motion != s.get("companionMotionEnabled", True):
            self.refresh()

    def refresh(self):
        active = self.prefs["snow"] and self.host.isVisible() and not self.host.isMinimized()
        visible = active and self.host.page in ("home", "chat")
        self.motion = self.host.bridge.state.get("companionMotionEnabled", True)
        self.ridge.sync(active and self.prefs["snowAnchor"] != "input")
        if not visible or not self.motion:
            self.release(True)
            self.world.stop()
            self.timer.stop()
        if not active or not self.motion:
            for flight in self.findChildren(Flight):
                flight.timer.stop()
                flight.hide()
                flight.deleteLater()
        self.setVisible(visible)
        if visible:
            self.raise_()
            if getattr(self.host, "tour", None) and self.host.tour.isVisible():
                self.host.tour.raise_()
            self.fit()
            self.record(True)
            if self.motion and not self.timer.isActive():
                self.last = monotonic()
                self.timer.start()
            self.update()

    def handoff(self, b):
        if len(self.findChildren(Flight)) < 8:
            Flight(self, b)
        else:
            self.world.shatter(b)

    def fit(self):
        h = self.host
        w = self.world
        if self.size() != h.size():
            self.setGeometry(h.rect())
            self.flakes.clear()
        deck = h.deck.mapTo(h, QPoint())
        self.sky = deck.x()
        comp = h.chat.composer
        point = comp.mapTo(h, QPoint())
        left, top, width = point.x() + 2, point.y() + 3, comp.width() - 4
        w.layout(left, top, width, self.width(), self.height(), self.prefs["snowAnchor"] == "edge")
        greeting = h.chat.greeting.mapTo(h, QPoint()).y()
        limit = clamp(top - greeting + 6, 32, 158) if h.page == "home" else 36
        if w.max_depth != limit:
            w.max_depth = limit
            w.depth[:] = [min(limit, v) for v in w.depth]
        self.ceiling = deck.y()
        if not self.flakes:
            for _ in range(clamp(ceil((self.width() - self.sky) * self.height() / 13000), 42, 105)):
                self.flakes.append(self.flake(True))

    def flake(self, initial=False):
        r = 0.5 + random() ** 2 * 1.6
        return [
            self.sky + random() * (self.width() - self.sky),
            random() * self.height() if initial else self.ceiling - 4,
            r,
            14 + r * 19,
            random() * 6.28,
        ]

    def record(self, force=False):
        w = self.world
        if not force and self.seen == w.revision:
            return
        self.seen = w.revision
        self.prefs.set("snowFriends", [asdict(p) for p in w.people])
        for figure in list(self.births):
            if figure not in w.people:
                self.births.pop(figure).deleteLater()
        for figure in w.people:
            if self.motion and self.known.get(figure) != figure.count:
                if figure not in self.births:
                    self.births[figure] = channel(self, self.update)
                value = self.births[figure]
                value.seek(0)
                value.travel(1, 370)
        self.known = {p: p.count for p in w.people}

    def clear(self):
        self.release(True)
        self.world.clear()
        self.ridge.world.clear()
        self.ridge.update()
        self.record()
        self.update()

    def blocked(self):
        return bool(
            QApplication.activeModalWidget()
            or QApplication.activePopupWidget()
            or (getattr(self.host, "tour", None) and self.host.tour.isVisible())
            or self.host.chat.matches.isVisible()
        )

    def step(self):
        now = monotonic()
        dt = clamp(now - self.last, 0, 0.066)
        self.last = now
        if self.blocked():
            self.release(True)
            self.timer.setInterval(80)
            return
        if self.isHidden():
            self.show()
        self.fit()
        w = self.world
        if w.busy:
            w.tick(dt)
        if self.held and not self.dragging and now - self.last_move > 0.26:
            self.release()
        self.record()
        # Keep the gesture simulation fast. Ambient flakes have a separate clock
        # and a swept dirty rectangle covering both positions at the maximum dt.
        busy = bool(self.held or w.busy)
        period = 0.032 if self.host.isActiveWindow() else 0.065
        interval = 8 if busy else round(period * 1000)
        if self.timer.interval() != interval:
            self.timer.setInterval(interval)
        if now - self.last_snowfall >= period - 0.002:
            dt = clamp(now - self.last_snowfall, 0, 0.07)
            self.last_snowfall = now
            region = QRegion()
            for i, f in enumerate(self.flakes):
                x, y = f[:2]
                f[1] += f[3] * dt
                f[0] += sin(now + f[4]) * dt * 14
                if not w.edge and w.contains(f[0]) and y < w.shelf(f[0]) <= f[1]:
                    w.deposit(w.index(f[0]), f[2] * 0.55)
                    self.flakes[i] = self.flake()
                elif f[1] > self.height() or f[0] < self.sky or f[0] > self.width():
                    self.flakes[i] = self.flake()
                if not busy and not (w.contains(x) and w.top + 6 < y < w.top + 124):
                    region |= QRect(int(x) - 7, int(y) - 6, 15, 17)
            self.accumulated += dt
            if self.accumulated >= 0.16 and not w.edge:
                w.accrete(self.accumulated)
                self.accumulated = 0
            if not w.edge and random() < dt * 5:
                w.deposit(randrange(len(w.depth)), 0.56)
            if w.people or w.loose:
                region |= QRect(int(w.left) - 30, int(w.top) - 335, int(w.width) + 60, 345)
            elif self.bank_key != self.bank_signature():
                region |= QRect(int(w.left) - 2, int(w.top) - 166, int(w.width) + 5, 175)
            if not busy:
                self.update(region)
        if busy or self.was_busy:
            self.update()
        self.was_busy = busy

    def decay(self, now):
        return exp(-max(0, now - self.last_move - 0.023) / 0.042)

    def release(self, cancelled=False):
        if not self.held:
            return
        b = self.held
        self.held = None
        hover = not self.dragging
        self.dragging = False
        if QWidget.mouseGrabber() == self:
            self.releaseMouse()
        now = monotonic()
        scale = 0 if cancelled or hover else self.decay(now)
        b.vx = clamp(self.vx * scale, -2350, 2350)
        b.vy = clamp(self.vy * scale, -2280, 2280)
        if b.speed < 100:
            b.vx = b.vy = 0
        self.world.release(b, hover, self.lifted and not cancelled and not hover)
        self.lifted = False
        self.prev = None
        self.hover_stop = now + 0.095
        self.record()
        self.update()

    def start(self, x, y, drag):
        b = self.held
        self.dragging = drag
        self.lifted = False
        self.offset = (b.x - x, b.y - y) if drag else (0, 0)
        self.pointer = x, y
        self.vx = self.vy = 0
        self.last_move = monotonic()
        self.timer.setInterval(8)
        if drag:
            self.grabMouse(Qt.ClosedHandCursor)
        self.record()

    def move_held(self, x, y, now):
        w, b = self.world, self.held
        px, py = self.pointer
        dx, dy = x - px, y - py
        if abs(dx) + abs(dy) < 0.1:
            return
        old_x, old_y = b.x, b.y
        steps = max(1, ceil(abs(dx) / 4))
        if not self.lifted and w.shelf(x) - 12 <= y <= w.top + 14 and w.shelf(px) - 14 <= py <= w.top + 16:
            for i in range(1, steps + 1):
                w.collect(b, px + dx * i / steps)
        elapsed = clamp(now - self.last_move, 0.002, 0.1)
        if elapsed > 0.095:
            self.vx = self.vy = 0
        alpha = 1 - exp(-elapsed / 0.028)
        self.vx += (dx / elapsed - self.vx) * alpha
        self.vy += (dy / elapsed - self.vy) * alpha
        b.angle += dx / b.r
        b.x = x + self.offset[0]
        b.y = y + self.offset[1]
        rest = w.shelf(b.x) - b.r
        if not self.dragging:
            b.y = rest
        elif not w.edge and old_y <= w.shelf(old_x) and w.contains(b.x):
            b.y = min(b.y, rest)
        if self.dragging and b.y < rest - 7:
            self.lifted = True
        if not self.lifted or b.y >= rest - 5:
            for i in range(1, steps + 1):
                sx = old_x + (b.x - old_x) * i / steps
                sy = old_y + (b.y - old_y) * i / steps if self.lifted else w.shelf(sx) - b.r
                w.push(replace(b, x=sx, y=sy), dx, self.vx)
        self.pointer = x, y
        self.last_move = now
        self.update()

    def eventFilter(self, obj, e):
        kind = e.type()
        if kind in (QEvent.Move, QEvent.Resize) and self.ridge.isVisible():
            self.ridge.align()
        if obj is self.host and kind in (QEvent.Show, QEvent.Hide, QEvent.WindowStateChange):
            QTimer.singleShot(0, self.refresh)
        if not self.motion or not self.isVisible():
            return False
        if obj is self.host and kind == QEvent.WindowDeactivate:
            self.release(True)
        return False

    def filter_pointer(self, e):
        if not self.motion or not self.isVisible() or self.blocked() or self.world.edge:
            return False
        pos = self.mapFromGlobal(e.globalPosition())
        return self.pointer_event(e.type(), pos.x(), pos.y(), e.button(), e.buttons())

    def pointer_event(self, kind, x, y, button, buttons):
        now = monotonic()
        w = self.world
        if self.dragging:
            if kind == QEvent.MouseMove:
                self.move_held(x, y, now)
            if kind == QEvent.MouseButtonRelease and button == Qt.LeftButton:
                if hypot(x - self.pointer[0], y - self.pointer[1]) > 1:
                    self.move_held(x, y, now)
                self.release()
            return True
        if w.edge or abs(y - w.top) > w.max_depth + 160 and not self.held:
            return False
        near = w.snow_at(x, y)
        over = w.figure_at(x, y) or w.loose_at(x, y)
        if kind == QEvent.MouseButtonPress and button == Qt.LeftButton:
            if self.held and hypot(x - self.held.x, y - self.held.y) > self.held.r + 14:
                self.release()
            if not (self.held or near or over):
                return False
            self.held = self.held or w.pick(x, y)
            if self.held:
                self.start(x, y, True)
            else:
                self.record()
            return True
        if kind != QEvent.MouseMove:
            return False
        if buttons or w.edge:
            if self.held:
                self.release(True)
            return False
        if self.held and (not w.contains(x) or y < w.shelf(x) - 22 or y > w.top + 8):
            self.release()
            return False
        if not self.held:
            if not near or over or now < self.hover_stop:
                self.prev = None
                return False
            if self.prev is None or now - self.prev[1] > 0.2:
                self.prev = (x, now)
                return False
            if abs(self.prev[0] - x) < 4:
                return False
            self.held = w.pick(self.prev[0], y, True) or w.pick(x, y, True)
            if not self.held:
                return False
            self.start(self.held.x, y, False)
        self.move_held(x, y, now)
        return True

    def bank_signature(self):
        w = self.world
        return (w.width, self.lit, self.devicePixelRatioF(), tuple(w.depth))

    def draw_bank(self, p):
        w = self.world
        key = self.bank_signature()
        if self.bank_key != key:
            self.bank_key = key
            self.bank_layer = QPixmap(ceil((w.width + 4) * key[2]), ceil(175 * key[2]))
            self.bank_layer.setDevicePixelRatio(key[2])
            self.bank_layer.fill(Qt.transparent)
            with QPainter(self.bank_layer) as layer:
                layer.setRenderHint(QPainter.Antialiasing)
                layer.translate(2 - w.left, 166 - w.top)
                bank(layer, w, self.lit)
        p.drawPixmap(QPointF(w.left - 2, w.top - 166), self.bank_layer)

    def sprite(self, size, rot):
        key = (size, rot, self.lit)
        if key not in self.atlas:
            image = QPixmap(24, 24)
            image.setDevicePixelRatio(2)
            image.fill(Qt.transparent)
            r = size / 6
            with QPainter(image) as p:
                p.setRenderHint(QPainter.Antialiasing)
                p.translate(6, 6)
                p.setOpacity(min(0.91, 0.34 + r * 0.29))
                if self.lit:
                    dot(p, 0, 0, r + 0.38, "#81a8c9")
                if size >= 12:
                    p.rotate(rot * 2.4)
                    for _ in range(3):
                        line(p, "#a1c9e6" if self.lit else "#f6fbff", 1.1, (-3.8, 0), (3.8, 0))
                        p.rotate(60)
                dot(p, 0, 0, r, "#fbfeff")
            self.atlas[key] = image
        return self.atlas[key]

    def paintEvent(self, e):
        w = self.world
        now = monotonic() if self.motion else 0
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            if self.motion:
                p.setRenderHint(QPainter.SmoothPixmapTransform)
                for x, y, r, _, phase in self.flakes:
                    if (
                        y < self.ceiling + (0 if w.edge else 50)
                        or w.contains(x)
                        and w.top < y < w.top + 130
                    ):
                        continue
                    rot = int((phase + now * 0.43) * 24) % 25 if r > 1.91 else 0
                    image = self.sprite(round(r * 6), rot)
                    p.drawPixmap(QPointF(x - 6, y - 6), image)
            if not w.edge:
                self.draw_bank(p)
                for q in w.loose:
                    x = w.x_of(q)
                    ball(p, x, w.shelf(x) - q.r, q.r, q.angle, q.grain)
                gaze = self.mapFromGlobal(QCursor.pos())
                for person in w.people:
                    growth = self.births.get(person)
                    sculpture(
                        p, w, person, now, gaze, growth.property("value") if growth and self.motion else 1
                    )
            b = self.held
            if (
                b
                and self.lifted
                and hypot(self.vx, self.vy) * self.decay(now) < 420
                and (target := w.placement(b))
            ):
                p.setPen(QPen(QColor("#187669" if self.lit else "#64e2c1"), 2, Qt.DashLine))
                p.setBrush(Qt.NoBrush)
                p.drawEllipse(QPointF(*target[:2]), b.r + 4, b.r + 4)
            if b:
                ball(p, b.x, b.y, b.r, b.angle, b.grain)
            for b in w.moving:
                ball(p, b.x, b.y, b.r, b.angle, b.grain)
            for s in w.settling:
                ball(p, s.ball.x, s.ball.y, s.ball.r, s.ball.angle, s.ball.grain)
            fragments(p, w.fragments)
