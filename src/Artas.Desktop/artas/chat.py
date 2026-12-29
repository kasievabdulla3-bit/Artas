from __future__ import annotations

import time

from PySide6.QtCore import QPoint, QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPixmap, QTextCursor
from PySide6.QtWidgets import (
    QFrame,
    QListWidget,
    QSizePolicy,
    QVBoxLayout,
    QWidget,
)

from .attachments import Attachments
from .controls import ModelPicker, arrange, button, effort_picker, label
from .picker import Menu
from .scene import Scene
from .thread import Thread
from .widgets import Clip, Dialog, Prompt, field, flat, primary

QUICK = (
    ("Найти файл", "fileSearch", "найди файл "),
    ("Презентация", "slide", "создай презентацию на 6 слайдов на тему "),
    ("Перевод окна", "scan", "переведи экран на русский"),
    ("Запуск", "launch", "запусти "),
)


class Chat(QWidget):
    def __init__(self, host):
        super().__init__()
        self.host = host
        self.bridge, self.prefs = host.bridge, host.prefs
        self.home = True
        self.commands = []
        self.transcript = None
        self.last_voice = 0
        self.scene = Scene(self.prefs)
        self.greeting = label("", "title")
        self.greeting.setAlignment(Qt.AlignCenter)
        self.greeting.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
        self.thread_title = Clip("", "subtitle")
        self.thread = Thread(self.prefs)
        self.thread.edit.connect(self.fill)
        self.thread.repeat.connect(self.repeat)
        self.status = Clip()
        self.pause = button(
            "Пауза", lambda: self.bridge.send("resume" if self.bridge.state.get("canResume") else "pause")
        )
        self.stop = button(
            "Остановить",
            lambda: self.bridge.send("chat.stop" if self.bridge.state.get("responding") else "stop"),
            "stop",
        )
        self.stop.setObjectName("danger")
        self.recent = flat("Открыть результат", lambda: self.bridge.send("recent"), "main")
        self.feedback = arrange((self.status, 1), self.recent, self.pause, self.stop)
        self.composer = QFrame()
        self.composer.setObjectName("composer")
        self.prompt = Prompt("Что сделать на компьютере?")
        self.shadow_key = None
        self.prompt.setToolTip(
            "Enter отправляет сообщение · Shift+Enter добавляет строку · / открывает команды"
        )
        self.prompt.submitted.connect(self.submit)
        self.prompt.textChanged.connect(self.suggest)
        self.prompt.dismissed.connect(self.dismiss)
        self.prompt.navigate.connect(self.select)
        self.model = ModelPicker(self.bridge, self.prefs)
        self.model.setMaximumWidth(228)
        self.effort = effort_picker(self.bridge)
        self.plus = flat("", lambda: self.attachments.menu(), "plus", "Вложения, навыки и MCP")
        self.catalog = flat("", self.thinking, "think", "Обдумывание и усилие")
        self.catalog.setCheckable(True)
        self.effort.setParent(self)
        self.effort.hide()
        self.model.setObjectName("picker")
        self.model.currentTextChanged.connect(self.fit_model)
        self.mic = flat(
            "", self.voice, "mic", "Голосовая команда · с текстом или вложением включается диктовка"
        )
        self.mic.setCheckable(True)
        self.send = primary("", self.submit, "up")
        self.send.setToolTip("Отправить · Enter")
        self.send.setAccessibleName("Отправить")
        self.attachments = Attachments(self)
        self.voice_state = Clip()
        self.voice_state.setFixedHeight(24)
        self.tools = arrange(
            self.plus, self.catalog, (self.voice_state, 1), self.model, self.mic, self.send, gap=6
        )
        for w in (self.plus, self.catalog, self.mic):
            w.setFixedSize(38, 38)
        self.send.setFixedSize(40, 40)
        self.tools.setMinimumHeight(40)
        self.form = QVBoxLayout(self.composer)
        self.form.setSpacing(0)
        self.form.setContentsMargins(12, 12, 12, 12)
        self.form.addWidget(self.attachments)
        self.form.addWidget(self.prompt)
        self.form.addWidget(self.tools)
        self.quick = arrange(None, gap=10)
        for (t, sym, v), color in zip(QUICK, ("#265dc1", "#a2540d", "#117267", "#8453c4")):
            btn = button(t, lambda v=v: self.quick_fill(v), sym, color=color)
            btn.setProperty("intent", True)
            btn.setFixedHeight(39)
            self.quick.layout().addWidget(btn)
        self.quick.layout().addStretch()
        self.column = arrange(
            self.thread_title,
            (self.thread, 1),
            self.greeting,
            self.feedback,
            self.composer,
            self.quick,
            vertical=True,
            gap=0,
        )
        self.column.setMaximumWidth(838)
        self.column.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Preferred)
        self.room = QWidget()
        self.body = QVBoxLayout(self)
        self.body.setSpacing(0)
        self.body.setContentsMargins(0, 0, 0, 0)
        self.body.addWidget(self.scene, 5)
        self.content = arrange(None, (self.column, 999), None, margin=16, gap=0)
        self.body.addWidget(self.content)
        self.body.addWidget(self.room, 1)
        self.matches = QListWidget(self)
        self.matches.setObjectName("suggestions")
        self.matches.setFocusPolicy(Qt.NoFocus)
        self.matches.itemClicked.connect(lambda _: self.complete())
        self.matches.hide()
        self.prefs.changed.connect(self.theme)
        self.clock = QTimer(self, interval=60000)
        self.clock.timeout.connect(self.greet)
        self.clock.start()
        self.switch(True)
        self.bridge.send("init", self.set_commands)
        self.model.refresh()
        self.providers = None

    def theme(self, key):
        if key == "nickname":
            self.greet()

    def set_commands(self, commands):
        self.commands = commands or []

    def greet(self):
        h = time.localtime().tm_hour
        nick = self.prefs["nickname"].strip()
        title = (
            "Доброй ночи"
            if h < 5
            else "Доброе утро"
            if h < 12
            else "Добрый день"
            if h < 18
            else "Добрый вечер"
        )
        text = title + (", " + nick if nick else "")
        self.greeting.setText(
            self.greeting.fontMetrics().elidedText(text, Qt.ElideRight, max(self.width() - 60, 320))
        )
        self.greeting.setToolTip(text)

    def fit_model(self, *_):
        self.model.setFixedWidth(
            min(
                260 if self.home else 185,
                max(79, self.model.fontMetrics().horizontalAdvance(self.model.currentText()) + 48),
            )
        )

    def thinking(self):
        menu = Menu(self)
        for i in range(self.effort.count()):
            a = menu.addAction(self.effort.itemText(i))
            a.setData(i)
            a.setCheckable(True)
            a.setChecked(i == self.effort.currentIndex())
        a = menu.exec(self.catalog.mapToGlobal(self.catalog.rect().bottomLeft()))
        if a:
            self.bridge.send("choice", effort=a.data())
        menu.deleteLater()
        self.catalog.setChecked(self.effort.currentIndex() > 0)

    def switch(self, home):
        self.home = home
        for w in (self.greeting, self.scene, self.quick, self.room):
            w.setVisible(home)
        for w in (self.thread_title, self.feedback, self.thread):
            w.setVisible(not home)
        self.body.setStretch(1, 0 if home else 1)
        self.tools.layout().removeWidget(self.prompt)
        self.tools.layout().removeWidget(self.catalog)
        self.form.removeWidget(self.prompt)
        if home:
            self.tools.layout().insertWidget(1, self.catalog)
            self.form.insertWidget(1, self.prompt)
            self.voice_state.show()
        else:
            self.tools.layout().insertWidget(1, self.prompt, 1)
            self.tools.layout().insertWidget(4, self.catalog)
            self.voice_state.hide()
        self.prompt.show()
        self.resize_layout()
        self.dismiss()
        self.greet()
        if not home:
            QTimer.singleShot(0, self.thread.scroll_down)
        self.prompt.setFocus()

    def paintEvent(self, event):
        # The shadow never contains editable text. Cache just its rounded outline
        # and draw it outside the column, so snow and cursor blinks don't reblur the input.
        c = self.composer
        origin = c.mapTo(self, QPoint()) - QPoint(36, 28)
        key = (c.size(), self.prefs["radius"], self.devicePixelRatioF(), self.thread.dark)
        if self.shadow_key != key:
            self.shadow_key = key
            self.shadow = QPixmap(round((c.width() + 72) * key[2]), round((c.height() + 76) * key[2]))
            self.shadow.setDevicePixelRatio(key[2])
            self.shadow.fill(Qt.transparent)
            with QPainter(self.shadow) as image:
                image.setRenderHint(QPainter.Antialiasing)
                image.setPen(Qt.NoPen)
                base = QRectF(36, 36, c.width(), c.height())
                for spread in range(31, -4, -1):
                    alpha = 1 if spread < 5 or spread % 2 == 0 else 0
                    image.setBrush(QColor(0, 0, 0, alpha * 2) if key[3] else QColor(22, 43, 70, alpha))
                    radius = key[1] + 6 + spread
                    image.drawRoundedRect(base.adjusted(-spread, -spread, spread, spread), radius, radius)
        with QPainter(self) as painter:
            painter.drawPixmap(origin, self.shadow)

    def resize_layout(self):
        h = self.height()
        short = h <= 630
        self.fit_model()
        self.quick.setStyleSheet(
            "QPushButton{font-size:12px;padding:3px 7px;}" if self.width() < 660 else ""
        )
        self.quick.setVisible(self.home and self.width() >= 560 and h >= 440)
        self.scene.setFixedHeight(round(min(192, h * 0.30) if short else min(465, h * 0.38)))
        if self.home:
            self.column.setMaximumWidth(min(700, round(self.width() * 0.87)))
            self.greeting.setFixedHeight(34 if short else 45)
            self.greeting.setStyleSheet(
                "font:700 "
                + str(27 if short else max(27, min(round(self.host.width() * 0.03), 39)))
                + 'px "Manrope"; letter-spacing:-1px;'
            )
            self.content.layout().setContentsMargins(12, 6 if short else min(round(h * 0.02), 28), 12, 0)
            self.column.layout().setSpacing(14 if short else 24)
            self.greeting.setFixedHeight(34 if short else 51)
            self.form.setSpacing(4 if short else 14)
            self.form.setContentsMargins(12, 8 if short else 12, 12, 8 if short else 12)
        else:
            self.column.setMaximumWidth(844)
            self.thread_title.setFixedHeight(25)
            self.content.layout().setContentsMargins(24, 18, 24, 24)
            self.column.layout().setSpacing(6)
            self.form.setContentsMargins(12, 12, 12, 12)
            self.form.setSpacing(4)
        self.feedback.layout().setContentsMargins(0, 0, 0, 0 if self.home else 9)
        self.prompt.fit()

    def resizeEvent(self, e):
        self.greet()
        self.resize_layout()
        if self.prompt.suggesting:
            self.locate()

    def locate(self):
        p = self.composer.mapTo(self, self.composer.rect().topLeft())
        height = min(max(36, p.y() - 8), self.matches.count() * 37 + 10)
        self.matches.setGeometry(p.x(), p.y() - height - 4, self.composer.width(), height)

    def suggest(self):
        text = self.prompt.toPlainText().strip().casefold()
        prefix = text.removeprefix("/")
        if not text.startswith("/") and len(prefix) < 3:
            return self.dismiss()
        self.filtered = [
            c
            for c in self.commands
            if c["command"].casefold().startswith(prefix) and c["command"].casefold() != prefix
        ][:4]
        if not self.filtered:
            return self.dismiss()
        self.matches.clear()
        for c in self.filtered:
            self.matches.addItem(c["command"] + "    ·    " + c["description"])
        self.prompt.suggesting = True
        self.locate()
        self.matches.show()
        self.matches.raise_()

    def dismiss(self):
        self.matches.hide()
        self.prompt.suggesting = False

    def select(self, delta):
        n = self.matches.currentRow()
        self.matches.setCurrentRow(
            (n + delta) % self.matches.count() if n >= 0 else (0 if delta > 0 else self.matches.count() - 1)
        )

    def complete(self):
        if self.matches.currentRow() >= 0:
            self.fill(self.filtered[self.matches.currentRow()]["command"])

    def search(self):
        d = Dialog(self.host, "Команды", 680)
        d.resize(680, 520)
        query = field("Найти команду или действие")
        results = QListWidget()
        results.setWordWrap(True)

        def search(text):
            results.clear()
            for c in self.commands:
                title = c["command"] + "\n" + c["description"]
                if text.casefold() in title.casefold():
                    results.addItem(title)
            results.setCurrentRow(0)

        def choose(*_):
            if item := results.currentItem():
                d.accept()
                self.fill(item.text().split("\n", 1)[0])

        search("")
        query.textChanged.connect(search)
        query.returnPressed.connect(choose)
        results.itemActivated.connect(choose)
        results.itemClicked.connect(choose)
        d.add(query, results)
        query.setFocus()
        d.exec()

    def quick_fill(self, text):
        if self.prompt.toPlainText().strip():
            return self.host.notice("Сначала отправьте или очистите черновик.")
        self.fill(text)

    def fill(self, text):
        if self.host.page not in ("home", "chat"):
            self.host.go("chat")
        self.prompt.setPlainText(text)
        self.prompt.moveCursor(QTextCursor.End)
        self.prompt.setFocus()
        self.dismiss()

    def reset(self):
        self.prompt.clear()
        self.attachments.files = []
        self.attachments.refresh()

    def repeat(self, text):
        if self.prompt.toPlainText().strip() or self.attachments.entries or self.bridge.state.get("isBusy"):
            return self.host.notice("Проверьте черновик, вложения и текущую задачу.")
        self.fill(text)
        self.submit()

    def voice(self):
        dictate = bool(self.prompt.toPlainText().strip() or self.attachments.entries)
        self.bridge.send("dictate" if dictate else "mic", value="main")

    def submit(self):
        if self.prompt.suggesting and self.matches.currentRow() >= 0:
            return self.complete()
        s = self.bridge.state
        if s.get("isConfirmationRequired") or s.get("responding"):
            return
        text = self.prompt.toPlainText().strip()
        if not text:
            return
        if len(text) > 2000:
            return self.host.notice("Сократите запрос до 2 000 символов или прикрепите файл.")
        files = self.attachments.files
        fresh = self.home and not s.get("attached") and bool(s.get("transcript")) and not s.get("isBusy")
        provider = (self.model.currentData() or ("", ""))[0]
        self.reset()
        self.host.go("chat")

        def failed(message):
            self.attachments.files = files + self.attachments.files
            self.attachments.refresh()
            if not self.prompt.toPlainText():
                self.fill(text)
            self.host.notice(message)

        self.bridge.send(
            "chat.answer" if files or s.get("attached") or provider else "submit",
            failed=failed,
            provider=provider,
            effort=self.effort.currentIndex(),
            fresh=fresh,
            value=text,
            context="\n\n".join(n + "\n" + t for n, t, skill in files if not skill),
            skills="\n".join(t for _, t, skill in files if skill),
        )

    def apply_state(self, s):
        feed = s.get("transcript") or ""
        if self.transcript != feed:
            if feed and self.transcript is not None and self.isVisible() and self.home:
                self.host.go("chat")
            self.transcript = feed
            self.thread.render(feed)
        self.status.setText("Готовлю ответ…" if s.get("responding") else s.get("statusText"))
        self.recent.setVisible(bool(s.get("recent")) and not s.get("isBusy"))
        self.recent.setToolTip(s.get("recent") or "")
        self.pause.setVisible(bool(s.get("canPause") or s.get("canResume")))
        self.pause.setText("Продолжить" if s.get("canResume") else "Пауза")
        self.stop.setVisible(bool(s.get("canStop") or s.get("responding")))
        self.send.setEnabled(not s.get("responding") and not s.get("isConfirmationRequired"))
        self.mic.setChecked(s.get("phase") == "Recording")
        self.voice_state.setText(
            s.get("voiceInputStateText")
            if s.get("phase") in ("Recording", "Transcribing", "Preparing", "Error")
            else ""
        )
        self.effort.setCurrentIndex(s.get("effort", 0))
        self.catalog.setChecked(bool(s.get("effort")))
        providers = (
            s.get("providers"),
            s.get("deepSeekEnabledDraft"),
            s.get("deepSeek"),
            s.get("isApiOnlyEnabled"),
        )
        if self.providers != providers:
            self.providers = providers
            self.model.refresh()
        self.model.select_state(
            s.get("endpoint"), s.get("modelPathDraft") if s.get("routing") == "manual" else ""
        )
        self.attachments.refresh()
        voice = s.get("dictation") or {}
        if voice.get("id") and voice["id"] != self.last_voice:
            self.last_voice = voice["id"]
            self.bridge.send("dictation.ack", id=self.last_voice)
            if voice.get("target") == "project":
                self.host.go("projects").dictate(voice["text"])
            else:
                self.fill((self.prompt.toPlainText() + " " + voice["text"]).strip())
