"""Snow in device-independent pixels. The simulation owns contacts, never the paint loop."""

from __future__ import annotations

from dataclasses import dataclass, field
from math import ceil, cos, hypot, pi, sin, sqrt
from random import random

STEP = 5
GRAVITY = 1560


def clamp(x, a, b):
    return max(a, min(b, x))


def sign(x):
    return (x > 0) - (x < 0)


@dataclass(slots=True, eq=False)
class Figure:
    fraction: float
    size: float
    style: int
    count: int
    radii: tuple = ()
    offsets: tuple = ()
    grains: tuple = ()

    def pieces(self):
        if self.radii:
            return zip(self.radii, self.offsets, self.grains)
        return (
            (r * self.size, 0, self.fraction * 37 + i) for i, r in enumerate((18, 15, 13)[: self.count])
        )


@dataclass(slots=True, eq=False)
class Ball:
    x: float
    y: float
    r: float
    vx: float = 0
    vy: float = 0
    angle: float = 0
    grain: float = field(default_factory=lambda: random() * 100, kw_only=True)

    @property
    def speed(self):
        return hypot(self.vx, self.vy)

    def advance(self, dt):
        self.x += self.vx * dt
        self.y += (self.vy + GRAVITY * dt * 0.5) * dt
        self.vy += GRAVITY * dt
        self.angle += self.vx * dt / self.r


@dataclass(slots=True, eq=False)
class Loose:
    fraction: float
    r: float
    angle: float = 0
    grain: float = field(default_factory=lambda: random() * 100, kw_only=True)
    vx: float = 0


@dataclass(slots=True, eq=False)
class Fragment(Ball):
    life: float = 0.5
    kind: int = 0


@dataclass(slots=True, eq=False)
class Placement:
    ball: Ball
    target: Loose | Figure
    x: float
    y: float
    age: float = 0


def burst(b, near=False, limit=360):
    for i in range(min(limit, int(14 + b.r * 2.5))):
        angle = random() * 2 * pi
        speed = (0.25 + random() * 0.75) * (180 + min(190, b.speed * 0.18))
        r = 0.65 + random() * 1.95 if i % 6 else b.r * (0.14 + random() * 0.15)
        dx, dy = cos(angle), sin(angle)
        yield Fragment(
            b.x + dx * b.r * 0.62,
            b.y + dy * b.r * 0.62,
            r,
            dx * speed + clamp(b.vx * 0.12, -145, 145),
            (-abs(dy) if near else dy) * speed - 65,
            angle,
            0.42 + random() * 0.45,
            i % 6,
        )


class SnowWorld:
    def __init__(self, handoff=None):
        self.handoff = handoff or (lambda _: None)
        self.people = []
        self.loose = []
        self.moving = []
        self.fragments = []
        self.settling = []
        self.depth = []
        self.edge = False
        self.max_depth = 23.0
        self.drift = random() * 36
        self.phase = self.drift
        self.revision = self.serial = 0
        self.layout(0, 0, 1, 1, 1)

    def layout(self, left, top, width, screen_width, screen_height, edge=False):
        self.left, self.top, self.width = left, top, max(1, width)
        self.right = left + self.width
        self.screen_width, self.screen_height = screen_width, screen_height
        count = ceil(self.width / STEP) + 1
        if len(self.depth) <= 2 or edge != self.edge:
            self.depth = [
                3.8 + sin(i / 9 + self.drift) * 0.65 + cos(i / 5) * 0.4 + random() * 0.5
                for i in range(count)
            ]
        elif count != len(self.depth):
            self.depth = [self.sample(i * (len(self.depth) - 1) / (count - 1)) for i in range(count)]
        self.edge = edge

    @property
    def busy(self):
        return bool(self.moving or self.fragments or self.settling or any(q.vx for q in self.loose))

    def x_of(self, p):
        return self.left + self.width * p.fraction

    def contains(self, x):
        return self.left <= x <= self.right

    def index(self, x):
        return clamp(int((x - self.left) / STEP + 0.5), 0, len(self.depth) - 1)

    def sample(self, u):
        u = clamp(u, 0, len(self.depth) - 1)
        i = int(u)
        return self.depth[i] + (self.depth[min(i + 1, len(self.depth) - 1)] - self.depth[i]) * (u - i)

    def shelf(self, x):
        u = clamp((x - self.left) / STEP, 0, len(self.depth) - 1)
        return self.top - (self.sample(u - 0.5) * 0.25 + self.sample(u) * 0.5 + self.sample(u + 0.5) * 0.25)

    def parts(self, p):
        x = self.x_of(p)
        y = self.shelf(x)
        prev = 0
        for radius, offset, grain in p.pieces():
            y -= (radius + prev) * (0.84 if prev else 0.94)
            x += offset
            yield x, y, radius, grain
            prev = radius

    def base(self, p):
        return next(self.parts(p))[1]

    def ceiling(self, i):
        # Multi-scale wind exposure fixes the final silhouette even at saturation.
        k = self.phase
        exposure = (
            0.48
            + 0.22 * sin(0.17 * i + k)
            + 0.14 * cos(0.35 * i + k * 1.6)
            + 0.09 * sin(0.62 * i + k * 3)
            + 0.045 * cos(1.13 * i)
        )
        return self.max_depth - min(9, self.max_depth * 0.32) * clamp(exposure, 0, 1)

    def deposit(self, i, amount, impact=False):
        spread = 8 if impact else 5
        for j in range(max(0, i - spread), min(len(self.depth), i + spread + 1)):
            change = amount * (1 + cos(pi * (j - i) / (spread + 1))) * 0.5
            limit = self.ceiling(j)
            self.depth[j] += max(0, min(change, limit - self.depth[j]))

    def accrete(self, dt):
        # Wind deposits broad drifts. Transport some of a steep lip downhill.
        self.drift += dt * 0.45
        for i, h in enumerate(self.depth):
            gain = dt * (0.24 + 0.09 * sin(i * 0.13 + self.drift) + 0.05 * cos(i * 0.37 - self.drift * 1.7))
            diff = 0
            if 0 < i < len(self.depth) - 1:
                diff = clamp(self.depth[i - 1] + self.depth[i + 1] - 2 * h, -6, 6) * dt * 0.6
            self.depth[i] = clamp(h + gain + diff, 0, self.ceiling(i))

    def collect(self, b, x):
        center = self.index(x)
        for i in range(max(0, center - 7), min(len(self.depth), center + 8)):
            d = abs(self.left + i * STEP - x)
            if d > b.r + 5:
                continue
            take = max(0, min(self.depth[i] - 0.22, (484 - b.r * b.r) / 1.55, 3.4 * (1 - d / (b.r + 5))))
            self.depth[i] -= take
            b.r = min(22, sqrt(b.r * b.r + take * 1.55))

    def snow_at(self, x, y):
        return self.contains(x) and self.top - self.depth[self.index(x)] - 3 <= y <= self.top + 3

    def loose_at(self, x, y):
        if not self.edge:
            for q in self.loose:
                px = self.x_of(q)
                if hypot(x - px, y - self.shelf(px) + q.r) <= q.r + 3:
                    return q

    def figure_at(self, x, y):
        if not self.edge:
            for p in self.people:
                if any(hypot(x - px, y - py) <= radius + 3 for px, py, radius, _ in self.parts(p)):
                    return p

    def pick(self, x, y, hover=False):
        if not hover:
            if q := self.loose_at(x, y):
                self.loose.remove(q)
                self.revision += 1
                px = self.x_of(q)
                return Ball(px, self.shelf(px) - q.r, q.r, angle=q.angle, grain=q.grain)
            if p := self.figure_at(x, y):
                pieces = list(self.parts(p))
                i = min(range(len(pieces)), key=lambda j: hypot(x - pieces[j][0], y - pieces[j][1]))
                px, py, r, g = pieces[i]
                if not i:
                    self.collapse(p, True)
                elif i != p.count - 1:
                    self.collapse(p)
                    return None
                elif p.count == 2:
                    self.people.remove(p)
                    self.loose.append(Loose(p.fraction, pieces[0][2], grain=pieces[0][3]))
                else:
                    p.count -= 1
                    p.radii, p.offsets, p.grains = p.radii[:2], p.offsets[:2], p.grains[:2]
                self.revision += 1
                return Ball(px, py, r, grain=g)
        if self.snow_at(x, y) and self.depth[self.index(x)] >= 0.6 and not (self.edge and hover):
            b = Ball(x, y, 2.4)
            self.collect(b, x)
            b.y = self.shelf(x) - b.r
            return b
        return None

    def seat(self, q, b, preferred):
        if isinstance(q, Figure):
            x, y, r, _ = list(self.parts(q))[-1]
        else:
            x = self.x_of(q)
            y, r = self.shelf(x) - q.r, q.r
        return x + clamp(preferred - x, -0.43 * r, 0.43 * r), y - 0.84 * (r + b.r), r

    def placement(self, b):
        if self.edge or b.r < 4:
            return None
        candidates = []
        for q in self.people + self.loose:
            if isinstance(q, Figure) and q.count == 3 or isinstance(q, Loose) and len(self.people) >= 12:
                continue
            if any(s.target is q for s in self.settling):
                continue
            x, y, r = self.seat(q, b, b.x)
            if (
                abs(x - b.x) <= max(6, 0.57 * r)
                and abs(y - b.y) < max(10, 0.76 * b.r)
                and b.y < self.shelf(x) - r - 4
            ):
                candidates.append((x, y, q))
        return min(candidates, key=lambda v: hypot(v[0] - b.x, v[1] - b.y), default=None)

    def crush(self, target, b):
        if isinstance(target, Loose):
            self.loose.remove(target)
            x = self.x_of(target)
            self.shatter(Ball(x, self.shelf(x) - target.r, target.r))
            self.revision += 1
        else:
            self.collapse(target, False, b.vx)
        self.shatter(b)

    def release(self, b, hover=False, lifted=False):
        if len(self.moving) >= 12:
            return self.shatter(b)
        if not hover and lifted and b.speed < 420 and (target := self.placement(b)):
            support = self.seat(target[2], b, b.x)[2]
            if b.r > support * 1.14 + 0.9:
                return self.crush(target[2], b)
            if isinstance(target[2], Loose):
                target[2].vx = 0
            self.settling.append(Placement(b, target[2], b.x, b.y))
            return
        if hover:
            b.vx = b.vy = 0
            b.y = self.shelf(b.x) - b.r
        close = self.contains(b.x) and abs(b.y + b.r - self.shelf(b.x)) <= 2
        if close and (hover or b.speed < 320):
            return self.land(b)
        if not self.edge and b.y < self.top + 8 and self.hit(b):
            return
        if close and b.vy > 0:
            return self.shatter(b)
        self.moving.append(b)

    def settle(self, dt):
        for placement in self.settling[:]:
            q, b = placement.target, placement.ball
            placement.age += dt
            u = min(1, placement.age / 0.155)
            t = u * u * (3 - 2 * u)
            x, y, _ = self.seat(q, b, placement.x)
            b.x = placement.x + (x - placement.x) * t
            b.y = placement.y + (y - placement.y) * t
            if u < 1:
                continue
            self.settling.remove(placement)
            if q in self.people and q.count == 2:
                old = list(q.pieces())
                last = list(self.parts(q))[-1][0]
                radii, offsets, grains = zip(*old)
                q.radii = radii + (b.r,)
                q.offsets = offsets + (x - last,)
                q.grains = grains + (b.grain,)
                q.count = 3
            elif q in self.loose and len(self.people) < 12:
                self.loose.remove(q)
                used = {person.style for person in self.people[-4:]}
                styles = [style for style in range(6) if style not in used]
                self.people.append(
                    Figure(
                        q.fraction,
                        clamp(q.r / 18, 0.5, 1.24),
                        styles[int(q.grain * 17) % len(styles)],
                        2,
                        (q.r, b.r),
                        (0, x - self.x_of(q)),
                        (q.grain, b.grain),
                    )
                )
                self.serial += 1
            else:
                self.shatter(b)
            self.revision += 1

    def push(self, b, dx, vx):
        if self.edge:
            return
        for q in self.loose:
            x = self.x_of(q)
            dy = b.y - self.shelf(x) + q.r
            if abs(dy) >= q.r + b.r:
                continue
            span = sqrt((b.r + q.r) ** 2 - dy * dy)
            if abs(x - b.x) >= span:
                continue
            direction = sign(x - b.x) or sign(dx) or 1
            offset = direction * span - (x - b.x)
            q.fraction += offset / self.width
            q.angle += offset / q.r
            if vx * direction > 0:
                q.vx = direction * min(300, max(abs(q.vx), abs(vx) * 0.6))
        self.contacts()

    def contacts(self):
        self.loose.sort(key=lambda q: q.fraction)
        for _ in range(4):
            for a, b in zip(self.loose, self.loose[1:]):
                overlap = 2 * sqrt(a.r * b.r) - (b.fraction - a.fraction) * self.width
                if overlap <= 0:
                    continue
                ratio = b.r * b.r / (a.r * a.r + b.r * b.r)
                a.fraction -= ratio * overlap / self.width
                b.fraction += (1 - ratio) * overlap / self.width
                impulse = 1.12 * max(0, a.vx - b.vx)
                a.vx -= ratio * impulse
                b.vx += (1 - ratio) * impulse

    def roll(self, dt):
        if self.edge or not self.loose:
            return
        for q in self.loose:
            t = min(dt, abs(q.vx) / 490)
            speed = sign(q.vx) * max(0, abs(q.vx) - dt * 490)
            dx = (q.vx + speed) * 0.5 * t
            q.fraction += dx / self.width
            q.angle += dx / q.r
            q.vx = speed
            for p in self.people:
                dist = self.x_of(q) - self.x_of(p)
                if abs(dist) < q.r + next(self.parts(p))[2]:
                    direction = sign(dist) or 1
                    q.fraction = p.fraction + direction * (q.r + next(self.parts(p))[2]) / self.width
                    if q.vx * direction < 0:
                        q.vx = 0
        self.contacts()
        for q in self.loose[:]:
            if 0 <= q.fraction <= 1:
                continue
            self.loose.remove(q)
            x = self.x_of(q)
            self.moving.append(
                Ball(
                    x,
                    self.shelf(x) - q.r,
                    q.r,
                    sign(q.fraction - 0.5) * max(60, abs(q.vx)),
                    angle=q.angle,
                    grain=q.grain,
                )
            )
            self.revision += 1

    def flight_contacts(self, b):
        for other in self.moving:
            if other is b:
                continue
            dx, dy = other.x - b.x, other.y - b.y
            dist = hypot(dx, dy)
            if dist >= b.r + other.r or dist < 0.001:
                continue
            nx, ny = dx / dist, dy / dist
            impulse = 1.08 * ((b.vx - other.vx) * nx + (b.vy - other.vy) * ny)
            if impulse <= 0:
                continue
            share = other.r**2 / (b.r**2 + other.r**2)
            overlap = b.r + other.r - dist
            for item, factor in ((b, -share), (other, 1 - share)):
                item.x += factor * nx * overlap
                item.y += factor * ny * overlap
                item.vx += factor * nx * impulse
                item.vy += factor * ny * impulse

    def hit(self, b):
        if self.edge:
            return False
        for p in self.people:
            for x, y, r, _ in self.parts(p):
                if hypot(b.x - x, b.y - y) >= r + b.r + 1:
                    continue
                if b.r >= 14 or b.r >= 10 and (b.speed > 420 or b.r >= r * 1.2):
                    self.collapse(p, False, b.vx)
                self.shatter(b)
                return True
        for q in self.loose:
            x = self.x_of(q)
            if hypot(b.x - x, b.y - self.shelf(x) + q.r) >= b.r + q.r:
                continue
            if b.y < self.shelf(x) - q.r and b.r > q.r * 1.14 + 0.9:
                self.crush(q, b)
                return True
            direction = sign(x - b.x) or sign(b.vx) or 1
            impulse = min(410, max(64, b.speed * 0.62) * 2 * b.r * b.r / (b.r * b.r + q.r * q.r))
            q.vx = direction * impulse
            if b.speed > 480:
                self.shatter(b)
            elif b.y < self.shelf(b.x) - b.r - 3:
                b.vx = -direction * min(138, impulse * 0.65)
                b.vy = max(0, b.vy * 0.5)
                return False
            else:
                b.vx = -direction * min(80, impulse * 0.32)
                self.land(b)
            return True
        return False

    def land(self, b):
        if self.edge or b.r < 4 or len(self.loose) >= 18:
            return self.shatter(b)
        self.loose.append(
            Loose(
                clamp((b.x - self.left) / self.width, 0, 1),
                b.r,
                b.angle,
                clamp(b.vx * 0.57, -260, 260),
                grain=b.grain,
            )
        )
        self.contacts()
        self.revision += 1

    def collapse(self, p, keep=False, impulse=0):
        if p not in self.people:
            return
        self.people.remove(p)
        for x, y, r, grain in list(self.parts(p))[int(keep) :]:
            self.shatter(Ball(x, y, r, impulse * 0.38, grain=grain))
        self.revision += 1

    def shatter(self, b):
        near = self.contains(b.x) and abs(b.y - self.shelf(b.x)) <= b.r + 10
        if near:
            self.deposit(self.index(b.x), max(2, b.r * 0.6), True)
        self.fragments.extend(burst(b, near, 360 - len(self.fragments)))

    def tick(self, dt):
        self.roll(dt)
        self.settle(dt)
        # Sweep at most four pixels per substep, even on a delayed frame.
        steps = max(1, ceil(dt * max([300] + [b.speed for b in self.moving]) / 4))
        for _ in range(steps):
            if not self.moving:
                break
            for b in self.moving[::-1]:
                was = b.y + b.r - self.shelf(b.x)
                b.advance(dt / steps)
                if not (0 <= b.x <= self.screen_width and 0 <= b.y <= self.screen_height):
                    self.handoff(b)
                    self.moving.remove(b)
                    continue
                if len(self.moving) > 1:
                    self.flight_contacts(b)
                if self.hit(b):
                    self.moving.remove(b)
                elif self.contains(b.x) and b.vy >= 0 and was <= 3 and b.y + b.r >= self.shelf(b.x):
                    if b.speed > 485:
                        self.shatter(b)
                    else:
                        self.land(b)
                    self.moving.remove(b)
        remaining = []
        for f in self.fragments:
            old = f.y
            f.x += f.vx * dt
            f.y += f.vy * dt
            f.vy += 1040 * dt
            f.angle += 6 * dt
            f.life -= dt
            if self.contains(f.x) and old <= self.shelf(f.x) <= f.y:
                self.deposit(self.index(f.x), f.r * 0.105, True)
            elif f.life > 0:
                remaining.append(f)
        self.fragments = remaining

    def stop(self):
        self.fragments.clear()
        self.moving.clear()
        self.settling.clear()

    def clear(self):
        self.stop()
        self.people.clear()
        self.loose.clear()
        self.depth[:] = [0.12] * len(self.depth)
        self.revision += 1
