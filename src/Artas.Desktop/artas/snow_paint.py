from __future__ import annotations

from functools import lru_cache
from math import cos, degrees, sin, sqrt, tau
from random import Random

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import (
    QColor,
    QLinearGradient,
    QPainterPath,
    QPen,
    QPolygonF,
    QRadialGradient,
)

from .physics import STEP, clamp

WOOL = [
    ("#cf394d", "#8e2644", "#ffcb80"),
    ("#158780", "#135962", "#a1edd2"),
    ("#6b58c5", "#474080", "#ffcd83"),
    ("#27609b", "#203659", "#f5b848"),
    ("#ed8131", "#af4433", "#fff4ba"),
    ("#c64c87", "#81315f", "#ffcecb"),
]


def dot(p, x, y, r, color, h=None):
    p.setBrush(QColor(color))
    p.setPen(Qt.NoPen)
    p.drawEllipse(QPointF(x, y), r, h or r)


def line(p, color, width, *points):
    p.setPen(QPen(QColor(color), width, Qt.SolidLine, Qt.RoundCap, Qt.RoundJoin))
    p.drawPolyline(QPolygonF([QPointF(x, y) for x, y in points]))


def bank(p, w, lit):
    left, right, top = w.left, w.right, w.top
    path = QPainterPath(QPointF(left, top + 1))
    depth = w.depth[:]
    for j in range(min(3, len(depth) // 2)):
        depth[j] *= sqrt(j / 2.5)
        depth[-j - 1] *= sqrt(j / 2.5)
    for i in range(1, len(depth) - 1):
        x = left + i * STEP
        path.quadTo(x, top - depth[i], min(x + STEP * 0.5, right), top - (depth[i] + depth[i + 1]) * 0.5)
    path.lineTo(right, top + 1)
    path.quadTo(right, top + 4, right - 9, top + 3)
    path.cubicTo(left + w.width * 0.66, top + 1, left + w.width * 0.45, top + 6, left + 10, top + 3)
    path.quadTo(left, top + 4, left, top + 1)
    h = max(3, max(depth))
    g = QLinearGradient(0, top - h, 0, top + 3)
    for a, c in ((0, "#fffefd"), (0.52, "#f7faff"), (0.93, "#e3effb"), (1, "#b7d2ec")):
        g.setColorAt(a, QColor(c))
    p.setBrush(g)
    p.setPen(QPen(QColor("#9fbfdd" if lit else "#dce9f5"), 0.8))
    p.drawPath(path)
    p.save()
    p.setClipPath(path, Qt.IntersectClip)
    rng = Random(2381)
    for tint, size in (("#82ffffff", 1.3), ("#3c7b9fbb", 0.8)):
        pts = QPolygonF()
        for _ in range(round(w.width * h / 52)):
            pts.append(QPointF(left + w.width * rng.random(), top + 2 - (h + 2) * rng.random()))
        p.setPen(QPen(QColor(tint), size, Qt.SolidLine, Qt.RoundCap))
        p.drawPoints(pts)
    p.restore()


@lru_cache(maxsize=180)
def outline(seed):
    points = []
    for i in range(24):
        a = tau * i / 24
        r = 1 + 0.043 * sin(3 * a + seed) + 0.035 * cos(5 * a + 2 * seed) + 0.017 * sin(8 * a - seed)
        points.append(QPointF(cos(a) * r, sin(a) * r * (0.96 + 0.04 * sin(seed))))
    path = QPainterPath((points[-1] + points[0]) * 0.5)
    for i, point in enumerate(points):
        path.quadTo(point, (point + points[(i + 1) % 24]) * 0.5)
    return path


def ball(p, x, y, r, angle=0, grain=0):
    p.save()
    p.translate(x, y)
    p.rotate(degrees(angle))
    p.scale(r, r)
    light = QRadialGradient(QPointF(), 1.1, QPointF(-0.38, -0.55), 0.18)
    light.setColorAt(0, QColor("#fffefb"))
    light.setColorAt(0.62, QColor("#f4f9ff"))
    light.setColorAt(1, QColor("#c1d9ee"))
    p.setBrush(light)
    p.setPen(QPen(QColor("#a1bdd9"), 0.65 / max(1, r)))
    p.drawPath(outline(grain))
    for i in range(1, 16):
        a = i * 2.39 + grain
        d = 0.86 * sqrt(i / 16)
        dot(p, cos(a) * d, sin(a) * d, 0.021, "#ffffff" if i % 2 else "#d8e6f4")
    p.restore()


def hat(p, style, c, dark, trim):
    p.save()
    p.translate(0, -10)
    p.rotate(7.5 if style % 2 else -6.3)
    if style == 1:
        line(p, dark, 3.8, (-14, 1), (-11, -7), (-5, -11), (5, -11), (12, -7), (14, 1))
        for d in (-1, 1):
            dot(p, d * 13, 5, 5.4, dark)
            dot(p, d * 13, 4, 4, c)
            dot(p, d * 13, 4, 1.8, trim)
    elif style == 2:
        line(p, dark, 4, (-8, -14), (0, -13), (8, -14))
        p.fillRect(QRectF(-10, -14, 20, 16), QColor(dark))
        p.fillRect(QRectF(-10, -7, 20, 6), QColor(c))
        line(p, dark, 4.5, (-16, 0), (16, 0))
        dot(p, 7, -4, 2.4, trim)
        line(p, trim, 1, (7, -5), (9, -11))
    elif style == 3:
        dot(p, 0, -1, 12, dark)
        dot(p, 0, -2, 13, c, 9)
        line(p, dark, 4, (-13, 1), (13, 1))
        for d in (-1, 1):
            line(p, trim, 3, (d * 10, -6), (d * 14, -12), (d * 15, -8))
    elif style == 4:
        for d in (-1, 1):
            dot(p, d * 8, -8, 6, dark)
            dot(p, d * 8, -8, 4, trim)
        dot(p, 0, 0, 13, c, 10)
        line(p, dark, 5, (-14, 1), (14, 1))
    else:
        dot(p, 0, -2, 12.5, c, 10.5)
        for i in (-9, -4.5, 0, 4.5, 9):
            line(p, dark, 0.9, (i, -2), (i * 0.7, -8))
        line(p, dark, 6, (-13, 0), (13, 0))
        line(p, c, 5, (-13, -1), (13, -1))
        for i in range(-11, 14, 5):
            line(p, trim, 1, (i, -2), (i + 1, 0), (i + 2, -2))
        dot(p, 2, -13, 5, trim)
        dot(p, 1, -14, 2, "#fff4d7")
    p.restore()


def sculpture(p, w, item, now, gaze, growth=1):
    c, dark, trim = WOOL[item.style]
    parts = list(w.parts(item))
    three = item.count == 3
    x, y, r, grain = parts[-1]
    cx, cy, chest_r, _ = parts[-2]
    bx, by, base_r, _ = parts[0]
    dx = clamp((gaze.x() - x) / 125, -1, 1)
    dy = clamp((gaze.y() - y) / 125, -1, 1)
    tilt = sin(now * 1.8 + grain) if now else 0
    dot(p, bx, by + 0.93 * base_r, base_r * 1.2, "#46789fbd", base_r * 0.14)
    for px, py, pr, pg in parts[:-1]:
        ball(p, px, py, pr, grain=pg)
    p.save()
    p.translate(cx, cy)
    p.scale(chest_r / 15, chest_r / 15)
    p.setOpacity(growth)
    for d in (-1, 1):
        reach = (-8 - 3 * cos(grain * d)) * growth
        if d > 0 and abs(gaze.x() - x) < 100:
            reach += sin(now * 16) * 3
        ex = d * (13 + 11 * growth)
        line(p, "#784842", 2, (d * 12, 0), (ex, reach), (ex + d * 3, reach - 5))
        if item.style % 2 == 0:
            dot(p, ex + d * 3, reach - 5, 4, c)
            dot(p, ex, reach - 5, 2, c)
            line(p, trim, 2, (ex, reach - 1), (ex + d * 5, reach - 3))
        else:
            line(p, "#784842", 1.6, (ex, reach), (ex + d * 7, reach))
    for yy in (0, 7):
        dot(p, dx * 1.6, yy, 1.9, dark)
        dot(p, dx * 1.6 - 0.4, yy - 0.5, 0.65, "#ebfafc")
    p.restore()
    p.save()
    p.translate(x, y + (1 - growth) * r * 0.18)
    p.rotate(degrees(dx * 0.12 + tilt * 0.023))
    size = r / 13 * (0.87 + 0.13 * growth)
    p.scale(size, size)
    ball(p, 0, 0, 13, grain=grain)
    p.setOpacity(growth)
    p.scale(0.62 + 0.38 * growth, 0.62 + 0.38 * growth)
    if three:
        t = -1 if item.style % 2 else 1
        line(p, dark, 7, (t * 6, 10), (t * 13, 17), (t * (12 + tilt), 28))
        line(p, c, 6, (t * 6, 10), (t * 13, 17), (t * (12 + tilt), 26))
        line(p, trim, 2, (t * 10, 22), (t * 15, 23))
        line(p, dark, 7, (-12, 9), (-5, 11), (6, 11), (12, 9))
        line(p, c, 6, (-12, 8), (-5, 10), (6, 10), (12, 8))
        line(p, trim, 1, (-7, 8), (-5, 9), (4, 9))
        hat(p, item.style, c, dark, trim)
    p.translate(dx * 2.7, dy * 1.6)
    for d in (-1, 1):
        dot(p, d * 8, 2, 2.8, "#ffb4a1", 1.65)
        if now and (now + item.fraction * 3.67) % 4.55 < 0.13:
            line(p, "#193657", 1.8, (d * 5 - 1.6, -2), (d * 5 + 1.6, -2))
        else:
            dot(p, d * 5, -2, 1.85, "#223652", 2.6)
            dot(p, d * 5 - 0.45, -2.8, 0.7, "#fbfeff")
    p.setBrush(QColor("#ed7226"))
    p.setPen(Qt.NoPen)
    p.drawPolygon(QPolygonF([QPointF(-2, -0.4), QPointF(1 + dx * 9, 2 + dy * 2), QPointF(2, 2.3)]))
    dot(p, 0, 1, 1.7, "#ff9639")
    if item.style % 3 == 0:
        dot(p, 0, 5, 1.35, "#334263", 1.45)
    else:
        line(p, "#384561", 1.05, (-3, 4), (-1, 5.2), (1, 5.2), (3, 4))
    p.restore()


def fragments(p, items):
    for f in items:
        p.setOpacity(min(1, f.life * 4.5))
        if f.kind == 0:
            p.save()
            p.translate(f.x, f.y)
            p.rotate(degrees(f.angle))
            dot(p, 0, 0, f.r * 1.22, "#93b7d5", f.r * 0.8)
            dot(p, 0, -0.8, f.r * 1.2, "#f8fcff", f.r * 0.72)
            p.restore()
        else:
            dot(p, f.x, f.y, f.r + 0.45, "#96b9d7")
            dot(p, f.x, f.y, f.r, "#fbfeff")
    p.setOpacity(1)
