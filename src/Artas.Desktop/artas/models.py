from __future__ import annotations

from PySide6.QtCore import QTimer
from PySide6.QtWidgets import QDoubleSpinBox, QProgressBar, QSpinBox

from .appearance import group, row, select, tick
from .controls import arrange, button, label
from .picker import Choice
from .sections import Sections, check, combo, options
from .widgets import Dialog, confirm, field, primary, wrap

FIT = {
    "gpu": "Вмещается в видеопамять",
    "mixed": "Частично в ОЗУ",
    "ram": "В ОЗУ · на процессоре",
    "low": "Может не хватить памяти",
}


def size(mb):
    return f"{(mb or 0) / 1024:.1f} ГБ"


class Models(Sections):
    def __init__(self, host):
        super().__init__(host, "Модели", ("На компьютере", "API", "Быстрая модель"))
        self.poll = QTimer(self, singleShot=True, interval=700)
        self.poll.timeout.connect(lambda: self.query("status") if self.isVisible() else None)
        self.data = {}
        self.previous = None
        self.api_data = {}
        self.presets = []
        self.settings = None
        self.bridge.send("api.providers.presets", self.set_presets)
        self.bridge.stateChanged.connect(self.sync)
        self.sync(self.state)
        self.replace(0, wrap("Проверяю установленные модели…"))

    def set_presets(self, items):
        self.presets = items

    def activate(self):
        if self.index == 1:
            self.providers()
        else:
            self.query()

    def providers(self):
        self.bridge.send("api.providers.list", self.provider_page)

    def sync(self, s):
        keys = (
            "deepSeek",
            "deepSeekEnabledDraft",
            "isApiOnlyEnabled",
            "credentialStatus",
            "localThinkingEnabledDraft",
            "fastModelEnabled",
            "fastModelPathDraft",
            "modelPathDraft",
            "routing",
            "providers",
            "endpoint",
        )
        changed = tuple(s.get(k) for k in keys)
        if changed == self.settings:
            return
        self.settings = changed
        if self.api_data:
            self.provider_state()
        if self.data:
            self.local_page()

    def query(self, operation="list", value=""):
        self.poll.stop()
        if operation == "scan":
            self.scan.setText("Остановить поиск")
            self.data["scanning"] = True

        def done(data):
            d = data.get("download") or {}
            previous = self.data.get("installed")
            self.data = data
            if previous != data["installed"]:
                self.host.chat.model.refresh()
                self.host.island.panel.model.refresh()
            if operation == "status" and d.get("status") == "Done" and self.previous != "Done":
                self.previous = "Done"
                return self.query()
            self.previous = d.get("status")
            self.local_page()
            if d.get("status") == "Running" or data.get("scanning") or "…" in (data.get("runtime") or ""):
                self.poll.start()

        self.bridge.send("models." + operation, done, value=value)

    def toggle_model(self, path, on):
        hidden = [item for item in self.prefs["excluded"] if item != path]
        if not on:
            hidden.append(path)
        self.prefs.set("excluded", hidden)

    def use(self, path):
        def choose(_=None):
            self.bridge.send("choice", provider="", path=path, effort=self.state["effort"])

        if self.state["isApiOnlyEnabled"]:
            if confirm(self, "Отключить «Только API»?", "Artas сможет использовать локальные модели."):
                self.bridge.send("apiOnly", choose)
        else:
            choose()

    def fast(self, path):
        s = self.state
        self.bridge.send(
            "routing",
            value=s["routing"],
            path=s["modelPathDraft"] if s["routing"] == "manual" else "",
            fast=path,
            enabled=bool(path),
        )

    def download(self, m):
        text = f"{m['fileName']}\n{size(m['sizeBytes'] / 1048576)} · {FIT[m['fit']]}\n\nОценка зависит от свободной памяти и длины диалога."
        if confirm(self, "Скачать " + m["name"] + "?", text, "Скачать"):
            self.query("download", m["id"])

    def local_page(self):
        m = self.data
        s = self.state
        d = m.get("download") or {}
        self.scan = button(
            "Остановить поиск" if m["scanning"] else "Найти на ПК",
            lambda: self.query("cancel", "scan") if self.data["scanning"] else self.query("scan"),
        )
        details = [
            wrap(f"ОЗУ {size(m['ramTotalMb'])}   ·   Видеопамять {size(m['totalVramMb'])}", "subtitle")
        ]
        if m["runtime"]:
            details.append(wrap(m["runtime"]))
        details.append(arrange(self.scan, button("Добавить GGUF", lambda: self.query("pick")), None))
        if m["scanning"]:
            details.append(wrap("Ищу модели на дисках…"))
        elif m.get("lastScanAttempted"):
            status = (
                "Поиск остановлен"
                if m["lastScanCancelled"]
                else "Проверена часть папок"
                if m["lastScanPotentiallyIncomplete"]
                else "Поиск завершён"
            )
            details.append(wrap(f"{status} · найдено моделей {m['lastScanModelCount']}"))
        auto = button("Авто", lambda: self.use(""))
        auto.setCheckable(True)
        auto.setChecked(s["routing"] == "auto" and not s["endpoint"])
        parts = [
            group(*details),
            arrange(label(f"На устройстве · {len(m['installed'])}", "subtitle"), None, auto),
        ]
        fast = [
            row(
                "Для простых команд",
                button("Выключить", lambda: self.fast(""))
                if s["fastModelEnabled"]
                else label("Выключена", "muted"),
                "Локальная модель 2B или 4B",
            )
        ]
        for item in m["installed"]:
            path = item["path"]
            toggle = tick(
                "В списке", path not in self.prefs["excluded"], lambda on, p=path: self.toggle_model(p, on)
            )
            chosen = s["routing"] == "manual" and not s["endpoint"] and s["modelPathDraft"] == path
            parts.append(
                group(
                    row(item["name"], toggle, size(item["sizeMb"])),
                    wrap(path),
                    button("Выбрана" if chosen else "Выбрать", lambda p=path: self.use(p)),
                )
            )
            if int((item.get("paramsB") or 0) + 0.5) in (2, 4):
                fast.append(
                    group(
                        row(
                            item["name"],
                            button(
                                "Выбрана"
                                if s["fastModelEnabled"] and s["fastModelPathDraft"] == path
                                else "Выбрать",
                                lambda p=path: self.fast(p),
                            ),
                            path,
                        )
                    )
                )
        if len(fast) == 1:
            fast.append(row("Нет подходящих моделей", button("В каталог", lambda: self.switch(0))))
        if not m["installed"]:
            parts.append(wrap("Выберите GGUF на диске или скачайте модель из каталога."))
        parts.append(label("Каталог", "subtitle"))
        loading = d.get("status") == "Running"
        if d.get("status") != "Idle" and d.get("message"):
            parts.append(wrap(d["message"]))
        if loading:
            progress = QProgressBar()
            progress.setValue(round(100 * d["downloadedBytes"] / max(1, d["totalBytes"])))
            parts.append(
                arrange((progress, 1), button("Остановить", lambda: self.query("cancel", "download")))
            )
        for item in sorted(m["catalog"], key=lambda i: i["id"] != m["recommended"]):
            installed = next(
                (
                    x
                    for x in m["installed"]
                    if x.get("catalogId") == item["id"]
                    or x["path"].casefold().endswith(item["fileName"].casefold())
                ),
                None,
            )
            recommended = item["id"] == m["recommended"]
            if installed:
                action = button("Выбрать", lambda p=installed["path"]: self.use(p))
            else:
                action = (primary if recommended else button)("Скачать", lambda it=item: self.download(it))
                action.setEnabled(not loading)
            parts.append(
                group(
                    row(
                        item["name"] + " · " + size(item["sizeBytes"] / 1048576),
                        action,
                        ("Рекомендую для этого ПК   ·   " if recommended else "") + FIT[item["fit"]],
                    ),
                    wrap(item["purpose"]),
                )
            )
        self.replace(0, *parts)
        self.replace(2, *fast)

    def provider_state(self):
        s = self.state
        check(self.api_only, s["isApiOnlyEnabled"])
        check(self.thinking, s["localThinkingEnabledDraft"])
        check(self.deep_enabled, s["deepSeekEnabledDraft"])
        combo(self.deep, s["deepSeek"])
        self.status.setText(s.get("credentialStatus") or "")

    def provider_page(self, data):
        self.api_data = data
        if not hasattr(self, "deep"):
            self.api_only = tick("Только API", False, lambda _: self.bridge.send("apiOnly"))
            self.thinking = tick(
                "Обдумывание локальной модели", False, lambda _: self.bridge.send("thinking")
            )
            self.deep_enabled = tick("Использовать DeepSeek", False, lambda _: None)
            self.deep = select(
                options(self.state["deepSeekModelOptions"]), self.state["deepSeek"], lambda _: None
            )
            self.status = wrap("")
            self.api_header = group(self.api_only, self.thinking)
            self.deep_card = group(
                label("DeepSeek", "subtitle"),
                self.deep_enabled,
                arrange(
                    (self.deep, 1),
                    button(
                        "Применить",
                        lambda: self.bridge.send(
                            "reasoning",
                            value=self.deep.currentData(),
                            enabled=self.deep_enabled.isChecked(),
                        ),
                    ),
                ),
                self.status,
            )
        self.provider_state()
        layout = self.pages[1]
        for w in (self.api_header, self.deep_card):
            layout.removeWidget(w)
        cards = [
            self.api_header,
            self.deep_card,
            arrange(label("Провайдеры", "subtitle"), None, button("Добавить API", self.add_provider)),
        ]
        for item in data["providers"]:
            deep = item["id"] == "deepseek"
            tools = [
                button(
                    "Ключ" if item["hasCredential"] else "Указать ключ", lambda it=item: self.credential(it)
                )
            ]
            if item["selected"]:
                tools.append(button("Проверить", self.probe))
            elif item["enabled"] and item["operatorRoutingAllowed"]:
                tools.append(button("Для оператора", lambda i=item["id"]: self.api("select", id=i)))
            if not deep:
                tools.extend(
                    [
                        button("Правка", lambda it=item: self.add_provider(it)),
                        button("Удалить", lambda it=item: self.delete(it)),
                    ]
                )
            cards.append(
                group(
                    wrap(item["displayName"] + "   ·   " + item["model"], "subtitle"),
                    wrap(item["endpoint"]),
                    wrap(
                        (
                            "Выбран для оператора"
                            if item["selected"]
                            else "Разрешён оператору"
                            if item["operatorRoutingAllowed"]
                            else "Только для чата"
                        )
                        + "   ·   "
                        + ("Ключ подключён" if item["hasCredential"] else "Нет ключа")
                    ),
                    arrange(*tools, None),
                )
            )
        self.replace(1, *cards)

    def api(self, op, **kw):
        def done(_):
            self.providers()
            self.host.chat.model.refresh()
            self.host.island.panel.model.refresh()

        self.bridge.send("api.providers." + op, done, **kw)

    def probe(self):
        if confirm(
            self,
            "Проверить выбранный API?",
            "Провайдер получит короткий тестовый запрос. Он может быть платным.",
            "Отправить",
        ):
            self.bridge.send(
                "api.providers.test",
                lambda r: self.host.notice(
                    f"{r['modelId']} · {r['elapsedMilliseconds']} мс · токенов {r['totalTokens']}"
                ),
                confirmed=True,
            )

    def delete(self, item):
        if confirm(self, "Удалить провайдера?", item["displayName"] + "\n" + item["endpoint"], "Удалить"):
            self.api("delete", id=item["id"])

    def credential(self, item):
        d = Dialog(self, "Ключ · " + item["displayName"])
        key = field("API-ключ", password=True)
        deep = item["id"] == "deepseek"

        def send(clear=False, persist=False):
            if clear and not confirm(d, "Удалить ключ?", item["displayName"], "Удалить"):
                return
            if not clear and not key.text():
                return
            value = key.text().strip()
            key.clear()
            d.accept()
            if deep:
                self.bridge.send(
                    "key.clear" if clear else "key",
                    lambda _: self.providers(),
                    persist=persist,
                    value=value,
                )
            else:
                self.api("key.clear" if clear else "key.set", id=item["id"], key=value, persist=persist)

        d.add(wrap(item["endpoint"]), key)
        if item["hasCredential"]:
            d.add(button("Удалить ключ", lambda: send(True)))
        d.actions(button("На этот сеанс", send), primary("Сохранить в системе", lambda: send(False, True)))
        d.exec()

    def add_provider(self, previous=None):
        data = previous or {}
        d = Dialog(self, "Совместимый API", 610)
        name = field("Название", data.get("displayName"))
        ident = field("ID латиницей", data.get("id"))
        endpoint = field("Полный HTTPS-адрес /chat/completions", data.get("endpoint"))
        model = field("Название модели", data.get("model"))
        ident.setEnabled(not previous)
        if not previous:
            choices = Choice()
            choices.addItems(["Свой сервер"] + [p["displayName"] for p in self.presets])

            def preset(n):
                p = self.presets[n - 1] if n else {}
                for box, k in ((ident, "id"), (name, "displayName"), (endpoint, "endpoint")):
                    box.setText(p.get(k, ""))

            choices.activated.connect(preset)
            d.add(choices)
        timeout = QSpinBox()
        timeout.setRange(1, 600)
        timeout.setValue(data.get("timeoutSeconds", 90))

        def rate(key):
            box = QDoubleSpinBox()
            box.setDecimals(6)
            box.setRange(0, 100000)
            box.setValue(data.get(key) or 0)
            return box

        incoming = rate("inputCostPerMillion")
        outgoing = rate("outputCostPerMillion")
        enabled = tick("Включён", data.get("enabled", True), lambda _: None)
        operator = tick("Разрешить оператору", data.get("operatorRoutingAllowed", False), lambda _: None)
        key = field("Новый API-ключ на этот сеанс · необязательно", password=True)
        note = wrap("Смена адреса отключает прежний ключ. Постоянное хранение доступно через «Ключ».")
        d.add(
            arrange(ident, name),
            endpoint,
            model,
            key,
            note,
            arrange(enabled, operator, None),
            row("Таймаут, сек.", timeout),
            row("USD за миллион токенов", arrange(incoming, outgoing), "Входящие и исходящие"),
        )

        def save():
            if not all(w.text().strip() for w in (ident, name, endpoint, model)):
                note.setText("Укажите ID, название, адрес и модель.")
                return
            self.bridge.send(
                "api.providers.upsert",
                lambda _: (d.accept(), self.providers()),
                failed=note.setText,
                id=ident.text(),
                displayName=name.text(),
                endpoint=endpoint.text(),
                model=model.text(),
                key=key.text(),
                persist=False,
                timeoutSeconds=timeout.value(),
                enabled=enabled.isChecked(),
                operatorRoutingAllowed=operator.isChecked(),
                inputCostPerMillion=incoming.value(),
                outputCostPerMillion=outgoing.value(),
            )
            key.clear()

        d.actions(primary("Сохранить", save))
        d.exec()
