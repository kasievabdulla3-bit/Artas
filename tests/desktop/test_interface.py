import os
import unittest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from artas.appearance import Page, Switch
from artas.controls import button
from artas.motion import capture, motion
from artas.picker import Choice, Menu
from artas.widgets import Dialog, wrap
from PySide6.QtCore import QPoint, Qt, QTimer
from PySide6.QtGui import QWheelEvent
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication, QWidget

app = QApplication.instance() or QApplication([])


class InterfaceTests(unittest.TestCase):
    def setUp(self):
        motion().enabled = True
        motion().keyboard = False
        self.host = QWidget()
        self.host.resize(900, 600)
        self.host.show()
        app.processEvents()

    def tearDown(self):
        motion().enabled = True
        motion().keyboard = False
        self.host.close()
        self.host.deleteLater()
        app.processEvents()

    def test_press_and_cancel(self):
        pressed = []
        b = button("Проверить", lambda: pressed.append(True))
        b.setParent(self.host)
        b.show()
        QTest.mousePress(b, Qt.LeftButton)
        self.assertTrue(b.feedback.property("held"))
        QTest.qWait(170)
        self.assertAlmostEqual(b.feedback.property("factor"), 0.97, places=3)
        QTest.mouseRelease(b, Qt.LeftButton, pos=QPoint(-3, -3))
        self.assertFalse(pressed)
        QTest.qWait(220)
        self.assertEqual(b.feedback.property("factor"), 1)

    def test_reduced_motion_and_keyboard(self):
        control = Switch("Нагрузка")
        control.setParent(self.host)
        control.show()
        motion().enabled = False
        QTest.mouseClick(control, Qt.LeftButton)
        self.assertEqual(control.position, 1)
        self.assertIsNone(capture(self.host))
        motion().enabled = True
        QTest.keyClick(control, Qt.Key_Space)
        self.assertEqual(control.position, 0)
        self.assertIsNone(capture(self.host))

    def test_custom_list_keyboard_and_model_invalidation(self):
        choice = Choice()
        choice.setParent(self.host)
        choice.addItems(["Снег", "Светлячки", "Листопад"])
        choice.model().item(1).setEnabled(False)
        choice.show()
        chosen = []
        choice.activated.connect(chosen.append)
        QTest.keyClick(choice, Qt.Key_Space)
        popup = choice.popup
        self.assertFalse(popup.panel.property("motion"))
        QTest.keyClick(popup, Qt.Key_Down)
        QTest.keyClick(popup, Qt.Key_Return)
        self.assertEqual(choice.currentIndex(), 2)
        self.assertEqual(chosen, [2])
        choice.showPopup()
        QTest.keyClick(choice.popup, Qt.Key_Home)
        QTest.keyClick(choice.popup, Qt.Key_Escape)
        self.assertEqual(choice.currentIndex(), 2)
        choice.showPopup()
        choice.clear()
        self.assertIsNone(choice.popup)
        self.assertEqual(chosen, [2])

    def test_action_menu_skips_separator_and_disabled_action(self):
        menu = Menu(self.host)
        chosen = []
        menu.addAction("Открыть")
        menu.addSeparator()
        menu.addAction("Занято").setEnabled(False)
        action = menu.addAction("Включить снег")
        action.setCheckable(True)
        action.triggered.connect(lambda: chosen.append(action.isChecked()))

        def select():
            popup = app.activePopupWidget()
            QTest.keyClick(popup, Qt.Key_Down)
            QTest.keyClick(popup, Qt.Key_Return)

        QTimer.singleShot(0, select)
        self.assertEqual(menu.exec(self.host.pos()), action)
        self.assertEqual(chosen, [True])
        self.assertTrue(action.isChecked())

    def test_dialog_reopens_at_the_same_size_and_releases_scrim(self):
        dlg = Dialog(self.host, "В работе", 635)
        dlg.resize(635, 532)
        dlg.add(wrap("Описание операции"))
        dlg.actions()
        sizes = []
        for _ in range(3):
            dlg.open()
            app.processEvents()
            self.assertTrue(dlg.scrim.isVisible())
            sizes.append(dlg.size())
            QTest.keyClick(dlg, Qt.Key_Escape)
            self.assertFalse(dlg.scrim.isVisible())
        self.assertLess(sizes[0].width(), 635)
        self.assertEqual(sizes[1:], sizes[:1] * 2)

    def test_scroll_reversal_and_hide(self):
        page = Page()
        page.resize(360, 300)
        page.content.setMinimumHeight(1500)
        page.show()
        self.addCleanup(page.close)
        app.processEvents()

        def wheel(delta):
            point = QPoint(20, 20)
            event = QWheelEvent(
                point,
                page.mapToGlobal(point),
                QPoint(),
                QPoint(0, delta),
                Qt.NoButton,
                Qt.NoModifier,
                Qt.NoScrollPhase,
                False,
            )
            app.sendEvent(page.viewport(), event)

        wheel(-120)
        first = page.target
        wheel(-120)
        self.assertEqual(page.target, 2 * first)
        QTest.qWait(60)
        before = page.verticalScrollBar().value()
        self.assertGreater(before, 0)
        wheel(120)
        self.assertLess(page.target, before)
        page.hide()
        self.assertFalse(page.scroll.property("moving"))
