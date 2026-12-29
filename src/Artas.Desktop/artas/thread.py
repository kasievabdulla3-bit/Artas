"""Native conversation view. Untrusted transcript content never opens links or resources."""

from __future__ import annotations

import re

from PySide6.QtCore import Qt, QTimer, Signal
from PySide6.QtGui import QImage, QTextDocument, QTextOption
from PySide6.QtWidgets import (
    QApplication,
    QFrame,
    QScrollArea,
    QSizePolicy,
    QTextBrowser,
    QVBoxLayout,
    QWidget,
)

from .controls import arrange, button, label
from .theme import dark

FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})")
CLEAN = re.compile(r"^\[Success\] [a-z_]+: ", re.MULTILINE)


def messages(text):
    blocks = []
    fence = ""
    offset = start = 0
    for line in text.split("\n"):
        if not fence and line.startswith("> ") and offset >= 2 and text[offset - 2 : offset] == "\n\n":
            blocks.append(text[start : offset - 2])
            start = offset
        match = FENCE.match(line)
        if match:
            marker = match[1]
            if not fence:
                fence = marker
            elif marker.startswith(fence) and line.strip() == marker:
                fence = ""
        offset += len(line) + 1
    blocks.append(text[start:])
    for block in blocks:
        if block.startswith("> "):
            q, _, block = block[2:].partition("\n\n")
            if q:
                yield True, q
        if block:
            yield False, block


def sections(text):
    code = None
    acc = []
    for line in text.split("\n"):
        marker = FENCE.match(line)
        if code is None and marker:
            if acc:
                yield None, "\n".join(acc).strip()
            code = (marker[1], line[marker.end() :].strip().partition(" ")[0].lower()[:32])
            acc = []
        elif code and marker and marker[1].startswith(code[0]) and line.strip() == marker[1]:
            yield code[1], "\n".join(acc)
            code = None
            acc = []
        else:
            acc.append(line)
    if acc:
        yield (code[1] if code else None), "\n".join(acc)


class SafeText(QTextBrowser):
    def __init__(self, text, markdown=False, code=False):
        super().__init__()
        self.setOpenExternalLinks(False)
        self.setOpenLinks(False)
        self.setAcceptDrops(False)
        self.setFrameStyle(QFrame.NoFrame)
        self.setVerticalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.setWordWrapMode(QTextOption.WrapAtWordBoundaryOrAnywhere)
        self.setStyleSheet("background:transparent; border:0; padding:0")
        self.document().setDocumentMargin(1)
        if markdown:
            md = QTextDocument.MarkdownFeature
            self.document().setMarkdown(text, md.MarkdownDialectGitHub | md.MarkdownNoHTML)
        else:
            self.setPlainText(text)
        if code:
            self.setStyleSheet(self.styleSheet() + ";font:14px Consolas;")
        self.document().documentLayout().documentSizeChanged.connect(self.fit)
        self.fit()
        self.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Fixed)

    def loadResource(self, kind, url):
        return QImage()

    def fit(self, *_):
        self.setFixedHeight(max(20, int(self.document().size().height()) + 3))


class Thread(QScrollArea):
    edit = Signal(str)
    repeat = Signal(str)

    def __init__(self, prefs=None):
        super().__init__()
        self.prefs = prefs
        self.setFrameStyle(QFrame.NoFrame)
        self.setWidgetResizable(True)
        self.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.setObjectName("thread")
        self.setStyleSheet(
            "QScrollArea#thread, QScrollArea#thread > QWidget > QWidget {background:transparent;}"
            'QPushButton[meta="true"] {border:0;min-height:20px;padding:1px 5px;background:transparent;}'
            'QPushButton[meta="true"]:hover {background:rgba(132,157,200,40);}'
        )
        self.body = QWidget()
        self.rows = QVBoxLayout(self.body)
        self.rows.setContentsMargins(4, 5, 4, 5)
        self.rows.setSpacing(10)
        self.empty = label("Попросите Artas выполнить команду\nили нажмите микрофон", "muted")
        self.empty.setAlignment(Qt.AlignCenter)
        self.rows.addWidget(self.empty, 1)
        self.rows.addStretch()
        self.setWidget(self.body)
        self.items = []

    @property
    def dark(self):
        # The island uses a permanent dark surface, independent of the main window.
        return self.prefs is None or dark(self.prefs)

    def snippet(self, text, lang):
        view = SafeText(text, code=True)
        if lang and len(text) <= 40_000:
            from .code_editor import LANGUAGES, Highlight

            # Never resolve an arbitrary lexer or module from a model response.
            aliases = {"c#": "csharp", "c++": "cpp", "ps": "powershell", "pwsh": "powershell"}
            language = LANGUAGES.get(lang, aliases.get(lang, lang))
            if language in LANGUAGES.values():
                view.highlight = Highlight(view.document(), language, self.prefs)
        return view

    def render(self, text):
        bar = self.verticalScrollBar()
        follow = not self.items or bar.maximum() - bar.value() < 45
        blocks = list(messages(text))
        self.empty.setVisible(not blocks)
        keep = 0
        for key, row in self.items:
            if keep >= len(blocks) or blocks[keep] != key:
                break
            keep += 1
        for _, w in self.items[keep:]:
            self.rows.removeWidget(w)
            w.hide()
            w.deleteLater()
        del self.items[keep:]
        for key in blocks[keep:]:
            row = self.bubble(*key)
            self.rows.insertWidget(self.rows.count() - 1, row)
            self.items.append((key, row))
        if follow:
            QTimer.singleShot(0, self.scroll_down)

    def scroll_down(self):
        bar = self.verticalScrollBar()
        bar.setValue(bar.maximum())

    def bubble(self, user, text):
        def tool(symbol, hint, fn):
            b = button("", fn, symbol, tooltip=hint, color="#a5b6d2" if self.dark else "#546982")
            b.setProperty("meta", True)
            b.setIconSize(b.iconSize() * 0.81)
            return b

        def copy(value):
            return tool("copy", "Копировать", lambda: QApplication.clipboard().setText(value))

        content = []
        if user:
            content.append(SafeText(text))
        elif re.match(r"^\[(Success|Failed|Blocked|Skipped|Cancelled|RequiresConfirmation)\]", text):
            text = CLEAN.sub("", text)
            content.append(SafeText(text))
        else:
            for lang, part in sections(text):
                if lang is None:
                    if part.strip():
                        content.append(SafeText(part, markdown=True))
                else:
                    code = arrange(
                        arrange(label(lang or "Код", "muted"), None, copy(part)),
                        self.snippet(part, lang),
                        vertical=True,
                        margin=8,
                    )
                    code.setObjectName("source")
                    code.setStyleSheet(
                        "QWidget#source {background:rgba(110,140,188,28);border-radius:8px;}"
                    )
                    content.append(code)
        tools = [copy(text)]
        if user:
            tools.extend(
                [
                    tool("settings", "Изменить запрос", lambda: self.edit.emit(text)),
                    tool("refresh", "Отправить заново", lambda: self.repeat.emit(text)),
                ]
            )
        metadata = arrange(*([None] + tools if user else tools + [None]), gap=1)
        metadata.setFixedHeight(25)
        card = arrange(*content, metadata, vertical=True, gap=2, margin=9 if user else 3)
        card.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Maximum)
        if user:
            card.setObjectName("request")
            card.setStyleSheet("QWidget#request {background:rgba(110,147,212,45);border-radius:14px;}")
            return arrange((QWidget(), 1), (card, 4))
        return card
