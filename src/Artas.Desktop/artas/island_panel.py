from __future__ import annotations

from PySide6.QtCore import QSignalBlocker, Qt, QTimer, Signal
from PySide6.QtWidgets import (
    QFrame,
    QLineEdit,
    QPlainTextEdit,
    QProgressBar,
    QSlider,
    QStackedWidget,
    QVBoxLayout,
)

from .appearance import Switch
from .controls import ModelPicker, arrange, button, effort_picker, label
from .motion import capture
from .music import Track
from .thread import Thread
from .widgets import Clip


def clock_label(seconds):
    m, s = divmod(max(0, int(seconds)), 60)
    if m >= 60:
        return f"{m // 60}:{m % 60:02}:{s:02}"
    return f"{m}:{s:02}"


class Timeline(QSlider):
    def mousePressEvent(self, event):
        if event.button() == Qt.LeftButton:
            self.setSliderDown(True)
            self.mouseMoveEvent(event)
        else:
            super().mousePressEvent(event)

    def mouseMoveEvent(self, event):
        if self.isSliderDown():
            width = max(1, self.width() - 14)
            self.setSliderPosition(round((event.position().x() - 7) * self.maximum() / width))
        else:
            super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        if self.isSliderDown() and event.button() == Qt.LeftButton:
            self.mouseMoveEvent(event)
            self.setSliderDown(False)
        else:
            super().mouseReleaseEvent(event)


class IslandPanel(QFrame):
    mainRequested = Signal(str)

    def __init__(self, bridge, prefs, player, parent):
        super().__init__(parent)
        self.bridge, self.prefs, self.player = bridge, prefs, player
        self.nav = []
        self.stack = QStackedWidget()
        self.pending = False
        self.transcript = ""
        self.command = QLineEdit()
        self.command.setMaxLength(2000)
        self.command.setPlaceholderText("Попросите Artas…")
        self.command.setAccessibleName("Команда")
        self.command.returnPressed.connect(self.submit)
        self.send = button("", self.submit, "up", tooltip="Отправить")
        self.send.setObjectName("primary")
        self.feed = Thread()
        self.feed.setAccessibleName("Текущий диалог")
        self.feed.edit.connect(self.edit)
        self.feed.repeat.connect(self.repeat)
        self.jobs = QPlainTextEdit()
        self.jobs.setReadOnly(True)
        self.jobs.setFrameStyle(QFrame.NoFrame)
        self.progress = QProgressBar()
        self.progress.setFixedHeight(4)
        self.progress.setTextVisible(False)
        self.add_page("Диалог", "chat", self.feed)
        self.add_page("Задачи", "tasks", arrange(self.progress, self.jobs, vertical=True))
        self.title = Clip("Музыка", "song")
        self.artist = Clip()
        self.title.setMinimumHeight(30)
        for widget in (self.title, self.artist):
            widget.value.setAlignment(Qt.AlignCenter)
        self.elapsed = label("0:00", "muted")
        self.length = label("0:00", "muted")
        self.scrub = Timeline(Qt.Horizontal)
        self.scrub.setAccessibleName("Положение в треке")
        self.scrub.setSingleStep(5)
        self.scrub.setPageStep(15)
        self.scrub.setTracking(False)
        self.scrub.sliderMoved.connect(lambda pos: self.elapsed.setText(clock_label(pos)))
        self.scrub.valueChanged.connect(self.seek)
        self.timeline = arrange(self.elapsed, (self.scrub, 1), self.length, gap=10)
        self.clock = QTimer(self, interval=500)
        self.clock.timeout.connect(self.position)
        self.current = Track()
        self.player_buttons = {}
        for key, symbol, hint in [
            ("previous", "previous", "Назад"),
            ("toggle", "play", "Пауза или воспроизведение"),
            ("next", "next", "Дальше"),
        ]:
            self.player_buttons[key] = button("", lambda k=key: player.request(k), symbol, tooltip=hint)
        self.add_page(
            "Плеер",
            "music",
            arrange(
                None,
                self.title,
                self.artist,
                self.timeline,
                arrange(None, *self.player_buttons.values(), None, gap=12),
                None,
                vertical=True,
            ),
        )
        player.changed.connect(self.track)
        player.failure.connect(self.artist.setText)
        self.track(player.track)
        switches = []
        self.checks = {}
        for key, title in [
            ("full", "Скрывать в полноэкранных приложениях"),
            ("sensors", "Нагрузка процессора и памяти"),
            ("notify", "Раскрывать при смене этапа"),
            ("sleep", "Сворачивать в полоску через 15 секунд"),
            ("gaze", "Персонаж следит за курсором"),
            ("music", "Реакция на музыку"),
        ]:
            check = Switch(title, compact=True)
            check.setChecked(prefs[key])
            check.toggled.connect(lambda value, k=key: prefs.set(k, value))
            switches.append(check)
            self.checks[key] = check
        prefs.changed.connect(self.preference)
        switches.append(button("Настроить внешний вид", lambda: self.mainRequested.emit("island"), "main"))
        self.add_page("Настройки", "settings", arrange(*switches, vertical=True, gap=3, margin=3))
        self.model = ModelPicker(bridge, prefs)
        self.effort = effort_picker(bridge)
        self.pause = button(
            "Пауза", lambda: bridge.send("resume" if bridge.state.get("canResume") else "pause")
        )
        self.stop = button(
            "Стоп", lambda: bridge.send("chat.stop" if bridge.state.get("responding") else "stop")
        )
        self.stop.setObjectName("danger")
        self.recent = button("Открыть файл", lambda: bridge.send("recent"))
        self.status = Clip()
        self.status.setMinimumWidth(0)
        self.status.setFixedHeight(18)
        self.decision = button("Проверить запрос", lambda: self.mainRequested.emit("chat"), "main")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(15, 0, 15, 14)
        layout.setSpacing(6)
        layout.addWidget(arrange(*self.nav, gap=2))
        layout.addWidget(self.stack, 1)
        layout.addWidget(self.status)
        layout.addWidget(arrange((self.model, 1), self.effort, self.recent, self.pause, self.stop))
        layout.addWidget(arrange((self.command, 1), self.send, self.decision))
        self.tab(0)
        self.setMinimumSize(0, 0)

    def preference(self, key):
        if key in self.checks:
            self.checks[key].setChecked(self.prefs[key])
        if key == "music":
            self.track(self.player.track)

    def edit(self, text):
        self.command.setText(text)
        self.command.setFocus()

    def repeat(self, text):
        if not self.command.text().strip():
            self.edit(text)
            self.submit()

    def add_page(self, title, symbol, page):
        index = self.stack.addWidget(page)
        b = button(title, lambda: self.tab(index), symbol)
        b.setCheckable(True)
        self.nav.append(b)

    def tab(self, index):
        reveal = capture(self.stack) if self.stack.currentIndex() != index else None
        self.stack.setCurrentIndex(index)
        if reveal:
            reveal()
        for i, b in enumerate(self.nav):
            b.setChecked(i == index)
        self.update_clock()
        if index == 0:
            self.command.setFocus()

    def update_clock(self):
        if self.timeline.isVisible() and self.current.playing:
            self.clock.start()
        else:
            self.clock.stop()
        self.position()

    def showEvent(self, event):
        self.update_clock()

    def hideEvent(self, event):
        self.clock.stop()

    def position(self):
        if not self.scrub.isSliderDown():
            position = self.current.elapsed()
            with QSignalBlocker(self.scrub):
                self.scrub.setValue(int(position))
            self.elapsed.setText(clock_label(position))

    def seek(self, seconds):
        if self.current.seek and self.current == self.player.track:
            self.player.request("seek", seconds)
            self.elapsed.setText(clock_label(seconds))

    def track(self, track: Track):
        from .controls import icon

        # A player can advance while the mouse is held. Cancel that gesture
        # without sending the old position to the new song.
        if self.scrub.isSliderDown() and (not track.seek or track.identity != self.current.identity):
            with QSignalBlocker(self.scrub):
                self.scrub.setSliderDown(False)
        self.current = track
        self.timeline.setVisible(bool(track.duration))
        self.length.setText(clock_label(track.duration))
        with QSignalBlocker(self.scrub):
            self.scrub.setRange(0, int(track.duration))
            self.scrub.setEnabled(track.seek)
        self.update_clock()
        self.title.setText(
            track.title or ("Плеер не активен" if self.prefs["music"] else "Музыка отключена")
        )
        self.artist.setText(
            track.artist
            or (
                "Запустите воспроизведение в Windows"
                if self.prefs["music"]
                else "Включите реакцию на музыку в настройках острова"
            )
        )
        self.player_buttons["toggle"].setIcon(icon("pause" if track.playing else "play"))
        for key, b in self.player_buttons.items():
            b.setEnabled(getattr(track, key))

    def apply_state(self, s):
        feed = s.get("transcript", "")[-24000:]
        if self.transcript != feed:
            self.transcript = feed
            self.feed.render(feed)
        plan = s.get("plan") or {}
        jobs = [plan.get("objective", "")]
        for i, step in enumerate(plan.get("steps", []), 1):
            prefix = "▶" if step.get("isCurrent") else str(i) + "."
            jobs.append(f"{prefix} {step.get('instruction', '')}   {step.get('statusText', '')}")
        queued = s.get("queue", [])
        if queued:
            jobs.extend(["", "Очередь", *queued])
        body = "\n".join(jobs).strip() or "Нет активных задач"
        if self.jobs.toPlainText() != body:
            self.jobs.setPlainText(body)
        self.progress.setVisible(bool(plan))
        self.progress.setValue(int(plan.get("progressValue", 0)))
        self.pause.setVisible(bool(s.get("canPause") or s.get("canResume")))
        self.pause.setText("Продолжить" if s.get("canResume") else "Пауза")
        self.stop.setVisible(bool(s.get("responding") or s.get("canStop")))
        self.decision.setVisible(bool(s.get("isConfirmationRequired")))
        self.send.setVisible(not s.get("isConfirmationRequired"))
        self.send.setEnabled(not self.pending and not s.get("responding"))
        self.recent.setVisible(bool(s.get("recent")) and not s.get("isBusy"))
        self.recent.setToolTip(s.get("recent") or "")
        self.effort.setCurrentIndex(s.get("effort") or 0)
        self.model.select_state(
            s.get("endpoint"), s.get("modelPathDraft") if s.get("routing") == "manual" else ""
        )
        detail = plan.get("progressText") or s.get("statusText") or ""
        self.status.setText(
            "" if detail.startswith("Введите команду.") else detail.splitlines()[0] if detail else ""
        )
        self.status.setVisible(bool(self.status.text))

    def submit(self):
        text = self.command.text().strip()
        s = self.bridge.state
        if not text or self.pending or s.get("responding") or s.get("isConfirmationRequired"):
            return
        self.pending = True
        self.send.setEnabled(False)
        self.command.clear()
        self.tab(0)

        def finish(_):
            self.pending = False
            self.send.setEnabled(True)

        def failed(message):
            finish(None)
            if not self.command.text():
                self.edit(text)
            self.status.setText(message)
            self.status.show()

        provider, path = self.model.currentData() or ("", "")
        self.bridge.send(
            "island.submit",
            finish,
            failed=failed,
            value=text,
            effort=self.effort.currentIndex(),
            provider=provider,
            path=path,
            context="",
        )
