"""Portable profile for both a checkout and an installed/frozen desktop."""

from __future__ import annotations

import json
import os
import shutil
import stat
import sys
import tempfile
from pathlib import Path


def application_root():
    if getattr(sys, "frozen", False):
        return Path(sys.executable).resolve().parent
    return Path(__file__).resolve().parents[3]


def legacy_profile():
    roaming = os.environ.get("APPDATA")
    if os.name == "nt" and roaming and Path(roaming).is_absolute():
        return Path(roaming) / "artas"
    return None


def _linked(entry):
    return entry.is_symlink() or bool(
        getattr(entry.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
    )


def _check_tree(folder, names):
    # Never follow junctions out of the user's old profile.
    for name in names:
        entry = Path(folder) / name
        if _linked(entry):
            raise OSError(f"Ссылка в старом профиле Artas. Проверьте путь {entry}")
    return []


def _rebase(value, old, new):
    if isinstance(value, dict):
        return {key: _rebase(v, old, new) for key, v in value.items()}
    if isinstance(value, list):
        return [_rebase(v, old, new) for v in value]
    if isinstance(value, str) and Path(value).is_absolute() and Path(value).is_relative_to(old):
        return str(new / Path(value).relative_to(old))
    return value


def migrate_profile(old, target):
    """Import once, publishing a complete profile atomically. Never merge two profiles."""
    if target.exists() or old is None or not old.is_dir():
        return False
    if not any(
        (old / file).is_file() for file in ("artas_config.json", "desktop-ui.json", "voice_center.json")
    ):
        return False
    if _linked(old) or target.resolve().is_relative_to(old.resolve()):
        raise OSError("Проверьте расположение старого профиля Artas.")
    with tempfile.TemporaryDirectory(dir=target.parent, prefix=".artas-import-") as work:
        staging = Path(work) / "profile"
        shutil.copytree(old, staging, ignore=_check_tree)
        for file in (
            "artas_config.json",
            "desktop-model-folders.json",
            "model_registry.json",
            "voice_center.json",
            "piper_voices.json",
        ):
            path = staging / file
            if not path.is_file():
                continue
            try:
                contents = json.loads(path.read_text(encoding="utf-8-sig"))
            except (ValueError, RecursionError):
                continue  # The engine has its own recovery path for damaged configuration.
            updated = _rebase(contents, old, target)
            if updated != contents:
                path.write_text(json.dumps(updated, ensure_ascii=False, indent=2), encoding="utf-8")
        try:
            staging.rename(target)
        except FileExistsError:
            if not target.is_dir():
                raise
            return False
    return True


def prepare(root, old=None):
    """No fallback to a global directory when a portable installation is read-only."""
    data = root / "data"
    models = root / "models"
    for folder in (data, models):
        if folder.is_symlink() or (folder.exists() and _linked(folder)):
            raise OSError(f"Папка Artas должна находиться внутри приложения. Проверьте {folder}")
    migrate_profile(old, data)
    for folder in (data, models):
        folder.mkdir(exist_ok=True)
        with tempfile.TemporaryFile(dir=folder):
            pass
    return data


def configure(data):
    """Set Qt paths before constructing QApplication or a QML engine."""
    cache = data / "cache"
    os.environ["ARTAS_DATA_DIRECTORY"] = str(data)
    os.environ["QML_DISK_CACHE_PATH"] = str(cache / "qml")
    os.environ["QSG_RHI_DISABLE_DISK_CACHE"] = "1"
    os.environ["QT_SHADER_CACHE_DIR"] = str(cache / "shaders")
    os.environ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = str(cache / "dotnet")
