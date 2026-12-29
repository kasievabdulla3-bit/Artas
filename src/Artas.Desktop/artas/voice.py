from __future__ import annotations

from PySide6.QtCore import QSignalBlocker, Qt, QTimer, QUrl
from PySide6.QtWidgets import QComboBox, QGridLayout, QProgressBar, QSlider, QWidget

from .appearance import group, row, select, tick
from .controls import arrange, button, label
from .picker import Choice
from .sections import Sections, check, combo
from .widgets import Dialog, confirm, field, primary, wrap


def preview_allowed(url):
    u = QUrl(url, QUrl.StrictMode)
    if not u.isValid() or u.scheme() != "https" or u.port(443) != 443 or u.userInfo():
        return False
    if u.host() in ("platform.r2.fish.audio", "storage.googleapis.com", "cdn.elevenlabs.io"):
        return True
    return (
        u.host().endswith(".r2.cloudflarestorage.com")
        and u.path().startswith("/fish-platform-data/task/")
        and u.path().lower().endswith(".mp3")
        and ".." not in u.path().split("/")
    )


class Voice(Sections):
    def __init__(self, host):
        super().__init__(
            host, "Голос", ("Микрофон", "Озвучка", "Библиотека"), [button("Обновить", self.activate)]
        )
        self.phase = wrap("", "subtitle")
        self.prepare = wrap("")
        self.level = QProgressBar()
        self.level.setRange(0, 100)
        self.level.setTextVisible(False)
        self.level.setFixedHeight(7)
        self.mic = primary("Начать запись", lambda: self.bridge.send("mic"), "mic")
        self.stop = button("Стоп", lambda: self.bridge.send("stop"))
        self.body.insertWidget(
            1, group(arrange((self.phase, 1), self.mic, self.stop), self.level, self.prepare)
        )
        self.hint = wrap("")
        self.enable = tick("Голосовой ввод", False, self.toggle("voice.input"))
        self.auto = tick("Останавливать запись после паузы", False, self.toggle("voice.auto"))
        self.sound = tick("Сигнал готовности", False, self.toggle("voice.sound"))
        self.device = Choice()
        self.device.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
        self.device.setMinimumContentsLength(25)
        self.device.activated.connect(lambda _: self.toggle("voice.device")(self.device.currentData()))
        self.devices = None
        self.model = select(
            {"auto": "Авто", "tiny": "Whisper Tiny", "base": "Whisper Base", "small": "Whisper Small"},
            "auto",
            self.toggle("voice.model"),
        )
        self.effective = wrap("")
        self.replace(
            0,
            group(
                self.enable,
                self.hint,
                row("Устройство", self.device),
                row("Распознавание", self.model),
                self.effective,
                self.auto,
                self.sound,
            ),
        )
        self.speech = tick("Озвучивать выполнение команд", False, self.toggle("speech"))
        self.answers = tick("Читать текстовые ответы", False, self.toggle("speech.answers"))
        self.rate = QSlider(Qt.Horizontal)
        self.rate.setAccessibleName("Темп речи")
        self.rate.setMinimumWidth(178)
        self.rate.setRange(-10, 10)
        self.delay = QTimer(self, singleShot=True, interval=280)
        self.delay.timeout.connect(lambda: self.toggle("speech.rate")(self.rate.value()))
        self.rate.valueChanged.connect(self.rate_changed)
        self.rate_value = label("")
        self.rate_value.setMinimumWidth(32)
        self.current = wrap("", "subtitle")
        self.test = wrap("")
        self.replace(
            1,
            group(
                self.current,
                self.speech,
                self.answers,
                row("Темп речи", arrange(self.rate, self.rate_value)),
                arrange(
                    primary("Проверить голос", self.test_speech),
                    button("Выбрать голос", lambda: self.switch(2)),
                    None,
                ),
                self.test,
            ),
        )
        self.snapshot = {}
        self.provider = ""
        self.pending = False
        self.epoch = 0
        self.results = []
        self.player = None
        self.install = QTimer(self, singleShot=True, interval=1500)
        self.install.timeout.connect(self.reload)
        self.search_delay = QTimer(self, singleShot=True, interval=450)
        self.search_delay.timeout.connect(self.search)
        self.query = field("Имя, язык, персонаж или стиль")
        self.query.textEdited.connect(self.search_changed)
        self.query.returnPressed.connect(self.search)
        self.search_bar = arrange((self.query, 1), primary("Найти", self.search))
        self.password = field("Вставьте ключ", password=True)
        self.password.setMaxLength(1024)
        self.password.returnPressed.connect(self.save_key)
        self.password_row = arrange((self.password, 1), button("Сохранить ключ", self.save_key))
        self.balance = wrap("")
        self.progress = QProgressBar()
        self.detail = wrap("")
        self.note = wrap("")
        self.result_area = QWidget()
        self.cards = arrange(vertical=True)
        self.bridge.stateChanged.connect(self.sync)
        self.sync(self.state)

    def rate_changed(self, n):
        self.rate_value.setText(str(n))
        self.delay.start()

    def activate(self):
        if self.index == 0:
            self.bridge.send("voice.refresh")
        self.reload()

    def hideEvent(self, e):
        self.search_delay.stop()
        self.install.stop()
        if self.player:
            self.player.stop()
        super().hideEvent(e)

    def sync(self, s):
        for w, k in [
            (self.enable, "isVoiceInputEnabled"),
            (self.auto, "isVoiceAutoStopEnabled"),
            (self.sound, "isVoiceReadySoundEnabled"),
            (self.speech, "isSpeechOutputEnabled"),
            (self.answers, "isTextResponseSpeechEnabled"),
        ]:
            check(w, s[k])
        if not self.delay.isActive() and not self.rate.isSliderDown():
            with QSignalBlocker(self.rate):
                self.rate.setValue(s["speechRate"])
            self.rate_value.setText(str(s["speechRate"]))
        self.phase.setText(s.get("voiceInputStateText") or "Голосовой ввод")
        self.mic.setText(s.get("voiceInputButtonText") or "Запись")
        self.stop.setVisible(bool(s.get("canStop")))
        self.level.setValue(min(100, round((s.get("voiceInputLevel") or 0) * 100)))
        self.level.setVisible(s.get("phase") == "Recording")
        self.prepare.setText(s.get("voiceModelPreparationText") or "")
        self.prepare.setVisible(bool(self.prepare.text()))
        cap = s.get("voiceInputBackendCapability") or {}
        self.hint.setText(
            "Windows не видит микрофон. Подключите устройство и нажмите «Обновить»."
            if not s.get("devices")
            else cap.get("unavailableReason") or cap.get("modelName") or ""
        )
        devices = s.get("devices") or []
        if devices != self.devices:
            self.devices = devices
            self.device.clear()
            self.device.addItem("Системный", "")
            for name in devices:
                self.device.addItem(name, name)
        combo(self.device, s.get("selectedVoiceInputDeviceName") or "")
        combo(self.model, s.get("selectedSpeechModelKey"))
        self.effective.setText("Активная модель · " + (s.get("effectiveSpeechModelKey") or "Авто"))

    def test_speech(self):
        self.test.setText("Проверяю озвучку…")
        self.bridge.send(
            "speech.test",
            lambda r: self.test.setText((r or {}).get("message") or "Озвучка недоступна."),
            failed=self.test.setText,
        )

    def reload(self):
        self.bridge.send("voicecenter.snapshot", self.loaded)

    def loaded(self, data):
        before = self.snapshot.get("install") or {}
        self.snapshot = data
        self.current.setText(data["statusText"])
        self.install.stop()
        if data["install"]["running"] and self.isVisible():
            self.install.start()
        if not self.provider:
            self.provider = data["selectedProvider"].lower()
        if self.index == 2:
            self.paint_library()
            if not before.get("running") or not data["install"]["running"]:
                self.search()

    def switch_provider(self, key):
        if self.player:
            self.player.stop()
        self.epoch += 1
        self.provider = key
        self.query.clear()
        self.password.clear()
        self.balance.clear()
        self.results = []
        self.paint_library()
        self.search()

    @property
    def cloud(self):
        return self.provider in ("fishaudio", "elevenlabs")

    @property
    def has_key(self):
        return self.snapshot.get(
            "fishAudioKeyConfigured" if self.provider == "fishaudio" else "elevenLabsKeyConfigured"
        )

    def paint_library(self):
        data = self.snapshot
        active = data["selectedProvider"].lower()
        for w in (
            self.search_bar,
            self.password_row,
            self.balance,
            self.progress,
            self.detail,
            self.note,
            self.cards,
        ):
            self.pages[2].removeWidget(w)
            w.hide()
        chooser = QWidget()
        grid = QGridLayout(chooser)
        grid.setContentsMargins(0, 0, 0, 0)
        parts = [wrap(data["statusText"]), chooser]
        key = self.provider
        for i, p in enumerate(data["providers"]):
            kind = p["kind"].lower()
            b = button(
                p["title"] + ("  ✓" if kind == active else ""), lambda k=kind: self.switch_provider(k)
            )
            b.setCheckable(True)
            b.setChecked(kind == key)
            b.setToolTip(p["summary"] + " · " + p["capabilityNote"])
            grid.addWidget(b, i // 3, i % 3)
            if kind == key:
                parts.append(
                    wrap(
                        ("Локально" if p["isLocal"] else "Облако")
                        + "  ·  "
                        + p["summary"]
                        + "  ·  "
                        + p["capabilityNote"],
                        "subtitle",
                    )
                )
        if self.cloud:
            parts.extend(
                [
                    wrap(
                        "После выбора голоса текст отправляется провайдеру. Сервис может списывать кредиты за озвучку."
                    ),
                    wrap(
                        "Ключ сохранён в системе" if self.has_key else "Укажите API-ключ для поиска.",
                        "subtitle",
                    ),
                    self.password_row,
                ]
            )
            tools = []
            if key == "fishaudio":
                free = data.get("fishFree")
                parts.append(
                    wrap(
                        (
                            "S3 Pro Free · действуют ограничения сервиса."
                            if free
                            else "S3 Pro · платный API."
                        )
                        + " Баланс API и кредиты сайта учитываются отдельно."
                    )
                )
                tools.append(
                    button(
                        "Перейти на платный API" if free else "Включить Free",
                        lambda: self.fish_mode(not free),
                    )
                )
                if self.has_key:
                    tools.append(button("Баланс API", self.get_balance))
            if self.has_key:
                tools.append(button("Удалить ключ", self.clear_key))
            parts.extend([arrange(*tools, None), self.balance])
        progress = data["install"]
        if progress["running"] or progress.get("error") or progress.get("percent") == 100:
            self.progress.setValue(round(progress.get("percent") or 0))
            self.detail.setText(
                progress.get("error")
                or " · ".join(filter(None, [progress.get("stage"), progress.get("detail")]))
            )
            parts.extend([self.progress, self.detail])
        if key in ("system", "piper"):
            if key != active:
                parts.append(
                    button(
                        "Выбрать Windows" if key == "system" else "Использовать Piper",
                        lambda: self.run("voicecenter.provider", value=key),
                    )
                )
            if key == "piper" and self.state.get("hasPiperVoiceLibrary"):
                parts.extend(
                    [
                        wrap(
                            "Для русского текста выберите голос ru_RU. При первом запуске укажите доверенный движок Piper."
                        ),
                        primary("Добавить .onnx или .gguf", self.import_piper),
                    ]
                )
                for v in self.state.get("voices", []):
                    parts.append(
                        group(
                            wrap(v["displayName"], "subtitle"),
                            arrange(
                                button("Выбрать", lambda i=v["id"]: self.run("piper.select", value=i)),
                                button(
                                    "Движок", lambda i=v["id"]: self.run("piper.select", value=i, pick=True)
                                ),
                                button("Убрать", lambda i=v["id"]: self.run("piper.remove", value=i)),
                                None,
                            ),
                        )
                    )
        elif not self.cloud or self.has_key:
            parts.extend([self.search_bar, self.note, self.cards])
        self.replace(2, *parts)
        for part in parts:
            part.show()

    def import_piper(self):
        d = Dialog(self, "Добавить голос Piper")
        name = field("Название голоса")
        d.add(name)
        d.actions(primary("Выбрать файл", d.accept))
        if d.exec() and name.text().strip():
            self.run("piper.import", value=name.text().strip())

    def fish_mode(self, free):
        if free or confirm(
            self, "Включить платный API?", "Fish Audio сможет списывать средства за озвучку.", "Включить"
        ):
            self.run("voicecenter.fish.free", value=free)

    def get_balance(self):
        self.balance.setText("Проверяю баланс…")
        self.bridge.send(
            "voicecenter.fish.balance",
            lambda r: self.balance.setText(r["message"]),
            failed=self.balance.setText,
        )

    def save_key(self):
        key = self.password.text().strip()
        self.password.clear()
        if key:
            self.run("voicecenter.key", value=key, provider=self.provider)

    def clear_key(self):
        if confirm(self, "Удалить ключ?", self.provider, "Удалить"):
            self.run("voicecenter.key.clear", provider=self.provider)

    def run(self, action, **kw):
        if self.pending:
            return self.host.notice("Дождитесь завершения операции.")
        self.pending = True

        def failed(message):
            self.pending = False
            self.host.notice(message)

        def done(result):
            self.pending = False
            self.report(result)
            if action not in ("voicecenter.preview", "voicecenter.source"):
                self.reload()

        self.bridge.send(action, done, failed=failed, **kw)

    def search_changed(self, *_):
        self.epoch += 1
        self.search_delay.start()

    def search(self):
        self.search_delay.stop()
        self.epoch += 1
        epoch = self.epoch
        if self.provider in ("system", "piper") or self.cloud and not self.has_key:
            return
        self.note.setText("Ищу голоса…")
        self.cards.hide()

        def render(items):
            if epoch != self.epoch:
                return
            from .widgets import clear

            clear(self.cards.layout())
            self.results = items
            self.note.setText(f"Найдено · {len(items)}" if items else "Попробуйте другое имя или стиль.")
            for v in items:
                self.cards.layout().addWidget(self.voice_card(v))
            self.cards.show()

        self.bridge.send(
            "voicecenter.search",
            render,
            failed=lambda msg: self.note.setText(msg) if epoch == self.epoch else None,
            provider=self.provider,
            value=self.query.text().strip(),
        )

    def voice_card(self, v):
        key = v["provider"].lower()
        active = (
            key == self.snapshot["selectedProvider"].lower() and v["id"] == self.snapshot["activeVoiceId"]
        )
        title = (
            "Выбран"
            if active
            else "Выбрать"
            if v["installed"]
            else "Подключить"
            if self.cloud
            else "Скачать и выбрать"
        )
        choose = primary(title, lambda: self.choose(v, key))
        choose.setEnabled(not active and (v["compatible"] or v["installed"]))
        parts = [
            arrange((wrap(v["name"], "subtitle"), 1), choose),
            wrap("  ·  ".join(filter(None, [v.get("language"), v.get("gender"), v.get("description")]))),
        ]
        if v.get("compatibilityNote"):
            parts.append(wrap(v["compatibilityNote"]))
        controls = []
        if v.get("sourceUrl"):
            controls.append(
                button("Источник", lambda: self.run("voicecenter.source", value=v["sourceUrl"]))
            )
        if v.get("previewUrl") and preview_allowed(v["previewUrl"]):
            controls.append(button("Слушать / стоп", lambda: self.sample(v["previewUrl"])))
        elif v["installed"] and not self.cloud:
            controls.append(
                button("Прослушать", lambda: self.run("voicecenter.preview", value=v["id"], provider=key))
            )
        if controls:
            parts.append(arrange(*controls, None))
        return group(*parts)

    def choose(self, v, key):
        if key != self.provider:
            return
        if (
            not v["installed"]
            and not self.cloud
            and not confirm(
                self,
                "Установить голос?",
                v["name"] + "\nArtas скачает модель и необходимые компоненты.",
                "Установить",
            )
        ):
            return
        self.run(
            "voicecenter." + ("select" if v["installed"] else "install"),
            provider=key,
            value=v["id"],
            artifact=v.get("artifactId") or "",
            speaker=v.get("speaker") or "",
            owner=v.get("publicOwnerId") or "",
            name=v["name"],
        )

    def sample(self, url):
        if not preview_allowed(url):
            return
        if not self.player:
            from PySide6.QtMultimedia import QAudioOutput, QMediaPlayer

            self.player = QMediaPlayer(self)
            self.audio = QAudioOutput(self)
            self.player.setAudioOutput(self.audio)
            self.player.errorOccurred.connect(
                lambda *_: self.host.notice("Не удалось воспроизвести пример.")
            )
        stop = self.player.isPlaying() and self.player.source() == QUrl(url)
        self.player.stop()
        if not stop:
            self.player.setSource(QUrl(url))
            self.player.play()
