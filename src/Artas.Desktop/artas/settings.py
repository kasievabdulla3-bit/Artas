from __future__ import annotations

import json

from PySide6.QtCore import Qt
from PySide6.QtGui import QKeySequence
from PySide6.QtWidgets import QFrame, QKeySequenceEdit

from .appearance import Switch, group, row, select, tick
from .controls import arrange, button, label
from .release_info import VERSION
from .sections import Sections, check, combo, options
from .shell import SHORTCUTS
from .widgets import Dialog, confirm, editor, primary, wrap


def ruled_group(*items):
    panel = group()
    layout = panel.layout()
    layout.setContentsMargins(20, 0, 20, 0)
    layout.setSpacing(0)
    for i, widget in enumerate(items):
        if i:
            divider = QFrame()
            divider.setFixedHeight(1)
            divider.setObjectName("divider")
            layout.addWidget(divider)
        if isinstance(widget, Switch):
            widget.setStyleSheet("min-height:55px;")
        else:
            widget.setMinimumHeight(63)
        layout.addWidget(widget)
    return panel


class General(Sections):
    def __init__(self, host):
        super().__init__(host, "Основные")
        updates = host.updates
        self.update_status = wrap(updates.status)
        self.update_button = button("Проверить обновления", updates.check, "refresh")
        self.auto_update = tick(
            "Скачивать обновления и устанавливать при выходе",
            self.prefs["autoUpdate"],
            lambda v: self.prefs.set("autoUpdate", v),
        )
        self.auto_update.setEnabled(updates.available)
        updates.changed.connect(self.reflect_update)
        self.reflect_update()
        self.cues = tick("Звуки интерфейса", False, self.toggle("cues"))
        self.blur = tick("Скрывать при потере фокуса", False, self.toggle("blur"))
        self.status = wrap("")
        self.refresh = button("Обновить", self.scan, "refresh")
        self.hotkeys = {
            "toggle": ("Окно Artas", "Ctrl+Alt+Space"),
            "talk": ("Удерживать для записи", "Ctrl+Shift+Space"),
            **SHORTCUTS,
        }
        self.buttons = {key: button("", lambda k=key: self.edit(k), "keyboard") for key in self.hotkeys}
        self.pages[0].setSpacing(18)
        for b in self.buttons.values():
            b.setObjectName("keycap")
        self.replace(
            0,
            ruled_group(
                self.cues,
                self.blur,
                row("Знакомство с Artas", button("Пройти заново", lambda: host.guide(0), "play")),
                arrange(
                    (arrange(label("Индексация программ"), self.status, vertical=True), 1), self.refresh
                ),
            ),
            ruled_group(
                arrange(
                    (arrange(label("Artas " + VERSION, "subtitle"), self.update_status, vertical=True), 1),
                    self.update_button,
                ),
                self.auto_update,
            ),
            label("Сочетания клавиш", "subtitle"),
            ruled_group(*[row(title, self.buttons[key]) for key, (title, _) in self.hotkeys.items()]),
        )
        self.bridge.stateChanged.connect(self.sync)
        self.sync(self.state)

    def reflect_update(self):
        updates = self.host.updates
        self.update_status.setText(updates.status)
        self.update_button.setEnabled(updates.available and not updates.busy)
        self.update_button.setText(
            "Обновить и перезапустить" if updates.pending else "Проверить обновления"
        )

    def scan(self):
        self.refresh.setEnabled(False)
        self.status.setText("Проверяю установленные программы…")
        self.bridge.send("apps.rescan", self.report)

    def current(self, k):
        value = {
            "toggle": self.state.get("toggleHotkey"),
            "talk": self.state.get("pushToTalkHotkeyText"),
        }.get(k)
        return QKeySequence(value or self.prefs["keys"].get(k, self.hotkeys[k][1]))

    def sync(self, s):
        check(self.cues, s.get("soundCuesEnabled"))
        check(self.blur, s.get("hideOnBlur"))
        self.refresh.setEnabled(not s.get("applicationIndexScanning"))
        self.status.setText(s.get("applicationIndexStatus") or "")
        for key, b in self.buttons.items():
            b.setText(self.current(key).toString().upper().replace("+", " + "))

    def edit(self, key):
        title, default = self.hotkeys[key]
        d = Dialog(self, title)
        msg = wrap("Нажмите новое сочетание с Ctrl, Alt или Shift.")
        box = QKeySequenceEdit(self.current(key))
        box.setMaximumSequenceLength(1)
        box.setAccessibleName(title)

        def save():
            seq = box.keySequence()
            if (
                seq.isEmpty()
                or not seq[0].keyboardModifiers()
                or seq[0].keyboardModifiers() & Qt.MetaModifier
            ):
                msg.setText("Добавьте Ctrl, Alt или Shift.")
                return
            for other in self.hotkeys:
                if key != other and self.current(other) == seq:
                    msg.setText("Сочетание занято — " + self.hotkeys[other][0])
                    return
            value = seq.toString()
            if key in ("toggle", "talk"):
                self.bridge.send(
                    "window.hotkey" if key == "toggle" else "voice.hotkey",
                    lambda ok: d.accept() if ok else msg.setText("Это сочетание недоступно."),
                    failed=msg.setText,
                    value=value.lower(),
                )
            else:
                self.prefs.set("keys", {**self.prefs["keys"], key: value})
                self.sync(self.state)
                d.accept()

        d.add(msg, box)
        d.actions(
            button("По умолчанию", lambda: box.setKeySequence(QKeySequence(default))),
            primary("Применить", save),
        )
        box.setFocus()
        d.exec()


class Directories(Sections):
    def __init__(self, host):
        super().__init__(host, "Директории", tools=[primary("Добавить папку", lambda: self.change("add"))])

    def activate(self):
        self.change("list")

    def change(self, op, path=""):
        self.bridge.send("directories." + op, self.render, value=path)

    def render(self, folders):
        intro = wrap(
            "Здесь Artas может выполнять команды. Новые файлы по умолчанию сохраняются на рабочий стол. Проект в редакторе выбирается отдельно."
        )

        def item(f):
            path = f["path"]
            tools = [button("Открыть", lambda: self.bridge.send("directories.open", value=path))]
            if not f["enabled"]:
                tools.append(button("Разрешить", lambda: self.change("allow", path)))
            if f["review"] or f["enabled"]:
                tools.append(
                    button(
                        "Убрать доступ" if f["enabled"] else "Забыть", lambda: self.change("remove", path)
                    )
                )
            return group(
                arrange((wrap(f["name"], "subtitle"), 1), *tools),
                wrap(path),
                *([wrap("Нужно заново разрешить доступ.", "error")] if f["review"] else []),
            )

        self.replace(0, intro, *[item(f) for f in folders])


class Commands(Sections):
    def __init__(self, host):
        super().__init__(host, "Свои команды", tools=[button("Каталог", host.chat.search)])
        self.doc = editor("Команды в JSON", mono=True)
        self.doc.setMinimumHeight(285)
        self.doc.setEnabled(False)
        self.info = wrap("Читаю локальные команды…")
        self.save = primary("Сохранить", self.submit)
        self.save.setEnabled(False)
        self.replace(
            0,
            group(
                wrap("Локальные команды · JSON", "subtitle"),
                self.doc,
                self.info,
                arrange(button("Форматировать", self.format), None, self.save),
            ),
        )
        self.bridge.send("commands", self.loaded)

    def loaded(self, r):
        if not r:
            self.info.setText("Хранилище недоступно.")
            return
        self.doc.setPlainText(r.get("rawText") or "")
        self.info.setText(
            r.get("error")
            or (
                f"Команд в файле · {r['commandCount']}"
                if r["exists"]
                else "Перед вами образец. Он начнёт работать после сохранения."
            )
        )
        self.doc.setEnabled(True)
        self.save.setEnabled(True)

    def format(self):
        try:
            self.doc.setPlainText(
                json.dumps(json.loads(self.doc.toPlainText()), ensure_ascii=False, indent=2)
            )
        except ValueError as exc:
            self.info.setText(str(exc))

    def submit(self):
        def done(result):
            self.info.setText((result or {}).get("message") or "Хранилище недоступно.")
            self.bridge.send("init", self.host.chat.set_commands)

        self.bridge.send("commands.save", done, value=self.doc.toPlainText())


class Privacy(Sections):
    def __init__(self, host):
        super().__init__(host, "Приватность", ("Режим", "Память", "Журнал", "Задачи"))
        s = self.state
        self.mode = select(
            options(s["privacyModeOptions"]), s["privacy"], lambda v: self.bridge.send("privacy", value=v)
        )
        self.desc = wrap("")
        self.cloud = tick("Разрешить API в режиме «Авто»", False, self.cloud_changed)
        self.filters = {
            k: tick(text, False, lambda _: self.changed())
            for k, text in (
                ("block", "Блокировать запрос с секретами"),
                ("redact", "Скрывать найденные ключи и пароли"),
                ("files", "Разрешать контекст файлов"),
                ("memory", "Разрешать контекст диалога и памяти"),
            )
        }
        self.nofilter = tick("Отключить фильтрацию данных", False, self.unfiltered)
        self.rules = arrange(*self.filters.values(), self.nofilter, vertical=True)
        self.replace(
            0,
            group(row("Режим", self.mode), self.desc),
            group(
                label("Свои правила", "subtitle"),
                self.cloud,
                self.rules,
                wrap("Эти настройки определяют, какие данные Artas может отправлять провайдеру."),
                arrange(None, primary("Сохранить правила", self.save)),
            ),
        )
        self.signature = None
        self.previous = {}
        self.bridge.stateChanged.connect(self.sync)
        self.sync(s)

    def activate(self):
        if self.index in (2, 3):
            self.bridge.send("audit")
        if self.index == 1:
            self.bridge.send("memory")

    def cloud_changed(self, on):
        self.rules.setEnabled(on)
        for k, b in self.filters.items():
            check(b, k in ("block", "redact"))
        self.changed()

    def changed(self):
        check(
            self.nofilter, all(b.isChecked() == (k in ("memory", "files")) for k, b in self.filters.items())
        )

    def unfiltered(self, value):
        for k, b in self.filters.items():
            check(b, value == (k in ("memory", "files")))

    def save(self):
        if (
            self.cloud.isChecked()
            and self.nofilter.isChecked()
            and not confirm(
                self,
                "Отключить фильтрацию?",
                "Облачной модели могут передаваться секреты, содержимое файлов и память диалога.",
                "Применить",
            )
        ):
            return
        self.bridge.send(
            "auto.rules",
            self.report,
            cloud=self.cloud.isChecked(),
            **{k: b.isChecked() for k, b in self.filters.items()},
        )

    def sync(self, s):
        mode = s["privacy"]
        r = s.get("rules") or {}
        signature = (mode, r)
        if self.signature != signature:
            self.signature = signature
            combo(self.mode, mode)
            self.desc.setText(s.get("privacyModeDescription") or "")
            custom = mode == "custom"
            cloud = r.get("allowCloud") if custom else mode != "local_only"
            check(self.cloud, cloud)
            self.rules.setEnabled(bool(cloud))
            for k, field, default in (
                ("block", "blockOnSecrets", mode == "privacy_first"),
                ("redact", "redactSecrets", True),
                ("files", "allowFileContext", mode == "hybrid"),
                ("memory", "allowMemoryContext", mode == "hybrid"),
            ):
                check(self.filters[k], r.get(field) if custom else default)
            self.changed()
        for index, (name, op, more, status, render) in enumerate(
            (
                ("facts", "memory", "canShowMoreMemoryFacts", "memoryStatus", self.fact),
                ("audit", "audit", "canShowMorePrivacyAuditEvents", "auditStatus", self.audit_item),
                ("history", "history", "canShowMoreTaskAuditRuns", "auditStatus", self.task),
            ),
            1,
        ):
            values = (s.get(name), s.get(more), s.get(status))
            if self.previous.get(name) == values:
                continue
            self.previous[name] = values
            tools = []
            if values[1]:
                tools.append(button("Ещё", lambda op=op: self.bridge.send(op + ".more")))
            if name != "audit" and values[0]:
                tools.append(button("Очистить", lambda op=op: self.bridge.send(op + ".clear")))
            cards = [render(item) for item in values[0] or []]
            self.replace(
                index, arrange((wrap(values[2] or ""), 1), *tools), *(cards or [wrap("Записей пока нет")])
            )

    def fact(self, f):
        def action(delete):
            d = Dialog(self, "Забыть запись?" if delete else "Правка записи")
            value = editor("Значение", f["value"], delete)
            d.add(wrap(f["key"]), value)
            d.actions(primary("Забыть" if delete else "Сохранить", d.accept))
            if d.exec():
                self.bridge.send(
                    "memory.delete" if delete else "memory.edit",
                    key=f["key"],
                    old=f["value"],
                    value=value.toPlainText(),
                )

        return group(
            arrange(
                (wrap(f["key"], "subtitle"), 1),
                button("Изменить", lambda: action(False)),
                button("Забыть", lambda: action(True)),
            ),
            wrap(f["value"]),
        )

    def audit_item(self, a):
        return group(
            wrap(a["titleText"], "subtitle"),
            wrap(a["detailText"]),
            wrap(a["timestampText"] + "   ·   " + a["decisionText"]),
        )

    def task(self, t):
        parts = [wrap(t["objective"], "subtitle"), wrap(t["statusText"] + "   ·   " + t["metaText"])]
        for step in t.get("steps", []):
            parts.append(
                wrap(
                    "\n".join(
                        filter(None, [step["titleText"], step["detailText"], step.get("verificationText")])
                    )
                )
            )
        return group(*parts)


PANELS = {"privacy": Privacy, "commands": Commands, "settings": General, "directories": Directories}
