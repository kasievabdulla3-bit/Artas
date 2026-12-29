"""First-run progress and an in-window keyboard-accessible walkthrough."""

from PySide6.QtCore import QEvent, QPoint, QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QPainter, QPainterPath, QPen
from PySide6.QtWidgets import QFrame, QProgressBar, QVBoxLayout, QWidget

from .controls import arrange, button, label
from .motion import channel, motion
from .theme import palette
from .widgets import flat, primary, wrap


class Welcome(QFrame):
    def __init__(self, host):
        super().__init__()
        self.host = host
        self.setObjectName("card")
        self.title = label("Знакомство с Artas", "subtitle")
        self.info = wrap("Покажу, как давать команды, выбирать модель и настраивать остров.")
        self.status = wrap("", "muted")
        self.progress = QProgressBar()
        self.progress.setObjectName("setupProgress")
        self.progress.setAccessibleName("Загрузка Whisper и llama.cpp")
        self.progress.setTextVisible(False)
        self.progress.setFixedHeight(6)
        self.progress.setRange(0, 1000)
        self.next = primary("Знакомство", lambda: host.guide(0))
        self.offer = button("Выбрать модель", self.models)
        self.retry = button("Повторить", lambda: self.poll(True), "refresh")
        self.close_action = flat("", self.dismiss, "close", "Закрыть подсказку")
        self.clock = QTimer(self, singleShot=True, interval=470)
        self.clock.timeout.connect(self.poll)
        self.dismissed = not host.prefs["welcome"]
        self.active = False
        self.checks = 0
        content = arrange(self.title, self.info, self.progress, self.status, vertical=True, gap=5)
        box = QVBoxLayout(self)
        box.setContentsMargins(17, 10, 12, 10)
        box.addWidget(arrange((content, 1), self.retry, self.offer, self.next, self.close_action, gap=10))
        for w in (self.retry, self.status, self.progress, self.offer):
            w.hide()
        self.setVisible(not self.dismissed)

    def poll(self, retry=False):
        self.retry.setEnabled(False)
        self.host.bridge.send("setup.retry" if retry else "setup.status", self.apply, failed=self.failed)

    def failed(self, _):
        self.title.setText("Нет связи с ядром")
        self.retry.setEnabled(True)
        self.retry.show()

    def dismiss(self):
        self.dismissed = True
        self.host.prefs.set("welcome", False)
        if not self.active:
            self.hide()
        self.next.hide()

    def models(self):
        self.dismiss()
        self.host.go("models").switch(0)

    def apply(self, data):
        if not data or not data.get("enabled"):
            return
        voice, runtime = data["voice"], data["runtime"]
        running = "running" in (voice, runtime)
        error = "error" in (voice, runtime)
        self.active = running
        self.checks += 1
        if (
            running
            and self.host.prefs["prepared"]
            and self.dismissed
            and self.checks <= 3
            and not self.isVisible()
        ):
            self.clock.start()
            return
        self.close_action.setVisible(not running)
        self.next.setVisible(not self.dismissed)
        self.retry.setEnabled(not running)
        self.retry.setVisible(error and not running)
        self.offer.setVisible(not running and not error)
        self.progress.setVisible(running)
        self.status.setVisible(running or error)
        total = data["total"]
        current = data["downloaded"]
        size = data.get("runtimeTotal", 0)
        done = size if runtime == "done" else data.get("runtimeDownloaded", 0)
        self.progress.setValue(min(999, round(1000 * (current + done) / max(1, total + size))))
        states = {"done": "готово", "error": "ошибка", "running": "загрузка…"}
        whisper = (
            f"{current / 1048576:.1f} из {total / 1048576:.1f} МБ" if voice == "running" else states[voice]
        )
        llama = states[runtime]
        if runtime == "running" and size:
            llama = f"{done / 1048576:.1f} из {size / 1048576:.1f} МБ" if done < size else "установка…"
        self.status.setText(f"{data['name']}  ·  {whisper}       llama.cpp  ·  {llama}")
        self.status.setToolTip(data.get("message") or data.get("runtimeMessage") or "")
        if running:
            self.title.setText("Подготавливаю голос и локальный запуск")
            self.info.setText(
                "Whisper распознаёт речь на компьютере. llama.cpp запускает выбранную вами языковую модель."
            )
            self.clock.start()
        elif error:
            self.title.setText("Подготовка не завершена")
            self.info.setText(
                "Проверьте подключение и свободное место. Текстовыми командами уже можно пользоваться."
            )
        else:
            self.dismissed = self.dismissed and self.host.prefs["prepared"]
            self.next.setVisible(not self.dismissed)
            self.host.prefs.set("prepared", True)
            self.title.setText("Голос готов. Добавим языковую модель?")
            self.info.setText(
                "Для бесед и сложных запросов можно скачать модель на ПК или подключить API. Простые команды уже доступны."
            )
        self.setVisible(running or error or not self.dismissed)
        if self.host.tour.isVisible():
            QTimer.singleShot(0, self.host.tour.place)


class Tour(QWidget):
    def __init__(self, host):
        super().__init__(host)
        self.host = host
        self.target = None
        self.step = -1
        self.area = QRectF()
        self.card = QFrame(self)
        self.card.setObjectName("card")
        self.card.setFixedWidth(366)
        self.count = label("", "muted")
        self.title = label("", "subtitle")
        self.copy = wrap("", "")
        self.close_action = flat("", self.finish, "close", "Закончить знакомство · Esc")
        self.next = primary("Далее", self.advance)
        self.back = button("Назад", lambda: self.show_step(self.step - 1), "back")
        self.models = button("Выбрать модель", self.choose)
        layout = QVBoxLayout(self.card)
        layout.setContentsMargins(20, 14, 20, 18)
        layout.setSpacing(10)
        layout.addWidget(arrange(self.count, None, self.close_action))
        layout.addWidget(self.title)
        layout.addWidget(self.copy)
        layout.addWidget(arrange(self.back, None, self.models, self.next))
        self.focus = channel(self, self.draw_step)
        self.host.installEventFilter(self)
        self.hide()

    def eventFilter(self, obj, event):
        if event.type() == QEvent.Resize and self.isVisible():
            self.setGeometry(self.host.rect())
            QTimer.singleShot(0, self.place)
        return False

    def choose(self):
        self.finish()
        self.host.go("models").switch(0)

    def advance(self):
        self.show_step(self.step + 1)

    def finish(self):
        self.hide()
        self.host.chat.prompt.setFocus()

    def focusNextPrevChild(self, forward):
        if not self.isVisible():
            return super().focusNextPrevChild(forward)
        buttons = [b for b in (self.close_action, self.back, self.models, self.next) if b.isVisible()]
        current = next((i for i, b in enumerate(buttons) if b.hasFocus()), 0)
        buttons[(current + (1 if forward else -1)) % len(buttons)].setFocus()
        return True

    def keyPressEvent(self, event):
        if event.key() == Qt.Key_Escape:
            self.finish()
        elif event.key() in (Qt.Key_Right, Qt.Key_Return, Qt.Key_Enter):
            self.advance()
        elif event.key() == Qt.Key_Left and self.step:
            self.show_step(self.step - 1)
        else:
            super().keyPressEvent(event)

    def show_step(self, n):
        if n >= 4:
            self.finish()
            return
        h = self.host
        h.guidebar.dismiss()
        if n == 0:
            h.go("home")
        chat = h.chat
        self.step = n
        self.target, title, text = (
            (
                chat.composer,
                "Команды и сообщения",
                "Напишите «Открой калькулятор» или «Найди отчёт на рабочем столе». Нажмите Enter для отправки. Через «+» добавляйте файлы.",
            ),
            (
                chat.mic,
                "Голос и диктовка",
                "Нажмите микрофон и произнесите команду. Если в поле уже есть текст, Artas дополнит его под диктовку.",
            ),
            (
                chat.model,
                "Локальная модель или API",
                "Здесь выбирают, кто ответит на сложный запрос. Для работы без интернета скачайте модель в каталоге. Загружать её сейчас необязательно.",
            ),
            (
                h.caption.scheme,
                "Настройте Artas под себя",
                "Палитра открывает темы и настройки острова. Снежинка рядом включает снег. Проведите по сугробу, чтобы скатать снежок.",
            ),
        )[n]
        self.count.setText(f"Знакомство с Artas    ·    {n + 1} из 4")
        self.title.setText(title)
        self.copy.setText(text)
        self.back.setVisible(n > 0)
        self.models.setVisible(n == 2)
        self.next.setText("Готово" if n == 3 else "Далее")
        h.style_region(self.card)
        self.setGeometry(h.rect())
        self.show()
        self.raise_()
        self.next.setFocus()
        self.focus.seek(0)
        self.place()
        QTimer.singleShot(0, self.place)
        self.focus.travel(1, 205 if motion().enabled else 0)

    def place(self):
        if not self.isVisible():
            return
        # Dismissing the setup banner moves the composer while the guide pauses snowfall.
        if self.host.snow.isVisible():
            self.host.snow.fit()
            self.host.snow.update()
        pt = self.target.mapTo(self.host, QPoint())
        rect = QRectF(pt, self.target.size()).adjusted(-6, -6, 6, 6)
        self.area = rect
        self.card.layout().activate()
        height = max(
            self.card.minimumSizeHint().height(), self.card.layout().heightForWidth(self.card.width())
        )
        self.card.resize(self.card.width(), height)
        self.draw_step()

    def draw_step(self):
        t = self.focus.property("value")
        r = self.area
        x = min(self.width() - self.card.width() - 16, max(16, r.center().x() - self.card.width() / 2))
        above = r.top() - self.card.height() - 17
        y = above if above >= 14 else r.bottom() + 17
        self.card.move(round(x), round(min(self.height() - self.card.height() - 12, y) + 7 * (1 - t)))
        self.update()

    def paintEvent(self, e):
        c = palette(self.host.prefs)
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            path = QPainterPath()
            path.addRoundedRect(QRectF(self.rect()), 15, 15)
            path.addRoundedRect(self.area, 17, 17)
            p.fillPath(path, QColor(6, 13, 31, round(138 + 40 * self.focus.property("value"))))
            p.setPen(QPen(QColor(c["accent"]), 2))
            p.drawRoundedRect(self.area, 17, 17)
