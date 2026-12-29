"""Bundle the Qt Widgets application with embedded Qt Quick controls and local resources."""
from importlib.metadata import distributions
from pathlib import Path
import sys
from PyInstaller.utils.hooks import collect_submodules

client = Path(SPECPATH).parents[1] / "src" / "Artas.Desktop"
assets = client / "artas" / "assets"
data = [(str(assets), "artas/assets"), (str(assets.parent / "qml"), "artas/qml")]
for dist in distributions():
    name = dist.metadata["Name"]
    if name.lower().startswith(("pyside6", "shiboken6", "pygments", "cryptography", "cffi", "pyte", "wcwidth", "winrt-")):
        for path in dist.files or []:
            if "license" in str(path).lower() and path.locate().is_file():
                data.append((str(path.locate()), "licenses/" + name))
license_file = Path(sys.base_prefix) / "LICENSE.txt"
if license_file.is_file():
    data.append((str(license_file), "licenses/python"))

a = Analysis(
    [str(client / "launcher.py")],
    pathex=[str(client)],
    hookspath=[str(Path(SPECPATH) / 'hooks')],
    datas=data,
    hiddenimports=collect_submodules("winrt"),
    # Pillow converts the app icon at build time. Images at runtime use Qt.
    excludes=["PIL", "PySide6.QtWebEngineCore", "PySide6.QtWebEngineWidgets"],
)

unused = {
    "qtvirtualkeyboardplugin.dll", "qt6virtualkeyboard.dll",
    "qpdf.dll", "qt6pdf.dll", "opengl32sw.dll",
}


def used(entry):
    path = Path(entry[0])
    key = path.as_posix().lower()
    if key.endswith(".qm"):
        return key.endswith("_ru.qm")
    return path.name.lower() not in unused


a.binaries = [entry for entry in a.binaries if used(entry)]
a.datas = [entry for entry in a.datas if used(entry)]
exe = EXE(
    PYZ(a.pure), a.scripts, [], exclude_binaries=True, name="Artas",
    console=False, upx=False, icon=str(assets / "Artas_idle_transparent.gif"),
)
coll = COLLECT(exe, a.binaries, a.datas, name="Artas", upx=False)
