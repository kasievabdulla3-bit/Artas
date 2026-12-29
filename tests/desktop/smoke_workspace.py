"""Round trip Qt → engine → disk and live Windows terminals, with a temporary profile."""

import os
import sys
import tempfile
from pathlib import Path

from artas.__main__ import Desktop
from artas.code_editor import LANGUAGES
from pygments.lexers import get_lexer_by_name
from PySide6.QtCore import Qt
from PySide6.QtGui import QTextCursor
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication
from smoke_engine import wait_until


def check_files(window, project):
    b = window.bridge
    folder = project / "sub"
    folder.mkdir()
    fn = folder / "тест.py"
    source = '# 🎉\r\nprint("пример")\r\n'
    fn.write_bytes(source.encode())
    (project / "README.md").write_text("# Test")
    b.request = lambda name, opts: [str(project)] if name == "pick" else None
    work = window.go("projects")
    work.folder()
    wait_until(lambda: len(work.files.items) == 3)
    work.files.find.setText("тест")
    QTest.keyClick(work.files.find, Qt.Key_Return)
    wait_until(lambda: work.current())
    e = work.current()
    cur = e.textCursor()
    cur.setPosition(5)
    cur.setPosition(10, QTextCursor.KeepAnchor)
    e.setTextCursor(cur)
    work.chat.attach()
    ref = work.chat.attached[e.path]
    assert source.encode("utf-16-le")[ref["start"] * 2 : ref["end"] * 2].decode("utf-16-le") == "print"
    work.chat.detach(e.path)
    assert e.search("пример")
    e.moveCursor(QTextCursor.End)
    e.insertPlainText("# ещё")
    assert e.dirty
    work.shortcut("save")
    wait_until(lambda: not work.busy)
    assert not e.dirty and fn.read_bytes() == (source + "# ещё").encode()
    work.files.create(False)
    work.files.inline.setText("подсказка.txt")
    work.files.commit()
    wait_until(lambda: len(work.docs) == 2)
    work.shortcut("close")
    wait_until(lambda: len(work.docs) == 1)
    assert (project / "подсказка.txt").is_file()
    fn.write_bytes(b"edited outside")
    e.insertPlainText("!")
    work.save()
    wait_until(lambda: not work.busy)
    assert e.dirty and fn.read_bytes() == b"edited outside"
    e.undo()
    work.reload()
    wait_until(lambda: e.toPlainText() == "edited outside")
    window.resize(810, 620)
    QTest.qWait(120)
    work.shortcut("find")
    assert work.files.isVisible() and work.chat.isHidden()
    window.resize(1242, 825)
    QTest.qWait(120)
    return work


def check_terminal(t):
    wait_until(lambda: t.new.isEnabled())
    for shell in ("cmd", "powershell"):
        idx = t.mode.findData(shell)
        assert idx >= 2
        t.mode.setCurrentIndex(idx)
        t.start()
        wait_until(lambda: t.stack.count() == 2)
        pane = t.stack.currentWidget()
        wait_until(lambda pane=pane: pane.after > 0)
        pane.write("echo ARTAS_CHECK_304\r")
        wait_until(lambda pane=pane: any(line.strip() == "ARTAS_CHECK_304" for line in pane.screen.display))
        pane.write("echo TAIL_812\r")
        pane.write("exit\r")
        wait_until(lambda pane=pane: pane.done)
        assert any(line.strip() == "TAIL_812" for line in pane.screen.display), pane.screen.display
        t.remove()
        assert not t.active()


def run():
    for lang in set(LANGUAGES.values()):
        get_lexer_by_name(lang)
    app = QApplication([])
    errors = []
    sys.excepthook = lambda *a: (errors.append(a), sys.__excepthook__(*a))
    with tempfile.TemporaryDirectory() as profile:
        os.environ["ARTAS_DATA_DIRECTORY"] = profile
        (Path(profile) / "artas_config.json").write_text(
            '{"runtime_auto_download":false,"hide_on_blur":false,"tts_enabled":false,"privacy_mode":"local_only"}'
        )
        project = Path(profile) / "пример"
        project.mkdir()
        desktop = Desktop(app)
        b = desktop.bridge
        b.fatal.disconnect()
        b.fatal.connect(errors.append)
        b.start()
        try:
            wait_until(lambda: desktop.window and b.state)
            w = desktop.window
            w.guide(4)
            w.resize(1242, 825)
            QTest.qWait(200)
            work = check_files(w, project)
            check_terminal(work.terminal)
            assert not errors, errors
        finally:
            desktop.close()
        assert b.process.exitCode() == 0
    print("Qt workspace, UTF-16 ranges, revision conflict, PowerShell and CMD output + exit OK")


if __name__ == "__main__":
    run()
