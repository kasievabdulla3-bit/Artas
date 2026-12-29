from PySide6.QtGui import QColor

THEMES = {
    "frost": (
        "Иней",
        "#f4f8fc",
        "#fcfdff",
        "#e6eef7",
        "#172b47",
        "#526780",
        "#285db5",
        "#265dc1",
        "#fafcff",
        "#126747",
        "#ad314a",
    ),
    "mint": (
        "Мята",
        "#f2f8f6",
        "#fcfffc",
        "#e3efec",
        "#193f39",
        "#496862",
        "#117267",
        "#117267",
        "#f9fffb",
        "#1c6743",
        "#aa2e43",
    ),
    "rose": (
        "Сакура",
        "#fcf6f7",
        "#fffcfc",
        "#f4e8ec",
        "#482639",
        "#755767",
        "#993769",
        "#a33c68",
        "#fffafa",
        "#126747",
        "#ad2844",
    ),
    "dusk": (
        "Сумерки",
        "#1d2434",
        "#272f43",
        "#333e54",
        "#f4f7ff",
        "#b3c2d8",
        "#91baff",
        "#3766bd",
        "#f9fbff",
        "#79dcba",
        "#ff98ad",
    ),
    "night": (
        "Ночь",
        "#090c12",
        "#11151e",
        "#181e29",
        "#f5f8ff",
        "#a1acc0",
        "#9cbfff",
        "#3066ce",
        "#fcfdff",
        "#60dbb1",
        "#ff8c90",
    ),
}
COLORS = ("base", "card", "fill", "ink", "dim", "accent", "primary", "onPrimary", "positive", "danger")


def palette(prefs):
    values = THEMES.get(prefs["theme"], THEMES["frost"])[1:]
    colors = dict(zip(COLORS, values))
    for k, v in prefs["custom"].items():
        if (
            k in colors
            and isinstance(v, str)
            and QColor.isValidColorName(v)
            and v.startswith("#")
            and len(v) == 7
        ):
            colors[k] = v
    return colors


def dark(prefs):
    return QColor(palette(prefs)["base"]).lightness() < 128


def mix(a, b, t):
    l, r = QColor(a), QColor(b)
    return QColor(*(round(x * (1 - t) + y * t) for x, y in zip(l.getRgb()[:3], r.getRgb()[:3]))).name()


def style(prefs, density="comfortable"):
    c = palette(prefs)
    r = prefs["radius"]
    k = min(12, r)
    unit = {"compact": 24, "spacious": 34}.get(density, 29)
    edge = mix(c["card"], c["ink"], 0.115)
    focus = mix(c["card"], c["accent"], 0.14)
    panel = mix(c["base"], c["fill"], 0.62)
    return f"""
    QWidget {{font: 14px "Inter";color:{c["ink"]};}}
    QTabBar::close-button {{image:url(artas:close.svg);width:15px;height:15px;}}
    QTabBar::close-button:hover {{background:{focus};}}
    QProgressBar#setupProgress {{border:none;background:{edge};border-radius:3px;}}
    QProgressBar#setupProgress::chunk {{background:{c["accent"]};border-radius:3px;}}
    QTabWidget::pane {{ border:0;background:{c["card"]}; }}
    QTabBar::tab {{ padding:7px 10px;background:{panel};color:{c["dim"]};border-radius:7px; }}
    QTabBar::tab:selected {{color:{c["ink"]};background:{c["card"]};border-bottom:2px solid {c["accent"]};}}
    QSplitter::handle {{background:{edge};}}
    QSplitter::handle:hover {{background:{c["accent"]};}}
    QWidget#workspace QPushButton[flat="true"] {{padding:2px 6px; min-height:24px;}}
    QWidget#workspace QTreeWidget::item {{padding:4px 1px;}}
    QFrame#divider {{background:{edge};}}
    QWidget#rail {{background:{panel};border-bottom-left-radius:{r}px;}}
    QWidget#card, QFrame#card, QFrame#composer {{background:{c["card"]};border:1px solid {edge};border-radius:{r}px;}}
    QWidget#composer {{border-radius:{r + 6}px;}}
    QWidget#composer[focus="true"] {{border-color:{c["accent"]};}}
    QWidget#blank, QScrollArea, QScrollArea > QWidget > QWidget {{background:transparent; border:none;}}
    QAbstractScrollArea, QTreeWidget, QListWidget {{background:{c["card"]};border:none;outline:none;selection-background-color:{focus};selection-color:{c["ink"]};}}
    QTreeWidget::item,QListWidget::item {{padding:5px;border-radius:6px;}}
    QTreeWidget::item:hover,QListWidget::item:hover {{background:{c["fill"]};}}
    QLineEdit,QPlainTextEdit,QTextEdit,QSpinBox,QDoubleSpinBox,QComboBox {{
        background:{c["base"]}; border:1px solid {edge}; border-radius:{k}px;
        padding:4px 10px; min-height:{unit - 6}px; selection-background-color:{c["primary"]};
        selection-color:{c["onPrimary"]};
    }}
    QComboBox {{padding-right:23px;}}
    QComboBox::drop-down {{border:0;width:23px;}}
    QComboBox::down-arrow {{image:url(artas:down-{"dark" if dark(prefs) else "light"}.svg);width:12px;height:12px;}}
    QPlainTextEdit#prompt {{font-size:16px;background:transparent;border:none;padding:3px;}}
    QListWidget#recent {{background:transparent;font-size:13px;color:{c["dim"]};}}
    QListWidget#recent::item {{padding:7px;}}
    QListWidget::item:selected, QTreeWidget::item:selected {{background:{focus};color:{c["accent"]};}}
    QPlainTextEdit#prompt {{placeholder-text-color:{c["dim"]};}}
    QLineEdit#command {{font-size:16px;background:transparent; border:0; padding:6px;min-height:30px;}}
    QLineEdit:focus,QPlainTextEdit:focus,QTextEdit:focus,QComboBox:focus {{border-color:{c["accent"]};}}
    QComboBox QAbstractItemView,QMenu,QDialog {{background:{c["card"]};color:{c["ink"]};}}
    QMenu {{padding:5px; border:1px solid {edge};}}
    QMenu::item {{padding:7px 17px;border-radius:6px;}}
    QMenu::item:selected {{background:{focus};}}
    QPushButton {{background:{c["fill"]}; border:1px solid transparent;
      min-height:{unit}px; padding:3px 11px; border-radius:{k}px;}}
    QPushButton[nav="true"] {{text-align:left;background:transparent;padding:4px 11px;}}
    QPushButton[flat="true"] {{background:transparent;min-height:24px;padding:3px 7px;}}
    QPushButton:hover, QPushButton[flat="true"]:hover, QPushButton[nav="true"]:hover {{background:{focus};}}
    QPushButton:checked, QPushButton[nav="true"]:checked {{background:{focus};color:{c["accent"]};border-color:{mix(c["card"], c["accent"], 0.33)};font-weight:600;}}
    QPushButton:focus {{border-color:{c["accent"]};}}
    QPushButton:pressed {{background:{mix(c["card"], c["accent"], 0.24)};}}
    QPushButton#primary {{background:{c["primary"]}; color:{c["onPrimary"]};font-weight:600;}}
    QPushButton#primary:hover {{background:{mix(c["primary"], c["ink"], 0.24)};}}
    QPushButton#danger {{color:{c["danger"]};}}
    QPushButton:disabled, QWidget:disabled {{color:{c["dim"]};}}
    QCheckBox {{spacing:10px;min-height:{unit}px;}}
    QCheckBox::indicator {{width:18px;height:18px;border-radius:6px;border:1px solid {c["dim"]};background:{c["card"]};}}
    QCheckBox::indicator:checked {{background:{c["primary"]};border:4px solid {focus};width:12px;height:12px;}}
    QLabel#title {{font:700 33px "Manrope";}}
    QLabel#heading {{font:700 26px "Manrope";}}
    QLabel#subtitle {{font-size:16px;font-weight:600;}}
    QLabel#muted {{font-size:13px;color:{c["dim"]};}}
    QLabel#error {{color:{c["danger"]};}}
    QSlider::groove:horizontal {{background:{edge};height:5px;border-radius:2px;}}
    QSlider::sub-page:horizontal {{background:{c["accent"]};border-radius:2px;}}
    QSlider::handle:horizontal {{background:{c["primary"]};width:15px;border-radius:7px;margin:-5px 0;}}
    QScrollBar:vertical {{background:transparent; width:8px;}}
    QScrollBar::handle:vertical {{background:{mix(c["card"], c["ink"], 0.23)};min-height:24px;border-radius:4px;}}
    QScrollBar::add-line:vertical,QScrollBar::sub-line:vertical {{height:0;}}
    QPushButton[caption="true"] {{border-radius:11px;min-height:21px;padding:2px 6px;}}
    QPushButton#hide:hover {{background:{mix(c["danger"], c["base"], 0.81)};}}
    QWidget#subNav {{background:transparent;}}
    QLabel#sectionLabel {{font-size:13px;font-weight:600;color:{c["dim"]};padding:18px 10px 6px;}}
    QFrame#segments {{background:{panel};border:1px solid {edge}; border-radius:14px;}}
    QFrame#segments QPushButton {{background:transparent;color:{c["dim"]};border:1px solid transparent;min-height:28px;padding:3px 8px;font-size:13px; border-radius:10px;}}
    QFrame#segments QPushButton:checked {{color:{c["accent"]};background:{c["card"]};border-color:{edge};font-weight:600;}}
    QFrame#segments QPushButton:focus {{border-color:{c["accent"]};}}
    QLineEdit:focus,QPlainTextEdit:focus,QComboBox:focus {{border:1px solid {c["accent"]};}}
    QWidget#subNav QPushButton {{font-size:14px;min-height:32px;padding:4px 12px;}}
    QWidget#pageHeader {{border-bottom:1px solid {edge};font-size:13px;}}
    QWidget#pageHeader[overlay="true"] {{border:none;}}
    QWidget#pageHeader[overlay="true"] QPushButton {{background:{mix(c["card"], c["base"], 0.2)};min-height:26px;border-radius:12px;font-size:12px;}}
    QWidget#pageHeader[overlay="true"] QPushButton:hover {{background:{c["card"]};}}
    QPushButton#keycap {{font:12px "Consolas";border:1px solid {edge};border-radius:9px;min-height:26px;}}
    QWidget#subNav QPushButton:checked {{background:{c["card"]};border-color:{edge};font-weight:600;}}
    QPushButton#newThread {{background:{c["card"]};font-size:13px;font-weight:600;}}
    QPushButton#newThread:hover {{background:{focus};}}
    QWidget#rail QPushButton[nav="true"] {{font-size:14px;min-height:30px;}}
    QFrame#composer QPushButton {{padding:0;min-height:36px;border-radius:14px;}}
    QComboBox#picker {{font:12px "Inter";color:{c["dim"]};background:transparent;border:none;padding:3px 21px 3px 5px;}}
    QComboBox#picker:hover {{background:{focus};}}
    QPushButton[intent="true"] {{font-size:13px;border-radius:14px;padding:4px 14px;}}
    QToolTip {{background:{c["ink"]}; color:{c["base"]}; padding:5px; border:0;}}
    """
