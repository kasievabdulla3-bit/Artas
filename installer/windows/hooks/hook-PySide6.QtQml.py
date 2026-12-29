"""Include only the QML modules used by Artas before DLL dependency resolution."""

from pathlib import Path

from PyInstaller.utils.hooks.qt import add_qt6_dependencies, pyside6_library_info

hiddenimports, binaries, datas = add_qt6_dependencies(__file__)
root = Path(pyside6_library_info.location["QmlImportsPath"])
for module in ("QtQuick", "QtQml", "QtQml/Models", "QtQml/WorkerScript"):
    destination = "PySide6/qml/" + module
    for entry in (root / module).iterdir():
        if entry.is_file():
            collection = binaries if entry.suffix == ".dll" else datas
            collection.append((str(entry), destination))
