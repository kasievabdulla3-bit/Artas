from __future__ import annotations

from pathlib import Path

from PySide6.QtWidgets import QComboBox, QFileDialog, QHBoxLayout, QWidget

from .controls import arrange, button
from .picker import Choice, Menu
from .widgets import Dialog, editor, flat, primary, wrap


def review(parent, name, old, new, action):
    before = old.replace("\r\n", "\n").split("\n")
    after = new.split("\n")
    start = end = 0
    size = min(len(before), len(after))
    while start < size and before[start] == after[start]:
        start += 1
    while end < size - start and before[-end - 1] == after[-end - 1]:
        end += 1
    d = Dialog(parent, "Сохранить «" + name + "»?", 830)
    d.resize(830, 490)

    def side(title, lines):
        part = "\n".join(lines[start : len(lines) - end])
        return arrange(wrap(title), editor(title, part or "∅", True, True), vertical=True)

    d.add(
        wrap(f"Изменения со строки {start + 1}. " + action),
        arrange(side("Было", before), side("Станет", after)),
    )
    d.actions(primary("Сохранить файл", d.accept), cancel="Вернуться")
    return d.exec()


class Attachments(QWidget):
    def __init__(self, chat):
        super().__init__()
        self.chat = chat
        self.host = chat.host
        self.bridge = self.host.bridge
        self.files = []
        self.entries = []
        self.signature = None
        self.items = Choice()
        self.items.setAccessibleName("Вложения")
        self.items.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
        self.items.setMinimumContentsLength(8)
        self.items.currentIndexChanged.connect(self.sync)
        self.edit = button("Изменить", self.open)
        self.remove = flat("", self.detach, "close", "Убрать выбранное вложение")
        box = QHBoxLayout(self)
        box.setContentsMargins(0, 0, 0, 0)
        box.addWidget(self.items, 1)
        box.addWidget(self.edit)
        box.addWidget(self.remove)
        self.hide()

    def menu(self):
        menu = Menu(self.chat)
        menu.addAction("Прикрепить файлы к чату", self.attach)
        menu.addAction("Текст для одного запроса", lambda: self.pick(False))
        menu.addAction("Инструкция из Markdown", lambda: self.pick(True))
        menu.addSeparator()
        menu.addAction("Подключить MCP", lambda: self.host.go("extensions").add_server())
        menu.addAction("Расширения и навыки", lambda: self.host.go("extensions"))
        menu.exec(self.chat.plus.mapToGlobal(self.chat.plus.rect().bottomLeft()))
        menu.deleteLater()

    def attach(self):
        def pick(_=None):
            self.host.go("chat")
            self.bridge.send("chat.attach")

        if self.chat.home and self.bridge.state.get("transcript"):
            self.bridge.send("chat.select", pick, value="")
        else:
            pick()

    def pick(self, skill):
        if skill:
            paths = QFileDialog.getOpenFileNames(
                self, "Инструкции для этого запроса", "", "Markdown (*.md)"
            )[0]
        else:
            paths = QFileDialog.getOpenFileNames(
                self,
                "Текст для этого запроса",
                "",
                "Текст (*.txt *.md *.cs *.js *.ts *.json *.py *.csv *.css *.html *.xml *.yml *.sql *.log)",
            )[0]
        for path in map(Path, paths):
            try:
                with path.open("rb") as stream:
                    raw = stream.read(128001)
                text = raw.decode("utf-8-sig")
                size = sum(len(n) + len(t) + 4 for n, t, _ in self.files)
                if (
                    len(raw) > 128000
                    or not text.strip()
                    or "\0" in text
                    or size + len(text) + len(path.name) > 31000
                ):
                    raise ValueError
            except (OSError, ValueError):
                self.host.notice("Нужен текст UTF-8. Общий предел — 31 000 символов.")
                break
            self.files.append((path.name, text, skill))
        self.refresh()

    def refresh(self):
        s = self.bridge.state
        signature = (s.get("chatId"), s.get("attached"), s.get("imageCount"), self.files[:])
        if signature == self.signature:
            return
        self.signature = signature
        self.entries = [("file", f, f["name"]) for f in s.get("attached", [])]
        if s.get("imageCount"):
            self.entries.append(("images", {}, f"Фото MCP · {s['imageCount']}"))
        self.entries.extend(
            ("once", i, ("Инструкция" if skill else "Один запрос") + " · " + n)
            for i, (n, _, skill) in enumerate(self.files)
        )
        self.items.clear()
        for i, (_, _, name) in enumerate(self.entries, 1):
            self.items.addItem(f"{i}/{len(self.entries)}   {name}")
        self.setVisible(bool(self.entries))

    def sync(self, index):
        self.edit.setVisible(
            index >= 0
            and self.entries[index][0] == "file"
            and self.entries[index][1].get("editable", False)
        )

    def detach(self):
        typ, ref, _ = self.entries[self.items.currentIndex()]
        if typ == "file":
            self.bridge.send("chat.detach", chat=self.signature[0], index=ref["index"])
        elif typ == "images":
            self.bridge.send("media.urls", urls=[])
        else:
            self.files.pop(ref)
            self.refresh()

    def open(self):
        chat = self.signature[0]
        _, ref, _ = self.entries[self.items.currentIndex()]

        def show(file):
            if self.bridge.state["chatId"] != chat:
                return
            d = Dialog(self, file["name"], 775)
            d.resize(775, 545)
            box = editor("Содержимое вложения", file["text"], mono=True)
            msg = wrap("Проверьте изменения перед записью.")

            def save():
                value = box.toPlainText()
                if value == file["text"].replace("\r\n", "\n"):
                    msg.setText("Изменений нет.")
                elif len(value) > 98304:
                    msg.setText("Предел — 98 304 символа.")
                elif review(d, file["name"], file["text"], value, "Artas создаст резервную копию."):
                    submit.setEnabled(False)

                    def failed(reason):
                        msg.setText(reason)
                        submit.setEnabled(True)

                    self.bridge.send(
                        "chat.save",
                        lambda _: (d.accept(), self.host.notice("Вложение сохранено")),
                        failed=failed,
                        chat=chat,
                        editId=file["id"],
                        value=value,
                    )

            submit = primary("Проверить изменения", save)
            d.add(box, msg)
            d.actions(submit)
            box.setFocus()
            d.exec()

        self.bridge.send("chat.edit", show, chat=chat, index=ref["index"])
