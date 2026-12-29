from __future__ import annotations

import base64

from PySide6.QtCore import (
    QRectF,
    QSignalBlocker,
    QSize,
    Qt,
)
from PySide6.QtGui import QColor, QIcon, QPainter, QPixmap
from PySide6.QtWidgets import (
    QApplication,
    QCheckBox,
    QFileDialog,
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QLineEdit,
    QScrollArea,
    QSlider,
    QVBoxLayout,
    QWidget,
)

from .companions import FACES, TRIMS
from .controls import arrange, button, label
from .motion import animated, capture, channel, colors
from .ornaments import WEATHER
from .picker import Choice
from .preferences import RANGES
from .sticker import LIMIT, StickerCanvas, dimensions
from .studio import Gallery, Tile
from .theme import COLORS, THEMES, mix, palette
from .widgets import primary, wrap


def row(title, control, hint=""):
    name = label(title)
    name.setWordWrap(True)
    control.setAccessibleName(title)
    if hint:
        note = label(hint, "muted")
        note.setWordWrap(True)
        name = arrange(name, note, vertical=True, gap=2)
    return arrange((name, 1), control, gap=15, margin=5)


def group(*parts):
    frame = QFrame()
    frame.setObjectName("card")
    layout = QVBoxLayout(frame)
    layout.setSpacing(6)
    layout.setContentsMargins(15, 13, 15, 13)
    for part in parts:
        layout.addWidget(part)
    return frame


def select(items, value, callback):
    choice = Choice()
    for key, text in items.items():
        choice.addItem(text, key)
    choice.setCurrentIndex(max(0, choice.findData(value)))
    choice.activated.connect(lambda _: callback(choice.currentData()))
    return choice


class Switch(QCheckBox):
    def __init__(self, title, *, compact=False):
        super().__init__(title)
        self.compact = compact
        self.position = 0.0
        self.animation = None
        self.toggled.connect(self.tween)
        self.setCursor(Qt.PointingHandCursor)
        self.setMinimumHeight(22 if compact else 36)
        self.setToolTip(title)

    def tween(self, value):
        if not self.isVisible() or not animated():
            if self.animation:
                self.animation.seek(float(value))
            self.position = float(value)
            self.update()
            return
        if not self.animation:
            self.animation = channel(self, self.update)
        self.animation.seek(self.position)
        self.animation.travel(float(value), 150)

    def sizeHint(self):
        size = super().sizeHint()
        return QSize(size.width() + (20 if self.compact else 30), max(self.minimumHeight(), size.height()))

    def hitButton(self, p):
        return self.rect().contains(p)

    def paintEvent(self, e):
        if self.animation and self.animation.property("moving"):
            self.position = self.animation.property("value")
        else:
            self.position = float(self.isChecked())
        c = colors(self)
        w, h = (34, 18) if self.compact else (44, 25)
        inset = 2 if self.compact else 3
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            if not self.isEnabled():
                p.setOpacity(0.55)
            x = self.width() - w - 2
            y = (self.height() - h) / 2
            p.setPen(QColor(c["ink"]))
            p.drawText(
                self.rect().adjusted(2, 0, -w - 8, 0),
                Qt.AlignVCenter | Qt.AlignLeft,
                self.fontMetrics().elidedText(self.text(), Qt.ElideRight, x - 7),
            )
            if self.hasFocus():
                p.drawRoundedRect(QRectF(x - 2, y - 2, w + 4, h + 4), h / 2 + 2, h / 2 + 2)
            p.setPen(Qt.NoPen)
            off, on = ("#464f67", "#74d6ac") if self.compact else ("#8395ab", c["primary"])
            p.setBrush(QColor(mix(off, on, self.position)))
            p.drawRoundedRect(QRectF(x, y, w, h), h / 2, h / 2)
            p.setBrush(QColor(mix("#ffffff", "#142334", self.position)) if self.compact else Qt.white)
            size = h - inset * 2
            p.drawEllipse(QRectF(x + inset + self.position * (w - h), y + inset, size, size))


def tick(title, value, callback):
    switch = Switch(title)
    switch.setChecked(value)
    switch.toggled.connect(callback)
    switch.setCursor(Qt.PointingHandCursor)
    return switch


class Page(QScrollArea):
    def __init__(self):
        super().__init__()
        self.scroll = None
        self.verticalScrollBar().sliderPressed.connect(self.stop_scroll)
        self.setWidgetResizable(True)
        self.setFrameShape(QFrame.NoFrame)
        self.content = QWidget()
        self.body = QVBoxLayout(self.content)
        self.body.setSpacing(19)
        self.body.setContentsMargins(22, 18, 22, 32)
        self.body.setAlignment(Qt.AlignTop)
        self.content.setObjectName("blank")
        self.setWidget(self.content)
        self.setStyleSheet("QScrollArea, QScrollArea > QWidget > QWidget {background:transparent;}")

    def stop_scroll(self):
        if self.scroll and self.scroll.property("moving"):
            self.scroll.seek(self.verticalScrollBar().value())

    def hideEvent(self, event):
        self.stop_scroll()
        super().hideEvent(event)

    def keyPressEvent(self, event):
        self.stop_scroll()
        super().keyPressEvent(event)

    def wheelEvent(self, event):
        bar = self.verticalScrollBar()
        delta = event.angleDelta().y()
        if (
            not animated()
            or not event.pixelDelta().isNull()
            or event.modifiers()
            or not delta
            or not bar.maximum()
            or event.phase() != Qt.NoScrollPhase
        ):
            self.stop_scroll()
            super().wheelEvent(event)
            return
        if not self.scroll:
            self.scroll = channel(self, self.scroll_frame)
        pos = bar.value()
        remaining = self.target - pos if self.scroll.property("moving") else 0
        # Carry unspent distance only on consecutive steps in the same direction.
        if delta * remaining > 0:
            remaining = 0
        step = min(
            bar.pageStep(), max(30, self.fontMetrics().height() * 2) * QApplication.wheelScrollLines()
        )
        self.target = min(bar.maximum(), max(bar.minimum(), round(pos + remaining - step * delta / 120)))
        self.scroll.seek(pos)
        self.scroll.travel(self.target, 160)
        event.accept()

    def scroll_frame(self):
        self.verticalScrollBar().setValue(round(self.scroll.property("value")))

    def add(self, *widgets):
        for widget in widgets:
            self.body.addWidget(widget)


class Appearance(Page):
    def __init__(self, bridge, prefs, island):
        super().__init__()
        self.bridge, self.prefs, self.island = bridge, prefs, island
        self.checks = {}
        self.options = {}
        self.canvas = StickerCanvas(island.sticker, island)
        self.show_island = tick("На экране", False, lambda value: bridge.send("island", value=value))
        self.motion = tick("Анимации", False, lambda value: bridge.send("motion", value=value))
        self.body.setSpacing(14)
        self.add(arrange(label("Внешний вид", "heading"), None, self.motion, self.show_island, gap=20))
        self.tabs = {}
        self.tabbar = self.segment(
            {"look": "Остров", "window": "Темы", "gif": "Свой GIF", "behavior": "Поведение"},
            self.tabs,
            self.display,
        )
        self.add(self.tabbar)
        self.preview = {}
        self.preview_bar = self.segment(
            {"rest": "Ожидание", "music": "Музыка", "voice": "Голос"}, self.preview, self.simulate
        )
        self.live = arrange(
            self.canvas,
            arrange(label("Предпросмотр", "subtitle"), None, self.preview_bar),
            vertical=True,
            gap=9,
        )
        self.add(self.live)
        self.panels = {}
        self.current = None
        self.options["kind"] = {}
        self.options["dock"] = {}
        kinds = self.segment(
            {"island": "Остров", "companion": "Компаньон"},
            self.options["kind"],
            lambda v: self.choose("kind", v),
        )
        docks = self.segment(
            {"left": "Слева", "center": "По центру", "right": "Справа"},
            self.options["dock"],
            lambda v: self.choose("dock", v),
        )
        self.faces = self.gallery("face", FACES, 7, 113)
        self.exterior = select(TRIMS, prefs["trim"], lambda v: prefs.set("trim", v))
        self.interior = select(WEATHER, prefs["weather"], lambda v: prefs.set("weather", v))
        self.exterior.setAccessibleName("Украшение по краю")
        self.interior.setAccessibleName("Эффект внутри острова")
        self.panel(
            "look",
            arrange(label("Персонаж", "subtitle"), None, kinds),
            self.faces,
            group(
                arrange(label("По краю"), (self.exterior, 1), label("Внутри"), (self.interior, 1), gap=12),
                row("Расположение", docks),
                self.range("zoom", "Масштаб"),
                self.range("opacity", "Непрозрачность"),
                self.range("intensity", "Движение"),
            ),
        )
        prefs.changed.connect(self.sync)
        bridge.stateChanged.connect(self.apply_state)
        self.apply_state(bridge.state)
        self.simulate("rest")
        self.display("look")
        self.sync()

    def build_gif(self):
        prefs = self.prefs
        self.behind = tick("За персонажем", False, lambda value: prefs.set(self.layer_key(), value))
        self.gif_tools = arrange(
            arrange(self.behind, self.switch("cutout", "Убрать фон"), gap=20),
            arrange(
                button("Сбросить положение", self.canvas.reset, "refresh"),
                None,
                button("Убрать", lambda: prefs.set("gif", ""), "bin"),
            ),
            vertical=True,
        )
        self.panel(
            "gif",
            group(
                arrange(
                    label("Свой GIF", "subtitle"),
                    None,
                    button("Логотип Artas", lambda: prefs.set("gif", "artas")),
                    primary("Выбрать GIF", self.pick, "plus"),
                ),
                wrap(
                    "GIF до 600 КБ. Перетащите его мышью и потяните за угол. С клавиатуры используйте стрелки, + и −."
                ),
                self.gif_tools,
            ),
        )

    def build_window(self):
        prefs, bridge = self.prefs, self.bridge
        self.density = Choice()
        self.density.activated.connect(lambda _: bridge.send("density", value=self.density.currentData()))
        self.name = QLineEdit(prefs["nickname"])
        self.name.setMaxLength(40)
        self.name.setMinimumWidth(222)
        self.name.setPlaceholderText("Как к вам обращаться")
        self.name.editingFinished.connect(lambda: prefs.set("nickname", self.name.text().strip()))
        self.themes = self.gallery("theme", {k: v[0] for k, v in THEMES.items()}, 5, 97)
        self.swatches = {}
        self.custom_panel = arrange(vertical=True)
        self.custom_panel.hide()
        self.custom_toggle = button("Своя палитра", self.expand_palette, "palette")
        self.custom_toggle.setCheckable(True)
        self.snow_anchor = select(
            {"both": "На окне и поле ввода", "input": "На поле ввода", "edge": "На окне"},
            prefs["snowAnchor"],
            lambda v: prefs.set("snowAnchor", v),
        )
        self.panel(
            "window",
            arrange(label("Цветовая тема", "subtitle"), None, self.custom_toggle),
            self.themes,
            self.custom_panel,
            group(
                self.switch("scene", "Зимний пейзаж"),
                self.switch("snow", "Снег"),
                row("Где лежит снег", self.snow_anchor),
                arrange(
                    button("Как лепить снеговиков", lambda: self.window().snow_help()),
                    None,
                    button("Расчистить", lambda: self.window().snow.clear()),
                ),
            ),
            group(
                row("Обращение", self.name),
                row("Плотность", self.density),
                self.range("radius", "Скругление", " пкс"),
                self.switch("edge", "Раскрывать меню у края окна"),
            ),
        )

    def build_behavior(self):
        self.panel(
            "behavior",
            group(
                self.switch("gaze", "Следить глазами за курсором"),
                self.switch("music", "Реагировать на звук и показывать плеер Windows"),
                self.switch("hover", "Показывать быстрые действия при наведении"),
                self.switch("fluid", "Подсвечивать край"),
                self.switch("night", "Затемнять ночью"),
                self.switch("full", "Скрывать в полноэкранных приложениях"),
                self.switch("sensors", "Показывать загрузку процессора и памяти"),
                self.switch("notify", "Раскрывать при смене этапа"),
                self.switch("sleep", "Сворачивать в полоску через 15 секунд"),
            ),
        )

    def panel(self, key, *items):
        page = arrange(*items, vertical=True, gap=13)
        self.panels[key] = page
        self.add(page)

    def simulate(self, mode):
        for k, b in self.preview.items():
            b.setChecked(k == mode)
        self.canvas.simulate(mode)

    def display(self, key):
        reveal = capture(self.viewport()) if self.current and self.current != key else None
        if key not in self.panels:
            builders = {"gif": self.build_gif, "window": self.build_window, "behavior": self.build_behavior}
            builders[key]()
            if hasattr(self.window(), "color_icons"):
                self.window().color_icons(self.panels[key])
            self.apply_state(self.bridge.state)
            self.sync()
        self.current = key
        self.live.setVisible(key != "window")
        for value, pane in self.panels.items():
            pane.setVisible(value == key)
        for value, b in self.tabs.items():
            b.setChecked(value == key)
        self.stop_scroll()
        self.verticalScrollBar().setValue(0)
        if reveal:
            reveal()

    def segment(self, items, controls, callback):
        box = QFrame()
        box.setObjectName("segments")
        layout = QHBoxLayout(box)
        layout.setContentsMargins(3, 3, 3, 3)
        layout.setSpacing(2)
        for key, text in items.items():
            b = button(text, lambda k=key: callback(k))
            b.setCheckable(True)
            controls[key] = b
            layout.addWidget(b, 1)
        return box

    def choose(self, key, value):
        if key == "theme" and self.prefs["custom"]:
            self.prefs.set("custom", {})
        self.prefs.set(key, value)
        self.sync(key)

    def gallery(self, key, items, cols, size):
        choices = {
            v: Tile(key, v, text, lambda value: self.choose(key, value)) for v, text in items.items()
        }
        self.options[key] = choices
        return Gallery(choices, cols, size)

    def expand_palette(self):
        if not self.swatches:
            self.custom_panel.layout().addWidget(self.palette_controls())
            self.sync("custom")
        self.custom_panel.setVisible(self.custom_toggle.isChecked())

    def palette_controls(self):
        colors = QWidget()
        grid = QGridLayout(colors)
        grid.setContentsMargins(0, 0, 0, 0)
        for i, (key, title) in enumerate(
            zip(
                COLORS,
                (
                    "Фон",
                    "Панели",
                    "Подложки",
                    "Текст",
                    "Подписи",
                    "Акцент",
                    "Кнопки",
                    "Текст кнопок",
                    "Успех",
                    "Ошибка",
                ),
            )
        ):
            b = button(title, lambda k=key: self.edit_color(k))
            self.swatches[key] = b
            grid.addWidget(b, i // 2, i % 2)
        return group(
            colors, arrange(None, button("Сбросить цвета", lambda: self.prefs.set("custom", {}), "refresh"))
        )

    def edit_color(self, key):
        from PySide6.QtWidgets import QColorDialog

        color = QColorDialog.getColor(QColor(palette(self.prefs)[key]), self, self.swatches[key].text())
        if color.isValid():
            self.prefs.set("custom", {**self.prefs["custom"], key: color.name()})

    def layer_key(self):
        return "pbehind" if self.prefs["kind"] == "companion" else "behind"

    def sync(self, key=""):
        if key in ("intensity", ""):
            self.canvas.motion_changed()
        if "window" in self.panels and key in ("", "theme", "custom"):
            for name, b in self.swatches.items():
                c = palette(self.prefs)[name]
                pix = QPixmap(20, 20)
                pix.fill(QColor(c))
                b.setIcon(QIcon(pix))
                b.setToolTip(c)
        for setting, choice in (
            ("trim", self.exterior),
            ("weather", self.interior),
            ("snowAnchor", getattr(self, "snow_anchor", None)),
        ):
            if choice is not None and key in ("", setting):
                choice.setCurrentIndex(choice.findData(self.prefs[setting]))
        self.interior.setEnabled(self.prefs["kind"] == "island")
        for name, options in self.options.items():
            for value, b in options.items():
                b.setChecked(self.prefs[name] == value)
        for k, b in self.checks.items():
            with QSignalBlocker(b):
                b.setChecked(self.prefs[k])
        if "gif" not in self.panels:
            return
        with QSignalBlocker(self.behind):
            self.behind.setChecked(self.prefs[self.layer_key()])
        self.gif_tools.setVisible(bool(self.prefs["gif"]))

    def apply_state(self, s):
        for b, key in [(self.show_island, "companionEnabled"), (self.motion, "companionMotionEnabled")]:
            with QSignalBlocker(b):
                b.setChecked(bool(s.get(key)))
        if "window" not in self.panels:
            return
        if not self.density.count():
            for item in s.get("densityOptions", []):
                self.density.addItem(item.get("label", item["value"]), item["value"])
        self.density.setCurrentIndex(self.density.findData((s.get("selectedDensity") or {}).get("value")))

    def range(self, key, name, suffix="%"):
        slider = QSlider(Qt.Horizontal)
        slider.setAccessibleName(name)
        slider.setRange(*RANGES[key])
        slider.setValue(self.prefs[key])
        slider.setMinimumWidth(155)
        value = label(str(self.prefs[key]) + suffix)
        value.setMinimumWidth(54)
        slider.valueChanged.connect(lambda n: value.setText(f"{n}{suffix}"))
        if key == "radius":
            slider.setTracking(False)
            slider.sliderMoved.connect(lambda n: value.setText(f"{n}{suffix}"))
        slider.valueChanged.connect(lambda n: self.prefs.set(key, n))
        return row(name, arrange(slider, value))

    def switch(self, key, title):
        self.checks[key] = tick(title, self.prefs[key], lambda checked: self.prefs.set(key, checked))
        return self.checks[key]

    def pick(self):
        path, _ = QFileDialog.getOpenFileName(self, "Свой GIF", "", "GIF (*.gif)")
        if not path:
            return
        try:
            with open(path, "rb") as f:
                raw = f.read(LIMIT + 1)
            dimensions(raw)
            self.prefs.set("gif", base64.b64encode(raw).decode("ascii"))
            if self.island.sticker.frame.isNull():
                self.prefs.set("gif", "")
                raise ValueError("Не удалось декодировать GIF")
            self.ensureWidgetVisible(self.canvas)
            self.canvas.setFocus()
        except (ValueError, OSError) as exc:
            self.window().notice("Не удалось открыть GIF. " + str(exc))
