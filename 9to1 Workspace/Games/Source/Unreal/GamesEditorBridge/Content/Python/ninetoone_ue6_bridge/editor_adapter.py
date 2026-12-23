"""Unreal Engine 6 editor adapter for the 9to1 Games bridge.

This module is imported only inside the Unreal Editor 6 process by init_unreal.py.
It uses the real LevelEditorSubsystem methods declared in the UE6 source:
editor_request_begin_play, editor_request_end_play, is_in_play_in_editor,
set_play_session_paused, is_play_session_paused and save_all_dirty_levels.

It does NOT yet implement viewport embedding, selection, transaction/undo,
Scene Graph entity authoring, C# component hosting, asset import or packaging.
Those commands are refused as unsupported; nothing here claims them.
"""
from __future__ import annotations

import queue
import threading

import unreal

from .protocol import CommandError

ENGINE_NAME = "Unreal Engine 6"
CAPABILITIES = ("status", "play", "stop", "pause", "resume", "save")


class EditorAdapter:
    """Runs on the editor game thread through EditorDispatch.pump."""

    def __init__(self) -> None:
        self.capabilities = CAPABILITIES

    def status(self) -> dict:
        subsystem = self._subsystem()
        playing = bool(subsystem.is_in_play_in_editor())
        paused = bool(subsystem.is_play_session_paused()) if playing else False
        return {
            "engine": ENGINE_NAME,
            "engineVersion": str(unreal.SystemLibrary.get_engine_version()),
            "projectDir": str(unreal.Paths.project_dir()),
            "contentDir": str(unreal.Paths.project_content_dir()),
            "isPlaying": playing,
            "isPaused": paused,
            "capabilities": list(CAPABILITIES),
            "sceneGraphAuthoring": False,
            "csharpHosting": False,
            "viewportEmbedding": False,
        }

    def execute(self, command: str, args: dict) -> dict:
        if command == "status":
            return self.status()
        subsystem = self._subsystem()
        try:
            if command == "play":
                subsystem.editor_request_begin_play()
                return {"requested": "play"}
            if command == "stop":
                subsystem.editor_request_end_play()
                return {"requested": "stop"}
            if command == "pause":
                subsystem.set_play_session_paused(True)
                return {"paused": True}
            if command == "resume":
                subsystem.set_play_session_paused(False)
                return {"paused": False}
            if command == "save":
                return {"saved": bool(subsystem.save_all_dirty_levels())}
        except Exception as error:  # convert editor script errors to truthful refusals
            if command in ("pause", "resume"):
                raise CommandError("not_playing", "Start Play before pausing or resuming the session.") from error
            raise CommandError("editor_failed", f"Unreal Editor refused {command}: {error}") from error
        raise CommandError("unsupported_command", f"The editor bridge does not implement '{command}' in this version.")

    @staticmethod
    def _subsystem():
        subsystem = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem)
        if subsystem is None:
            raise CommandError("editor_unavailable", "The Level Editor subsystem is not available in this editor session.")
        return subsystem


class EditorDispatch:
    """Marshals requests from socket worker threads to the Slate game thread."""

    def __init__(self, adapter: EditorAdapter) -> None:
        self._adapter = adapter
        self._requests: queue.Queue = queue.Queue()

    def submit(self, command: str, args: dict, timeout: float) -> dict:
        event = threading.Event()
        holder: dict = {}
        self._requests.put((command, args, event, holder))
        if not event.wait(timeout):
            raise TimeoutError("The Unreal editor game thread did not drain the request before the timeout.")
        if "error" in holder:
            raise holder["error"]
        return holder["result"]

    def pump(self, _delta_seconds: float = 0.0) -> None:
        # Runs on the Slate/game thread only. Never call the editor API from a socket thread.
        while True:
            try:
                command, args, event, holder = self._requests.get_nowait()
            except queue.Empty:
                return
            try:
                holder["result"] = self._adapter.execute(command, args)
            except CommandError as error:
                holder["error"] = error
            except Exception as error:  # noqa: BLE001 - a correlated failure, never fake success
                holder["error"] = CommandError("editor_failed", f"{type(error).__name__}: {error}")
            finally:
                event.set()
