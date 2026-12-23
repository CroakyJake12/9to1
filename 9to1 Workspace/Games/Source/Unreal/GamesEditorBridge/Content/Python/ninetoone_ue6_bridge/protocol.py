"""Bounded JSON-lines framing for the 9to1 Games ↔ UE6 editor bridge.

This module is deliberately independent of the Unreal Python API. The same
framing is used by the C# client (Ue6EditorBridgeClient) and by the Python
server in the plugin. Protocol 1 accepts one JSON object per UTF-8 line.
"""
from __future__ import annotations

import json

PROTOCOL = 1
MAX_MESSAGE_BYTES = 1_048_576
MAX_DEPTH = 8


class ProtocolError(Exception):
    """A bounded framing or shape failure. It is never sent as a successful reply."""

    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code
        self.message = message


class CommandError(Exception):
    """A truthful refusal from the editor adapter for one correlated request."""

    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code
        self.message = message


def _pairs(pairs):
    value = {}
    for key, item in pairs:
        if key in value:
            raise ValueError(f"duplicate key {key!r}")
        value[key] = item
    return value


def _constant(value):
    raise ValueError(f"non-finite number {value!r}")


def _depth(value, depth=0):
    if depth > MAX_DEPTH:
        raise ValueError("nesting depth exceeds limit")
    if isinstance(value, dict):
        for item in value.values():
            _depth(item, depth + 1)
    elif isinstance(value, list):
        for item in value:
            _depth(item, depth + 1)


def encode(value: dict) -> bytes:
    if not isinstance(value, dict):
        raise ProtocolError("invalid_message", "A bridge message must be a JSON object.")
    _depth(value)
    try:
        data = json.dumps(value, separators=(",", ":"), allow_nan=False, ensure_ascii=True).encode("ascii")
    except (TypeError, ValueError) as error:
        raise ProtocolError("invalid_message", f"The bridge message cannot be encoded: {error}") from error
    if len(data) > MAX_MESSAGE_BYTES:
        raise ProtocolError("message_too_large", "The bridge message exceeds the 1 MiB limit.")
    return data + b"\n"


def decode(data: bytes) -> dict:
    if len(data) > MAX_MESSAGE_BYTES:
        raise ProtocolError("message_too_large", "The bridge message exceeds the 1 MiB limit.")
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError as error:
        raise ProtocolError("invalid_encoding", "The bridge message is not valid UTF-8.") from error
    try:
        value = json.loads(text, object_pairs_hook=_pairs, parse_constant=_constant)
    except (ValueError, RecursionError) as error:
        raise ProtocolError("invalid_json", f"The bridge message is not valid JSON: {error}") from error
    if not isinstance(value, dict):
        raise ProtocolError("invalid_message", "A bridge message must be a JSON object.")
    try:
        _depth(value)
    except ValueError as error:
        raise ProtocolError("invalid_message", str(error)) from error
    return value


def require_string(value: dict, key: str, *, maximum: int = 1024) -> str:
    item = value.get(key)
    if not isinstance(item, str) or not item or len(item) > maximum:
        raise ProtocolError("invalid_message", f"Field '{key}' must be a non-empty string of at most {maximum} characters.")
    return item


def require_int(value: dict, key: str) -> int:
    item = value.get(key)
    if isinstance(item, bool) or not isinstance(item, int):
        raise ProtocolError("invalid_message", f"Field '{key}' must be an integer.")
    return item
