"""Playback metadata stays local. Never open a recording device or fetch artwork."""

from __future__ import annotations

import asyncio
import math
import queue
import sys
import threading
import time
from dataclasses import dataclass

from PySide6.QtCore import QObject, Signal


@dataclass(frozen=True)
class Track:
    title: str = ""
    artist: str = ""
    playing: bool = False
    previous: bool = False
    toggle: bool = False
    next: bool = False
    source: str = ""
    start: float = 0
    duration: float = 0
    position: float = 0
    updated: float = 0
    rate: float = 1
    seek: bool = False

    @property
    def identity(self):
        return self.source, self.title, self.artist

    def elapsed(self, now=None):
        # Windows reports the last seek/play/pause event, not a ticking position.
        delta = (
            max(0, (time.time() if now is None else now) - self.updated)
            if self.playing and self.updated
            else 0
        )
        return min(self.duration, max(0, self.position + self.rate * delta))

    def ticks(self, seconds):
        return round((self.start + max(0, min(self.duration, seconds))) * 10_000_000)


def timeline(session, info):
    try:
        meta = session.get_timeline_properties()
        start = meta.start_time.total_seconds()
        duration = meta.end_time.total_seconds() - start
        if not 0 < duration <= 7 * 86400:
            return {}
        updated = meta.last_updated_time.timestamp()
        return {
            "start": start,
            "duration": duration,
            "position": meta.position.total_seconds() - start,
            "updated": max(0, updated),
            "rate": float(info.playback_rate or 1.0),
            "seek": bool(info.controls.is_playback_position_enabled),
        }
    except (AttributeError, OSError, OverflowError, TypeError, ValueError):
        return {}


class MediaSession(QObject):
    changed = Signal(object)
    failure = Signal(str)

    def __init__(self, parent=None):
        super().__init__(parent)
        self._stop = threading.Event()
        self._thread = None
        self._generation = 0
        self._commands = queue.Queue(maxsize=5)
        self._track = Track()

    @property
    def track(self):
        return self._track

    def enable(self, enabled):
        if enabled and self._thread is None and sys.platform == "win32":
            self._generation += 1
            self._stop = threading.Event()
            self._commands = queue.Queue(maxsize=5)
            self._thread = threading.Thread(
                target=self._run, daemon=True, args=(self._generation, self._stop, self._commands)
            )
            self._thread.start()
        elif not enabled and self._thread:
            self._generation += 1
            self._stop.set()
            self._thread = None
            self._publish(Track())

    def request(self, command, seconds=None):
        if command == "seek" and (seconds is None or not math.isfinite(seconds)):
            return
        if command in ("previous", "toggle", "next", "seek") and getattr(self._track, command):
            try:
                self._commands.put_nowait((self._track, command, seconds))
            except queue.Full:
                self.failure.emit("Плеер ещё обрабатывает запрос")

    def _publish(self, track):
        if self._track != track:
            self._track = track
            self.changed.emit(track)

    def _run(self, generation, stop, commands):
        try:
            from winrt.windows.media.control import (
                GlobalSystemMediaTransportControlsSessionManager as Manager,
            )
            from winrt.windows.media.control import (
                GlobalSystemMediaTransportControlsSessionPlaybackStatus as Status,
            )
        except (ImportError, OSError):
            self.failure.emit("Управление плеером недоступно в этой версии Windows")
            return

        async def watch():
            manager = await Manager.request_async()
            while not stop.is_set():
                session = manager.get_current_session()
                track = Track()
                if session:
                    info = session.get_playback_info()
                    c = info.controls
                    props = await session.try_get_media_properties_async()
                    track = Track(
                        (props.title or "")[:160],
                        (props.artist or "")[:100],
                        info.playback_status == Status.PLAYING,
                        c.is_previous_enabled,
                        c.is_play_pause_toggle_enabled,
                        c.is_next_enabled,
                        session.source_app_user_model_id,
                        **timeline(session, info),
                    )
                if stop.is_set() or generation != self._generation:
                    return
                self._publish(track)
                for _ in range(14):
                    if stop.is_set():
                        return
                    try:
                        expected, action, seconds = commands.get_nowait()
                    except queue.Empty:
                        await asyncio.sleep(0.05)
                        continue
                    target = manager.get_current_session()
                    if not target or target.source_app_user_model_id != expected.source:
                        break
                    if action == "seek":
                        current = await target.try_get_media_properties_async()
                        if (
                            stop.is_set()
                            or generation != self._generation
                            or (current.title or "")[:160] != expected.title
                            or (current.artist or "")[:100] != expected.artist
                        ):
                            break
                        if not await target.try_change_playback_position_async(expected.ticks(seconds)):
                            self.failure.emit("Перемотка недоступна")
                        break
                    method = {
                        "previous": target.try_skip_previous_async,
                        "toggle": target.try_toggle_play_pause_async,
                        "next": target.try_skip_next_async,
                    }[action]
                    if not await method():
                        self.failure.emit("Плеер отклонил команду")
                    break

        while not stop.is_set():
            try:
                asyncio.run(watch())
            except (OSError, RuntimeError, AttributeError, ValueError):
                if generation == self._generation:
                    self._publish(Track())
                stop.wait(3)
