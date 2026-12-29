"""Decorations live outside the island's content clip, including on rounded ends."""

from math import cos, sin, tau

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import QColor, QPainterPath, QPen, QRadialGradient

from .companions import dot, line

BULBS = ("#ff9764", "#98e5ff", "#ffd66e", "#92ebbc", "#ef8ba6", "#baa4ff")


def halo(p, x, y, radius, color, alpha):
    tint = QColor(color)
    tint.setAlphaF(min(1.0, max(0.0, alpha)))
    gradient = QRadialGradient(QPointF(x, y), radius)
    gradient.setColorAt(0, tint)
    tint.setAlpha(0)
    gradient.setColorAt(1, tint)
    p.setPen(Qt.NoPen)
    p.setBrush(gradient)
    p.drawEllipse(QPointF(x, y), radius, radius)


def trim(p, rect: QRectF, name, pose, accent, radius):
    if name == "none":
        return
    p.save()
    path = QPainterPath()
    path.addRoundedRect(rect.adjusted(-2, -2, 2, 2), radius + 2, radius + 2)
    length = max(1.0, path.length())
    t = pose.phase
    beat = pose.beat
    count = max(8, round(length / 29))
    center = rect.center()

    def position(v):
        return path.pointAtPercent(path.percentAtLength(length * (v % 1.0)))

    if name == "lights":
        p.setPen(QPen(QColor("#a84b5366"), 1.25))
        p.setBrush(Qt.NoBrush)
        p.drawPath(path)
        for i in range(count):
            q = position((i + 0.5) / count)
            a, b = q.x(), q.y()
            nx = (a - max(rect.left() + radius, min(rect.right() - radius, a))) / (radius + 2)
            ny = (b - max(rect.top() + radius, min(rect.bottom() - radius, b))) / (radius + 2)
            x, y = a + nx * 2.7, b + ny * 2.7
            c = BULBS[i % len(BULBS)]
            line(p, a, b, x, y, "#48555d", 1.45)
            halo(p, x, y, 6 + beat * 2, c, 0.33 + 0.13 * sin(i * 3.1 + t * 3) + beat * 0.28)
            dot(p, x, y, 1.9 + beat * 0.55, c)
            dot(p, x - 0.4, y - 0.6, 0.85, "#fff7e2")
    elif name in ("satellites", "orbit"):
        if name == "orbit":
            p.setPen(QPen(QColor("#74649cc5"), 0.9))
            p.setBrush(Qt.NoBrush)
            p.drawPath(path)
        for i in range(4 if name == "satellites" else 9):
            pt = position(i / (4 if name == "satellites" else 9) + t * 0.048)
            c = BULBS[i % 6]
            halo(p, pt.x(), pt.y(), 9, c, 0.6)
            dot(p, pt.x(), pt.y(), 3.4 if name == "satellites" else 1.75, c)
    elif name == "petals":
        for i in range(max(4, count // 4)):
            pt = position(i / max(4, count // 4) + 0.04)
            x, y = pt.x(), pt.y()
            for j in range(5):
                a = tau * j / 5 + 0.3 * sin(t + i)
                dot(p, x + 2.7 * cos(a), y + 2.7 * sin(a), 2.1, "#ffaecb")
            dot(p, x, y, 1.8, "#ffe49e")
    elif name == "aurora":
        for i in range(32):
            a = (i + 0.5) / 32
            x = rect.left() + a * rect.width()
            y = rect.bottom() + 2 * sin(a * 7 + t * 2)
            halo(p, x, y, 12 + beat * 3, "#58e4be" if sin(a * 8 + t) > 0 else "#ae85ff", 0.26)
    elif name == "pulse":
        for i in range(-10, 11):
            x = center.x() + i * 4.2
            y = rect.bottom() + 2
            h = 2 + abs(sin(t * 4 + i * 0.5)) * (2 + 6 * pose.volume)
            line(p, x, y, x, y + h, accent, 2)
    p.restore()


WEATHER = {"none": "Без эффекта", "snow": "Снег", "leaves": "Листопад", "lights": "Светлячки"}


def inside(p, rect, weather, track, phase, radius):
    """Clip the ambient layer beneath the labels, controls and exterior trim."""
    if weather == "none" or rect.height() < 20:
        return
    leaves = weather == "leaves"
    p.save()
    path = QPainterPath()
    path.addRoundedRect(rect.adjusted(1, 1, -1, -1), radius, radius)
    p.setClipPath(path, Qt.IntersectClip)
    count = min(54, max(9, round(rect.width() * rect.height() / 875)))
    vals = track.flakes(phase, count, leaves).toVariant()
    p.setPen(Qt.NoPen)
    for n in range(0, len(vals), 4):
        u, v, rotation, strength = vals[n : n + 4]
        x = rect.left() + u * rect.width()
        y = rect.top() + v * rect.height()
        i = n // 4
        if leaves:
            p.save()
            p.translate(x, y)
            p.rotate(rotation)
            p.setOpacity(p.opacity() * (0.2 + strength * 0.68))
            p.setBrush(QColor(("#f49459", "#f5c56b", "#ed7753")[i % 3]))
            leaf = QPainterPath(QPointF(-5, 0))
            leaf.quadTo(0, -5, 5, 0)
            leaf.quadTo(0, 5, -5, 0)
            p.drawPath(leaf)
            line(p, -6, 0, 2, 0, "#a7663a", 0.7)
            p.restore()
        else:
            c = QColor("#eaf5ff" if weather == "snow" else "#ffda77")
            c.setAlphaF(0.18 + 0.6 * max(0, strength))
            if weather == "lights":
                halo(p, x, y, 7, c, 0.2 * strength)
            dot(p, x, y, 0.65 + 0.38 * (i % 3), c)
    p.restore()


def meter(p, anchor, cy, track, pose, accent):
    heights = track.levels(pose.phase, pose.volume, pose.beat).toVariant()
    for i, size in enumerate(heights):
        c = QColor(accent)
        c.setAlphaF(1 - 0.09 * abs(i - 4))
        line(p, anchor + i * 4.6, cy - size, anchor + i * 4.6, cy + size, c, 2.7)
