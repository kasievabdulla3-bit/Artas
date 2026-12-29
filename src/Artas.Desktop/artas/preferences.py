from __future__ import annotations

import json
from pathlib import Path

from PySide6.QtCore import QIODevice, QObject, QSaveFile, QTimer, Signal
from PySide6.QtGui import QColor

from .companions import FACES, TRIMS
from .ornaments import WEATHER
from .theme import THEMES

DEFAULTS = {
    "face": "claude",
    "trim": "none",
    "weather": "none",
    "dock": "center",
    "kind": "island",
    "zoom": 100,
    "opacity": 100,
    "intensity": 75,
    "night": False,
    "music": True,
    "gaze": True,
    "fluid": True,
    "hover": True,
    "full": True,
    "sensors": True,
    "notify": True,
    "sleep": False,
    "background": "#11131b",
    "ink": "#f5f7ff",
    "accent": "#74d6ac",
    "excluded": [],
    "collapsed": False,
    "geometry": "",
    "hiddenPanes": [],
    "panels": "",
    "console": "",
    "welcome": True,
    "prepared": False,
    "autoUpdate": True,
    "keys": {},
    "theme": "frost",
    "custom": {},
    "radius": 16,
    "edge": False,
    "snow": True,
    "scene": True,
    "snowAnchor": "both",
    "snowFriends": [],
    "nickname": "",
    "gif": "",
    "behind": False,
    "pbehind": False,
    "cutout": False,
    "gx": 29,
    "gy": 0,
    "gs": 32,
    "px": 29,
    "py": 0,
    "ps": 32,
}
OPTIONS = {
    "theme": THEMES,
    "face": FACES,
    "trim": TRIMS,
    "weather": WEATHER,
    "dock": ("left", "center", "right"),
    "kind": ("island", "companion"),
    "snowAnchor": ("edge", "input", "both"),
}
RANGES = {
    "radius": (6, 26),
    "zoom": (85, 125),
    "opacity": (65, 100),
    "intensity": (0, 100),
    "gx": (-16, 46),
    "gy": (-20, 20),
    "gs": (16, 64),
    "px": (-16, 46),
    "py": (-20, 20),
    "ps": (16, 64),
}


class Preferences(QObject):
    changed = Signal(str)
    error = Signal(str)

    def __init__(self, path: Path | None = None):
        super().__init__()
        self.path = path
        self.values = {}
        self.pending = QTimer(self, singleShot=True, interval=180)
        self.pending.timeout.connect(self.flush)
        if path and path.is_file():
            try:
                data = json.loads(path.read_text(encoding="utf-8"))
                if isinstance(data, dict):
                    for key, value in data.items():
                        if self.valid(key, value):
                            self.values[key] = value
            except (OSError, ValueError):
                pass

    @staticmethod
    def valid(key, value):
        if key not in DEFAULTS or type(value) is not type(DEFAULTS[key]):
            return False
        if key == "keys":
            return all(isinstance(v, str) for v in value.values())
        if key in ("excluded", "hiddenPanes"):
            return all(isinstance(v, str) for v in value)
        if key in OPTIONS:
            return value in OPTIONS[key]
        if key in RANGES:
            lo, hi = RANGES[key]
            return lo <= value <= hi
        if key in ("background", "ink", "accent"):
            return len(value) == 7 and value.startswith("#") and QColor(value).isValid()
        return True

    def __getitem__(self, key):
        return self.values.get(key, DEFAULTS[key])

    def set(self, key, value):
        if self[key] == value or not self.valid(key, value):
            return
        self.values[key] = value
        if self.path:
            if key in RANGES:
                self.pending.start()
            else:
                self.flush()
        self.changed.emit(key)

    def flush(self):
        self.pending.stop()
        if self.path:
            try:
                self.path.parent.mkdir(parents=True, exist_ok=True)
                data = json.dumps(self.values, ensure_ascii=False).encode()
                target = QSaveFile(str(self.path))
                if (
                    not target.open(QIODevice.WriteOnly)
                    or target.write(data) != len(data)
                    or not target.commit()
                ):
                    raise OSError(target.errorString())
            except OSError:
                self.error.emit("Изменения действуют до выхода. Не удалось сохранить настройки.")
