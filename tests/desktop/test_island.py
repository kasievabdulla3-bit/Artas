import math
import os
import unittest
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from artas.companions import FACES, TRIMS, Pose, draw_actor
from artas.island import Island
from artas.music import Track
from artas.preferences import Preferences
from artas.sticker import StickerCanvas
from artas.thread import Thread, messages, sections
from PySide6.QtCore import QObject, QPoint, QRectF, Qt, Signal
from PySide6.QtGui import QImage, QPainter
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication

app = QApplication.instance() or QApplication([])


class Bridge(QObject):
    stateChanged = Signal(dict)
    meter = Signal(int, int, int, bool)
    failure = Signal(str)
    changed = Signal(object)
    track = Track()

    def __init__(self):
        super().__init__()
        self.state = {"companionEnabled": False}
        self.calls = []
        self.music = False

    def send(self, action, callback=None, *, failed=None, **data):
        self.calls.append((action, data))
        if callback:
            callback({})

    def monitor(self, value):
        self.music = value

    def enable(self, value):
        self.enabled = value


class IslandTests(unittest.TestCase):
    def setUp(self):
        self.bridge = Bridge()
        self.prefs = Preferences()
        self.widget = Island(self.bridge, self.prefs, self.bridge)
        self.widget.pose.phase = 1

    def tearDown(self):
        self.widget.watch.stop()
        self.widget.timer.stop()
        self.widget.close()
        self.widget.deleteLater()
        app.processEvents()

    def test_strip_idles_and_wakes_without_losing_draft(self):
        w = self.widget
        self.bridge.state.update(companionEnabled=True, companionMotionEnabled=False)
        w.apply_state(self.bridge.state)
        self.prefs.set("sleep", True)
        w.panel.command.setText("Черновик")
        w._last_input -= 20
        w.visibility()
        self.assertFalse(w.sleeping)
        w.panel.command.clear()
        w._inside = False
        w.visibility()
        w.tick()
        self.assertTrue(w.isVisible())
        self.assertTrue(w.sleeping)
        self.assertEqual((w.w, w.h), (76, 6))
        self.assertFalse(w.timer.isActive())
        self.assertFalse(self.bridge.music)
        w.wake()
        self.assertTrue(w.timer.isActive())
        self.assertGreater(w.h, 6)
        w.tuck()
        self.assertTrue(w.sleeping)
        self.bridge.state["isBusy"] = True
        w.apply_state(self.bridge.state)
        self.assertFalse(w.sleeping)
        self.assertGreater(w.h, 6)
        w.meter(0, 0, 0, True)
        self.assertFalse(w.isVisible())

    def test_interrupting_island_transition_preserves_position(self):
        w = self.widget
        self.bridge.state.update(companionEnabled=True)
        w.apply_state(self.bridge.state)
        w.change("open")
        w._last_tick -= 0.04
        w.tick()
        prev = w.h
        self.assertTrue(44 < prev < w.goal[1])
        w.change("rest")
        self.assertEqual(prev, w.h)
        for _ in range(20):
            w._last_tick -= 0.03
            w.tick()
        self.assertEqual((w.w, w.h), w.goal)
        self.assertTrue(w.panel.isHidden())

    def test_only_the_face_tracks_cursor(self):
        w = self.widget
        w.grab()
        for kind in ("island", "companion"):
            self.prefs.set("kind", kind)
            w.retarget(True)
            rect = w.geometry()
            with patch("artas.island.QCursor") as cursor:
                for x in (-700, 1300):
                    cursor.pos.return_value = QPoint(x, 150)
                    for _ in range(10):
                        w._last_tick -= 0.05
                        w.tick()
                    self.assertEqual(w.geometry(), rect)
                    self.assertGreater(w.pose.x * math.copysign(1, x), 0.75)
            self.prefs.set("gaze", False)
            for _ in range(12):
                w._last_tick -= 0.05
                w.tick()
            self.assertAlmostEqual(w.pose.x, 0, places=3)
            self.prefs.set("gaze", True)

    def test_music_transients_and_silence(self):
        pose = Pose()
        kicks = []
        for _ in range(4):
            pose.advance(0.016, 0, 0, 0.8)
            kicks.append(pose.beat)
            for _ in range(17):
                pose.advance(0.016, 0, 0, 0)
        self.assertTrue(all(k > 0.75 for k in kicks))
        for _ in range(60):
            pose.advance(0.016, 0, 0, 0)
        self.assertLess(pose.volume, 0.001)
        pose.advance(0.03, 100, 100, 1, 0)
        self.assertEqual((pose.volume, pose.beat, pose.x, pose.y), (0, 0, 0, 0))

    def test_no_drift_or_overshoot_at_different_refresh_rates(self):
        for rate in (30, 60, 90, 120, 144, 240, 300):
            x, v = 44.0, 0.0
            for target in (426, 44):
                for _ in range(rate):
                    before = x
                    x, v = self.widget.flow.step(x, target, v, 1 / rate).toTuple()
                    self.assertLessEqual(abs(x - target), abs(before - target))
                self.assertEqual(x, target)

    def test_decor_extends_past_body_without_growing_window(self):
        w = self.widget
        w.retarget(True)
        before = w.geometry()
        self.prefs.set("trim", "lights")
        image = w.grab().toImage()
        pixels = sum(
            image.pixelColor(x, y).alpha() > 150
            for x in range(image.width())
            for y in range(int(w._bounds.top()) - 1)
        )
        self.assertGreater(pixels, 20)
        for key in TRIMS:
            self.prefs.set("trim", key)
            self.assertFalse(w.grab().isNull())
            self.assertEqual(w.geometry(), before)

    def test_actor_silhouettes_are_distinct(self):
        images = set()
        for face in FACES:
            img = QImage(88, 88, QImage.Format_ARGB32)
            img.fill(0)
            with QPainter(img) as p:
                draw_actor(p, QRectF(0, 0, 88, 88), face, Pose(phase=1.2))
            images.add(bytes(img.bits()))
        self.assertEqual(len(images), 13)

    def test_manual_gif_layout_is_independent_for_each_mode(self):
        s = self.widget.sticker
        self.prefs.set(
            "gif", "R0lGODlhEAAQAPAAAP8AAP///ywAAAAAEAAQAAACFISPqcvtD6OctNqLs968+w+G4kiW5gEAOw=="
        )
        self.assertFalse(s.frame.isNull())
        c = StickerCanvas(s, self.widget)
        c.resize(550, 154)
        c.show()
        self.addCleanup(c.close)
        for kind, prefix in [("island", "g"), ("companion", "p")]:
            self.prefs.set("kind", kind)
            self.widget.retarget(True)
            self.widget.grab()
            _, actor, rect = c.geometry_for()
            self.assertEqual(rect.width(), 32)
            self.assertEqual(actor.size(), self.widget._actor.size())
            self.assertEqual(
                rect.center() - actor.center(),
                s.rect(self.widget._actor).center() - self.widget._actor.center(),
            )
            start = rect.center().toPoint()
            QTest.mousePress(c, Qt.LeftButton, pos=start)
            QTest.mouseMove(c, start + QPoint(-12, 3))
            QTest.mouseRelease(c, Qt.LeftButton, pos=start + QPoint(-12, 3))
            self.assertEqual(self.prefs[prefix + "x"], 17)
            self.assertEqual(self.prefs[prefix + "y"], 3)
            QTest.keyClick(c, Qt.Key_Right)
            self.assertEqual(self.prefs[prefix + "x"], 18)
            corner = c.geometry_for()[2].bottomRight().toPoint()
            QTest.mousePress(c, Qt.LeftButton, pos=corner)
            QTest.mouseMove(c, corner + QPoint(6, 6))
            QTest.mouseRelease(c, Qt.LeftButton, pos=corner + QPoint(6, 6))
            self.assertEqual(self.prefs[prefix + "s"], 44)
        c.reset()
        self.assertEqual(self.prefs["ps"], 32)
        self.assertEqual(self.prefs["gs"], 44)

    def test_submission_and_live_stop_are_routed_separately(self):
        w = self.widget
        w.change("open")
        w.panel.command.setText("Сколько времени?")
        w.panel.submit()
        self.assertEqual(self.bridge.calls[-1][0], "island.submit")
        self.assertEqual(self.bridge.calls[-1][1]["value"], "Сколько времени?")
        self.bridge.state.update(isConfirmationRequired=True)
        w.panel.command.setText("Не отправлять")
        w.panel.submit()
        self.assertEqual(w.panel.command.text(), "Не отправлять")
        self.bridge.state.update(liveUntil=9999999999999)
        w.stop_action()
        self.assertEqual(self.bridge.calls[-1][0], "live.exit")

    def test_time_and_seek_use_the_players_clock_and_start_offset(self):
        track = Track(playing=True, duration=235, start=5, position=120, updated=4000, rate=1.5)
        self.assertEqual(track.elapsed(4010), 135)
        self.assertEqual(track.elapsed(9000), 235)
        self.assertEqual(track.elapsed(3980), 120)
        self.assertEqual(track.ticks(0), 50_000_000)
        self.assertEqual(track.ticks(300), 2_400_000_000)
        self.assertEqual(Track(duration=60, position=3, updated=4).elapsed(10), 3)

    def test_seek_is_local_until_release_and_cancels_when_song_changes(self):
        panel = self.widget.panel
        bar = panel.scrub
        self.bridge.request = lambda *args: self.bridge.calls.append(args)

        def publish(title, position, seek=True):
            self.bridge.track = Track(title, source="fixture", duration=240, position=position, seek=seek)
            panel.track(self.bridge.track)

        publish("A", 12)
        panel.tab(2)
        bar.resize(314, 22)
        self.bridge.calls.clear()
        QTest.mousePress(bar, Qt.LeftButton, pos=QPoint(47, 10))
        publish("A", 13)
        self.assertTrue(bar.isSliderDown())
        self.assertFalse(self.bridge.calls)
        QTest.mouseRelease(bar, Qt.LeftButton, pos=QPoint(157, 10))
        self.assertEqual(self.bridge.calls, [("seek", 120)])
        QTest.mousePress(bar, Qt.LeftButton, pos=QPoint(270, 10))
        publish("B" * 160, 22)
        QTest.mouseRelease(bar, Qt.LeftButton, pos=QPoint(220, 10))
        self.assertFalse(bar.isSliderDown())
        self.assertEqual(bar.value(), 22)
        self.assertEqual(len(self.bridge.calls), 1)
        publish("C", 85, False)
        self.assertFalse(bar.isEnabled())
        self.assertEqual(bar.value(), 85)
        self.assertEqual(len(self.bridge.calls), 1)

    def test_face_opens_chat_and_title_opens_player(self):
        w = self.widget
        self.bridge.track = Track("Example", playing=True, toggle=True)
        w.retarget(True)
        w.grab()
        QTest.mouseClick(w, Qt.LeftButton, pos=w._bounds.center().toPoint())
        self.assertEqual(w.panel.stack.currentIndex(), 2)
        self.assertTrue(w.buttons["player"].isHidden())
        w.retarget(True)
        w.grab()
        QTest.mouseClick(w, Qt.LeftButton, pos=w._actor.center().toPoint())
        self.assertEqual(w.panel.stack.currentIndex(), 0)
        self.assertFalse(w.buttons["player"].isHidden())

    def test_snippets_keep_original_text_and_recolor_after_theme_change(self):
        chat = Thread(self.prefs)
        self.addCleanup(chat.deleteLater)
        lang, text = next(sections("~~~PY linenos\ndef пример():\n    return '🎵'\n~~~"))
        code = chat.snippet(text, lang)
        self.addCleanup(code.deleteLater)
        self.assertEqual(code.toPlainText(), text)

        def keyword_color(widget=code):
            formats = widget.document().firstBlock().layout().formats()
            return formats[0].format.foreground().color()

        light = keyword_color()
        self.prefs.set("theme", "night")
        self.assertNotEqual(keyword_color(), light)
        island = self.widget.panel.feed.snippet(text, "python")
        self.addCleanup(island.deleteLater)
        self.assertEqual(
            keyword_color(island),
            keyword_color(),
        )
        plain = chat.snippet("<b>text</b>", "unknown")
        self.addCleanup(plain.deleteLater)
        self.assertEqual(plain.toPlainText(), "<b>text</b>")
        self.assertFalse(hasattr(plain, "highlight"))

    def test_code_markers_are_not_new_requests(self):
        text = "> Вопрос\n\n```text\n\n> пример\n```\n\n> Ещё"
        self.assertEqual(
            list(messages(text)), [(True, "Вопрос"), (False, "```text\n\n> пример\n```"), (True, "Ещё")]
        )
