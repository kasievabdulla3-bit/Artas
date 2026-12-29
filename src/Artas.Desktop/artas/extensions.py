from __future__ import annotations

import json
import re
from pathlib import Path

from PySide6.QtGui import QIcon
from PySide6.QtWidgets import QFileDialog, QSpinBox, QVBoxLayout, QWidget

from .appearance import group, row, select, tick
from .controls import arrange, button, label
from .scene import ASSETS
from .sections import Sections
from .widgets import Dialog, clear, confirm, editor, field, primary, wrap

METHODS = {
    "tools/call": "Вызвать инструмент",
    "resources/list": "Список ресурсов",
    "resources/read": "Прочитать ресурс",
    "prompts/list": "Список промптов",
    "prompts/get": "Получить промпт",
}
TRUST = {
    "untrusted": "Только проверка подключения",
    "readonly": "Инструменты с readOnlyHint",
    "confirmed": "Вызовы с подтверждением",
}


def images(text):
    matches = re.findall(r"""https://[^\s"<>?\\#]+?\.(?:png|jpe?g)(?=$|[\s"',)])""", text, re.IGNORECASE)
    return list(dict.fromkeys(matches))[:5]


class Extensions(Sections):
    def __init__(self, host):
        super().__init__(host, "Расширения", tools=[primary("Добавить MCP", self.add_server)])
        self.blocks = []
        for i in range(3):
            block = QWidget()
            box = QVBoxLayout(block)
            box.setContentsMargins(0, 0, 0, 0)
            self.blocks.append(box)
            self.pages[0].addWidget(block)
        self.skills = []
        self.servers = []
        self.tools = []
        self.epoch = 0

    def activate(self):
        self.bridge.send("media.list", self.media)
        self.bridge.send("skills.list", self.library)
        self.load_servers()

    def display(self, n, *items):
        box = self.blocks[n]
        clear(box)
        for w in items:
            box.addWidget(w)
            self.host.color_icons(w)

    def media(self, data):
        options = data["choices"]
        keys = {
            "openverse": "Openverse",
            "wikimedia": "Wikimedia · через Википедию",
            "pinterest": "Pinterest",
            "partner": "Партнёрский поиск Pinterest (США) вместо моих пинов",
        }
        controls = {k: tick(text, options[k], lambda _: None) for k, text in keys.items()}
        controls["pinterest"].setIcon(QIcon(str(ASSETS / "pinterest.png")))

        def save():
            self.bridge.send(
                "media.save",
                lambda _: self.host.notice("Источники сохранены"),
                **{k: c.isChecked() for k, c in controls.items()},
            )

        def test():
            self.bridge.send(
                "media.test",
                lambda r: self.host.notice(f"Проверка по запросу «design» · найдено пинов {r}"),
                value=controls["partner"].isChecked(),
            )

        tools = [primary("Сохранить", save), button("Токен Pinterest", self.pin)]
        if data["configured"]:
            tools.extend([button("Проверить", test), button("Отключить", lambda: self.pin(True))])
        self.display(
            0,
            group(
                label("Иллюстрации для презентаций", "subtitle"),
                wrap(
                    "При разрешённом поиске Artas подбирает изображения к содержанию слайдов. В локальном режиме используются вложения."
                ),
                *controls.values(),
                wrap(
                    (
                        "Токен хранится в Windows"
                        if data["configured"]
                        else "Для Pinterest нужен токен доступа"
                    )
                    + " · Значок Pinterest от Icons8"
                ),
                arrange(*tools, None),
            ),
        )

    def pin(self, remove=False):
        token = ""
        if remove:
            if not confirm(
                self, "Отключить Pinterest?", "Удалить сохранённый токен из Windows?", "Удалить"
            ):
                return
        else:
            d = Dialog(self, "Pinterest")
            secret = field("Токен API Pinterest", password=True)
            d.add(secret, wrap("После сохранения выберите Pinterest среди источников."))
            d.actions(primary("Сохранить", d.accept))
            if not d.exec():
                return
            token = secret.text().strip()
            secret.clear()
            if not token:
                return self.host.notice("Введите токен.")
        self.bridge.send("media.key", lambda _: self.bridge.send("media.list", self.media), value=token)

    def library(self, data):
        self.skills = data["skills"]
        parts = [
            arrange(
                (wrap("Инструкции Markdown", "subtitle"), 1),
                button("Импорт", self.import_file),
                button("Создать", self.edit),
            ),
            wrap("Включённые инструкции применяются к общему чату. Файлы хранятся локально."),
        ]
        for item in self.skills:
            parts.append(
                row(
                    item["name"],
                    arrange(
                        button(
                            "Отключить" if item["enabled"] else "Включить",
                            lambda it=item: self.change_skill(it),
                        ),
                        button("Правка", lambda it=item: self.edit(it)),
                        button("Удалить", lambda it=item: self.change_skill(it, True)),
                    ),
                    f"{len(item['content'])} символов",
                )
            )
        self.display(1, group(*parts))

    def import_file(self):
        path = QFileDialog.getOpenFileName(self, "Импорт инструкции", "", "Markdown (*.md *.markdown)")[0]
        if not path:
            return
        try:
            with open(path, "rb") as f:
                raw = f.read(48001)
            if len(raw) > 48000:
                raise ValueError
            self.edit({"name": Path(path).stem, "content": raw.decode("utf-8-sig")})
        except (ValueError, OSError):
            self.host.notice("Нужен файл Markdown в UTF-8 до 12 000 символов.")

    def edit(self, skill=None):
        data = skill or {}
        d = Dialog(self, "Инструкция Markdown", 660)
        d.resize(660, 500)
        title = field("Название", data.get("name"))
        title.setMaxLength(100)
        text = editor("Содержание", data.get("content"), mono=True)
        status = wrap("До 12 000 символов. Новая инструкция включается сразу.")

        def done(r):
            if r["success"]:
                d.accept()
                self.bridge.send("skills.list", self.library)
            else:
                status.setText(r["message"])
            save_btn.setEnabled(True)

        def fail(msg):
            status.setText(msg)
            save_btn.setEnabled(True)

        def save():
            if not title.text().strip() or not text.toPlainText().strip():
                return fail("Заполните название и содержание.")
            save_btn.setEnabled(False)
            self.bridge.send(
                "skills.update" if data.get("id") else "skills.import",
                done,
                failed=fail,
                id=data.get("id"),
                name=title.text(),
                value=text.toPlainText(),
            )

        save_btn = primary("Сохранить", save)
        d.add(title, text, status)
        d.actions(save_btn)
        d.exec()

    def change_skill(self, item, delete=False):
        if delete and not confirm(self, "Удалить инструкцию?", item["name"], "Удалить"):
            return

        def done(r):
            self.report(r)
            self.bridge.send("skills.list", self.library)

        self.bridge.send(
            "skills.delete" if delete else "skills.enable", done, id=item["id"], enabled=not item["enabled"]
        )

    def load_servers(self):
        self.epoch += 1
        epoch = self.epoch

        def store(servers):
            if epoch != self.epoch:
                return
            self.servers = servers
            self.tools = []
            self.show_servers()
            if servers:
                self.bridge.send("mcp.tools", loaded)

        def loaded(items):
            if epoch == self.epoch:
                self.tools = items
                self.show_servers()

        self.bridge.send("mcp.servers", store)

    def show_servers(self):
        parts = [
            label("Серверы MCP", "heading"),
            wrap("Проверка и обновление могут запустить программу или отправить сетевой запрос."),
        ]
        if not self.servers:
            parts.append(wrap("Серверы пока не подключены."))
        for s in self.servers:
            tools = [t for t in self.tools if t["serverId"] == s["id"]]
            buttons = [
                button("Настроить", lambda s=s: self.add_server(s)),
                button(
                    "Выключить" if s["enabled"] else "Включить",
                    lambda s=s: self.op("server.enable", s, value=not s["enabled"]),
                ),
                button("Проверить", lambda s=s: self.op("server.test", s)),
                button("Удалить", lambda s=s: self.op("server.delete", s)),
            ]
            actions = []
            if s["enabled"]:
                actions.append(primary("Запрос", lambda s=s: self.request(s)))
            actions.append(button("Обновить инструменты", lambda s=s: self.op("tools.refresh", s)))
            if s["useBearerCredential"]:
                actions.append(button("Токен", lambda s=s: self.token(s)))
            parts.append(
                group(
                    wrap(s["displayName"] + f"   ·   инструментов {len(tools)}", "subtitle"),
                    wrap(s.get("url") or s["command"]),
                    arrange(*buttons, None),
                    arrange(*actions, None),
                    *(
                        [
                            row(
                                t["name"],
                                button("Открыть", lambda s=s, t=t: self.request(s, t)),
                                t.get("description"),
                            )
                            for t in tools
                        ]
                        if s["enabled"]
                        else []
                    ),
                )
            )
        self.display(2, *parts)

    def op(self, action, server, **kw):
        if action == "server.delete" and not confirm(
            self, "Отключить и удалить сервер?", server["displayName"], "Удалить"
        ):
            return

        def done(result):
            self.report(result)
            if action == "tools.refresh":
                self.host.notice("Список инструментов обновлён.")
            self.load_servers()

        self.bridge.send("mcp." + action, done, id=server["id"], **kw)

    def add_server(self, previous=None):
        data = previous or {}
        d = Dialog(self, "Настроить MCP" if previous else "Подключить MCP", 635)
        ident = field("Идентификатор", data.get("id"))
        ident.setEnabled(not previous)
        name = field("Название", data.get("displayName"))
        address = field("HTTPS URL или полный путь к программе", data.get("url") or data.get("command"))
        args = field("Аргументы JSON", json.dumps(data.get("arguments") or [], ensure_ascii=False))
        cwd = field("Рабочая папка · необязательно", data.get("workingDirectory"))
        trust = select(TRUST, list(TRUST)[min(2, data.get("trustLevel", 0))], lambda _: None)
        timeout = QSpinBox()
        timeout.setRange(1, 120)
        timeout.setValue(data.get("timeoutSeconds", 30))
        enabled = tick("Включить", data.get("enabled", True), lambda _: None)
        bearer = tick("Токен для HTTPS", data.get("useBearerCredential", False), lambda _: None)
        status = wrap("Подключайте только доверенные программы и серверы.")

        def web():
            return address.text().strip().lower().startswith(("https:", "http:"))

        def sync(*_):
            args.setVisible(not web())
            cwd.setVisible(not web())
            bearer.setVisible(web())

        address.textChanged.connect(sync)
        sync()

        def save():
            try:
                params = [] if web() else json.loads(args.text() or "[]")
                if not isinstance(params, list) or not all(isinstance(s, str) for s in params):
                    raise ValueError
            except ValueError:
                return status.setText('Нужен список аргументов, например ["server.js"].')
            endpoint = address.text().strip()
            self.bridge.send(
                "mcp.server.save",
                lambda _: (d.accept(), self.load_servers()),
                failed=status.setText,
                id=ident.text().strip(),
                displayName=name.text().strip() or ident.text(),
                transport="streamable_http" if web() else "stdio",
                args=params,
                trustLevel=trust.currentData(),
                workingDirectory="" if web() else cwd.text().strip(),
                enabled=enabled.isChecked(),
                command="" if web() else endpoint,
                url=endpoint if web() else "",
                useBearerCredential=web() and bearer.isChecked(),
                timeoutSeconds=timeout.value(),
            )

        d.add(
            arrange(ident, name),
            address,
            args,
            cwd,
            row("Доступ", trust),
            row("Таймаут, сек.", timeout),
            arrange(enabled, bearer, None),
            status,
        )
        d.actions(primary("Сохранить", save))
        d.exec()

    def token(self, s):
        d = Dialog(self, s["displayName"])
        secret = field("Токен", password=True)
        d.add(wrap(s["url"]), secret)

        def remove():
            if confirm(d, "Удалить токен?", s["displayName"], "Удалить"):
                self.op("server.credential.clear", s)
                d.reject()

        d.actions(button("Удалить", remove), primary("Сохранить", d.accept))
        if d.exec():
            self.op("server.credential.set", s, value=secret.text().strip())
        secret.clear()

    def request(self, s, tool=None):
        d = Dialog(self, s["displayName"], 640)
        endpoint = s.get("url") or s["command"]
        name = field("Имя или URI", (tool or {}).get("name"))
        args = editor("Аргументы JSON", "{}", mono=True)
        info = wrap("Перед выполнением вы увидите все данные запроса.")

        def sync(key):
            args.setEnabled(key in ("tools/call", "prompts/get"))
            name.setEnabled(not key.endswith("/list"))

        method = select(METHODS, "tools/call", sync)

        def send():
            params = args.toPlainText() if args.isEnabled() else "{}"
            try:
                if not isinstance(json.loads(params), dict):
                    raise TypeError
            except (ValueError, TypeError):
                return info.setText("Аргументы должны быть объектом JSON.")
            data = {
                "id": s["id"],
                "method": method.currentData(),
                "target": name.text() if name.isEnabled() else "",
                "args": params,
            }
            summary = (
                endpoint
                + "\nСервер получит эти данные. Инструмент может изменить файлы или внешние сервисы.\n\n"
                + json.dumps(data, ensure_ascii=False, indent=2)
            )
            if not confirm(d, "Подтвердите запрос MCP", summary, "Выполнить один раз"):
                return
            d.accept()
            self.bridge.send(
                "mcp.manual" if data["method"] == "tools/call" else "mcp.catalog",
                self.response,
                approved=True,
                **data,
            )

        d.add(wrap(endpoint), method, name)
        if tool:
            d.add(editor("Схема", tool.get("inputSchemaJson") or "{}", True, True))
        d.add(args, info)
        d.actions(primary("Проверить запрос", send))
        d.exec()

    def response(self, result):
        text = (result.get("text") or result.get("message")) if isinstance(result, dict) else result
        d = Dialog(self, "Ответ MCP", 665)
        d.resize(665, 475)
        d.add(editor("Результат", text or "Нет данных", True, True))
        links = images(text or "") if isinstance(result, dict) and result.get("success") else []
        if links:
            d.actions(primary(f"Для презентации · {len(links)}", d.accept), cancel="Закрыть")
            if d.exec():
                self.bridge.send(
                    "media.urls", lambda _: self.host.notice("Ссылки добавлены в текущий чат."), urls=links
                )
        else:
            d.actions(cancel="Закрыть")
            d.exec()
