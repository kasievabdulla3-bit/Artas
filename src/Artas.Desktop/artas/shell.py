from __future__ import annotations

import time

from PySide6.QtCore import QByteArray, QEvent, QRectF, QSize, Qt, QTimer
from PySide6.QtGui import QColor, QCursor, QKeySequence, QMovie, QPainter, QShortcut
from PySide6.QtWidgets import (
    QApplication,
    QListWidget,
    QListWidgetItem,
    QMenu,
    QPushButton,
    QSizeGrip,
    QStackedWidget,
    QSystemTrayIcon,
    QVBoxLayout,
    QWidget,
)

from .appearance import Appearance
from .chat import Chat
from .controls import arrange, button, icon, label
from .motion import capture, channel, motion
from .operations import Decision, Jobs
from .picker import Menu
from .scene import ASSETS
from .snow import Snow
from .theme import THEMES, mix, palette, style
from .updates import Updates
from .welcome import Tour, Welcome
from .widgets import Clip, confirm, field, flat, wrap

PAGES = {
    "home": ("Главная", "home"),
    "projects": ("Проекты", "project"),
    "directories": ("Директории", "folder"),
    "island": ("Внешний вид", "palette"),
    "voice": ("Голос", "voice"),
    "models": ("Модели", "chat"),
    "privacy": ("Приватность", "private"),
    "commands": ("Свои команды", "tasks"),
    "extensions": ("Расширения", "plus"),
    "settings": ("Настройки", "settings"),
}
SHORTCUTS = {
    "command": ("К полю ввода", "Ctrl+K"),
    "catalog": ("Каталог команд", "Ctrl+J"),
    "save": ("Сохранить файл", "Ctrl+S"),
    "find": ("Найти файл", "Ctrl+P"),
    "term": ("Терминал", "Ctrl+\x60"),
    "close": ("Закрыть файл", "Ctrl+W"),
    "new": ("Новый чат", "Ctrl+N"),
}


class Caption(QWidget):
    def __init__(self, host):
        super().__init__()
        self.host = host
        self.setFixedHeight(45)

        def control(sym, desc, fn):
            w = flat("", fn, sym, desc)
            w.setProperty("caption", True)
            w.setFixedWidth(35)
            return w

        self.sidebar = control("sidebar", "Свернуть или открыть меню", host.collapse)
        self.brand = label()
        self.brand.setFixedSize(40, 38)
        self.brand.setAlignment(Qt.AlignCenter)
        self.logo = QMovie(str(ASSETS / "Artas_idle_transparent.gif"), parent=self)
        self.logo.setScaledSize(QSize(112, 112))
        self.logo.frameChanged.connect(self.logo_frame)
        self.logo.jumpToFrame(0)
        name = label("Artas", "subtitle")
        self.title = Clip()
        for w in (self.brand, name, self.title):
            w.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.jobs = flat("", host.jobs, "tasks")
        self.live = button("Live", lambda: host.bridge.send("live.exit"))
        self.live.setToolTip("Остановить Live · Ctrl+Shift+F12")
        self.live.setObjectName("danger")
        self.live.hide()
        self.snow = control("flake", "Снег", host.winter)
        self.snow.setCheckable(True)
        self.snow.setIconSize(QSize(20, 20))
        self.scheme = control("palette", "Цветовая тема", host.themes)
        close = control("close", "Скрыть в трей", host.close)
        close.setObjectName("hide")
        bar = arrange(
            self.sidebar,
            self.brand,
            name,
            (self.title, 1),
            control("min", "Свернуть", host.showMinimized),
            control("max", "Развернуть или восстановить", host.maximize),
            close,
            gap=5,
        )
        bar.setAttribute(Qt.WA_NoMousePropagation, False)
        bar.mousePressEvent = self.mousePressEvent
        bar.mouseDoubleClickEvent = self.mouseDoubleClickEvent
        box = QVBoxLayout(self)
        box.setContentsMargins(16, 3, 10, 3)
        box.addWidget(bar)

    def logo_frame(self, _):
        pix = self.logo.currentPixmap().copy(17, 9, 80, 76)
        pix.setDevicePixelRatio(2)
        self.brand.setPixmap(pix)

    def sync_logo(self):
        if self.isVisible() and motion().enabled:
            self.logo.start()
        else:
            self.logo.setPaused(True)

    def showEvent(self, e):
        self.sync_logo()

    def hideEvent(self, e):
        self.logo.setPaused(True)

    def mousePressEvent(self, e):
        if e.button() == Qt.LeftButton:
            self.host.windowHandle().startSystemMove()

    def mouseDoubleClickEvent(self, e):
        if e.button() == Qt.LeftButton:
            self.host.maximize()


class Rail(QWidget):
    def __init__(self, host):
        super().__init__()
        self.host = host
        self.setObjectName("rail")
        self.setAttribute(Qt.WA_StyledBackground)
        self.setFixedWidth(232)
        self.nav = {}
        self.history = QListWidget()
        self.history.setObjectName("recent")
        self.history.setAccessibleName("Недавние чаты")
        self.history.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.history.setContextMenuPolicy(Qt.CustomContextMenu)
        self.history.customContextMenuRequested.connect(self.context)
        self.history.itemClicked.connect(self.open)
        self.history.itemActivated.connect(self.open)
        self.filter = field("Поиск по названию")
        self.filter.hide()
        self.filter.textChanged.connect(self.search)
        self.empty = label("Здесь появятся ваши диалоги", "muted")
        self.empty.setAlignment(Qt.AlignVCenter | Qt.AlignLeft)
        self.empty.setContentsMargins(9, 8, 0, 0)
        self.signature = None

        def nav(k):
            text, sym = PAGES[k]
            b = button(text, lambda: host.go(k), sym)
            b.setProperty("nav", True)
            b.setCheckable(True)
            self.nav[k] = b
            return b

        self.privacy = button("Временный чат", host.private, "private")
        self.privacy.setProperty("nav", True)
        commands = button("Команды     Ctrl+J", host.chat.search, "command")
        commands.setProperty("nav", True)
        self.catalog = commands
        self.catalog_key = label("", "muted")
        self.catalog_key.setParent(commands)
        self.catalog_key.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.catalog_key.setGeometry(114, 0, 77, 38)
        self.catalog_key.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        top = button("Новый чат", host.new_chat, "plus")
        top.setObjectName("newThread")
        fold = flat("", host.collapse, "sidebar", "Свернуть меню")
        top.setToolTip("Новый чат · Ctrl+N")
        show = flat("", self.toggle_filter, "search", "Поиск по чатам")
        QShortcut(QKeySequence.Delete, self.history, self.remove, context=Qt.WidgetShortcut)
        settings_button = button("Настройки", lambda: host.go("settings"), "settings")
        settings_button.setProperty("nav", True)
        settings_button.setCheckable(True)
        self.nav["settings"] = settings_button
        recents = label("Недавние", "muted")
        recents.setStyleSheet("font-size:12px; font-weight:700;")
        self.main = arrange(
            arrange((top, 1), fold),
            nav("home"),
            nav("projects"),
            nav("directories"),
            commands,
            arrange(recents, None, show, gap=1, margin=5),
            self.filter,
            self.empty,
            (self.history, 1),
            nav("voice"),
            nav("island"),
            settings_button,
            vertical=True,
            gap=3,
        )
        self.prefs_nav = {}

        def item(key):
            title, sym = PAGES[key]
            if key == "settings":
                title = "Основные"
            if key == "commands":
                title = "Команды"
            btn = button(title, lambda: host.go(key), sym)
            btn.setProperty("nav", True)
            btn.setCheckable(True)
            self.prefs_nav[key] = btn
            return btn

        back = button("К диалогу", host.return_to_chat, "back")
        back.setObjectName("newThread")
        self.settings = arrange(
            arrange((back, 1), flat("", host.collapse, "sidebar", "Свернуть меню")),
            label("Разделы", "sectionLabel"),
            *[
                item(k)
                for k in ("settings", "island", "models", "voice", "privacy", "commands", "extensions")
            ],
            None,
            vertical=True,
            gap=5,
            margin=0,
        )
        self.settings.setObjectName("subNav")
        self.settings.setAttribute(Qt.WA_StyledBackground)
        self.settings.hide()
        self.rail = QVBoxLayout(self)
        self.rail.setContentsMargins(12, 13, 12, 16)
        self.rail.addWidget(self.main)
        self.rail.addWidget(self.settings)
        self.empty.setStyleSheet("font-size:12px;")
        self.catalog_key.setStyleSheet("font-size:11px;")
        self.main.layout().setSpacing(2)
        self.main.layout().insertSpacing(1, 7)
        self.main.layout().insertSpacing(6, 11)

    def switch(self, key):
        details = key in self.prefs_nav
        self.settings.setVisible(details)
        self.main.setVisible(not details)
        c = palette(self.host.prefs)
        for k, b in self.prefs_nav.items():
            b.setChecked(k == key)
            b.setIcon(icon(b.property("symbol"), c["accent"] if b.isChecked() else c["dim"]))
        for k, b in self.nav.items():
            b.setChecked(k == ("home" if key == "chat" else key if key in self.nav else "settings"))
            b.setIcon(icon(b.property("symbol"), c["accent"] if b.isChecked() else c["dim"]))
        if key in ("home", "chat"):
            self.refresh()

    def refresh(self):
        self.host.bridge.send("chats", self.populate)

    def populate(self, rows):
        if rows == self.signature:
            return
        self.signature = rows
        self.history.clear()
        for entry in rows:
            title = entry["title"] or "Новый чат"
            item = QListWidgetItem(title)
            item.setData(Qt.UserRole, entry["id"])
            item.setToolTip(title)
            self.history.addItem(item)
            if entry["active"]:
                self.history.setCurrentItem(item)
        self.search(self.filter.text())

    def search(self, text):
        found = False
        for i in range(self.history.count()):
            w = self.history.item(i)
            match = text.strip().casefold() in w.text().casefold()
            w.setHidden(not match)
            found |= match
        self.empty.setText("Нет совпадений" if text else "Здесь появятся ваши диалоги")
        self.empty.setVisible(not found)

    def open(self, item):
        self.host.select(item.data(Qt.UserRole))

    def context(self, pos):
        item = self.history.itemAt(pos)
        if item:
            self.history.setCurrentItem(item)
            menu = Menu(self)
            menu.addAction("Открыть", lambda: self.open(item))
            menu.addAction("Удалить чат", self.remove)
            menu.exec(self.history.mapToGlobal(pos))
            menu.deleteLater()

    def remove(self):
        if not (item := self.history.currentItem()) or item.isHidden():
            return
        ident = item.data(Qt.UserRole)
        if confirm(self, "Удалить чат?", item.text() + "\nВосстановить переписку не получится.", "Удалить"):
            self.host.bridge.send("chat.delete", lambda _: self.refresh(), value=ident)

    def toggle_filter(self):
        self.filter.setVisible(self.filter.isHidden())
        self.filter.clear()
        if self.filter.isVisible():
            self.filter.setFocus()


class Shell(QWidget):
    def __init__(self, bridge, prefs, island):
        super().__init__(None, Qt.Window | Qt.FramelessWindowHint | Qt.WindowMinMaxButtonsHint)
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setWindowTitle("Artas")
        self.setMinimumSize(795, 596)
        area = QApplication.primaryScreen().availableGeometry()
        self.resize(min(1242, area.width() - 48), min(825, area.height() - 48))
        self.move(area.center() - self.rect().center())
        if prefs["geometry"]:
            self.restoreGeometry(QByteArray.fromBase64(prefs["geometry"].encode()))
        self.bridge, self.prefs, self.island = bridge, prefs, island
        self.page = "home"
        self.last = {}
        self.pages = {}
        self.stack = QStackedWidget()
        self.chat = Chat(self)
        self.stack.addWidget(self.chat)
        self.pages["chat"] = self.pages["home"] = self.chat
        self.caption = Caption(self)
        self.rail = Rail(self)
        self.drawer = QWidget()
        self.rail.setParent(self.drawer)
        self.drawer.installEventFilter(self)
        self.slide = channel(self, self.draw_rail)
        self.rail_target = not prefs["collapsed"]
        self.slide.seek(float(self.rail_target))
        self.draw_rail()
        self.edge_watch = QTimer(self, interval=110)
        self.edge_watch.timeout.connect(self.check_edge)
        self.edge_open = False
        self.header_title = label("")
        self.compact_settings = flat("Разделы", self.sections_menu, "expand")
        self.rail.privacy.setProperty("nav", False)
        self.content = arrange((self.stack, 1), gap=0)
        self.deck = arrange((self.content, 1), vertical=True, gap=0)
        self.bar = arrange(
            self.header_title,
            self.compact_settings,
            self.rail.privacy,
            None,
            self.caption.jobs,
            self.caption.live,
            self.caption.snow,
            self.caption.scheme,
        )
        self.bar.setObjectName("pageHeader")
        self.bar.setParent(self.deck)
        self.bar.layout().setContentsMargins(18, 6, 18, 6)
        self.bar.setAttribute(Qt.WA_StyledBackground)
        self.deck.installEventFilter(self)
        self.frame = arrange(
            self.caption, (arrange(self.drawer, (self.deck, 1), gap=0), 1), vertical=True, gap=0, margin=1
        )
        self.frame.setObjectName("window")
        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.addWidget(self.frame)
        self.guidebar = Welcome(self)
        self.frame.layout().insertWidget(1, self.guidebar)
        self.grip = QSizeGrip(self)
        self.grip.setFixedSize(14, 14)
        self.decision = Decision(self, bridge)
        self.tasks = Jobs(self, bridge)
        self.toast = wrap("", "")
        self.toast.setParent(self)
        self.toast.hide()
        self.timeout = QTimer(self, singleShot=True, interval=5500)
        self.timeout.timeout.connect(self.toast.hide)
        self.ticker = QTimer(self, interval=500)
        self.ticker.timeout.connect(self.tick)
        self.tray = QSystemTrayIcon(QApplication.windowIcon(), self)
        self.tray.setToolTip("Artas")
        self.menu = QMenu(self)
        self.menu.addAction("Открыть Artas", self.reveal)
        self.menu.addAction("Скрыть Artas", self.hide)
        self.menu.addAction("Голосовая команда", lambda: bridge.send("mic"))
        self.menu.addAction("Остров и компаньон", lambda: self.request("island"))
        self.menu.addSeparator()
        self.menu.addAction("Выход", self.quit)
        self.tray.setContextMenu(self.menu)
        self.tray.activated.connect(self.activate)
        self.tray.show()
        self.bindings = {}
        self.shortcuts()
        self.paint_theme()
        prefs.changed.connect(self.preference)
        prefs.error.connect(self.notice)
        bridge.stateChanged.connect(self.apply_state)
        bridge.error.connect(self.notice)
        bridge.window.connect(self.window_message)
        island.mainRequested.connect(self.request)
        QApplication.instance().focusWindowChanged.connect(self.focus_changed)
        self.snow = Snow(self)
        self.tour = Tour(self)
        self.updates = Updates(self)
        self.go("home")
        if bridge.state:
            self.apply_state(bridge.state)
        QTimer.singleShot(0, self.guidebar.poll)

    def shortcuts(self):
        for k, (title, default) in SHORTCUTS.items():
            seq = QKeySequence(self.prefs["keys"].get(k, default))
            if k not in self.bindings:
                shortcut = QShortcut(seq, self)
                shortcut.activated.connect(lambda k=k: self.shortcut(k))
                self.bindings[k] = shortcut
            else:
                self.bindings[k].setKey(seq)
        self.rail.catalog.setText("Команды")
        seq = self.bindings["catalog"].key().toString().replace("+", " ")
        self.rail.catalog_key.setText(
            self.rail.catalog_key.fontMetrics().elidedText(seq, Qt.ElideRight, 77)
        )

    def shortcut(self, key):
        if self.tour.isVisible():
            self.tour.finish()
        if key == "command":
            if self.page not in ("chat", "home"):
                self.go("home")
            self.chat.prompt.setFocus()
        elif key == "catalog":
            self.chat.search()
        elif key == "new":
            self.new_chat()
        elif self.page == "projects":
            self.pages["projects"].shortcut(key)

    def guide(self, n):
        if n < 0:
            self.guidebar.show()
        elif n >= 4:
            self.guidebar.dismiss()
            self.tour.finish()
        else:
            self.tour.show_step(n)

    def preference(self, key):
        if key in ("theme", "custom", "radius"):
            reveal = capture(self) if key != "radius" else None
            self.paint_theme()
            if reveal:
                reveal()
        if key == "snow":
            self.sync_snow()
        if key == "edge":
            self.prefs.set("collapsed", self.prefs["edge"])
            self.set_rail(not self.prefs["collapsed"])
        if key in ("collapsed", "edge"):
            self.update_edge()
        if key == "keys":
            self.shortcuts()

    def paintEvent(self, event):
        with QPainter(self) as painter:
            painter.setRenderHint(QPainter.Antialiasing)
            painter.setBrush(self.surface)
            painter.setPen(self.outline)
            radius = self.prefs["radius"]
            painter.drawRoundedRect(QRectF(self.rect()).adjusted(0.5, 0.5, -0.5, -0.5), radius, radius)

    def paint_theme(self):
        # A shell-wide stylesheet re-polishes every previously visited page.
        # Scope it to the chrome and the visible page, including its icons.
        density = (self.bridge.state.get("selectedDensity") or {}).get("value")
        sheet = style(self.prefs, density)
        if sheet == getattr(self, "theme_sheet", None):
            return
        self.theme_sheet = sheet
        c = palette(self.prefs)
        self.surface = QColor(c["base"])
        self.outline = QColor(mix(c["card"], c["ink"], 0.115))
        for region in (self.rail, self.caption, self.bar, self.guidebar, self.stack.currentWidget()):
            self.style_region(region)
        self.sync_snow()
        self.toast.setStyleSheet(
            f"font:14px Inter;background:{c['ink']};color:{c['base']};padding:12px;border-radius:12px;"
        )
        self.update()

    def style_region(self, region):
        if getattr(region, "_applied_theme", None) != self.theme_sheet:
            if not hasattr(region, "_local_sheet"):
                region._local_sheet = region.styleSheet()
            region.setStyleSheet(self.theme_sheet + region._local_sheet)
            region._applied_theme = self.theme_sheet
            self.color_icons(region)

    def color_icons(self, root):
        c = palette(self.prefs)
        for b in root.findChildren(QPushButton):
            if b.property("intent"):
                continue
            if sym := b.property("symbol"):
                tint = c["onPrimary"] if b.objectName() == "primary" else c["ink"]
                if b.property("nav"):
                    tint = c["accent"] if b.isChecked() else c["dim"]
                b.setIcon(icon(sym, tint))

    def build(self, key):
        if key == "island":
            return Appearance(self.bridge, self.prefs, self.island)
        if key == "projects":
            from .workspace import Workspace

            return Workspace(self)
        if key == "voice":
            from .voice import Voice

            return Voice(self)
        if key == "models":
            from .models import Models

            return Models(self)
        if key == "extensions":
            from .extensions import Extensions

            return Extensions(self)
        from .settings import PANELS

        return PANELS[key](self)

    def go(self, key):
        reveal = (
            capture(self.stack)
            if self.page != key
            and self.page not in ("projects", "chat")
            and key not in ("projects", "chat")
            else None
        )
        if key not in self.pages:
            w = self.build(key)
            self.stack.addWidget(w)
            self.pages[key] = w
        target = self.pages[key]
        self.style_region(target)
        if key == "projects" and self.page != key:
            self.set_rail(False)
        elif self.page == "projects" and self.page != key:
            self.set_rail(not self.prefs["collapsed"])
        if "projects" in self.pages:
            self.pages["projects"].toolbar.setVisible(key == "projects")
        self.page = key
        self.stack.setCurrentWidget(target)
        self.rail.switch(key)
        self.header_title.setVisible(key != "home")
        self.rail.privacy.setVisible(
            key == "home" or (key == "chat" and self.bridge.state.get("isMemoryIncognitoEnabled", False))
        )
        self.position_header()
        if target == self.chat:
            self.chat.switch(key == "home")
        if hasattr(target, "activate"):
            target.activate()
        self.title()
        self.snow.refresh()
        if reveal:
            reveal()
        return target

    def title(self):
        s = self.bridge.state
        if self.page == "chat":
            text = (
                "Временный чат"
                if s.get("isMemoryIncognitoEnabled")
                else (s.get("transcript") or "Новый чат").split("\n")[0].removeprefix("> ")
            )
        else:
            text = PAGES[self.page][0] if self.page != "home" else ""
        self.caption.title.setText("")
        self.header_title.setText(
            "Настройки" if self.page in self.rail.prefs_nav else "Диалог" if self.page == "chat" else text
        )
        self.chat.thread_title.setText(text)
        self.rail.privacy.setVisible(
            self.page == "home" or (self.page == "chat" and bool(s.get("isMemoryIncognitoEnabled")))
        )

    def return_to_chat(self):
        self.go("chat" if self.bridge.state.get("transcript") else "home")

    def sections_menu(self):
        menu = Menu(self)
        for key, b in self.rail.prefs_nav.items():
            action = menu.addAction(b.text())
            action.setData(key)
        selected = menu.exec(self.compact_settings.mapToGlobal(self.compact_settings.rect().bottomLeft()))
        menu.deleteLater()
        if selected:
            self.go(selected.data())

    def position_header(self):
        home = self.page == "home"
        self.deck.layout().setContentsMargins(0, 0 if home else 48, 0, 0)
        self.bar.setGeometry(0, 8 if home else 0, self.deck.width(), 48)
        self.bar.raise_()
        if self.bar.property("overlay") != home:
            self.bar.setProperty("overlay", home)
            for w in [self.bar, *self.bar.findChildren(QPushButton)]:
                w.style().unpolish(w)
                w.style().polish(w)
        details = self.page in self.rail.prefs_nav
        compact = details and not self.rail_target
        self.compact_settings.setVisible(compact)
        pad = max(0, (self.deck.width() - 1020) // 2) if details else 0
        self.content.layout().setContentsMargins(pad, 0, pad, 0)
        self.caption.sidebar.setVisible(not self.rail_target)

    def new_chat(self):
        self.select("")

    def select(self, ident):
        def open_chat(_=None):
            self.bridge.send("chat.select", lambda _: (self.chat.reset(), self.go("chat")), value=ident)

        if self.bridge.state.get("isMemoryIncognitoEnabled"):
            self.bridge.send("private.end", open_chat)
        else:
            open_chat()

    def private(self):
        current = self.bridge.state.get("isMemoryIncognitoEnabled")
        self.bridge.send(
            "private.end" if current else "private.start",
            lambda _: (self.chat.reset(), self.go("home" if current else "chat")),
        )

    def update_edge(self):
        self.edge_open = False
        if self.prefs["edge"] and self.prefs["collapsed"] and self.isVisible():
            self.edge_watch.start()
        else:
            self.edge_watch.stop()

    def check_edge(self):
        if QApplication.activeModalWidget() or QApplication.activePopupWidget():
            return
        pos = self.mapFromGlobal(QCursor.pos())
        inside = self.rect().contains(pos)
        if not self.edge_open and inside and pos.x() < 10:
            self.set_rail(True)
            self.edge_open = True
        elif self.edge_open and (not inside or pos.x() > self.rail.width() + 24):
            self.set_rail(False)
            self.edge_open = False

    def draw_rail(self):
        width = round(self.rail.width() * self.slide.property("value"))
        self.drawer.setFixedWidth(width)
        self.rail.setGeometry(width - self.rail.width(), 0, self.rail.width(), self.drawer.height())
        self.rail.setVisible(width > 0)

    def set_rail(self, expanded):
        self.rail_target = expanded
        self.slide.travel(float(expanded), 235 if self.isVisible() and motion().enabled else 0)
        self.position_header()

    def collapse(self):
        self.prefs.set("collapsed", self.rail_target)
        self.set_rail(not self.prefs["collapsed"])
        self.position_header()

    def maximize(self):
        if self.isMaximized():
            self.showNormal()
        else:
            self.showMaximized()

    def resizeEvent(self, e):
        self.grip.move(self.width() - 18, self.height() - 18)
        self.grip.setVisible(not self.isMaximized())

    def jobs(self):
        self.tasks.open()
        self.tasks.apply_state(self.bridge.state)

    def themes(self):
        menu = Menu(self)
        for k, v in THEMES.items():
            item = menu.addAction(
                v[0], lambda k=k: (self.prefs.set("custom", {}), self.prefs.set("theme", k))
            )
            item.setCheckable(True)
            item.setChecked(self.prefs["theme"] == k)
            item.setProperty("swatch", v[6])
        menu.addSeparator()
        menu.addAction("Настроить оформление", lambda: self.go("island"))
        menu.exec(QCursor.pos())
        menu.deleteLater()

    def winter(self):
        self.prefs.set("snow", not self.prefs["snow"])

    def sync_snow(self):
        b = self.caption.snow
        on = self.prefs["snow"]
        c = palette(self.prefs)
        b.setChecked(on)
        b.setToolTip("Выключить снег" if on else "Включить снег")
        b.setAccessibleName(b.toolTip())
        b.setIcon(icon("flake", c["accent"] if on else mix(c["card"], c["dim"], 0.62)))

    def snow_help(self):
        from .widgets import Dialog

        d = Dialog(self, "Первый снег")
        d.add(
            wrap(
                "Проведите мышью вдоль снега без нажатия. Остановитесь, чтобы оставить ком. Снежки можно толкать друг другом."
            ),
            wrap(
                "Поднимите меньший снежок и отпустите над большим. Слишком тяжёлый ком раздавит основание. Третий добавит шапку и шарф."
            ),
            wrap(
                "Выньте основание или бросьте в снеговика большой снежок, и он рассыплется. Осколки пополняют снег на полке."
            ),
        )
        d.actions(cancel="Понятно")
        d.exec()

    def notice(self, text):
        if not self.isVisible():
            self.tray.showMessage("Artas", text)
            return
        self.toast.setText(text)
        self.toast.setMaximumWidth(min(600, self.width() - 60))
        self.toast.adjustSize()
        self.toast.move((self.width() - self.toast.width()) // 2, self.height() - self.toast.height() - 26)
        self.toast.raise_()
        self.toast.show()
        self.timeout.start()

    def apply_state(self, s):
        motion().enabled = s.get("companionMotionEnabled", True)
        self.caption.sync_logo()
        if self.last.get("selectedDensity") != s.get("selectedDensity"):
            self.paint_theme()
        self.chat.apply_state(s)
        if (
            not s.get("isBusy")
            and not s.get("responding")
            and any(self.last.get(k) != s.get(k) for k in ("transcript", "responding", "chatId", "isBusy"))
        ):
            self.rail.refresh()
        self.rail.privacy.setText(
            "Завершить временный" if s.get("isMemoryIncognitoEnabled") else "Временный чат"
        )
        n = len(s.get("queue") or []) + int(
            any(s.get(k) for k in ("isBusy", "responding", "isConfirmationRequired", "isAutonomousPaused"))
        )
        self.caption.jobs.setVisible(bool(n))
        self.caption.jobs.setText(f"В работе · {n}")
        self.title()
        self.tick()
        self.decision.apply_state(s)
        self.last = s

    def tick(self):
        until = self.bridge.state.get("liveUntil") or 0
        remaining = int(until / 1000 - time.time() + 0.99)
        self.caption.live.setVisible(remaining > 0)
        if remaining > 0:
            self.caption.live.setText(f"Стоп Live  {remaining // 60}:{remaining % 60:02}")
            if not self.ticker.isActive():
                self.ticker.start()
        else:
            self.ticker.stop()

    def eventFilter(self, obj, e):
        if e.type() == QEvent.Resize and obj == self.drawer:
            self.draw_rail()
        if e.type() == QEvent.Resize and obj == self.deck and hasattr(self, "bar"):
            self.position_header()
        return False

    def route_pointer(self, obj, e):
        if not hasattr(self, "tour") or self.tour.isVisible():
            return False
        if self.snow.filter_pointer(e):
            return True
        if e.type() == QEvent.MouseButtonPress:
            if (
                self.chat.matches.isVisible()
                and obj != self.chat.matches
                and not self.chat.matches.isAncestorOf(obj)
            ):
                self.chat.dismiss()
            pos = self.mapFromGlobal(e.globalPosition().toPoint())
            if not self.isMaximized() and e.button() == Qt.LeftButton and self.rect().contains(pos):
                edges = Qt.Edge(0)
                for hit, side in [
                    (pos.x() < 5, Qt.LeftEdge),
                    (pos.y() < 5, Qt.TopEdge),
                    (pos.x() >= self.width() - 5, Qt.RightEdge),
                    (pos.y() >= self.height() - 5, Qt.BottomEdge),
                ]:
                    if hit:
                        edges |= side
                if edges and self.windowHandle().startSystemResize(edges):
                    return True
        return False

    def activate(self, reason):
        if reason == QSystemTrayIcon.Trigger:
            self.window_message("toggle")

    def request(self, key):
        self.go(key)
        self.reveal()

    def window_message(self, action):
        if action == "exit":
            self.quit()
        elif (
            action == "toggle"
            and self.isVisible()
            and not self.isMinimized()
            and not self.decision.isVisible()
        ):
            self.hide()
        else:
            self.reveal()

    def reveal(self):
        if self.isMinimized():
            self.setWindowState(self.windowState() & ~Qt.WindowMinimized)
        self.show()
        self.raise_()
        self.activateWindow()
        if self.bridge.state.get("isConfirmationRequired"):
            self.decision.apply_state(self.bridge.state)
        elif self.page in ("home", "chat"):
            self.chat.prompt.setFocus()

    def focus_changed(self, *_):
        self.bridge.visibility(self.isVisible() and not self.isMinimized(), self.island.isActiveWindow())
        if self.isVisible() and self.bridge.state.get("hideOnBlur"):
            QTimer.singleShot(170, self.check_blur)

    def check_blur(self):
        if (
            not QApplication.focusWindow()
            and not QApplication.activeModalWidget()
            and self.bridge.state.get("hideOnBlur")
        ):
            self.hide()

    def showEvent(self, e):
        self.update_edge()
        self.focus_changed()

    def hideEvent(self, e):
        self.edge_watch.stop()
        if self.edge_open:
            self.set_rail(False)
        self.focus_changed()

    def keyPressEvent(self, e):
        if e.key() == Qt.Key_Escape:
            if self.chat.matches.isVisible():
                self.chat.dismiss()
            elif self.page in self.rail.prefs_nav:
                self.return_to_chat()
            elif self.page not in ("home", "chat"):
                self.go("home")
            else:
                self.close()
        else:
            super().keyPressEvent(e)

    def closeEvent(self, e):
        e.ignore()
        if not QSystemTrayIcon.isSystemTrayAvailable():
            self.quit()
        else:
            self.hide()

    def quit(self, *, restart=False):
        if "projects" in self.pages and not self.pages["projects"].can_quit():
            return
        self.updates.restart = restart
        self.updates.install_on_exit = restart or self.prefs["autoUpdate"]
        # Explicit exit already passed can_quit. A normal window close goes to the tray.
        QApplication.exit(0)

    def shutdown(self):
        self.removeEventFilter(self.snow)
        self.snow.timer.stop()
        self.prefs.set("geometry", bytes(self.saveGeometry().toBase64()).decode())
        if self.prefs.pending.isActive():
            self.prefs.flush()
        self.tray.hide()
        self.hide()
