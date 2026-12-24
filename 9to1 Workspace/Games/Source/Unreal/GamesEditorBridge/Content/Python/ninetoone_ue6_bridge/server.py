"""Local authenticated JSON-lines server for the 9to1 Games editor bridge.

Only 127.0.0.1 is bound and only an ephemeral port is used. The server has no
Unreal import: the plugin supplies a dispatch callable that runs editor work on
the game thread. protocol.py + server.py can therefore be exercised with a
fixture handler outside the editor; such a run is contract evidence only and is
never UE6 editor verification.
"""
from __future__ import annotations

import hmac
import json
import os
from pathlib import Path
import secrets
import socket
import socketserver
import threading
from typing import Callable

from .protocol import (
    MAX_MESSAGE_BYTES,
    PROTOCOL,
    CommandError,
    ProtocolError,
    decode,
    encode,
    require_int,
    require_string,
)


class EditorBridgeServer:
    HANDSHAKE_FILE_NAME = "editor-bridge.json"

    def __init__(
        self,
        handshake_path: str | os.PathLike[str],
        token: str | None,
        dispatch: Callable[[str, dict, float], dict],
        engine_version: str,
        project_name: str,
        project_dir: str,
        capabilities: list[str] | tuple[str, ...],
        engine_name: str = "Unreal Engine 6",
        command_timeout: float = 8.0,
        log: Callable[[str], None] | None = None,
    ):
        if token is None:
            token = secrets.token_hex(32)
        if len(token) < 32 or len(token) > 256 or any(character not in "0123456789abcdefABCDEF" for character in token):
            raise ValueError("The bridge token must be 32 to 256 hexadecimal characters.")
        self.handshake_path = Path(handshake_path).expanduser().absolute()
        self._token = token
        self._dispatch = dispatch
        self.engine_name = engine_name
        self.engine_version = engine_version
        self.project_name = project_name
        self.project_dir = project_dir
        self.capabilities = tuple(sorted(set(capabilities)))
        self.command_timeout = command_timeout
        self._log = log
        self._server: socketserver.ThreadingTCPServer | None = None
        self._thread: threading.Thread | None = None
        self._port = 0
        self._stopped = threading.Event()

    @property
    def port(self) -> int:
        return self._port

    def start(self) -> None:
        if self._server is not None:
            raise RuntimeError("The editor bridge is already started.")
        if self.handshake_path.is_symlink():
            raise RuntimeError("The editor bridge handshake path is a link; refusing to write it.")

        bridge = self

        class Handler(socketserver.BaseRequestHandler):
            def handle(self) -> None:
                bridge._handle(self.request)

        class Server(socketserver.ThreadingTCPServer):
            allow_reuse_address = True
            daemon_threads = True

            def server_bind(self) -> None:
                super().server_bind()

        self._server = Server(("127.0.0.1", 0), Handler)
        self._port = int(self._server.server_address[1])
        self._thread = threading.Thread(target=self._server.serve_forever, name="9to1-ue6-editor-bridge", daemon=True)
        self._thread.start()
        self._write_handshake()
        self._log_message(f"listening on 127.0.0.1:{self._port}")

    def stop(self) -> None:
        self._stopped.set()
        server, self._server = self._server, None
        if server is not None:
            server.shutdown()
            server.server_close()
        thread, self._thread = self._thread, None
        if thread is not None and thread is not threading.current_thread():
            thread.join(timeout=2.0)
        self._remove_handshake()

    def _log_message(self, message: str) -> None:
        if self._log is not None:
            try:
                self._log("9to1 editor bridge: " + message)
            except Exception:
                pass

    def _handshake(self) -> dict:
        return {
            "protocol": PROTOCOL,
            "port": self._port,
            "token": self._token,
            "pid": os.getpid(),
            "engine": self.engine_name,
            "engineVersion": self.engine_version,
            "project": self.project_name,
            "capabilities": list(self.capabilities),
        }

    def _write_handshake(self) -> None:
        parent = self.handshake_path.parent
        parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        data = (json.dumps(self._handshake(), separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")
        temp = parent / ("." + self.handshake_path.name + ".9to1-save-" + secrets.token_hex(8))
        fd = os.open(temp, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        try:
            with os.fdopen(fd, "wb") as stream:
                stream.write(data)
                stream.flush()
                os.fsync(stream.fileno())
            if self.handshake_path.is_symlink():
                raise RuntimeError("The editor bridge handshake path became a link; refusing to replace it.")
            os.replace(temp, self.handshake_path)
            try:
                os.chmod(self.handshake_path, 0o600)
            except OSError:
                pass
        finally:
            try:
                if temp.exists():
                    temp.unlink()
            except OSError:
                pass

    def _remove_handshake(self) -> None:
        try:
            if not self.handshake_path.is_file() or self.handshake_path.is_symlink():
                return
            current = json.loads(self.handshake_path.read_text(encoding="utf-8"))
            if isinstance(current, dict) and current.get("token") == self._token:
                self.handshake_path.unlink()
        except (OSError, ValueError):
            pass

    def _send(self, connection: socket.socket, message: dict) -> None:
        connection.sendall(encode(message))

    def _handle(self, connection: socket.socket) -> None:
        connection.settimeout(30.0)
        buffer = b""
        authenticated = False
        try:
            while not self._stopped.is_set():
                data = connection.recv(65536)
                if not data:
                    return
                buffer += data
                if len(buffer) > MAX_MESSAGE_BYTES * 2:
                    self._send(connection, {"type": "error", "code": "message_too_large",
                                            "message": "A bridge message exceeds the 1 MiB limit."})
                    return
                while b"\n" in buffer:
                    line, buffer = buffer.split(b"\n", 1)
                    if not line:
                        continue
                    try:
                        message = decode(line)
                        if not authenticated:
                            authenticated = self._authenticate(connection, message)
                            if not authenticated:
                                return
                            continue
                        response = self._message(message)
                        self._send(connection, response)
                        if message.get("command") == "close":
                            return
                    except ProtocolError as error:
                        self._send(connection, {"type": "error", "code": error.code, "message": error.message})
                        return
        except (socket.timeout, ConnectionError, OSError):
            return
        except ProtocolError:
            return

    def _authenticate(self, connection: socket.socket, message: dict) -> bool:
        try:
            if message.get("type") != "hello":
                raise ProtocolError("authentication_required", "The first message must be hello.")
            if require_int(message, "protocol") != PROTOCOL:
                raise ProtocolError("protocol_mismatch", f"This editor bridge speaks protocol {PROTOCOL}.")
            token = require_string(message, "token", maximum=256)
            if not hmac.compare_digest(token, self._token):
                raise ProtocolError("authentication_failed", "The editor bridge token is not valid for this session.")
        except ProtocolError as error:
            self._send(connection, {"type": "error", "code": error.code, "message": error.message})
            return False
        self._send(connection, {
            "type": "welcome",
            "protocol": PROTOCOL,
            "engine": self.engine_name,
            "engineVersion": self.engine_version,
            "pid": os.getpid(),
            "project": self.project_name,
            "capabilities": list(self.capabilities),
        })
        return True

    def _message(self, message: dict) -> dict:
        request_id = require_int(message, "id")
        command = require_string(message, "command", maximum=64)
        args = message.get("args", {})
        if not isinstance(args, dict):
            raise ProtocolError("invalid_message", "Field 'args' must be a JSON object.")
        if command not in self.capabilities:
            return self._failure(request_id, "unsupported_command",
                                 f"The editor bridge does not implement '{command}' in this version.")
        try:
            result = self._dispatch(command, dict(args), self.command_timeout)
        except CommandError as error:
            return self._failure(request_id, error.code, error.message)
        except TimeoutError:
            return self._failure(request_id, "editor_busy",
                                 "The Unreal editor did not process the request on its game thread before the timeout.")
        except ProtocolError as error:
            return self._failure(request_id, error.code, error.message)
        except Exception as error:  # noqa: BLE001 - reported as a correlated editor error, never as success
            self._log_message(f"command {command} failed: {type(error).__name__}")
            return self._failure(request_id, "editor_failed",
                                 f"The Unreal editor failed the request: {type(error).__name__}: {error}")
        if not isinstance(result, dict):
            return self._failure(request_id, "editor_invalid_result",
                                 "The Unreal editor returned no JSON object for the request.")
        return {"id": request_id, "type": "result", "ok": True, "result": result}

    @staticmethod
    def _failure(request_id: int, code: str, message: str) -> dict:
        return {"id": request_id, "type": "result", "ok": False,
                "error": {"code": code, "message": message[:2048]}}
