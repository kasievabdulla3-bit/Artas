from __future__ import annotations

from PySide6.QtWidgets import QProgressBar

from .appearance import Page, row
from .controls import arrange, button, label
from .widgets import Dialog, clear, editor, primary, wrap


class Decision(Dialog):
    """Only the currently displayed revision can be approved."""

    def __init__(self, parent, bridge):
        super().__init__(parent, "Нужно подтверждение", 630)
        self.resize(630, 430)
        self.bridge = bridge
        self.risk = wrap("", "error")
        self.action = editor("Операция", "", True)
        self.approve = primary("Подтвердить", lambda: self.send("approve"))
        self.cancel = button("Отменить", lambda: self.send("cancel"))
        self.approve.setAutoDefault(False)
        self.add(self.risk, self.action, arrange(None, self.cancel, self.approve))
        self.revision = None
        self.requesting = False

    def apply_state(self, s):
        if not s.get("isConfirmationRequired"):
            self.revision = None
            self.hide()
            return
        if self.revision != s["revision"]:
            self.revision = s["revision"]
            self.risk.setText((s.get("confirmation") or {}).get("riskText") or "")
            self.action.setPlainText(s.get("confirmationText") or "")
            self.requesting = False
            self.cancel.setFocus()
        self.cancel.setEnabled(not self.requesting)
        self.approve.setEnabled(not self.requesting and s.get("canConfirm", False))
        if self.parent().isVisible() and not self.isVisible():
            self.open()
            self.cancel.setFocus()

    def send(self, op):
        if self.requesting or self.revision is None:
            return
        self.requesting = True
        self.approve.setEnabled(False)
        self.cancel.setEnabled(False)

        def failed(message):
            self.requesting = False
            self.apply_state(self.bridge.state)
            self.risk.setText(message)

        self.bridge.send(op, failed=failed, revision=self.revision)

    def reject(self):
        self.send("cancel")


class Jobs(Dialog):
    def __init__(self, parent, bridge):
        super().__init__(parent, "В работе", 635)
        self.resize(635, 532)
        self.bridge = bridge
        self.page = Page()
        self.add(self.page)
        self.actions(cancel="Закрыть")
        self.signature = None
        bridge.stateChanged.connect(self.apply_state)

    def apply_state(self, s):
        if not self.isVisible():
            return
        signature = [
            s.get(k)
            for k in (
                "queue",
                "plan",
                "statusText",
                "responding",
                "canPause",
                "canStop",
                "canResume",
                "isRestoredQueueAwaitingResume",
            )
        ]
        if signature == self.signature:
            return
        self.signature = signature
        clear(self.page.body)
        plan = s.get("plan") or {}
        self.page.add(
            wrap(plan.get("objective") or s.get("operatorStateText") or "Нет задач", "subtitle"),
            wrap(s.get("statusText") or ""),
        )
        if plan:
            progress = QProgressBar()
            progress.setValue(round(plan.get("progressValue") or 0))
            self.page.add(progress, wrap(plan.get("progressText") or ""))
            for i, step in enumerate(plan.get("steps", []), 1):
                self.page.add(
                    row(
                        str(i) + ". " + step["instruction"],
                        label(step.get("statusText") or ""),
                        step.get("detailsText"),
                    )
                )
        ctrls = []
        for flag, op, text in [
            ("canPause", "pause", "Пауза"),
            ("canResume", "resume", "Продолжить"),
            ("canStop", "stop", "Стоп"),
            ("responding", "chat.stop", "Остановить ответ"),
            ("isRestoredQueueAwaitingResume", "queue.resume", "Продолжить очередь"),
        ]:
            if s.get(flag):
                ctrls.append(button(text, lambda op=op: self.bridge.send(op)))
        queue = s.get("queue") or []
        self.page.add(arrange(*ctrls, None), label(f"Очередь · {len(queue)}", "subtitle"))
        for index, text in enumerate(queue):
            self.page.add(
                row(
                    text,
                    button(
                        "Убрать", lambda i=index, q=text: self.bridge.send("queue.remove", index=i, value=q)
                    ),
                )
            )
