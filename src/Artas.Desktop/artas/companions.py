"""Small 2D actors drawn in logical coordinates, shared by live and preview surfaces."""

from __future__ import annotations

import math
from dataclasses import dataclass
from math import cos, sin, tau

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import QColor, QPainter, QPen, QPolygonF

FACES = {
    "claude": "Мистер Клауд",
    "gpt": "Мистер GPT",
    "deep": "Дипсик",
    "codex": "Кодекс",
    "ember": "Искра",
    "arcade": "Аркад",
    "luna": "Луна",
    "reef": "Риф",
    "seed": "Мох",
    "nova": "Нова",
    "quartz": "Кварц",
    "nox": "Нокс",
    "network": "Сеть",
}
TRIMS = {
    "none": "Без декора",
    "lights": "Гирлянда",
    "orbit": "Созвездие",
    "pulse": "Сигнал",
    "aurora": "Сияние",
    "petals": "Лепестки",
    "satellites": "Орбита",
}
INK = "#131527"


def mix(source: float, target: float, dt: float, rate: float) -> float:
    return target + (source - target) * math.exp(-rate * dt)


@dataclass
class Pose:
    x: float = 0
    y: float = 0
    volume: float = 0
    beat: float = 0
    baseline: float = 0
    cooldown: float = 0
    phase: float = 0
    reaction: float = 0

    def advance(self, dt: float, dx: float, dy: float, volume: float, strength: float = 1):
        """Follow direction inside the sprite. A transient produces one bounded kick."""
        dt = min(max(dt, 0), 0.1)
        if strength <= 0:
            self.x = self.y = self.volume = self.beat = self.reaction = self.phase = 0
            return
        distance = math.sqrt(dx * dx + dy * dy + 86**2)
        self.x = mix(self.x, dx / distance, dt, 18)
        self.y = mix(self.y, dy / distance, dt, 18)
        self.phase += dt
        value = min(1.0, max(0.0, volume))
        self.cooldown -= dt
        if value > 0.055 and value > self.baseline * 1.32 + 0.035 and self.cooldown <= 0:
            self.beat = min(1, (value - self.baseline) * 2.4) * strength
            self.cooldown = 0.175
        self.baseline = mix(self.baseline, value, dt, 3.2)
        self.volume = mix(self.volume, value * strength, dt, 34 if value > self.volume else 7)
        self.beat *= math.exp(-dt * 8)
        self.reaction = max(0.0, self.reaction - dt)


def dot(p, x, y, r, color, h=None):
    p.setPen(Qt.NoPen)
    p.setBrush(QColor(color))
    p.drawEllipse(QPointF(x, y), r, r if h is None else h)


def box(p, x, y, w, h, color, r=0):
    p.setPen(Qt.NoPen)
    p.setBrush(QColor(color))
    p.drawRoundedRect(QRectF(x, y, w, h), r, r)


def line(p, x, y, u, v, color, width=1.5):
    p.setPen(QPen(QColor(color), width, Qt.SolidLine, Qt.RoundCap))
    p.drawLine(QPointF(x, y), QPointF(u, v))


def poly(p, color, *coords):
    p.setPen(Qt.NoPen)
    p.setBrush(QColor(color))
    p.drawPolygon(QPolygonF([QPointF(*xy) for xy in coords]))


def star(p, x, y, size, color, points=4):
    poly(
        p,
        color,
        *(
            (
                x + cos(i * math.pi / points) * size * (1 if i % 2 == 0 else 0.4),
                y + sin(i * math.pi / points) * size * (1 if i % 2 == 0 else 0.4),
            )
            for i in range(points * 2)
        ),
    )


def draw_actor(p: QPainter, rect: QRectF, face: str, pose: Pose, mood="rest"):
    p.save()
    p.setRenderHint(QPainter.Antialiasing)
    p.translate(rect.center())
    scale = min(rect.width(), rect.height()) / 64
    p.scale(scale, scale)
    t = pose.phase
    level = pose.volume
    beat = pose.beat
    bounce = pose.reaction * abs(sin(pose.reaction * 13)) * 11
    dance = sin(11 * t) * level
    p.translate(0, 0.8 * sin(2.2 * t) - 5 * beat - abs(dance) * 2.5 - bounce)
    p.rotate(3 * pose.x + dance * 9)
    blink = 0 < (t + 0.45) % 4.7 < 0.115
    thinking = mood == "thinking"
    listening = mood == "voice"
    gx = pose.x * 4
    gy = pose.y * 3

    def eyes(spread=9, height=-2, color=INK):
        for d in (-1, 1):
            x, y = gx + d * spread, height + gy
            if blink or mood == "success" or pose.reaction > 0.23:
                line(p, x - 2.6, y + 1, x, y - 1, color, 2.4)
                line(p, x, y - 1, x + 2.6, y + 1, color, 2.4)
            elif thinking:
                dot(p, x, y + sin(t * 9 + d) * 2, 2.45, color)
            else:
                box(p, x - 2.35, y - 4, 4.7, 8.6 if listening else 8, color, 1 if face == "claude" else 2.2)
        if listening:
            dot(p, gx, height + gy + 5, 2.3, color, 1.2 + level * 3.1)
        elif mood == "error":
            line(p, gx - 2, height + gy + 6, gx + 2, height + gy + 5, color, 1.7)

    if face == "claude":
        # The flat silhouette stays readable down to 24px, even with no outline.
        orange = "#ff874b"
        for i, x in enumerate((-18, -10, 5, 13)):
            kick = (i % 2 * 2 - 1) * dance * 3
            box(p, x, 12, 5, 11 + kick, orange, 0.8)
        for d in (-1, 1):
            box(p, 20 * d - 5, 2 + d * dance * 4 - 7 * beat, 10, 8, orange, 0.8)
        box(p, -21, -16, 42, 32, orange, 1.3)
        eyes(10, -3)
    elif face == "gpt":
        for i in range(6):
            a = tau * i / 6 + t * (1.9 if thinking else 0.24)
            dot(p, cos(a) * 14, sin(a) * 14, 11 + beat * 2, "#60e1ba")
        dot(p, 0, 0, 17, "#142f37")
        eyes(7, 0, "#cbfff4")
        star(p, 17, -17, 7 + sin(t * 6) * 2, "#ffe494")
    elif face == "deep":
        tip = -6 + sin(t * 5) * 5
        poly(
            p,
            "#5b93ff",
            (11, 0),
            (19, tip),
            (18, tip - 12),
            (31, tip - 4),
            (29, tip + 6),
            (19, tip + 8),
            (9, 14),
        )
        dot(p, -4, 2, 22, "#548aff", 17)
        dot(p, -6, 9, 16, "#dff6ff", 9)
        eyes(8, 0)
        for d in (-1, 1):
            f = (t * 1.35 + d * 0.1) % 1
            dot(p, -3 + d * f * 11, -15 - 37 * f * (1 - f), 2.6 * (1 - f), "#9ae6ff")
    elif face in ("codex", "arcade"):
        arcade = face == "arcade"
        box(p, -21, -21, 42, 43, "#ffbfc0" if arcade else "#c2b9ff", 8)
        box(p, -17, -17, 34, 24, "#1b213d", 6)
        eyes(7, -5, "#bffff0")
        if arcade:
            for d in (-1, 1):
                line(p, -10 - d * 4, 14, -10 + d * 4, 14, INK, 2.5)
            line(p, -10, 10, -10, 18, INK, 2.5)
            for i in range(2):
                dot(p, 6 + 7 * i, 15 - 3 * i, 3 + beat, "#ff496a" if i else "#6d4ad8")
        else:
            box(p, -22, 13, 44, 12, "#7061bc", 4)
            for i in range(7):
                box(p, -19 + i * 5.5, 17, 4, 4, "#e1deff", 1)
            for d in (-1, 1):
                dot(p, d * 11, 12 + sin(t * (15 if thinking else 6) + d) * 3, 5, "#f3edff")
    elif face == "ember":
        for d in (-1, 1):
            flap = sin(t * 6) * 5 - 6 * beat
            poly(p, "#ff8061", (d * 11, -3), (d * 29, -13 + flap), (d * 26, 6 + flap), (d * 14, 13))
            poly(p, "#ffcb71", (d * 6, -13), (d * 16, -27), (d * 17, -9))
        dot(p, 0, 1, 18, "#ff9b55", 19)
        dot(p, 0, 11, 11, "#ffeab1", 8)
        eyes()
        star(p, 21, 10 + sin(t * 6) * 3, 3 + beat * 3, "#ffdb68")
    elif face == "network":
        anchors = []
        for i in range(8):
            a = tau * i / 8 + t * 0.44
            r = 19 + 4 * sin(3 * a + t * 2) + beat * 3
            anchors.append((cos(a) * r, sin(a) * r))
        for i, xy in enumerate(anchors):
            for k in (1, 3):
                line(p, *xy, *anchors[(i + k) % 8], "#629fff", 1.5)
        for xy in anchors:
            dot(p, *xy, 2.5, "#a4eeff")
    else:
        color = {
            "luna": "#ffe6b7",
            "reef": "#7bccef",
            "seed": "#b0e88c",
            "nova": "#feb7d0",
            "quartz": "#c6adff",
            "nox": "#7475bb",
        }.get(face, "#89ecd9")
        if face in ("luna", "nox"):
            for d in (-1, 1):
                poly(p, color, (5 * d, -13), (18 * d, -24 + sin(t * 3 + d) * 2), (20 * d, 0))
            dot(p, 0, 0, 21, color, 18)
            if face == "luna":
                star(p, 0, -13, 4, "#e49156")
            else:
                dot(p, 0, 0, 16, "#252742", 13)
        elif face == "reef":
            for i in range(5):
                dot(p, 9 * i - 18, 12 + sin(t * 4 + i) * 3, 4.5, color, 7)
            dot(p, 0, -4, 22, color, 17)
        elif face == "seed":
            for d in (-1, 1):
                dot(p, 8 * d, -18 + sin(t * 3 + d) * 2, 9, "#65c37c", 5)
            dot(p, 0, 2, 20, color, 18)
        elif face == "quartz":
            poly(p, color, (-21, -7), (0, -24), (21, -7), (16, 14), (0, 23), (-16, 14))
            poly(p, "#e5d7ff", (-21, -7), (0, -24), (-7, -8))
        else:
            star(p, 0, 0, 28, color, 5)
            dot(p, 0, 0, 17, color)
        eyes(8, 0, "#fcfaf0" if face == "nox" else INK)
    if pose.reaction > 0.1 and face != "network":
        star(p, -22, -19, 5, "#fff3a7")
    p.restore()
