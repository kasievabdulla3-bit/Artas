"""Project view. Files are addressed by relative name and revision-checked by the engine."""

from __future__ import annotations

import difflib
from pathlib import PureWindowsPath as Path

from PySide6.QtCore import QByteArray, Qt, QTimer
from PySide6.QtGui import QKeySequence, QShortcut
from PySide6.QtWidgets import (
    QSplitter,
    QStackedWidget,
    QTabWidget,
    QTreeWidget,
    QTreeWidgetItem,
    QVBoxLayout,
    QWidget,
)

from .code_editor import CodeEditor, file_icon
from .controls import arrange, button, icon, label
from .picker import Menu
from .widgets import Clip, Dialog, confirm, field, flat, primary, wrap


def diff_editor(before, after, prefs):
    lines = difflib.unified_diff(
        before.splitlines(), after.splitlines(), "На диске", "Изменения", n=5, lineterm=""
    )
    text = "\n".join(lines)
    if not text:
        text = "Меняются только переносы строк" if before != after else "Изменений нет"
    return CodeEditor("compare.diff", {"text": text, "editable": False}, prefs)


class Files(QWidget):
    def __init__(self, work):
        super().__init__()
        self.work = work
        self.title = Clip("Проект", "subtitle")
        self.find = field("Найти файл")
        self.find.textChanged.connect(self.filter)
        self.find.returnPressed.connect(self.first)
        self.status = Clip()
        self.tree = QTreeWidget()
        self.tree.setAccessibleName("Файлы проекта")
        self.tree.setHeaderHidden(True)
        self.tree.setIndentation(14)
        self.tree.setExpandsOnDoubleClick(False)
        self.tree.itemClicked.connect(self.open)
        self.tree.itemActivated.connect(self.open)
        self.tree.setContextMenuPolicy(Qt.CustomContextMenu)
        self.tree.customContextMenuRequested.connect(self.menu)
        self.items = {}
        self.matches = []
        self.inline = field("Имя")
        self.inline.hide()
        self.inline.returnPressed.connect(self.commit)
        QShortcut(QKeySequence("Esc"), self.inline, self.inline.hide, context=Qt.WidgetShortcut)
        head = arrange(
            (self.title, 1),
            flat("", work.folder, "folder", "Открыть папку"),
            flat("", lambda: self.create(False), "plus", "Новый файл"),
            flat("", lambda: self.create(True), "addFolder", "Новая папка"),
            flat("", work.scan, "refresh", "Обновить"),
            gap=0,
        )
        box = QVBoxLayout(self)
        box.setContentsMargins(8, 3, 6, 6)
        for widget in (head, self.find, self.inline, self.tree, self.status):
            box.addWidget(widget, 1 if widget == self.tree else 0)
        self.setMinimumWidth(196)

    def display(self, data):
        expanded = {name for name, item in self.items.items() if item.isExpanded()}
        self.tree.clear()
        self.items = {}
        self.tree.setUpdatesEnabled(False)
        entries = data["entries"]

        def key(e):
            parts = Path(e["relativePath"]).parts
            return [
                (index == len(parts) - 1 and not e["isDirectory"], p.casefold())
                for index, p in enumerate(parts)
            ]

        folder = icon("folder", "#698fdc")
        for entry in sorted(entries, key=key):
            name = entry["relativePath"]
            path = Path(name)
            item = QTreeWidgetItem(self.items.get(path.parent, self.tree), [path.name])
            self.items[path] = item
            item.setData(0, Qt.UserRole, entry)
            item.setIcon(0, folder if entry["isDirectory"] else file_icon(name))
            item.setToolTip(0, name if entry["isDirectory"] else f"{name} · {entry.get('sizeBytes', 0)} Б")
            item.setExpanded(path in expanded)
        self.tree.setUpdatesEnabled(True)
        self.count = f"Объектов · {len(entries)}"
        if data.get("truncated") or data.get("readError"):
            self.count += " · неполный список"
        if n := data.get("skippedEntries"):
            self.count += f" · пропущено {n}"
        self.filter(self.find.text())

    def filter(self, text):
        term = text.strip().casefold().replace("\\", "/")
        self.matches = []
        if not hasattr(self, "count"):
            return
        for path, item in self.items.items():
            match = term in path.as_posix().casefold()
            item.setHidden(not match)
            if term and match:
                if not item.data(0, Qt.UserRole)["isDirectory"]:
                    self.matches.append(item)
                parent = item.parent()
                while parent:
                    parent.setHidden(False)
                    parent.setExpanded(True)
                    parent = parent.parent()
        self.status.setText(f"Файлов · {len(self.matches)}" if term else self.count)

    def first(self):
        if self.matches:
            self.open(self.matches[0])

    def open(self, item, *_):
        entry = item.data(0, Qt.UserRole)
        if entry["isDirectory"]:
            item.setExpanded(not item.isExpanded())
        else:
            self.work.open_file(entry["relativePath"])

    def menu(self, pos):
        item = self.tree.itemAt(pos)
        menu = Menu(self)
        menu.addAction("Новый файл", lambda: self.create(False, item))
        menu.addAction("Новая папка", lambda: self.create(True, item))
        if item:
            entry = item.data(0, Qt.UserRole)
            menu.addSeparator()
            menu.addAction("Переименовать", lambda: self.work.action(entry, "rename"))
            menu.addAction("Удалить…", lambda: self.work.action(entry, "delete"))
        menu.exec(self.tree.viewport().mapToGlobal(pos))
        menu.deleteLater()

    def create(self, directory, item=None):
        if not self.work.root:
            return self.work.folder()
        self.directory = directory
        prefix = ""
        if item:
            entry = item.data(0, Qt.UserRole)
            path = Path(entry["relativePath"])
            if not entry["isDirectory"]:
                path = path.parent
            if path.parts:
                prefix = path.as_posix() + "/"
        self.inline.setPlaceholderText("Имя папки" if directory else "Имя файла")
        self.inline.setText(prefix)
        self.inline.show()
        self.inline.setFocus()

    def commit(self):
        name = self.inline.text().strip()
        if not name:
            return
        directory = self.directory

        def done(_):
            self.inline.hide()
            self.find.clear()

            def created():
                if item := self.items.get(Path(name)):
                    self.tree.setCurrentItem(item)
                    self.tree.scrollToItem(item)
                    if not directory:
                        self.open(item)

            self.work.scan(created)

        self.work.io("project.create", done, name=name, directory=directory)


class Workspace(QWidget):
    def __init__(self, host):
        from .project_chat import ProjectChat
        from .terminal import Terminal

        super().__init__()
        self.host, self.prefs, self.bridge = host, host.prefs, host.bridge
        self.setObjectName("workspace")
        self.root = ""
        self.busy = False
        self.rescan = False
        self.docs = {}
        self.files = Files(self)
        self.terminal = Terminal(self)
        self.chat = ProjectChat(self)
        self.tabs = QTabWidget()
        self.tabs.setMovable(True)
        self.tabs.setDocumentMode(True)
        self.tabs.setTabsClosable(True)
        self.tabs.setElideMode(Qt.ElideMiddle)
        self.tabs.tabCloseRequested.connect(self.close_file)
        self.tabs.currentChanged.connect(self.status)
        self.path = Clip()
        self.info = Clip()
        self.line = label("", "muted")
        self.save_btn = flat("", self.save, "save", "Сохранить · Ctrl+S")
        self.compare_btn = flat("", self.compare, "diff", "Сравнить с сохранённой версией")
        tools = arrange(
            (self.path, 1),
            flat("", self.search, "search", "Поиск и замена · Ctrl+F"),
            flat("", self.reload, "refresh", "Прочитать заново"),
            self.compare_btn,
            self.save_btn,
            gap=2,
            margin=3,
        )
        self.query = field("Найти")
        self.replacement = field("Заменить на")
        self.query.returnPressed.connect(self.next_match)
        self.replacement.returnPressed.connect(self.replace)
        self.searchbar = arrange(
            (self.query, 1),
            (self.replacement, 1),
            flat("", self.next_match, "expand", "Дальше"),
            flat("", lambda: self.next_match(True), "collapse", "Назад"),
            flat("Заменить", self.replace),
            flat("", self.end_search, "close", "Закрыть поиск"),
            gap=1,
        )
        self.searchbar.hide()
        self.surface = QStackedWidget()
        self.welcome = label("Откройте файл", "heading")
        self.hint = wrap("Выберите папку проекта")
        for t in (self.welcome, self.hint):
            t.setAlignment(Qt.AlignCenter)
        self.surface.addWidget(
            arrange(
                None,
                self.welcome,
                self.hint,
                arrange(None, primary("Выбрать папку", self.folder, "folder"), None),
                None,
                vertical=True,
                gap=13,
            )
        )
        self.surface.addWidget(
            arrange(
                tools,
                self.searchbar,
                (self.tabs, 1),
                arrange((self.info, 1), self.line, margin=6),
                vertical=True,
                gap=0,
            )
        )
        self.surface.setMinimumSize(250, 160)
        self.split = QSplitter(Qt.Horizontal)
        self.middle = QSplitter(Qt.Vertical)
        for panel in (self.surface, self.terminal):
            self.middle.addWidget(panel)
        for panel in (self.files, self.middle, self.chat):
            self.split.addWidget(panel)
        for splitter, key, sizes in (
            (self.split, "panels", [242, 620, 358]),
            (self.middle, "console", [460, 215]),
        ):
            splitter.setHandleWidth(5)
            splitter.setChildrenCollapsible(False)
            splitter.setSizes(sizes)
            if self.prefs[key]:
                splitter.restoreState(QByteArray.fromBase64(self.prefs[key].encode()))
            splitter.splitterMoved.connect(
                lambda *_, s=splitter, k=key: self.prefs.set(k, bytes(s.saveState().toBase64()).decode())
            )
        box = QVBoxLayout(self)
        box.setContentsMargins(4, 0, 4, 5)
        box.addWidget(self.split)
        self.buttons = {}
        self.panels = {"tree": self.files, "term": self.terminal, "chat": self.chat}
        for key, title, symbol in (
            ("tree", "Файлы", "folder"),
            ("term", "Терминал", "project"),
            ("chat", "Чат проекта", "chat"),
        ):
            b = flat("", lambda k=key: self.toggle(k), symbol, title)
            b.setCheckable(True)
            self.buttons[key] = b
        self.toolbar = arrange(*self.buttons.values(), gap=1)
        host.bar.layout().insertWidget(1, self.toolbar)
        host.color_icons(self.toolbar)
        for seq, fn in (
            ("Ctrl+F", self.search),
            ("Ctrl+H", self.search),
            ("F3", self.next_match),
            ("Escape", self.end_search),
        ):
            QShortcut(QKeySequence(seq), self.surface, fn, context=Qt.WidgetWithChildrenShortcut)
        self.side = "chat"
        self.state_changed(self.bridge.state)
        self.bridge.stateChanged.connect(self.state_changed)
        self.status()

    def resizeEvent(self, event):
        self.fit_panels()

    def fit_panels(self):
        hidden = self.prefs["hiddenPanes"]
        for key, panel in self.panels.items():
            visible = key not in hidden
            if key != "term" and self.width() < 1010 and self.side not in hidden:
                visible = visible and key == self.side
            panel.setVisible(visible)
            self.buttons[key].setChecked(visible)

    def toggle(self, key, on=None):
        visible = self.panels[key].isHidden() if on is None else on
        if key != "term" and visible:
            self.side = key
        hidden = set(self.prefs["hiddenPanes"])
        if visible:
            hidden.discard(key)
        else:
            hidden.add(key)
        self.prefs.set("hiddenPanes", sorted(hidden))
        self.fit_panels()
        if key == "term" and visible:
            self.terminal.focus_input()

    def shortcut(self, key):
        if key == "save":
            self.save()
        elif key == "close":
            self.close_file(self.tabs.currentIndex())
        elif key == "find":
            self.toggle("tree", True)
            self.files.find.setFocus()
            self.files.find.selectAll()
        elif key == "term":
            self.toggle("term")

    def activate(self):
        self.fit_panels()
        root = self.bridge.state.get("trustedRootPath") or ""
        if self.root != root:
            self.reset(root)
        elif root and not self.busy:
            self.scan()
        self.chat.model.refresh()

    def dictate(self, text):
        self.toggle("chat", True)
        box = self.chat.prompt
        box.setPlainText((box.toPlainText() + " " + text).strip())
        box.setFocus()

    def state_changed(self, s):
        self.terminal.state_changed(s)
        self.chat.state_changed(s)
        if self.rescan and not (self.busy or s.get("isBusy") or s.get("isConfirmationRequired")):
            self.rescan = False
            QTimer.singleShot(60, self.scan)

    def can_quit(self):
        if self.busy or self.chat.applying:
            self.host.notice("Дождитесь завершения операции с файлами.")
            return False
        warnings = []
        if dirty := [e.path for e in self.docs.values() if e.dirty]:
            warnings.append("Пропадут несохранённые изменения в файлах\n" + "\n".join(dirty))
        if self.terminal.active():
            warnings.append("Завершатся запущенные терминалы.")
        if self.chat.busy:
            warnings.append("Прервётся ответ в чате проекта.")
        return not warnings or confirm(self, "Выйти из Artas?", "\n\n".join(warnings), "Выйти")

    def folder(self):
        if self.chat.busy or self.terminal.active() or self.chat.applying:
            return self.host.notice("Завершите терминалы и запросы проекта перед сменой папки.")
        if any(e.dirty for e in self.docs.values()):
            return self.host.notice("Сохраните изменения или закройте изменённые файлы.")
        self.io("folder", lambda path: self.reset(path) if path else None)

    def reset(self, root):
        self.root = root
        self.terminal.reset()
        self.chat.reset()
        self.tabs.clear()
        for e in self.docs.values():
            e.deleteLater()
        self.docs.clear()
        self.files.find.clear()
        self.files.inline.hide()
        self.files.display({"entries": []})
        self.files.title.setText(Path(root).name or root or "Проект")
        self.files.title.setToolTip(root)
        self.hint.setText("Выберите файл слева или нажмите Ctrl+P" if root else "Выберите папку проекта")
        if root:
            self.scan()
            self.chat.recover()

    def io(self, action, done, **data):
        if self.busy or self.chat.applying:
            return self.host.notice("Дождитесь завершения операции.")
        self.busy = True
        if action in ("close", "open", "folder"):
            self.surface.setEnabled(False)

        def result(value=None, error=None):
            self.busy = False
            self.surface.setEnabled(True)
            if error:
                self.host.notice(error)
                if action == "scan":
                    self.files.status.setText(error)
            else:
                done(value)
            self.state_changed(self.bridge.state)

        self.bridge.send(action, result, root=self.root, failed=lambda msg: result(error=msg), **data)

    def scan(self, after=None):
        if not self.root:
            return
        self.files.status.setText("Читаю проект…")

        def done(data):
            self.files.display(data)
            if after:
                after()

        self.io("scan", done)

    def action(self, entry, operation):
        name = entry["relativePath"]
        if any(Path(name) == p or Path(name) in p.parents for p in self.docs):
            return self.host.notice("Закройте связанные с этим путём вкладки.")
        if self.busy or self.chat.applying:
            return
        rename = operation == "rename"
        d = Dialog(self, "Переименовать" if rename else "Удалить из проекта?")
        d.add(wrap(name))
        dest = field("Новое имя", Path(name).name)
        if rename:
            d.add(dest)
            dest.selectAll()
            dest.returnPressed.connect(d.accept)
        d.actions(primary("Переименовать" if rename else "Запросить удаление", d.accept))
        if not d.exec():
            return
        value = dest.text().strip()
        if rename and (not value or value in (".", "..") or any(c in value for c in "/\\:")):
            return self.host.notice("Введите только имя без пути.")

        def after(_):
            self.rescan = True
            self.state_changed(self.bridge.state)

        self.bridge.send(
            "project.action",
            after,
            operation=operation,
            path=name,
            value=str(Path(name).with_name(value)) if rename else "",
            root=self.root,
        )

    def current(self):
        return self.tabs.currentWidget()

    def open_file(self, name, reload=False, after=None):
        key = Path(name)
        existing = self.docs.get(key)
        if existing and not reload:
            self.tabs.setCurrentWidget(existing)
            existing.setFocus()
            return

        def loaded(doc):
            if existing:
                existing.load(doc)
            else:
                e = CodeEditor(name, doc, self.prefs)
                self.docs[key] = e
                index = self.tabs.addTab(e, file_icon(name), key.name)
                self.tabs.setTabToolTip(index, name)
                e.modificationChanged.connect(lambda _: self.status())
                e.cursorPositionChanged.connect(self.position)
                self.tabs.setCurrentWidget(e)
                e.setFocus()
            self.status()
            if after:
                after()

        self.io("open", loaded, name=name, reload=reload)

    def reload(self):
        if (e := self.current()) and (
            not e.dirty or confirm(self, "Отменить правки?", e.path, "Перечитать")
        ):
            self.open_file(e.path, True)

    def refresh_changed(self, names):
        pending = [e for path, e in self.docs.items() if path in {Path(n) for n in names}]

        def step():
            while pending:
                e = pending.pop()
                if not e.dirty:
                    self.open_file(e.path, True, step)
                    break

        self.scan(step)

    def save(self, e=None, after=None):
        e = e or self.current()
        if not e or e.isReadOnly() or not e.dirty:
            return
        value = e.value()

        def saved(_):
            e.original = value
            e.document().setModified(e.value() != value)
            self.status()
            if not e.dirty and after:
                after()

        self.io("save", saved, name=e.path, value=value)

    def close_file(self, index):
        if self.busy or not (e := self.tabs.widget(index)):
            return
        if e.dirty:
            d = Dialog(self, "Сохранить изменения?")
            d.add(wrap(e.path))
            d.actions(button("Не сохранять", lambda: d.done(2)), primary("Сохранить", d.accept))
            result = d.exec()
            if not result:
                return
            if result == 1:
                return self.save(e, lambda: self.close_file(self.tabs.indexOf(e)))

        def closed(_):
            self.docs.pop(Path(e.path))
            self.tabs.removeTab(self.tabs.indexOf(e))
            e.deleteLater()
            self.status()

        self.io("close", closed, name=e.path)

    def status(self, *_):
        e = self.current()
        self.surface.setCurrentIndex(int(e is not None))
        for doc in self.docs.values():
            self.tabs.setTabText(self.tabs.indexOf(doc), Path(doc.path).name + ("  •" if doc.dirty else ""))
        if e:
            self.path.setText(e.path)
            self.save_btn.setEnabled(e.dirty and not e.isReadOnly())
            self.compare_btn.setEnabled(e.dirty)
            self.info.setText(
                (e.reason or "Только чтение")
                if e.isReadOnly()
                else "Есть изменения"
                if e.dirty
                else f"UTF-8   ·   {e.language or 'Текст'}"
            )
            self.position()

    def position(self):
        if e := self.current():
            c = e.textCursor()
            self.line.setText(f"Стр {c.blockNumber() + 1}   ·   Стб {c.positionInBlock() + 1}")

    def compare(self):
        if e := self.current():
            d = Dialog(self, "Изменения · " + e.path, 790)
            d.add(diff_editor(e.original, e.value(), self.prefs))
            d.resize(790, 500)
            d.actions(cancel="Закрыть")
            d.exec()
            d.deleteLater()

    def search(self):
        if e := self.current():
            self.searchbar.show()
            if e.textCursor().hasSelection():
                self.query.setText(e.textCursor().selectedText())
            self.query.setFocus()
            self.query.selectAll()

    def next_match(self, back=False):
        if (e := self.current()) and not e.search(self.query.text(), back):
            self.host.notice("Нет совпадений")

    def replace(self):
        if (e := self.current()) and not e.isReadOnly():
            c = e.textCursor()
            if c.hasSelection() and c.selectedText().casefold() == self.query.text().casefold():
                c.insertText(self.replacement.text())
            self.next_match()

    def end_search(self):
        self.searchbar.hide()
        if e := self.current():
            e.setFocus()
