import unittest
from dataclasses import replace
from math import ceil, isfinite
from random import Random

from artas.physics import Ball, Figure, SnowWorld


def create():
    w = SnowWorld()
    w.layout(120, 390, 700, 1100, 760)
    return w


def advance(w, ms, fps=60):
    count = ceil(ms * fps / 1000)
    for _ in range(count):
        w.tick(ms / 1000 / count)
        if not w.busy:
            break


class SnowTests(unittest.TestCase):
    def test_collection_removes_powder_only_on_track(self):
        w = create()
        before = w.depth[:]
        b = w.pick(145, 390, True)
        for x in range(145, 770, 3):
            w.collect(b, x)
        assert 12 < b.r <= 22
        assert w.depth[17] < before[17] and min(w.depth) >= 0 and w.depth[-1] == before[-1]

    def test_drop_continuous_without_bounce(self):
        w = create()
        b = Ball(370, 337, 12)
        w.release(b)
        advance(w, 60)
        assert 337 < b.y < 341 and not w.loose
        advance(w, 500)
        assert len(w.loose) == 1 and not w.fragments and not w.moving

    def test_impact_returns_snow(self):
        w = create()
        before = w.depth[45]
        w.release(Ball(345, 94, 17, 0, 55))
        advance(w, 600)
        assert not w.moving and len(w.fragments) > 10 and w.depth[45] > before
        advance(w, 1300)
        assert not w.busy and not w.loose

    def test_overweight_ball_crushes_a_small_base(self):
        w = create()
        w.release(Ball(300, 0, 8), hover=True)
        b = Ball(300, w.shelf(300) - 31, 20)
        assert w.placement(b)
        w.release(b, lifted=True)
        assert not w.people and not w.loose and not w.settling and len(w.fragments) > 20

    def test_parts_retain_radii_and_placement_offset(self):
        w = create()
        w.release(Ball(300, 0, 20), hover=True)
        for x, r in [(306, 15), (302, 11)]:
            b = Ball(x, 0, r)
            b.y = w.seat((w.people or w.loose)[0], b, x)[1]
            w.release(b, lifted=True)
            advance(w, 250)
        figure = w.people[0]
        assert figure.radii == (20, 15, 11)
        assert [round(item[0]) for item in w.parts(figure)] == [300, 306, 302]
        # A gentle drop of a large ball on a completed figure also breaks it.
        w.release(Ball(302, list(w.parts(figure))[-1][1] - 29, 19))
        advance(w, 100)
        assert not w.people and len(w.fragments) > 40

    def test_accumulation_stops_with_a_natural_silhouette(self):
        w = create()
        w.max_depth = 75
        for _ in range(900):
            w.accrete(0.5)
        assert 64 < min(w.depth) < max(w.depth) <= 75
        assert max(w.depth) - min(w.depth) > 3

    def test_motion_at_different_refresh_rates(self):
        for fps in [30, 60, 144, 300]:
            w = create()
            b = Ball(510, 130, 12, 370, -120)
            w.release(b)
            advance(w, 200, fps)
            assert abs(b.x - 584) < 0.02 and abs(b.y - 137.2) < 0.03

    def test_assembly_and_base_removal(self):
        w = create()
        for x in (214, 474):
            for i, offset in enumerate([14, 40, 62]):
                w.release(Ball(x, w.shelf(x) - offset, 14), i == 0, i > 0)
                advance(w, 240)
        assert [p.count for p in w.people] == [3, 3]
        b = w.pick(214, w.base(w.people[0]))
        assert (
            b.r > 12
            and len(w.people) == 1
            and abs(w.x_of(w.people[0]) - 474) < 0.0001
            and len(w.fragments) > 20
        )

    def test_large_impact_breaks_figure(self):
        for r in (6, 17):
            w = create()
            w.people.append(Figure(0.5, 0.93, 1, 3))
            w.release(Ball(376, 330, r, 2100))
            w.tick(0.066)
            assert len(w.people) == int(r < 10)
            assert len(w.fragments) > 8 and not w.moving

    def test_desktop_handoff_exactly_once(self):
        w = create()
        exits = []
        w.handoff = exits.append
        w.release(Ball(1080, 110, 15, 820, 75))
        advance(w, 1200)
        assert len(exits) == 1 and not w.moving
        assert 1100 <= exits[0].x < 1105 and 110 < exits[0].y < 115 and exits[0].vy > 75

    def test_clear_cancels_assembly(self):
        w = create()
        w.release(Ball(370, 374, 12), True)
        w.release(Ball(370, w.shelf(370) - 34, 12), lifted=True)
        assert w.settling
        w.clear()
        advance(w, 450)
        assert not w.loose and not w.busy and not w.people

    def test_no_automatic_assembly(self):
        for hover in (True, False):
            w = create()
            w.release(Ball(325, 374, 14), True)
            w.release(Ball(325, w.shelf(325) - 42, 14), hover)
            advance(w, 1200)
            assert not w.people and len(w.loose) == 2
            assert w.x_of(w.loose[1]) - w.x_of(w.loose[0]) >= 27.9

    def test_pushing_a_row_transfers_momentum(self):
        for fps in (30, 60, 144):
            w = create()
            for x in (300, 329, 358):
                w.release(Ball(x, 374, 14), True)
            for x in range(268, 292, 3):
                w.push(Ball(x, w.shelf(x) - 14, 14), 3, 175)
            advance(w, 1200, fps)
            assert not w.people and len(w.loose) == 3 and w.x_of(w.loose[2]) > 370
            assert not any(b.vx for b in w.loose)

    def test_in_flight_momentum(self):
        w = create()
        a, b = Ball(250, 110, 15, 420), Ball(300, 110, 15)
        w.release(a)
        w.release(b)
        advance(w, 110)
        assert b.vx > 180 and a.vx < 220 and b.x - a.x > 29 and not w.people

    def test_throw_at_valid_target_is_not_a_placement(self):
        w = create()
        w.release(Ball(325, 374, 14), True)
        b = Ball(325, w.shelf(325) - 38, 14, 0, 970)
        assert w.placement(b)
        w.release(b, False, True)
        advance(w, 150)
        assert not w.people and len(w.fragments) > 10 and w.x_of(w.loose[0]) > 325

    def test_rolling_off_edge(self):
        w = create()
        w.release(Ball(810, 374, 14), True)
        w.push(Ball(800, w.shelf(800) - 14, 14), 7, 80)
        advance(w, 140)
        assert not w.loose and len(w.moving) == 1 and w.moving[0].x > w.right and w.moving[0].y > 378

    def test_shelf_continuity(self):
        w = create()
        w.depth[40:42] = [0.25, 19]
        x = w.left + 40.5 * 5
        assert abs(w.shelf(x - 0.001) - w.shelf(x + 0.001)) < 0.01

    def test_random_strokes_and_throws(self):
        rand = Random(20261228).random
        for fps in (30, 60, 90, 120, 144, 240, 300):
            for _ in range(20):
                w = create()
                for _ in range(38):
                    b = Ball(
                        120 + rand() * 700,
                        110 + rand() * 260,
                        4 + rand() * 18,
                        (rand() - 0.5) * 1400,
                        (rand() - 0.6) * 900,
                    )
                    sweep = rand() < 0.52
                    if sweep:
                        w.push(replace(b, y=w.shelf(b.x) - b.r), 8, 120)
                    w.release(b, sweep, False)
                    for _ in range(ceil(fps * 0.08)):
                        w.tick(1 / fps)
                    assert not w.people and len(w.fragments) <= 360
                    assert all(isfinite(q.fraction) and isfinite(q.vx) for q in w.loose)
                advance(w, 5000, fps)
                assert not w.fragments and not w.moving and not w.people
                assert 0 <= min(w.depth) <= max(w.depth) <= 23
