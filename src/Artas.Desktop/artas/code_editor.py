"""Plain text editor. Qt cursor positions and .NET strings both count UTF-16 units."""

from __future__ import annotations

import json
from functools import lru_cache
from pathlib import Path, PureWindowsPath

from pygments.lexers import get_lexer_by_name
from pygments.token import Comment, Generic, Keyword, Name, Number, String
from PySide6.QtCore import Qt
from PySide6.QtGui import (
    QColor,
    QIcon,
    QPainter,
    QPixmap,
    QSyntaxHighlighter,
    QTextCursor,
    QTextDocument,
)
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import QPlainTextEdit, QWidget

from .controls import icon
from .theme import dark, palette

LANGUAGES = {
    suffix: lang
    for lang, suffixes in {
        "python": "py pyw pyi",
        "csharp": "cs csx",
        "xml": "xml xaml axaml csproj fsproj config svg",
        "javascript": "js mjs cjs jsx",
        "typescript": "ts cts mts tsx",
        "css": "css",
        "html": "htm html vue svelte",
        "cpp": "cpp cxx hpp cc",
        "c": "c h",
        "go": "go",
        "rust": "rs",
        "java": "java",
        "kotlin": "kt kts",
        "ruby": "rb",
        "php": "php",
        "json": "json jsonc json5 ipynb",
        "shell": "sh zsh bash",
        "bat": "bat cmd",
        "yaml": "yaml yml",
        "toml": "toml",
        "sql": "sql",
        "diff": "patch diff",
        "markdown": "md mdx markdown",
        "powershell": "ps1 psm1",
        "lua": "lua",
        "ini": "ini cfg",
    }.items()
    for suffix in suffixes.split()
}


@lru_cache(maxsize=1)
def file_icons():
    data = json.loads(Path(__file__).with_name("assets").joinpath("files.json").read_text("utf8"))
    lookup = {}
    for ext, body in data.items():
        pix = QPixmap(48, 48)
        pix.fill(Qt.transparent)
        svg = f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32">{body}</svg>'
        with QPainter(pix) as p:
            QSvgRenderer(svg.encode()).render(p)
        item = QIcon(pix)
        for key in ext.split():
            lookup[key] = item
    return lookup, icon("file", "#8492aa")


def file_icon(path):
    lookup, other = file_icons()
    leaf = PureWindowsPath(path).name.lower()
    return lookup.get(leaf, lookup.get(leaf.split(".")[-1], other))


def units(text):
    return len(text.encode("utf-16-le")) // 2


class Highlight(QSyntaxHighlighter):
    def __init__(self, document, language, prefs):
        super().__init__(document)
        self.lexer = get_lexer_by_name(language, stripnl=False, ensurenl=False)
        self.prefs = prefs
        self.recolor()
        if prefs is not None:
            prefs.changed.connect(self.recolor)

    def recolor(self, key="theme"):
        if key not in ("theme", "custom"):
            return
        colors = (
            ["#9ca8bb", "#dca3ff", "#a3dfae", "#ffbc84", "#8acaff", "#f795ab"]
            if self.prefs is None or dark(self.prefs)
            else ["#707e91", "#873fc2", "#18774b", "#a04609", "#045fb4", "#b12546"]
        )
        self.styles = [
            (token, QColor(colors[n]))
            for token, n in (
                (Comment, 0),
                (Keyword, 1),
                (Name.Tag, 1),
                (String, 2),
                (Number, 3),
                (Name.Function, 4),
                (Name.Class, 4),
                (Name.Builtin, 4),
                (Generic.Inserted, 2),
                (Generic.Deleted, 5),
                (Generic.Subheading, 4),
            )
        ]
        self.rehighlight()

    def highlightBlock(self, text):
        if not text or len(text) > 3000:
            return
        start = 0
        for _, token, value in self.lexer.get_tokens_unprocessed(text):
            length = units(value)
            for family, color in self.styles:
                if token in family:
                    self.setFormat(start, length, color)
                    break
            start += length


class Gutter(QWidget):
    def paintEvent(self, event):
        e = self.parent()
        block = e.firstVisibleBlock()
        with QPainter(self) as p:
            p.setFont(e.font())
            p.setPen(QColor(palette(e.prefs)["dim"]))
            while block.isValid():
                top = round(e.blockBoundingGeometry(block).translated(e.contentOffset()).top())
                if top > event.rect().bottom():
                    break
                if block.isVisible():
                    p.drawText(
                        0,
                        top,
                        self.width() - 9,
                        e.fontMetrics().height(),
                        Qt.AlignRight | Qt.AlignVCenter,
                        str(block.blockNumber() + 1),
                    )
                block = block.next()


class CodeEditor(QPlainTextEdit):
    def __init__(self, path, doc, prefs):
        super().__init__()
        self.path, self.prefs = path, prefs
        self.setAccessibleName(path)
        self.setLineWrapMode(QPlainTextEdit.NoWrap)
        self.setStyleSheet('QPlainTextEdit {font:14px "Consolas";border:none;border-radius:0;padding:2px;}')
        self.setTabStopDistance(self.fontMetrics().horizontalAdvance(" ") * 4)
        self.gutter = Gutter(self)
        self.updateRequest.connect(self.gutter_update)
        self.blockCountChanged.connect(self.measure)
        self.language = LANGUAGES.get(path.lower().split(".")[-1])
        self.syntax = None
        self.load(doc)

    def measure(self, *_):
        width = 18 + self.fontMetrics().horizontalAdvance("9") * len(str(self.blockCount()))
        self.setViewportMargins(width, 0, 0, 0)
        self.gutter.setGeometry(0, self.viewport().y(), width, self.viewport().height())

    def resizeEvent(self, event):
        super().resizeEvent(event)
        self.measure()

    def gutter_update(self, rect, delta):
        if delta:
            self.gutter.scroll(0, delta)
        else:
            self.gutter.update(0, rect.y(), self.gutter.width(), rect.height())

    def load(self, doc):
        self.original = doc["text"]
        self.eol = "\r\n" if "\r\n" in self.original else "\r" if "\r" in self.original else "\n"
        self.reason = doc.get("editReason")
        self.setReadOnly(not doc["editable"])
        previous = self.textCursor().position()
        scroll = self.verticalScrollBar().value()
        self.setPlainText(self.original)
        cur = self.textCursor()
        cur.setPosition(min(previous, self.document().characterCount() - 1))
        self.setTextCursor(cur)
        self.verticalScrollBar().setValue(scroll)
        if self.language and not self.syntax and len(self.original) < 250000:
            self.syntax = Highlight(self.document(), self.language, self.prefs)
        self.measure()

    def value(self):
        return self.document().toRawText().replace("\u2029", self.eol)

    @property
    def dirty(self):
        return self.document().isModified()

    def attachment(self):
        if self.dirty:
            raise ValueError("Сохраните изменения перед прикреплением.")
        result = {"path": self.path}
        cur = self.textCursor()
        if cur.hasSelection():
            # Match the exact CR/LF widths on disk, including mixed line endings.
            start = cur.selectionStart()
            end = cur.selectionEnd()
            delta = start_offset = 0
            pos = 0
            for line in self.original.splitlines(keepends=True):
                pos += units(line) - int(line.endswith("\r\n"))
                if pos > end:
                    break
                if line.endswith("\r\n"):
                    delta += 1
                    if pos <= start:
                        start_offset = delta
            result.update(start=start + start_offset, end=end + delta)
            if result["end"] - result["start"] > 4000:
                raise ValueError("Выделите до 4000 символов.")
        return result

    def search(self, text, backwards=False):
        if not text:
            return False
        flag = QTextDocument.FindBackward if backwards else QTextDocument.FindFlags()
        if self.find(text, flag):
            return True
        old = self.textCursor()
        self.moveCursor(QTextCursor.End if backwards else QTextCursor.Start)
        if self.find(text, flag):
            return True
        self.setTextCursor(old)
        return False

    def keyPressEvent(self, event):
        c = self.textCursor()
        if not self.isReadOnly() and not c.hasSelection() and event.modifiers() == Qt.NoModifier:
            if event.key() == Qt.Key_Tab:
                c.insertText(" " * (4 - c.positionInBlock() % 4))
                return
            if event.key() in (Qt.Key_Return, Qt.Key_Enter):
                line = c.block().text()
                prefix = line[: len(line) - len(line.lstrip())]
                if c.atBlockEnd() and line.rstrip().endswith(("{", ":", "[")):
                    prefix += "    "
                c.insertText("\n" + prefix)
                return
        super().keyPressEvent(event)
