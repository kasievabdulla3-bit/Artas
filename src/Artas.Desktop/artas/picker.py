"""Shared Qt Quick list for actions and data-backed selectors."""

import time
from pathlib import Path

from PySide6.QtCore import QEventLoop, QPoint, Qt, QUrl, Signal
from PySide6.QtGui import QPainter
from PySide6.QtQuickWidgets import QQuickWidget
from PySide6.QtWidgets import QApplication, QComboBox, QMenu, QVBoxLayout, QWidget

from .motion import animated, channel, colors, motion
from .theme import mix


def item(title, marked=False, active=True, divider=False, swatch=""):
    return {
        "title": title,
        "marked": marked,
        "active": active and not divider,
        "divider": divider,
        "swatch": swatch,
        "danger": title.startswith(("Удалить", "Очистить", "Забыть")),
    }


class FadingList(QWidget):
    """Qt dismisses a Popup immediately. Finish its visual exit without holding focus."""

    def __init__(self, source):
        super().__init__(
            source.parentWidget().window(),
            Qt.ToolTip
            | Qt.FramelessWindowHint
            | Qt.WindowTransparentForInput
            | Qt.WindowDoesNotAcceptFocus
            | Qt.NoDropShadowWindowHint,
        )
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setAttribute(Qt.WA_ShowWithoutActivating)
        self.image = source.view.grabFramebuffer()
        self.setGeometry(source.geometry())
        self.corner = (
            self.width() if source.panel.property("rightAligned") else 0,
            self.height() if source.panel.property("upwards") else 0,
        )
        self.fade = channel(self, self.update)
        self.fade.settled.connect(self.deleteLater)
        self.fade.seek(1.0)
        self.show()
        self.fade.travel(0.0, 135)

    def paintEvent(self, e):
        with QPainter(self) as p:
            t = self.fade.property("value")
            p.setOpacity(t)
            p.setRenderHint(QPainter.SmoothPixmapTransform)
            p.translate(*self.corner)
            p.scale(0.96 + 0.04 * t, 0.96 + 0.04 * t)
            p.drawImage(-self.corner[0], -self.corner[1], self.image)


class Picker(QWidget):
    closed = Signal()

    def __init__(self, parent, entries, origin, offset=0, minimum=0):
        super().__init__(parent, Qt.Popup | Qt.FramelessWindowHint)
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setAttribute(Qt.WA_NoMouseReplay)
        self.setFocusPolicy(Qt.StrongFocus)
        self.setAccessibleName(parent.accessibleName() or "Варианты")
        self.chosen = -1
        self.entries = entries
        self.search = ""
        self.typed = 0
        self.options = [n for n, entry in enumerate(entries) if entry["active"]]
        self.view = QQuickWidget(motion().engine, self)
        self.view.setClearColor(Qt.transparent)
        self.view.setFocusPolicy(Qt.NoFocus)
        self.view.setResizeMode(QQuickWidget.SizeRootObjectToView)
        self.view.setSource(QUrl.fromLocalFile(str(Path(__file__).with_name("qml") / "PickList.qml")))
        self.panel = self.view.rootObject()
        if self.panel is None:
            raise RuntimeError(str([e.toString() for e in self.view.errors()]))
        form = QVBoxLayout(self)
        form.setContentsMargins(0, 0, 0, 0)
        form.addWidget(self.view)
        c = colors(parent)
        c.update(
            line=mix(c["card"], c["ink"], 0.2),
            hover=mix(c["card"], c["accent"], 0.16),
            pressed=mix(c["card"], c["accent"], 0.24),
            current=mix(c["card"], c["accent"], 0.08),
        )
        area = (QApplication.screenAt(origin) or parent.screen()).availableGeometry().adjusted(6, 6, -6, -6)
        height = min(24 + sum(9 if it["divider"] else 39 for it in entries), 375, area.height())
        self.setFixedSize(
            min(
                area.width(),
                max(
                    202,
                    minimum + 10,
                    max(self.fontMetrics().horizontalAdvance(it["title"]) + 115 for it in entries),
                ),
            ),
            height,
        )
        above = (
            area.bottom() - origin.y() < height
            and origin.y() - offset - area.top() > area.bottom() - origin.y()
        )
        right = origin.x() + self.width() > area.right()
        y = origin.y() - offset - height if above else origin.y()
        self.move(
            max(area.left(), min(origin.x() - 5, area.right() - self.width())),
            max(area.top(), min(y, area.bottom() - height)),
        )
        for k, v in (
            ("tones", c),
            ("motion", animated()),
            ("upwards", above),
            ("rightAligned", right),
            ("entries", entries),
        ):
            self.panel.setProperty(k, v)
        self.panel.selected.connect(self.accept)
        self.current = next(
            (i for i in self.options if entries[i]["marked"]), self.options[0] if self.options else -1
        )

    def showEvent(self, event):
        super().showEvent(event)
        self.panel.locate(self.current)
        self.panel.setProperty("opened", True)
        self.setFocus(Qt.PopupFocusReason)

    def hideEvent(self, event):
        if animated() and self.parentWidget().isVisible() and self.panel.property("opened"):
            FadingList(self)
        super().hideEvent(event)
        self.closed.emit()
        self.deleteLater()

    def accept(self, n):
        if n in self.options:
            self.chosen = n
            self.hide()

    def keyPressEvent(self, event):
        key = event.key()
        if key in (Qt.Key_Escape, Qt.Key_Tab, Qt.Key_Backtab, Qt.Key_F4):
            self.hide()
            return
        if not self.options:
            return
        current = self.panel.property("current")
        pos = self.options.index(current) if current in self.options else 0
        if key in (Qt.Key_Enter, Qt.Key_Return, Qt.Key_Space):
            self.accept(current)
            return
        steps = {Qt.Key_Up: -1, Qt.Key_Down: 1, Qt.Key_PageUp: -8, Qt.Key_PageDown: 8}
        if key in steps:
            pos = max(0, min(len(self.options) - 1, pos + steps[key]))
        elif key in (Qt.Key_Home, Qt.Key_End):
            pos = 0 if key == Qt.Key_Home else -1
        elif event.text().isprintable() and event.text():
            now = time.monotonic()
            self.search = (self.search if now - self.typed < 0.7 else "") + event.text().casefold()
            self.typed = now
            pos = next(
                (
                    p
                    for p, n in enumerate(self.options)
                    if self.entries[n]["title"].casefold().startswith(self.search)
                ),
                pos,
            )
        else:
            super().keyPressEvent(event)
            return
        self.panel.locate(self.options[pos])


class Choice(QComboBox):
    popup = None

    def __init__(self):
        super().__init__()
        self.setCursor(Qt.PointingHandCursor)
        self.setFocusPolicy(Qt.StrongFocus)
        self.currentTextChanged.connect(self.setToolTip)
        self.model().modelAboutToBeReset.connect(self.hidePopup)
        self.model().rowsAboutToBeRemoved.connect(self.hidePopup)
        self.model().rowsAboutToBeInserted.connect(self.hidePopup)

    def showPopup(self):
        if self.popup or not self.count():
            return
        self.setFocus(Qt.PopupFocusReason)
        entries = [
            item(
                self.itemText(i),
                i == self.currentIndex(),
                bool(self.model().index(i, 0).flags() & Qt.ItemIsEnabled),
            )
            for i in range(self.count())
        ]
        self.popup = Picker(
            self, entries, self.mapToGlobal(QPoint(0, self.height())), self.height(), self.width()
        )
        self.popup.closed.connect(self.commit)
        self.popup.show()

    def commit(self):
        n = self.popup.chosen
        self.popup = None
        super().hidePopup()
        if 0 <= n < self.count():
            self.setCurrentIndex(n)
            self.activated.emit(n)
            self.textActivated.emit(self.itemText(n))

    def hidePopup(self, *args):
        if self.popup:
            self.popup.hide()

    def keyPressEvent(self, event):
        if event.key() in (Qt.Key_Return, Qt.Key_Enter, Qt.Key_Space, Qt.Key_F4):
            self.showPopup()
        else:
            super().keyPressEvent(event)

    def wheelEvent(self, event):
        if self.hasFocus() or self.objectName() == "picker":
            super().wheelEvent(event)
        else:
            event.ignore()


class Menu(QMenu):
    """Preserve QAction semantics for commands, including checkable actions."""

    def exec(self, origin):
        actions = self.actions()
        if not actions:
            return None
        rows = [
            item(a.text(), a.isChecked(), a.isEnabled(), a.isSeparator(), a.property("swatch") or "")
            for a in actions
        ]
        view = Picker(self.parentWidget(), rows, origin)
        loop = QEventLoop(self)
        selected = []

        def finish():
            selected.append(view.chosen)
            loop.quit()

        view.closed.connect(finish)
        view.show()
        if not selected:
            loop.exec()
        action = actions[selected[0]] if selected and selected[0] >= 0 else None
        if action:
            action.trigger()
        return action
