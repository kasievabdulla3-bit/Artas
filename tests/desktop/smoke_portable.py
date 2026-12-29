"""Run the real desktop entry point with a synthetic old profile and an unrelated working directory."""

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path
from unittest.mock import patch

from artas import __main__ as desktop
from PySide6.QtCore import QTimer


def run_desktop(work):
    root = Path(work) / "Приложение с пробелами"
    root.mkdir()
    roaming = Path(work) / "Roaming"
    legacy = roaming / "artas"
    legacy.mkdir(parents=True)
    config = json.dumps(
        {
            "runtime_auto_download": False,
            "hide_on_blur": False,
            "tts_enabled": False,
            "privacy_mode": "local_only",
        }
    )
    (legacy / "artas_config.json").write_text(config, encoding="utf-8")
    (legacy / "desktop-ui.json").write_bytes(b'{"welcome":false,"prepared":true}')
    env = {
        "APPDATA": str(roaming),
        "LOCALAPPDATA": str(Path(work) / "Local"),
        "ARTAS_DATA_DIRECTORY": str(Path(work) / "ignored"),
    }
    seen = []

    class InspectDesktop(desktop.Desktop):
        def ready(self, directory):
            seen.append(directory)
            super().ready(directory)
            self.window.prefs.set("snow", False)
            QTimer.singleShot(800, lambda: self.app.exit(0))

        def fatal(self, text):
            seen.append(text)
            self.app.exit(1)

    with (
        patch.dict(os.environ, env),
        patch.object(desktop, "application_root", return_value=root),
        patch.object(desktop, "Desktop", InspectDesktop),
    ):
        code = desktop.main()
    assert code == 0 and seen == [root / "data"], seen

    assert (legacy / "artas_config.json").read_text(encoding="utf-8") == config
    assert (legacy / "desktop-ui.json").read_bytes() == b'{"welcome":false,"prepared":true}'


def check():
    # Wait for the process to release its memory-mapped QML files before cleanup.
    with tempfile.TemporaryDirectory(prefix="artas-portable-") as work:
        root = Path(work) / "Приложение с пробелами"
        subprocess.run(
            [sys.executable, "-B", str(Path(__file__).resolve()), work], cwd=work, timeout=45, check=True
        )
        ui = json.loads((root / "data/desktop-ui.json").read_text(encoding="utf-8"))
        assert ui["snow"] is False
        assert ui["prepared"] is True
        assert sorted(f.name for f in (Path(work) / "Roaming/artas").iterdir()) == [
            "artas_config.json",
            "desktop-ui.json",
        ]
        assert (root / "models").is_dir()
        assert not (Path(work) / "ignored").exists()
        assert not (Path(work) / "Local/Artas").exists()
        assert not list(root.glob(".artas-import-*"))
        print("Portable profile import, engine handshake, Qt settings and cache isolation OK")


if __name__ == "__main__":
    if len(sys.argv) == 1:
        check()
    else:
        run_desktop(sys.argv[1])
