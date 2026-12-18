#!/usr/bin/env python3
"""Real Freefall-style computer use for ALORA on an isolated X11 display.

The worker only drives its private display (:99 by default). Screenshots are
captured from the actual X server and input is injected through xdotool. No
state injection or internal application APIs are used.
"""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import time
from pathlib import Path
from typing import Any


DEFAULT_DISPLAY = ":99"
XDOTOOL_CANDIDATES = (
    os.path.expanduser("~/.local/bin/xdotool"),
    "/usr/bin/xdotool",
    shutil.which("xdotool") or "",
)
DISPLAY_RE = re.compile(r"^:\d+$")


class ComputerUseError(RuntimeError):
    pass


def _require_private_display(display: str) -> str:
    if not DISPLAY_RE.fullmatch(display or ""):
        raise ComputerUseError("ALORA computer use requires a private X display such as :99")
    if display == ":0":
        raise ComputerUseError("Shared desktop :0 is prohibited for synthetic input")
    return display


def _xdotool() -> str:
    for candidate in XDOTOOL_CANDIDATES:
        if candidate and os.path.isfile(candidate) and os.access(candidate, os.X_OK):
            return candidate
    raise ComputerUseError("xdotool is not available")


def _env(display: str) -> dict[str, str]:
    display = _require_private_display(display)
    env = {
        "DISPLAY": display,
        "PATH": os.environ.get("PATH", "/usr/bin:/bin"),
        "HOME": os.environ.get("HOME", "/tmp"),
        "LANG": os.environ.get("LANG", "C.UTF-8"),
        "LC_ALL": os.environ.get("LC_ALL", "C.UTF-8"),
    }
    xauth = os.environ.get("XAUTHORITY")
    if xauth:
        env["XAUTHORITY"] = xauth
    return env


def _run_xdotool(args: list[str], display: str, timeout: float = 20.0) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [_xdotool(), *args],
        env=_env(display),
        text=True,
        capture_output=True,
        timeout=timeout,
    )


def _check(result: subprocess.CompletedProcess[str], label: str) -> None:
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or "").strip()
        raise ComputerUseError(f"{label} failed: {detail[:500]}")


def _int(value: Any, name: str, minimum: int = 0, maximum: int = 10000) -> int:
    if isinstance(value, bool):
        raise ComputerUseError(f"{name} must be an integer")
    try:
        number = int(value)
    except (TypeError, ValueError) as exc:
        raise ComputerUseError(f"{name} must be an integer") from exc
    if number < minimum or number > maximum:
        raise ComputerUseError(f"{name} must be between {minimum} and {maximum}")
    return number


def screenshot(display: str, destination: Path) -> Path:
    """Capture the whole private X display from real X11 pixels."""
    display = _require_private_display(display)
    try:
        from PIL import Image
        from Xlib import X, display as xdisplay
    except Exception as exc:  # pragma: no cover - environment failure is reported
        raise ComputerUseError(f"X11 screenshot dependencies unavailable: {exc}") from exc

    try:
        connection = xdisplay.Display(display)
        root = connection.screen().root
        geometry = root.get_geometry()
        raw = root.get_image(0, 0, geometry.width, geometry.height, X.ZPixmap, 0xFFFFFFFF)
        image = Image.frombytes(
            "RGB", (geometry.width, geometry.height), raw.data, "raw", "BGRX"
        )
    except Exception as exc:
        raise ComputerUseError(f"Cannot capture {display}: {exc}") from exc
    destination.parent.mkdir(parents=True, exist_ok=True)
    image.save(destination, format="PNG", optimize=True)
    return destination


def _window_exists(display: str) -> list[str]:
    result = _run_xdotool(["search", "--onlyvisible", "--class", "Haven"], display)
    if result.returncode != 0:
        return []
    return [line.strip() for line in result.stdout.splitlines() if line.strip()]


def act(display: str, action: str, **kwargs: Any) -> str:
    """Execute one real visible-input action on the private display."""
    display = _require_private_display(display)
    action = str(action or "").strip().lower().replace("-", "_")
    allowed = {
        "click", "double_click", "right_click", "move", "type", "key",
        "scroll", "drag", "wait", "activate_window", "raise",
    }
    if action not in allowed:
        raise ComputerUseError(f"Unsupported computer action '{action}'. Allowed: {sorted(allowed)}")

    if action == "wait":
        seconds = float(kwargs.get("seconds", 1.0))
        if not (0 <= seconds <= 60):
            raise ComputerUseError("wait seconds must be between 0 and 60")
        time.sleep(seconds)
        return f"waited {seconds:g}s"

    if action == "activate_window":
        windows = _window_exists(display)
        if not windows:
            raise ComputerUseError("No visible Haven window to activate")
        result = _run_xdotool(["windowactivate", "--sync", windows[0]], display)
        _check(result, "windowactivate")
        time.sleep(0.3)
        return f"activated window {windows[0]}"

    if action in {"click", "double_click", "right_click", "move", "scroll"}:
        x = _int(kwargs.get("x"), "x", 0, 4096)
        y = _int(kwargs.get("y"), "y", 0, 4096)
        if action == "move":
            _check(_run_xdotool(["mousemove", "--sync", str(x), str(y)], display), "mousemove")
            return f"moved pointer to {x},{y}"
        if action == "scroll":
            direction = str(kwargs.get("direction", "down")).lower()
            if direction not in {"up", "down"}:
                raise ComputerUseError("scroll direction must be up or down")
            clicks = _int(kwargs.get("clicks", 3), "clicks", 1, 30)
            button = "4" if direction == "up" else "5"
            result = _run_xdotool(
                ["mousemove", "--sync", str(x), str(y), "click", "--repeat", str(clicks), "--delay", "60", button],
                display,
            )
            _check(result, "scroll")
            return f"scrolled {direction} {clicks} clicks at {x},{y}"
        button = "1"
        if action == "right_click":
            button = "3"
        argv = ["mousemove", "--sync", str(x), str(y)]
        if action == "double_click":
            argv += ["click", "--repeat", "2", "--delay", "120", button]
        else:
            argv += ["click", button]
        _check(_run_xdotool(argv, display), action)
        time.sleep(0.35)
        return f"{action} at {x},{y}"

    if action == "drag":
        x1 = _int(kwargs.get("x1"), "x1", 0, 4096)
        y1 = _int(kwargs.get("y1"), "y1", 0, 4096)
        x2 = _int(kwargs.get("x2"), "x2", 0, 4096)
        y2 = _int(kwargs.get("y2"), "y2", 0, 4096)
        argv = [
            "mousemove", "--sync", str(x1), str(y1), "mousedown", "1",
            "mousemove", "--sync", str(x2), str(y2), "mouseup", "1",
        ]
        _check(_run_xdotool(argv, display), "drag")
        time.sleep(0.4)
        return f"dragged from {x1},{y1} to {x2},{y2}"

    if action == "type":
        text = str(kwargs.get("text", ""))
        if not text:
            raise ComputerUseError("type requires non-empty text")
        if len(text) > 4000:
            raise ComputerUseError("type text is limited to 4000 characters")
        result = _run_xdotool(["type", "--clearmodifiers", "--delay", "18", "--", text], display, timeout=60)
        _check(result, "type")
        time.sleep(0.25)
        return f"typed {len(text)} characters"

    if action == "key":
        keys = str(kwargs.get("keys", "")).strip()
        if not keys:
            raise ComputerUseError("key requires keys such as Return or ctrl+a")
        if len(keys) > 200:
            raise ComputerUseError("key chord is too long")
        result = _run_xdotool(["key", "--clearmodifiers", keys], display, timeout=30)
        _check(result, "key")
        time.sleep(0.25)
        return f"pressed {keys}"

    if action == "raise":
        windows = _window_exists(display)
        if not windows:
            return "no visible Haven window to raise"
        _check(_run_xdotool(["windowraise", windows[0]], display), "windowraise")
        return f"raised window {windows[0]}"

    raise ComputerUseError(f"Unhandled action {action}")
