"""Verify the frozen bundle with a disposable profile. No API credentials, downloads or model calls."""

import os
import sys
import tempfile
from pathlib import Path

from PySide6.QtCore import QTimer
from PySide6.QtWidgets import QApplication

from .__main__ import Desktop
from .scene import ASSETS
from .storage import application_root, configure


def check():
    with tempfile.TemporaryDirectory(dir=application_root(), prefix=".artas-test-") as tmp:
        configure(Path(tmp))
        # Qt holds mapped .qmlc files until process exit on Windows. The test
        # removes its private directory while QApplication is still alive.
        os.environ["QML_DISABLE_DISK_CACHE"] = "1"
        app = QApplication([])
        (Path(tmp) / "artas_config.json").write_text(
            '{"runtime_auto_download":false,"hide_on_blur":false,"tts_enabled":false,"privacy_mode":"local_only"}'
        )
        desktop = Desktop(app)
        engine = desktop.bridge
        errors = []

        def fail(*args):
            errors.append(str(args[0]))
            app.exit(1)

        sys.excepthook = lambda kind, exc, tb: fail(exc)
        engine.fatal.disconnect()
        engine.fatal.connect(fail)
        engine.error.connect(fail)
        steps = iter(
            [
                "home",
                "projects",
                "directories",
                "island",
                "voice",
                "models",
                "privacy",
                "commands",
                "extensions",
                "settings",
                "home",
            ]
        )

        def next_page():
            key = next(steps, None)
            if key:
                window = desktop.window
                window.guide(4)
                window.go(key)
                QTimer.singleShot(170, next_page)
            else:
                engine.send("submit", lambda _: QTimer.singleShot(450, verify), value="Сколько времени?")

        def verify():
            if "get_datetime" not in engine.state.get("transcript", ""):
                return fail("clock")
            app.exit(0)

        def ready(state):
            engine.stateChanged.disconnect(ready)
            if desktop.window.prefs.path != Path(tmp) / "desktop-ui.json":
                return fail("Engine did not use the isolated profile")
            from pygments.lexers import get_lexer_by_name
            from PySide6.QtMultimedia import QMediaPlayer

            if not QMediaPlayer(desktop.window).isAvailable():
                return fail("Multimedia")
            from winrt.windows.media.control import (
                GlobalSystemMediaTransportControlsSessionManager,
            )

            from .code_editor import LANGUAGES, file_icon

            if not GlobalSystemMediaTransportControlsSessionManager or not desktop.window:
                return fail("desktop")
            for lang in set(LANGUAGES.values()):
                get_lexer_by_name(lang)
            for name in (
                "artas.png",
                "Artas_idle_transparent.gif",
                "valley.svg",
                "Inter_400Regular.ttf",
                "Manrope_700Bold.ttf",
                "files.json",
                "vscode-icons-license.txt",
                "down-dark.svg",
                "down-light.svg",
                "pinterest.png",
            ):
                if not (ASSETS / name).is_file():
                    return fail(name)
            from .release_info import VERSION, public_key, version_number

            version_number(VERSION)
            public_key()
            from .picker import Picker, item

            picker = Picker(desktop.window, [item("Artas")], desktop.window.pos())
            picker.show()
            if picker.panel.property("current") != 0 or picker.view.grabFramebuffer().isNull():
                return fail("Qt Quick selector")
            picker.hide()
            desktop.window.prefs.set("gif", "artas")
            if file_icon("demo.py").isNull() or desktop.island.sticker.frame.isNull():
                return fail("Qt assets")
            QTimer.singleShot(50, next_page)

        engine.stateChanged.connect(ready)
        QTimer.singleShot(30000, lambda: fail("timeout"))
        QTimer.singleShot(0, engine.start)
        result = app.exec()
        if errors and sys.stderr:
            print(errors, file=sys.stderr)
        return result or int(bool(errors))
