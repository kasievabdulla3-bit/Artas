"""Launch Qt and the real desktop engine against a fresh profile. Run on Windows."""

import os
import tempfile
import time

from artas.engine import Engine
from artas.island import Island
from artas.music import MediaSession
from artas.preferences import Preferences
from PySide6.QtCore import Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication


def wait_until(check, timeout=15):
    until = time.monotonic() + timeout
    while not check() and time.monotonic() < until:
        QTest.qWait(20)
    if not check():
        raise TimeoutError("No matching desktop event")


def run():
    app = QApplication([])
    app.setQuitOnLastWindowClosed(False)
    errors = []
    with tempfile.TemporaryDirectory(prefix="artas-qt-check-") as profile:
        os.environ["ARTAS_DATA_DIRECTORY"] = profile
        from pathlib import Path

        (Path(profile) / "artas_config.json").write_text(
            '{"runtime_auto_download":false,"tts_enabled":false,"privacy_mode":"local_only"}'
        )
        bridge = Engine()
        prefs = Preferences()
        prefs.set("trim", "lights")
        island = Island(bridge, prefs, MediaSession())
        bridge.error.connect(errors.append)
        bridge.fatal.connect(errors.append)
        bridge.start()
        try:
            wait_until(lambda: bool(bridge.state))
            if not bridge.state["companionEnabled"]:
                bridge.send("island", value=True)
            wait_until(island.isVisible)
            QTest.mouseClick(island, Qt.LeftButton, pos=island._actor.center().toPoint())
            wait_until(island.panel.isVisible)
            wait_until(lambda: island.panel.model.count() > 0)
            for request, answer in [
                ("Сколько времени?", "get_datetime"),
                ("Джарвис, можешь создать папку?", "как назвать папку"),
                ("отмена", "Отменено"),
            ]:
                island.panel.command.setText(request)
                QTest.keyClick(island.panel.command, Qt.Key_Return)
                wait_until(
                    lambda answer=answer: (
                        answer in bridge.state.get("transcript", "") and not island.panel.pending
                    )
                )
            QTest.keyClick(island.panel.command, Qt.Key_Escape)
            wait_until(lambda: island.mode == "rest")
            assert not errors, errors
        finally:
            island.watch.stop()
            island.timer.stop()
            island.player.enable(False)
            bridge.close()
        assert bridge.process.exitCode() == 0
        print("Qt → engine → Qt, voice-style request, follow-up, cancellation, Escape, clean exit: OK")


if __name__ == "__main__":
    run()
