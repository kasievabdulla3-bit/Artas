"""Small native controls shared by dialogs, settings and the workspace."""

from __future__ import annotations

from PySide6.QtCore import QEvent, QRectF, Qt, Signal
from PySide6.QtGui import QColor, QFont, QPainter
from PySide6.QtWidgets import (
    QDialog,
    QFrame,
    QLineEdit,
    QPlainTextEdit,
    QPushButton,
    QSizePolicy,
    QVBoxLayout,
    QWidget,
)

from .controls import arrange, button, icon, label
from .motion import animated, channel, colors


def primary(text, fn, symbol=None):
    w = button(text, fn, symbol)
    w.setObjectName("primary")
    return w


def flat(text, fn, symbol=None, hint=None):
    w = button(text, fn, symbol, tooltip=hint)
    w.setFlat(True)
    return w


def wrap(text, name="muted"):
    w = label(text, name)
    w.setWordWrap(True)
    w.setTextInteractionFlags(Qt.TextSelectableByMouse | Qt.TextSelectableByKeyboard)
    return w


def field(title, text="", password=False):
    w = QLineEdit()
    w.setAccessibleName(title)
    w.setPlaceholderText(title)
    w.setClearButtonEnabled(True)
    if password:
        w.setEchoMode(QLineEdit.Password)
    w.setText(text or "")
    return w


def editor(title, text="", readonly=False, mono=False):
    w = QPlainTextEdit()
    w.setAccessibleName(title)
    w.setPlaceholderText(title)
    w.setReadOnly(readonly)
    w.setPlainText(text or "")
    if mono:
        w.setFont(QFont("Consolas", 11))
        w.setStyleSheet('font:14px "Consolas"')
    w.setTabChangesFocus(True)
    return w


def clear(box):
    while box.count():
        item = box.takeAt(0)
        if w := item.widget():
            w.hide()
            w.deleteLater()


class Clip(QWidget):
    """Single line that never forces the parent wider than its viewport."""

    def __init__(self, text="", name="muted"):
        super().__init__()
        self.value = label("", name)
        self.value.setParent(self)
        self.text = ""
        self.setMinimumHeight(23)
        self.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
        self.setText(text)

    def setText(self, text):
        self.text = text or ""
        self.setToolTip(self.text)
        self.fit()

    def resizeEvent(self, e):
        self.fit()

    def fit(self):
        self.value.setGeometry(self.rect())
        self.value.setText(
            self.value.fontMetrics().elidedText(self.text.replace("\n", " "), Qt.ElideRight, self.width())
        )


class Veil(QWidget):
    def __init__(self, parent):
        super().__init__(parent)
        self.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.strength = 0.0

    def paintEvent(self, e):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            p.setPen(Qt.NoPen)
            p.setBrush(QColor(14, 22, 44, round(75 * self.strength)))
            p.drawRoundedRect(QRectF(self.rect()), 15, 15)


class Dialog(QDialog):
    def __init__(self, parent, title, width=530):
        super().__init__(parent, Qt.Dialog | Qt.FramelessWindowHint)
        self.host = parent.window()
        self.prefs = getattr(self.host, "prefs", None)
        self.setAttribute(Qt.WA_TranslucentBackground)
        self.setWindowTitle(title)
        self.setAccessibleName(title)
        self.setObjectName("sheet")
        self.setWindowModality(Qt.WindowModal)
        self.resize(width, 140)
        self.requested_size = None
        self.scrim = Veil(self.host)
        self.scrim.hide()
        self.destroyed.connect(self.scrim.deleteLater)
        self.transition = channel(self, self.reveal)
        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        card = QFrame(self)
        card.setObjectName("card")
        layout.addWidget(card)
        self.box = QVBoxLayout(card)
        self.box.setContentsMargins(20, 16, 20, 19)
        self.box.setSpacing(13)
        self.heading = label(title, "subtitle")
        self.heading.setWordWrap(True)
        self.heading.setToolTip(title)
        self.close_action = flat("", self.reject, "close", "Закрыть · Esc")
        self.close_action.setFixedWidth(34)
        self.close_action.setFocusPolicy(Qt.TabFocus)
        self.add(arrange((self.heading, 1), self.close_action))
        self.setStyleSheet("QDialog#sheet {background:transparent;}")

    def add(self, *widgets):
        for w in widgets:
            self.box.addWidget(w)

    def actions(self, *buttons, cancel="Отмена"):
        back = button(cancel, self.reject)
        self.add(arrange(None, back, *buttons, gap=8))

    def reveal(self):
        amount = self.transition.property("value")
        self.scrim.strength = amount
        self.scrim.update()
        self.setWindowOpacity(amount)

    def eventFilter(self, obj, e):
        if obj == self.host and e.type() == QEvent.Resize:
            self.scrim.setGeometry(self.host.rect())
        return False

    def showEvent(self, e):
        if hasattr(self.host, "style_region"):
            self.host.style_region(self)
        super().showEvent(e)
        c = colors(self)
        self.close_action.setIcon(icon("close", c["dim"]))
        for b in self.findChildren(QPushButton):
            if b.property("symbol"):
                b.setIcon(
                    icon(b.property("symbol"), c["onPrimary"] if b.objectName() == "primary" else c["dim"])
                )
        self.host.installEventFilter(self)
        self.scrim.setGeometry(self.host.rect())
        self.scrim.show()
        self.scrim.raise_()
        area = self.host.screen().availableGeometry()
        if self.requested_size is None:
            self.requested_size = self.size()
        wanted = self.requested_size
        width = min(
            wanted.width(),
            max(428, round(wanted.width() * 0.86)),
            self.host.width() - 36,
            area.width() - 32,
        )
        h = max(self.minimumSizeHint().height(), self.layout().heightForWidth(width))
        height = min(
            max(h, wanted.height() if wanted.height() < 280 else round(wanted.height() * 0.9)),
            self.host.height() - 30,
            area.height() - 32,
        )
        self.resize(width, height)
        pos = self.host.mapToGlobal(self.host.rect().center()) - self.rect().center()
        self.move(
            max(area.left(), min(area.right() - self.width() + 1, pos.x())),
            max(area.top(), min(area.bottom() - self.height() + 1, pos.y())),
        )
        self.transition.seek(0.0)
        self.reveal()
        self.transition.travel(1.0, 200 if animated() else 0)

    def hideEvent(self, e):
        self.host.removeEventFilter(self)
        self.scrim.hide()
        self.transition.seek(1.0)
        super().hideEvent(e)


def confirm(parent, title, text, yes="Продолжить"):
    d = Dialog(parent, title)
    if len(text) > 380 or text.count("\n") > 5:
        d.add(editor("Подробности", text, True))
        d.resize(590, 415)
    else:
        d.add(wrap(text, ""))
    d.actions(primary(yes, d.accept))
    return bool(d.exec())


class Prompt(QPlainTextEdit):
    submitted = Signal()
    navigate = Signal(int)
    dismissed = Signal()

    def __init__(self, hint="Чем могу помочь?"):
        super().__init__()
        self.setObjectName("prompt")
        self.setPlaceholderText(hint)
        self.setAccessibleName(hint)
        self.setTabChangesFocus(True)
        self.setFixedHeight(56)
        self.suggesting = False
        self.document().documentLayout().documentSizeChanged.connect(self.fit)

    def fit(self, *_):
        self.setFixedHeight(
            max(
                40, min(146, round(self.document().size().height() * self.fontMetrics().lineSpacing()) + 12)
            )
        )

    def keyPressEvent(self, e):
        if e.key() in (Qt.Key_Return, Qt.Key_Enter) and not e.modifiers() & Qt.ShiftModifier:
            if not e.isAutoRepeat():
                self.submitted.emit()
        elif self.suggesting and e.key() in (Qt.Key_Up, Qt.Key_Down):
            self.navigate.emit(1 if e.key() == Qt.Key_Down else -1)
        elif self.suggesting and e.key() == Qt.Key_Escape:
            self.dismissed.emit()
        else:
            super().keyPressEvent(e)
