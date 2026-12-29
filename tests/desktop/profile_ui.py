"""Exercise the actual UI against an isolated, local-only engine for qmlprofiler."""

import json
import os
import sys
import tempfile
import time
from pathlib import Path
from statistics import median, quantiles

from artas.__main__ import Desktop
from artas.music import Track
from PySide6.QtCore import QEvent, QEventLoop, QObject, Qt, QTimer
from PySide6.QtQml import QQmlDebuggingEnabler
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication


class PaintClock(QObject):
    def __init__(self):
        super().__init__()
        self.ticks = []

    def eventFilter(self, obj, event):
        if event.type() == QEvent.Paint:
            self.ticks.append(time.perf_counter_ns())
        return False

    def summary(self):
        steps = [(b - a) / 1e6 for a, b in zip(self.ticks, self.ticks[1:])]
        if len(steps) < 2:
            return {"intervals": len(steps)}
        cuts = quantiles(steps, n=100, method="inclusive")
        return {
            "intervals": len(steps),
            "p50": round(median(steps), 2),
            "p95": round(cuts[94], 2),
            "p99": round(cuts[98], 2),
            "max": round(max(steps), 2),
            "over33": sum(x > 33 for x in steps),
        }


def settle(ms):
    loop = QEventLoop()
    QTimer.singleShot(ms, loop.quit)
    loop.exec()


def exercise(desktop):
    window, island = desktop.window, desktop.island
    window.guide(4)
    window.resize(1242, 825)
    island.player.enable(False)
    island.player.enable = lambda _: None
    if not desktop.bridge.state.get("companionEnabled"):
        desktop.bridge.send("island", value=True)
    settle(250)
    page = window.go("island")
    settle(420)
    for button in [page.preview["voice"], page.preview["music"], page.options["face"]["deep"]]:
        QTest.mousePress(button, Qt.LeftButton)
        settle(90)
        QTest.mouseRelease(button, Qt.LeftButton)
        settle(245)
    for box in (page.interior, page.exterior):
        QTest.mouseClick(box, Qt.LeftButton)
        settle(290)
        popup = box.popup
        assert popup and popup.isVisible()
        QTest.keyClick(popup, Qt.Key_Down)
        QTest.keyClick(popup, Qt.Key_Return)
        settle(180)
    QTest.mouseClick(page.tabs["window"], Qt.LeftButton)
    settle(360)
    for button in [page.options["theme"]["dusk"], page.tabs["look"]]:
        QTest.mouseClick(button, Qt.LeftButton)
        settle(360)
    window.go("home")
    settle(420)
    island.buttons["pin"].setChecked(True)
    island.player._publish(
        Track("Тест", "Демо", True, True, True, True, "demo", 0, 230, 92, time.time(), 1, True)
    )
    island.audio = 0.56
    island.panel.tab(2)
    window.prefs.set("weather", "leaves")
    window.prefs.set("trim", "lights")
    settle(400)
    assert island.isVisible()
    for mode in ("open", "rest", "open", "rest"):
        clock = PaintClock()
        island.installEventFilter(clock)
        island.change(mode)
        settle(410)
        island.removeEventFilter(clock)
        print(mode, json.dumps(clock.summary()), flush=True)
    island.tuck()
    settle(450)
    island.wake()
    settle(420)


def main():
    if any(arg.startswith("-qmljsdebugger=") for arg in sys.argv):
        QQmlDebuggingEnabler.enableDebugging(True)
    app = QApplication(sys.argv)
    with tempfile.TemporaryDirectory(prefix="artas-qt-profile-") as tmp:
        os.environ["ARTAS_DATA_DIRECTORY"] = tmp
        (Path(tmp) / "artas_config.json").write_text(
            json.dumps(
                {
                    "runtime_auto_download": False,
                    "hide_on_blur": False,
                    "tts_enabled": False,
                    "privacy_mode": "local_only",
                }
            )
        )
        desktop = Desktop(app)
        failed = []

        def check(state):
            desktop.bridge.stateChanged.disconnect(check)
            QTimer.singleShot(0, run)

        def run():
            try:
                exercise(desktop)
            except (AssertionError, RuntimeError, ValueError, AttributeError):
                sys.excepthook(*sys.exc_info())
                failed.append(True)
            finally:
                desktop.window.quit()

        desktop.bridge.stateChanged.connect(check)
        QTimer.singleShot(0, desktop.bridge.start)
        result = app.exec()
        return result or int(bool(failed))


if __name__ == "__main__":
    sys.exit(main())
