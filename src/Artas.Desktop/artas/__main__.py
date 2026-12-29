from __future__ import annotations

import sys

from PySide6.QtCore import QDir, QLibraryInfo, QTimer, QTranslator
from PySide6.QtGui import QFontDatabase, QIcon, QPixmap
from PySide6.QtWidgets import QApplication, QMessageBox

from .engine import Engine
from .island import Island
from .music import MediaSession
from .preferences import Preferences
from .scene import ASSETS
from .shell import Shell
from .storage import application_root, configure, legacy_profile, prepare


class Desktop:
    def __init__(self, app):
        self.app = app
        QDir.addSearchPath("artas", str(ASSETS))
        for path in ASSETS.glob("*.ttf"):
            QFontDatabase.addApplicationFont(str(path))
        app.setQuitOnLastWindowClosed(False)
        app.setApplicationName("Artas")
        app.setWindowIcon(QIcon(QPixmap(str(ASSETS / "Artas_idle_transparent.gif")).copy(77, 40, 332, 332)))
        self.translation = QTranslator(app)
        if self.translation.load("qtbase_ru", QLibraryInfo.path(QLibraryInfo.TranslationsPath)):
            app.installTranslator(self.translation)
        self.bridge = Engine(app)
        self.window = None
        self.bridge.ready.connect(self.ready)
        self.bridge.fatal.connect(self.fatal)
        self.bridge.activated.connect(app.quit)
        app.aboutToQuit.connect(self.close)

    def ready(self, directory):
        prefs = Preferences(directory / "desktop-ui.json")
        self.island = Island(self.bridge, prefs, MediaSession())
        self.window = Shell(self.bridge, prefs, self.island)
        if (
            "--autostart" not in sys.argv
            or not prefs["prepared"]
            or not self.window.tray.isSystemTrayAvailable()
        ):
            self.window.reveal()

    def fatal(self, text):
        QMessageBox.critical(None, "Artas", text)
        self.app.exit(1)

    def close(self):
        if self.window:
            self.window.shutdown()
            self.island.watch.stop()
            self.island.timer.stop()
            self.island.player.enable(False)
            self.island.hide()
        self.bridge.close()
        if self.window:
            self.window.updates.launch()


def main():
    try:
        configure(prepare(application_root(), legacy_profile()))
    except (OSError, ValueError) as exc:
        app = QApplication(sys.argv)
        QMessageBox.critical(
            None,
            "Artas",
            "Не удалось открыть профиль рядом с Artas. "
            "Выберите папку с правом записи и проверьте свободное место.\n" + str(exc),
        )
        return 1
    app = QApplication(sys.argv)
    desktop = Desktop(app)
    QTimer.singleShot(0, desktop.bridge.start)
    return app.exec()


if __name__ == "__main__":
    sys.exit(main())
