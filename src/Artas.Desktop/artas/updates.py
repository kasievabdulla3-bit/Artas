"""Download verified releases in the background. Install only on a clean exit."""

import hashlib
import os
import subprocess
import sys
import tempfile
import threading
import urllib.error
import urllib.request
from http.client import HTTPException
from pathlib import Path
from urllib.parse import urlsplit

from cryptography.exceptions import InvalidSignature
from PySide6.QtCore import QObject, QTimer, Signal

from .release_info import CHANNEL, VERSION, Release, public_key, version_number

BASE = f"https://github.com/{CHANNEL}/releases"
HOSTS = {"github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"}
INVALID = (InvalidSignature, ValueError, TypeError, RecursionError)


class GithubRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        dest = urlsplit(newurl)
        if dest.scheme != "https" or dest.netloc not in HOSTS:
            raise ValueError("Untrusted update redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def fetch(url):
    request = urllib.request.Request(url, headers={"User-Agent": f"Artas-Desktop/{VERSION}"})
    return urllib.request.build_opener(GithubRedirect()).open(request, timeout=30)


def newer(release):
    return version_number(release.version) > version_number(VERSION)


def cached(folder, key):
    with (folder / "release.json").open("rb") as f:
        release = Release.parse(f.read(4097), key)
    if not newer(release):
        # Only remove files named by the verified manifest once the upgrade succeeded.
        (folder / release.filename).unlink(missing_ok=True)
        (folder / "release.json").unlink(missing_ok=True)
        return None
    release.verify_file(folder / release.filename)
    return release


def download(folder, key, report, get=fetch):
    with get(BASE + "/latest/download/release.json") as response:
        raw = response.read(4097)
    release = Release.parse(raw, key)
    if not newer(release):
        return None
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    url = f"{BASE}/download/v{release.version}/{release.filename}"
    digest = hashlib.sha256()
    size = 0
    last = -1
    with tempfile.TemporaryDirectory(dir=folder) as temp:
        setup = Path(temp) / release.filename
        manifest = Path(temp) / "release.json"
        with setup.open("xb") as file, get(url) as response:
            while chunk := response.read(512 * 1024):
                size += len(chunk)
                if size > release.size:
                    raise ValueError("Oversized download")
                file.write(chunk)
                digest.update(chunk)
                percent = size * 100 // release.size
                if percent != last:
                    last = percent
                    report(f"Загружаю Artas {release.version}  ·  {percent}%")
        if size != release.size or digest.hexdigest() != release.sha256:
            raise ValueError("Download failed verification")
        manifest.write_bytes(raw)
        setup.replace(folder / release.filename)
        manifest.replace(folder / manifest.name)
    return release


def install(folder, target, restart):
    release = cached(folder, public_key())
    if not release:
        raise ValueError("Stale release")
    command = [
        str(folder / release.filename),
        "/VERYSILENT",
        "/SUPPRESSMSGBOXES",
        "/NORESTART",
        "/NOCLOSEAPPLICATIONS",
        "/NORESTARTAPPLICATIONS",
        f"/DIR={target}",
        f"/ARTASWAIT={os.getpid()}",
        f"/ARTASRESTART={int(restart)}",
        f"/LOG={folder / 'install.log'}",
    ]
    return subprocess.Popen(
        command, cwd=folder, close_fds=True, env={**os.environ, "PYINSTALLER_RESET_ENVIRONMENT": "1"}
    )


class Updates(QObject):
    changed = Signal()
    progress = Signal(str)
    finished = Signal(str, object)

    def __init__(self, host):
        super().__init__(host)
        self.host = host
        self.target = Path(sys.executable).parent
        self.available = (
            getattr(sys, "frozen", False)
            and "--self-test" not in sys.argv
            and (self.target / "Artas.install.ini").is_file()
            and host.prefs.path is not None
        )
        self.status = (
            "Проверка обновлений через GitHub Releases."
            if self.available
            else "Автообновление доступно в установленной версии Artas."
        )
        self.busy = False
        self.pending = None
        self.install_on_exit = False
        self.restart = False
        self.progress.connect(self.describe)
        self.finished.connect(self.done)
        if self.available:
            self.folder = host.prefs.path.parent / "updates"
            self.timer = QTimer(self, interval=6 * 3600 * 1000)
            self.timer.timeout.connect(self.automatic)
            self.timer.start()
            QTimer.singleShot(12000, self.automatic)

    def automatic(self):
        if self.host.prefs["autoUpdate"] and not self.pending:
            self.check()

    def describe(self, text):
        self.status = text
        self.changed.emit()

    def check(self):
        if self.busy or not self.available:
            return
        if self.pending:
            if self.host.guidebar.active:
                self.describe("Дождитесь загрузки голосовых компонентов, затем перезапустите Artas.")
                return
            self.host.quit(restart=True)
            return
        self.busy = True
        self.describe("Проверяю обновления…")
        threading.Thread(target=self.worker, daemon=True).start()

    def worker(self):
        message = "Установлена последняя версия."
        release = None
        try:
            key = public_key()
            try:
                release = cached(self.folder, key)
            except (OSError, *INVALID):
                pass
            if release is None:
                release = download(self.folder, key, self.progress.emit)
        except urllib.error.HTTPError as ex:
            message = (
                "В канале пока нет доступных выпусков."
                if ex.code == 404
                else f"GitHub не ответил на запрос обновления ({ex.code})."
            )
        except INVALID:
            message = "Файлы обновления не прошли проверку. Установка отменена."
        except (OSError, HTTPException):
            message = "Не удалось получить обновление. Проверьте подключение и свободное место."
        try:
            self.finished.emit(message, release)
        except RuntimeError:
            pass  # The application has exited.

    def done(self, message, release):
        self.busy = False
        self.pending = release
        if release:
            message = f"Artas {release.version} готов к установке."
            if self.host.prefs["autoUpdate"]:
                message += " Обновление установится при выходе."
            self.host.notice(message)
        self.describe(message)

    def launch(self):
        if self.install_on_exit and self.pending:
            try:
                install(self.folder, self.target, self.restart)
            except (OSError, *INVALID):
                from PySide6.QtWidgets import QMessageBox

                QMessageBox.warning(
                    None,
                    "Artas",
                    "Не удалось проверить или запустить обновление. Текущая версия сохранена.",
                )
