"""Project-only conversations, explicit context and revision-bound change review."""

from __future__ import annotations

from pathlib import PureWindowsPath as Path

from PySide6.QtCore import Qt, QTimer
from PySide6.QtWidgets import (
    QComboBox,
    QListWidget,
    QSplitter,
    QTabWidget,
    QVBoxLayout,
    QWidget,
)

from .code_editor import CodeEditor, units
from .controls import ModelPicker, arrange, button
from .picker import Choice, Menu
from .thread import Thread
from .widgets import (
    Clip,
    Dialog,
    Prompt,
    clear,
    confirm,
    editor,
    field,
    flat,
    primary,
    wrap,
)


class ProjectChat(QWidget):
    def __init__(self, work):
        super().__init__()
        self.work, self.bridge = work, work.bridge
        self.title = Clip("Artas", "subtitle")
        self.status = Clip()
        self.feed = Thread(work.prefs)
        self.feed.empty.setText("Спросите о проекте\nили прикрепите код через «+»")
        self.feed.edit.connect(self.edit)
        self.feed.repeat.connect(self.repeat)
        self.prompt = Prompt("Спросите Artas…")
        self.prompt.submitted.connect(self.submit)
        self.model = ModelPicker(self.bridge, work.prefs)
        self.model.setObjectName("picker")
        self.model.setMinimumContentsLength(3)
        self.model.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
        self.effort = flat("", self.choose_effort, "think", "Обдумывание")
        self.effort.setCheckable(True)
        self.levels = ("Без раздумий", "Низкое", "Среднее", "Высокое")
        self.send = primary("", self.submit, "up")
        self.send.setAccessibleName("Отправить")
        self.stop = flat("", lambda: self.bridge.send("project.chat.cancel"), "stop", "Остановить ответ")
        self.add = flat("", self.attach, "plus", "Прикрепить файл или выделение")
        self.mic = flat("", lambda: self.bridge.send("dictate", value="project"), "mic", "Диктовка")
        self.history = flat("", self.dialogs, "chat", "Диалоги проекта")
        self.new = flat("", self.new_chat, "plus", "Новый диалог")
        self.recovery = button("Проверить незавершённые правки", self.review_recovery)
        self.recovery.hide()
        head = arrange(
            (self.title, 1),
            self.new,
            self.history,
            flat("", lambda: work.toggle("chat"), "close", "Скрыть чат"),
            gap=2,
        )
        self.chips = arrange(vertical=True, gap=0)
        self.composer = arrange(
            self.chips,
            self.prompt,
            arrange(self.add, (self.model, 2), self.effort, self.mic, self.send, self.stop, gap=1),
            vertical=True,
            gap=1,
            margin=7,
        )
        self.composer.setObjectName("card")
        self.composer.setAttribute(Qt.WA_StyledBackground)
        box = QVBoxLayout(self)
        box.setContentsMargins(8, 3, 8, 7)
        for widget in (head, self.recovery, self.feed, self.status, self.composer):
            box.addWidget(widget, 1 if widget == self.feed else 0)
        self.setMinimumWidth(284)
        self.proposals = {}
        self.cap = {}
        self.epoch = 0
        self.reset()
        self.bridge.send("project.chat.capability", self.cap.update)

    def choose_effort(self):
        menu = Menu(self)
        level = self.bridge.state.get("effort", 0)
        self.effort.setChecked(bool(level))
        for i, name in enumerate(self.levels):
            item = menu.addAction(name)
            item.setData(i)
            item.setCheckable(True)
            item.setChecked(level == i)
        if selected := menu.exec(self.effort.mapToGlobal(self.effort.rect().topLeft())):
            self.bridge.send("choice", effort=selected.data())
        menu.deleteLater()

    def state_changed(self, s):
        self.model.select_state(
            s.get("endpoint"), s.get("modelPathDraft") if s.get("routing") == "manual" else ""
        )
        level = s.get("effort", 0)
        self.effort.setChecked(bool(level))
        self.effort.setToolTip("Обдумывание · " + self.levels[level])
        self.mic.setToolTip(s.get("voiceInputStateText") if s.get("phase") == "Recording" else "Диктовка")

    def reset(self):
        self.proposals.clear()
        self.recovery.hide()
        self.busy = self.applying = False
        self.new_chat()

    def new_chat(self):
        if self.busy:
            return
        self.epoch += 1
        self.ident = ""
        self.attached = {}
        self.prompt.clear()
        self.feed.render("")
        self.status.setText("")
        self.title.setText("Artas")
        self.sync()

    def sync(self):
        self.stop.setVisible(self.busy and not self.applying)
        self.send.setVisible(not self.busy)
        self.send.setEnabled(bool(self.work.root))
        self.new.setDisabled(self.busy)
        self.history.setDisabled(self.busy or not self.work.root)
        self.add.setDisabled(self.busy)
        self.prompt.setPlaceholderText("Спросите Artas…" if self.work.root else "Сначала выберите папку")
        clear(self.chips.layout())
        for path, ref in self.attached.items():
            chip = Clip(path + (" · выделение" if "start" in ref else ""))
            detach = flat("", lambda k=path: self.detach(k), "close", "Открепить")
            row = arrange((chip, 1), detach)
            self.work.host.color_icons(row)
            self.chips.layout().addWidget(row)
        self.chips.setVisible(bool(self.attached))

    def attach(self):
        e = self.work.current()
        if not e:
            return self.work.host.notice("Откройте файл в редакторе.")
        if len(self.attached) >= 3 and e.path not in self.attached:
            return self.work.host.notice("Можно прикрепить до трёх файлов.")
        try:
            self.attached[e.path] = e.attachment()
        except ValueError as ex:
            return self.work.host.notice(str(ex))
        self.sync()
        self.prompt.setFocus()

    def detach(self, path):
        self.attached.pop(path, None)
        self.sync()

    def edit(self, text):
        if not self.busy and (
            not self.prompt.toPlainText() or confirm(self, "Заменить черновик?", text, "Заменить")
        ):
            self.prompt.setPlainText(text)
            self.prompt.setFocus()

    def repeat(self, text):
        if not self.busy and not self.prompt.toPlainText() and not self.attached:
            self.edit(text)
            self.submit()

    def bubble(self, user, text, attachments=(), proposal=None):
        row = self.feed.bubble(user, text)
        if attachments:
            row = arrange(wrap("  ·  ".join(attachments)), row, vertical=True)
        if proposal in self.proposals:
            review = button("Посмотреть изменения", lambda: self.review(proposal, review))
            row = arrange(row, review, vertical=True)
        self.feed.rows.insertWidget(self.feed.rows.count() - 1, row)
        self.feed.items.append(((user, text), row))
        self.feed.empty.hide()
        QTimer.singleShot(0, self.feed.scroll_down)

    def blocked(self, names):
        return self.work.busy or any(
            e.dirty and path in {Path(n) for n in names} for path, e in self.work.docs.items()
        )

    def submit(self):
        value = self.prompt.toPlainText().strip()
        if not self.work.root:
            return self.work.host.notice("Сначала выберите папку проекта.")
        if not value or self.busy:
            return
        if units(value) > self.cap.get("maxMessageChars", 2000):
            return self.work.host.notice("Сократите запрос до 2000 символов.")
        if self.blocked(self.attached):
            return self.work.host.notice("Сохраните прикреплённые файлы и дождитесь завершения операции.")
        epoch = self.epoch
        self.busy = True
        refs = self.attached
        self.attached = {}
        self.prompt.clear()
        self.sync()
        self.bubble(True, value, refs.keys())
        self.status.setText("Готовлю ответ…")

        def success(data):
            if epoch != self.epoch:
                return
            self.busy = False
            if not self.ident:
                self.title.setText(value[:42])
            self.ident = data["conversationId"]
            proposal = data.get("proposal") or {}
            if proposal:
                if len(self.proposals) >= 20:
                    self.proposals.pop(next(iter(self.proposals)))
                self.proposals[proposal["id"]] = proposal
            self.bubble(False, data["assistantText"], proposal=proposal.get("id"))
            note = (
                ("Внешняя модель" if data.get("usedExternalProvider") else "Локально")
                + " · "
                + str(data.get("modelId") or "Artas")
            )
            if n := data.get("privacyRedactions"):
                note += f" · скрыто {n}"
            if data.get("privacyMinimized"):
                note += " · контекст сокращён"
            self.status.setText(note)
            self.sync()

        def failed(message):
            if epoch != self.epoch:
                return
            self.busy = False
            _, row = self.feed.items.pop()
            self.feed.rows.removeWidget(row)
            row.hide()
            row.deleteLater()
            self.feed.empty.setVisible(not self.feed.items)
            self.attached = refs
            if not self.prompt.toPlainText():
                self.prompt.setPlainText(value)
            self.status.setText(message)
            self.sync()

        provider, _ = self.model.currentData() or ("", "")
        self.bridge.send(
            "project.chat",
            success,
            failed=failed,
            value=value,
            root=self.work.root,
            effort=self.bridge.state.get("effort", 0),
            provider=provider,
            attachments=list(refs.values()),
            conversationId=self.ident or None,
        )

    def dialogs(self):
        epoch = self.epoch

        def show(data):
            if self.busy or self.epoch != epoch:
                return
            d = Dialog(self, "Диалоги проекта")
            rows = QListWidget()
            for item in data:
                rows.addItem(f"{item['title']}   ·   {item['messageCount']}")
            rows.setCurrentRow(0)
            rows.itemActivated.connect(lambda _: d.accept())
            mode = (
                "Сохранены на этом устройстве"
                if self.cap.get("persistentDialogs")
                else "В памяти до выхода или двух часов бездействия"
            )
            d.add(wrap(mode if data else "Пока нет диалогов"), rows)
            d.actions(
                button("Удалить", lambda: d.done(3)),
                button("Переименовать", lambda: d.done(2)),
                primary("Открыть", d.accept),
            )
            result = d.exec()
            if result and rows.currentRow() >= 0 and epoch == self.epoch:
                self.conversation(data[rows.currentRow()], result)
            d.deleteLater()

        self.bridge.send("project.chat.conversations", show, root=self.work.root)

    def conversation(self, item, result):
        ident = item["id"]
        epoch = self.epoch
        action = "project.chat.conversation"
        value = ""
        if result == 2:
            d = Dialog(self, "Название диалога")
            name = field("Название", item["title"])
            name.setMaxLength(100)
            d.add(name)
            name.returnPressed.connect(d.accept)
            d.actions(primary("Сохранить", d.accept))
            if not d.exec() or not (value := name.text().strip()):
                return
            action += ".rename"
        elif result == 3:
            if not confirm(self, "Удалить диалог и его предложения правок?", item["title"], "Удалить"):
                return
            action += ".delete"

        def done(data):
            if epoch != self.epoch or self.busy:
                return
            if result == 1:
                if not data:
                    return self.work.host.notice("Диалог больше недоступен.")
                self.new_chat()
                self.ident = ident
                self.title.setText(data["title"])
                for m in data["messages"]:
                    self.bubble(
                        m["role"].lower() == "user",
                        m["text"],
                        [a["relativePath"] for a in m.get("attachments") or []],
                        m.get("proposalId"),
                    )
                if n := data.get("omittedOlderMessages"):
                    self.status.setText(f"Пропущено ранних сообщений · {n}")
            elif ident == self.ident:
                if result == 2:
                    self.title.setText(value)
                else:
                    self.new_chat()

        self.bridge.send(action, done, root=self.work.root, id=ident, value=value)

    def review(self, ident, link):
        from .workspace import diff_editor

        if self.busy:
            return
        if not (proposal := self.proposals.get(ident)):
            return self.work.host.notice("Предложение уже недоступно.")
        files = list(proposal["files"])
        files.extend(
            {
                "relativePath": f["relativePath"],
                "originalText": "",
                "proposedText": f["content"],
                "new": True,
            }
            for f in proposal.get("createdFiles") or []
        )
        names = [f["relativePath"] for f in files]
        d = Dialog(self, "Проверка правок", 880)
        picker = Choice()
        picker.setAccessibleName("Файлы с изменениями")
        for f in files:
            picker.addItem(("Новый · " if f.get("new") else "") + f["relativePath"])
        tabs = QTabWidget()

        def render(index):
            while tabs.count():
                item = tabs.widget(0)
                tabs.removeTab(0)
                item.deleteLater()
            f = files[index]
            before, after = f["originalText"], f["proposedText"]
            tabs.addTab(diff_editor(before, after, self.work.prefs), "Изменения")
            pair = QSplitter()
            for text in (before, after):
                pair.addWidget(CodeEditor(names[index], {"text": text, "editable": False}, self.work.prefs))
            tabs.addTab(pair, "До и после")

        picker.currentIndexChanged.connect(render)
        render(0)
        d.add(wrap(proposal["explanation"]), picker, tabs)
        d.actions(
            button("Отклонить", lambda: d.done(2)), primary(f"Применить все ({len(files)})", d.accept)
        )
        d.resize(880, 585)
        result = d.exec()
        d.deleteLater()
        if not result:
            return
        if result == 1 and self.blocked(names):
            return self.work.host.notice("Сохраните открытые файлы перед применением.")

        def done(_):
            self.proposals.pop(ident, None)
            link.hide()
            self.status.setText("Изменения применены" if result == 1 else "Изменения отклонены")
            if result == 1:
                self.work.refresh_changed(names)

        self.change("apply" if result == 1 else "discard", done, proposalId=ident)

    def change(self, action, done, **payload):
        self.busy = self.applying = True
        self.work.surface.setEnabled(False)
        self.sync()

        def finish(data=None, error=None):
            self.busy = self.applying = False
            self.work.surface.setEnabled(True)
            self.sync()
            if error:
                self.work.host.notice(error)
                self.recover()
            else:
                done(data)

        self.bridge.send(
            "project.chat." + action,
            finish,
            failed=lambda msg: finish(error=msg),
            root=self.work.root,
            **payload,
        )

    def recover(self):
        root = self.work.root

        def checked(data):
            if self.work.root == root:
                self.journal = data
                self.recovery.setVisible(bool(data))

        self.bridge.send("project.chat.recovery", checked, root=root)

    def review_recovery(self):
        if self.busy or not (journal := self.journal):
            return
        entries = journal["entries"]
        names = [e["relativePath"] for e in entries]
        d = Dialog(self, "Незавершённые правки проекта", 630)
        d.add(
            wrap("Проверьте состояние файлов. При откате движок пропустит конфликтующие изменения."),
            editor(
                "Состояние",
                journal["diagnostic"]
                + "\n"
                + "\n".join(
                    f"{e['relativePath']} · {e['currentState']} {e['diagnostic']}" for e in entries
                ),
                True,
            ),
        )
        rollback = primary("Откатить правки", d.accept)
        rollback.setEnabled(not journal["corrupt"] and any(e["canRollback"] for e in entries))
        d.actions(button("Оставить как есть", lambda: d.done(2)), rollback)
        result = d.exec()
        if not result:
            return
        if self.blocked(names):
            return self.work.host.notice("Сохраните изменения перед восстановлением.")
        if result == 2 and not confirm(
            self,
            "Удалить запись о восстановлении?",
            "Файлы останутся в текущем состоянии. Автоматический откат станет недоступен.",
        ):
            return

        def done(data):
            if result == 1:
                self.work.refresh_changed(names)
                if data.get("conflicts"):
                    self.work.host.notice("Конфликты · " + ", ".join(data["conflicts"]))
            self.recover()

        self.change(
            "recovery.rollback" if result == 1 else "recovery.acknowledge",
            done,
            fingerprint=journal["fingerprint"],
        )
