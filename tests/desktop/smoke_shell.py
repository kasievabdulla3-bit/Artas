"""Real Qt clicks, native dialogs, isolated .NET profile. No external API or model downloads."""

import os
import sys
import tempfile
from pathlib import Path

from artas.__main__ import Desktop
from PySide6.QtCore import Qt, QTimer
from PySide6.QtTest import QTest
from PySide6.QtWidgets import (
    QApplication,
    QCheckBox,
    QLineEdit,
    QPlainTextEdit,
    QPushButton,
)
from smoke_engine import wait_until


def click(button):
    QTest.mouseClick(button, Qt.LeftButton)


def snow_gestures(w):
    from artas.physics import Ball
    from artas.snow import Flight
    from PySide6.QtCore import QPoint

    world = w.snow.world

    def point(x, y):
        return QPoint(round(x), round(y))

    # QWindow sends pointer events through Qt without moving the system cursor.
    top = world.top
    greeting = w.chat.greeting.mapTo(w, QPoint())
    for i in [0, 1]:
        x = world.left + 70 + i * 228
        for n in range(0, 125, 5):
            QTest.mouseMove(w.windowHandle(), point(x + n, top - 1))
            QTest.qWait(6)
        wait_until(lambda n=i + 1: len(world.loose) == n)
    assert len(world.loose) == 2 and not world.people
    # The larger snowball supports the smaller one. Reversing them may crush the base.
    wait_until(lambda: not world.busy)
    a, z = sorted(world.loose, key=lambda b: b.r)
    x, y = world.x_of(a), world.shelf(world.x_of(a)) - a.r
    target = world.x_of(z)
    _, ty, _ = world.seat(z, a, target)
    QTest.mousePress(w.windowHandle(), Qt.LeftButton, pos=point(x, y))
    for dx, dy in [(x, y - 50), (target, ty - 15), (target, ty)]:
        QTest.mouseMove(w.windowHandle(), point(dx, dy))
        QTest.qWait(60)
    QTest.qWait(180)
    assert w.snow.lifted and world.placement(w.snow.held)
    QTest.mouseRelease(w.windowHandle(), Qt.LeftButton, pos=point(target, ty))
    QTest.qWait(600)
    assert len(world.people) == 1 and len(w.prefs["snowFriends"]) == 1
    assert abs(top - world.top) <= 1
    assert greeting == w.chat.greeting.mapTo(w, QPoint())
    assert w.snow.ridge.isVisible()
    click(w.caption.snow)
    assert not w.snow.isVisible() and not w.snow.ridge.isVisible()
    click(w.caption.snow)
    assert w.snow.isVisible() and w.snow.ridge.isVisible()
    world.release(Ball(w.width() - 5, 300, 18, 1400, -120))
    wait_until(lambda: w.snow.findChildren(Flight))
    wait_until(lambda: not w.snow.findChildren(Flight))
    w.snow.clear()
    assert not world.people and not w.prefs["snowFriends"]


def check():
    app = QApplication([])
    errors = []
    sys.excepthook = lambda *args: (errors.append(args), sys.__excepthook__(*args))
    with tempfile.TemporaryDirectory(prefix="artas-shell-") as folder:
        root = Path(folder)
        os.environ["ARTAS_DATA_DIRECTORY"] = folder
        (root / "artas_config.json").write_text(
            '{"runtime_auto_download":false,"hide_on_blur":false,"tts_enabled":false,"privacy_mode":"local_only"}'
        )
        desktop = Desktop(app)
        b = desktop.bridge
        b.fatal.disconnect()
        b.fatal.connect(errors.append)
        b.error.connect(errors.append)
        b.start()

        def primary():
            click(app.activeModalWidget().findChild(QPushButton, "primary"))

        def timeout():
            if dialog := app.activeModalWidget():
                errors.append("Dialog timeout")
                dialog.reject()

        timer = QTimer(app, interval=7000)
        timer.timeout.connect(timeout)
        # A previous periodic timer could close the next dialog milliseconds after it opened.
        timer.setSingleShot(True)
        try:
            wait_until(lambda: desktop.window and b.state)
            w = desktop.window
            c = w.chat
            g = w.guidebar
            setup = {
                "enabled": True,
                "voice": "done",
                "runtime": "running",
                "name": "Whisper Tiny",
                "total": 30,
                "downloaded": 30,
                "runtimeTotal": 30,
                "runtimeDownloaded": 15,
            }
            g.apply(setup)
            g.clock.stop()
            assert g.active and g.isVisible() and not g.close_action.isVisible()
            assert g.progress.value() == 750
            g.apply(dict(setup, runtime="error"))
            assert g.retry.isVisible() and g.retry.isEnabled()
            g.apply(dict(setup, runtime="done"))
            assert g.offer.isVisible() and w.prefs["prepared"]
            click(g.next)
            for i, target in enumerate((c.composer, c.mic, c.model, w.caption.scheme)):
                QTest.qWait(240)
                assert w.tour.isVisible() and w.tour.step == i and w.tour.target is target
                assert not w.tour.area.intersects(w.tour.card.geometry().toRectF())
                if i == 0:
                    assert abs(w.snow.world.top - (w.tour.area.top() + 9)) < 1
                click(w.tour.next)
            assert not w.tour.isVisible() and not g.isVisible()
            w.collapse()
            wait_until(lambda: 0 < w.drawer.width() < w.rail.width())
            wait_until(lambda: not w.drawer.width())
            w.collapse()
            wait_until(lambda: 0 < w.drawer.width() < w.rail.width())
            wait_until(lambda: w.drawer.width() == w.rail.width())
            assert w.windowFlags() & Qt.FramelessWindowHint
            assert desktop.island.windowFlags() & Qt.WindowStaysOnTopHint
            assert desktop.island.windowFlags() & Qt.Tool
            assert not w.tray.icon().isNull()
            assert [a.text() for a in w.menu.actions() if not a.isSeparator()] == [
                "Открыть Artas",
                "Скрыть Artas",
                "Голосовая команда",
                "Остров и компаньон",
                "Выход",
            ]
            w.prefs.set("gif", "artas")
            assert not desktop.island.sticker.frame.isNull()
            w.prefs.set("gif", "")
            w.resize(1242, 825)
            QTest.qWait(240)
            assert c.composer.size().toTuple() == (700, 120), c.composer.size()
            snow_gestures(w)
            c.fill("Сколько времени?")
            click(c.send)
            wait_until(lambda: "get_datetime" in b.state["transcript"])
            wait_until(lambda: w.rail.history.count() == 1)
            assert c.composer.size().toTuple() == (844, 66), c.composer.size()
            old = b.state["chatId"]
            w.new_chat()
            wait_until(lambda: b.state["chatId"] != old)
            w.select(old)
            wait_until(lambda: b.state["chatId"] == old)
            w.private()
            wait_until(lambda: b.state["isMemoryIncognitoEnabled"])
            c.fill("Какое сейчас время?")
            click(c.send)
            wait_until(lambda: "get_datetime" in b.state["transcript"] and not b.state["isBusy"])
            w.private()
            wait_until(lambda: not b.state["isMemoryIncognitoEnabled"])
            assert not b.state["transcript"] and w.rail.history.count() == 1
            doc = root / "example.txt"
            doc.write_text("тест\n", encoding="utf-8")
            b.request = lambda name, opts: [str(doc)] if name == "pick" else None
            c.attachments.attach()
            wait_until(lambda: bool(b.state.get("attached")))

            def edit():
                dialog = app.activeModalWidget()
                if not dialog:
                    QTimer.singleShot(40, edit)
                    return
                timer.start()
                dialog.findChild(QPlainTextEdit).setPlainText("изменено")
                QTimer.singleShot(100, primary)
                primary()

            QTimer.singleShot(100, edit)
            click(c.attachments.edit)
            wait_until(lambda: doc.read_text("utf-8") == "изменено")
            click(c.attachments.remove)
            wait_until(lambda: not b.state.get("attached"))
            for key in [
                "directories",
                "settings",
                "commands",
                "island",
                "models",
                "voice",
                "privacy",
                "extensions",
            ]:
                page = w.go(key)
                for i in range(len(getattr(page, "pages", []))):
                    page.switch(i)
                    QTest.qWait(100)
                    assert page.horizontalScrollBar().maximum() == 0, key

            def draft():
                dialog = app.activeModalWidget()
                dialog.findChild(QLineEdit).setText("Проверка")
                dialog.findChild(QPlainTextEdit).setPlainText("Для тестов")
                primary()

            timer.start()
            QTimer.singleShot(100, draft)
            page.edit()
            wait_until(lambda: page.skills)
            page.change_skill(page.skills[0])
            wait_until(lambda: not page.skills[0]["enabled"])

            def add():
                dialog = app.activeModalWidget()
                for box in dialog.findChildren(QLineEdit):
                    if box.placeholderText() == "Идентификатор":
                        box.setText("test-server")
                    if "HTTPS" in box.placeholderText():
                        box.setText("https://example.invalid/mcp")
                dialog.findChild(QCheckBox).setChecked(False)
                primary()

            timer.start()
            QTimer.singleShot(100, add)
            page.add_server()
            wait_until(lambda: page.servers)
            assert not page.servers[0]["enabled"]
            w.resize(795, 596)
            page = w.go("island")
            for key in ("gif", "behavior", "window", "look"):
                click(page.tabs[key])
                QTest.qWait(240)
                assert page.horizontalScrollBar().maximum() == 0, key
                assert page.canvas.isVisible() == (key != "window")
            click(page.preview["music"])
            assert page.canvas.demo == "music"
            page.ensureWidgetVisible(page.interior)
            click(page.interior)
            wait_until(lambda: page.interior.popup and page.interior.popup.isVisible())
            QTest.keyClick(page.interior.popup, Qt.Key_End)
            QTest.keyClick(page.interior.popup, Qt.Key_Return)
            assert w.prefs["weather"] == "lights"
            page.verticalScrollBar().setValue(0)
            QTest.qWait(90)
            click(page.tabs["window"])
            QTest.qWait(240)
            assert page.current == "window"
            w.prefs.set("snowAnchor", "edge")
            assert page.snow_anchor.currentData() == "edge"
            click(page.options["theme"]["dusk"])
            assert w.prefs["theme"] == "dusk"
            click(page.custom_toggle)
            assert page.custom_panel.isVisible() and page.swatches["accent"].toolTip()
            QTest.qWait(250)
            w.go("settings")
            assert w.stack._transition.image.toImage().pixelColor(300, 12).lightness() < 128
            assert w.pages["settings"]._applied_theme == w.theme_sheet
            QTest.keyClick(w, Qt.Key_Escape)
            assert w.page in ("home", "chat")
            assert not errors, errors
        finally:
            desktop.close()
        assert b.process.exitCode() == 0
        print("Shell geometry, history, private chat, file review, settings, skills and MCP passed.")


if __name__ == "__main__":
    check()
