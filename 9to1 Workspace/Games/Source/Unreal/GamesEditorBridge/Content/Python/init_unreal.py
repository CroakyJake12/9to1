"""Loaded by the Unreal Editor 6 Python plugin when 9to1GamesEditorBridge is enabled.

Starts the authenticated local bridge on the editor process. This file is never
run by the 9to1 repository build; the plugin is uncompiled/unverified until a
real UE6 editor is built and this plugin is enabled in a disposable project.
"""
from __future__ import annotations

import os
import secrets
import sys

_HERE = os.path.dirname(os.path.abspath(__file__))
if _HERE not in sys.path:
    sys.path.insert(0, _HERE)

import unreal  # type: ignore  # provided only by the Unreal Editor Python plugin

_STATE: dict = {}


def _shutdown() -> None:
    bridge = _STATE.get("server")
    handle = _STATE.get("tick")
    _STATE.clear()
    try:
        if handle is not None:
            unreal.unregister_slate_post_tick_callback(handle)
    except Exception:
        pass
    try:
        if bridge is not None:
            bridge.stop()
    except Exception:
        pass


def _start() -> None:
    from ninetoone_ue6_bridge.editor_adapter import CAPABILITIES, ENGINE_NAME, EditorAdapter, EditorDispatch
    from ninetoone_ue6_bridge.server import EditorBridgeServer

    commandlet = getattr(unreal.SystemLibrary, "is_running_commandlet", None)
    if callable(commandlet) and commandlet():
        return

    handshake = os.path.join(str(unreal.Paths.project_saved_dir()), "9to1", "editor-bridge.json")
    adapter = EditorAdapter()
    dispatch = EditorDispatch(adapter)
    server = EditorBridgeServer(
        handshake_path=handshake,
        token=secrets.token_hex(32),
        dispatch=dispatch.submit,
        engine_name=ENGINE_NAME,
        engine_version=str(unreal.SystemLibrary.get_engine_version()),
        project_name=os.path.basename(str(unreal.Paths.project_dir()).rstrip("/\\")),
        project_dir=str(unreal.Paths.project_dir()),
        capabilities=list(CAPABILITIES),
        command_timeout=30.0,
        log=lambda message: unreal.log(message),
    )
    server.start()
    handle = unreal.register_slate_post_tick_callback(lambda delta: dispatch.pump(delta))
    _STATE["server"] = server
    _STATE["tick"] = handle
    try:
        unreal.register_python_shutdown_callback(_shutdown)
    except Exception:
        pass


try:
    _start()
except Exception as error:  # do not crash the editor; report the real limitation
    unreal.log_error(f"9to1 Games Editor Bridge did not start: {type(error).__name__}: {error}")
