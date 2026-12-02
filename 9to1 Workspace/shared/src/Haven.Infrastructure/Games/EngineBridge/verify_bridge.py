#!/usr/bin/env python3
"""Exercise the bundled renderer with an installed Godot and owned disposable data.

No owner project path is accepted. Native mode requires an explicitly supplied
private X display; it never defaults to the user's desktop. No .NET build runs.
The evidence directory and bounded logs remain available after owned processes exit.
"""
from __future__ import annotations

import argparse
import copy
import ctypes
import hashlib
import json
import os
from pathlib import Path
import secrets
import select
import shutil
import socket
import struct
import subprocess
import tempfile
import time
import zlib


class Frames:
    def __init__(self, connection):
        self.connection = connection
        self.buffer = b""

    def send(self, value):
        self.connection.sendall(json.dumps(value, separators=(",", ":"), allow_nan=False).encode() + b"\n")

    def read(self, timeout=5):
        deadline = time.monotonic() + timeout
        while b"\n" not in self.buffer:
            remaining = deadline - time.monotonic()
            if remaining <= 0 or not select.select([self.connection], [], [], max(0, remaining))[0]:
                raise TimeoutError("No renderer frame before deadline")
            data = self.connection.recv(65536)
            if not data:
                raise EOFError("Renderer disconnected")
            self.buffer += data
            assert len(self.buffer) <= 1048576
        line, self.buffer = self.buffer.split(b"\n", 1)
        return json.loads(line)


def png(width, height, colour):
    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))
    raw = b"".join(b"\0" + bytes(colour) * width for _ in range(height))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def state():
    return {"type": "state", "sceneId": "fixture_scene_a", "sequence": 1, "revision": 7,
            "view": "ui", "canvas": [320, 200], "selected": None, "tool": "move",
            "theme": {"background": [0, 0, 0, 1], "grid": [0, 0, 0, 0],
                      "outline": [0, 0, 1, 1], "selection": [0, 0, 1, 0]},
            "nodes": [
                {"id": ".", "parent": None, "type": "Node"},
                {"id": "Parent", "parent": ".", "type": "Node2D", "transform": [2, 0, 0, 2, 40, 30]},
                {"id": "Parent/Sprite", "parent": "Parent", "type": "Sprite2D", "editable": True,
                 "transform": [1, 0, 0, 1, 20, 10], "texture": "assets/red.png"},
                {"id": "HUD", "parent": ".", "type": "Control", "anchors": [0, 0, 1, 1], "zIndex": -1},
                {"id": "HUD/Label", "parent": "HUD", "type": "Label", "offsets": [20, 80, 220, 112],
                 "text": "Donor engine text", "fontSize": 20, "fontColor": [1, 1, 1, 1]},
                {"id": "HUD/Colour", "parent": "HUD", "type": "ColorRect", "editable": True,
                 "offsets": [40, 140, 120, 180], "color": [0, 1, 0, 1], "zIndex": 2},
                {"id": "HUD/Button", "parent": "HUD", "type": "Button", "offsets": [220, 10, 310, 45], "text": "Button"},
                {"id": "HUD/Panel", "parent": "HUD", "type": "Panel", "offsets": [230, 120, 310, 180],
                 "backgroundColor": [0.2, 0.2, 0.2, 1]},
                {"id": "HUD/Texture", "parent": "HUD", "type": "TextureRect", "offsets": [240, 55, 264, 79],
                 "texture": "assets/red.png", "expandMode": 1, "stretchMode": 0},
                {"id": "HUD/Text", "parent": "HUD", "type": "TextEdit", "offsets": [130, 135, 215, 185],
                 "text": "res://Canary.gd"}
            ]}


def canvas_layer_state(sequence):
    return {"type": "state", "sceneId": "fixture_canvas_layers", "sequence": sequence, "revision": 3,
            "view": "2d", "canvas": [320, 200], "selected": None, "tool": "move",
            "camera": {"offset": [0, 0], "zoom": 1},
            "theme": {"background": [0, 0, 0, 1], "grid": [0, 0, 0, 0],
                      "outline": [0, 0, 1, 1], "selection": [0, 0, 1, 0]},
            "nodes": [
                {"id": ".", "parent": None, "type": "Node"},
                {"id": "World", "parent": ".", "type": "ColorRect", "offsets": [0, 0, 320, 200],
                 "color": [1, 0, 0, 1], "zIndex": 4096},
                {"id": "Clip", "parent": ".", "type": "Control", "offsets": [0, 0, 1, 1], "clipContents": True},
                {"id": "Clip/Overlay", "parent": "Clip", "type": "CanvasLayer", "layer": 1024, "visible": True},
                {"id": "Clip/Overlay/Badge", "parent": "Clip/Overlay", "type": "ColorRect", "editable": True,
                 "offsets": [200, 40, 280, 90], "color": [0, 1, 0, 1], "zIndex": -4096},
                {"id": "Clip/Overlay/Nested", "parent": "Clip/Overlay", "type": "CanvasLayer", "layer": 7},
                {"id": "Clip/Overlay/Nested/Note", "parent": "Clip/Overlay/Nested", "type": "ColorRect",
                 "offsets": [20, 150, 60, 180], "color": [0, 0, 1, 1]},
                {"id": "BackgroundLayer", "parent": ".", "type": "CanvasLayer", "layer": -1024},
                {"id": "BackgroundLayer/Fill", "parent": "BackgroundLayer", "type": "ColorRect",
                 "offsets": [0, 0, 320, 200], "color": [1, 0, 1, 1]},
                {"id": "Clip/Overlay/Neutral", "parent": "Clip/Overlay", "type": "Node"},
                {"id": "Clip/Overlay/Neutral/Badge", "parent": "Clip/Overlay/Neutral", "type": "ColorRect",
                 "topLevel": True, "offsets": [110, 150, 140, 175], "color": [0, 1, 1, 1]}
            ]}


def node_by_id(snapshot, identity):
    return next(node for node in snapshot["nodes"] if node["id"] == identity)


def editor_overlay_state(sequence):
    return {"type": "state", "sceneId": "fixture_editor_overlays", "sequence": sequence, "revision": 0,
            "view": "2d", "canvas": [320, 200], "selected": None, "tool": "move",
            "camera": {"offset": [0, 0], "zoom": 1},
            "theme": {"background": [0, 0, 0, 1], "grid": [0, 0, 0, 0],
                      "outline": [0, 1, 1, 1], "selection": [0, 1, 1, 0]},
            "nodes": [
                {"id": ".", "parent": None, "type": "Node"},
                {"id": "Body", "parent": ".", "type": "Node2D", "transform": [2, 0, 0, 2, 40, 30]},
                {"id": "Body/Sprite", "parent": "Body", "type": "Sprite2D",
                 "transform": [1, 0, 0, 1, 20, 10], "texture": "assets/red.png"},
                {"id": "Body/Collider", "parent": "Body", "type": "CollisionShape2D", "editable": True,
                 "transform": [1, 0, 0, 1, 60, 40], "shape": {"type": "RectangleShape2D", "size": [20, 30]}},
                {"id": "Circle", "parent": ".", "type": "CollisionShape2D", "editable": True,
                 "transform": [1, 0, 0, 1, 240, 40], "shape": {"type": "CircleShape2D", "radius": 14}},
                {"id": "Capsule", "parent": ".", "type": "CollisionShape2D", "editable": True, "disabled": True,
                 "transform": [1, 0, 0, 1, 260, 140], "shape": {"type": "CapsuleShape2D", "radius": 10, "height": 50}},
                {"id": "Camera", "parent": ".", "type": "Node2D", "editable": True, "cameraMarker": True,
                 "transform": [1, 0, 0, 1, 70, 160]}
            ]}


def expect_applied(frames, snapshot):
    frames.send(snapshot)
    reply = frames.read()
    assert reply["type"] == "applied", reply
    for key in ("sceneId", "sequence", "revision"):
        assert reply[key] == snapshot[key], reply
    return {node["id"]: node for node in reply["layout"]}


def capture_native_pixels(native, environment, points):
    """Read pixels from the same already-qualified owned private engine window."""
    x11 = ctypes.CDLL("libX11.so.6")
    x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
    x11.XOpenDisplay.restype = ctypes.c_void_p
    x11.XGetImage.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int,
                            ctypes.c_uint, ctypes.c_uint, ctypes.c_ulong, ctypes.c_int]
    x11.XGetImage.restype = ctypes.c_void_p
    x11.XGetPixel.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int]
    x11.XGetPixel.restype = ctypes.c_ulong
    x11.XDestroyImage.argtypes = [ctypes.c_void_p]
    x11.XCloseDisplay.argtypes = [ctypes.c_void_p]
    display = x11.XOpenDisplay(environment["DISPLAY"].encode())
    assert display, "Private display cannot be opened"
    try:
        time.sleep(0.15)
        image = x11.XGetImage(display, int(native["window"]), 0, 0, native["width"], native["height"],
                             ctypes.c_ulong(-1).value, 2)
        assert image
        try:
            pixels = {}
            for identity, point in points.items():
                value = x11.XGetPixel(image, *native["screen"](*point))
                pixels[identity] = ((value >> 16) & 255, (value >> 8) & 255, value & 255)
            return pixels
        finally:
            x11.XDestroyImage(image)
    finally:
        x11.XCloseDisplay(display)


def native_probe(frames, snapshot, process, environment, evidence):
    xdotool = shutil.which("xdotool") or str(Path.home() / ".local/bin/xdotool")
    def xd(*arguments):
        return subprocess.check_output([xdotool, *map(str, arguments)], env=environment,
                                       text=True, timeout=3).strip()
    deadline = time.monotonic() + 5
    window = None
    while time.monotonic() < deadline:
        try:
            windows = xd("search", "--onlyvisible", "--pid", process.pid).splitlines()
            if windows:
                assert len(windows) == 1, windows
                window = windows[0]
                break
        except subprocess.CalledProcessError:
            pass
        time.sleep(0.05)
    assert window is not None, "No native window from the exact owned engine PID"
    geometry = dict(line.split("=", 1) for line in xd("getwindowgeometry", "--shell", window).splitlines())
    width, height = int(geometry["WIDTH"]), int(geometry["HEIGHT"])
    factor = min(width / 320, height / 200)
    origin = ((width - 320 * factor) / 2, (height - 200 * factor) / 2)
    def screen(x, y):
        return (round(origin[0] + x * factor), round(origin[1] + y * factor))
    def move(x, y):
        sx, sy = screen(x, y)
        xd("mousemove", "--window", window, sx, sy)
    # This is the exact owned private display and exact PID window, never :0.
    xd("windowfocus", "--sync", window)
    x11 = ctypes.CDLL("libX11.so.6")
    x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
    x11.XOpenDisplay.restype = ctypes.c_void_p
    x11.XGetImage.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int,
                            ctypes.c_uint, ctypes.c_uint, ctypes.c_ulong, ctypes.c_int]
    x11.XGetImage.restype = ctypes.c_void_p
    x11.XGetPixel.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int]
    x11.XGetPixel.restype = ctypes.c_ulong
    x11.XDestroyImage.argtypes = [ctypes.c_void_p]
    x11.XCloseDisplay.argtypes = [ctypes.c_void_p]
    display = x11.XOpenDisplay(environment["DISPLAY"].encode())
    assert display, "Private display cannot be opened"
    try:
        # Allow bounded GPU presentation after the geometry acknowledgement.
        time.sleep(0.15)
        image = x11.XGetImage(display, int(window), 0, 0, width, height, ctypes.c_ulong(-1).value, 2)
        assert image
        try:
            def pixel(x, y):
                value = x11.XGetPixel(image, *screen(x, y))
                return ((value >> 16) & 255, (value >> 8) & 255, value & 255)
            red, green = pixel(80, 50), pixel(60, 155)
            assert red[0] > 220 and red[1] < 40 and red[2] < 40, red
            assert green[1] > 220 and green[0] < 40 and green[2] < 40, green
            white = sum(all(channel > 170 for channel in pixel(x, y))
                        for y in range(80, 112) for x in range(20, 220))
            assert white > 30, f"Actual Label glyph pixels missing: {white}"
            evidence.update(native_window=int(window), native_geometry=[width, height],
                            sprite_pixel=red, control_pixel=green, label_white_pixels=white)
        finally:
            x11.XDestroyImage(image)
    finally:
        x11.XCloseDisplay(display)

    # Deliberately release BEFORE acknowledging selection: no unauthorized old-
    # selection edit may escape, and the final proposal must use the later state.
    move(80, 50)
    xd("mousedown", 1)
    time.sleep(0.04)
    move(100, 60)
    time.sleep(0.04)
    xd("mouseup", 1)
    selected = frames.read()
    assert selected["type"] == "select" and selected["id"] == "Parent/Sprite", selected
    try:
        unexpected = frames.read(0.2)
        raise AssertionError(f"Edit escaped before selection admission: {unexpected}")
    except TimeoutError:
        pass
    snapshot["sequence"] += 1
    snapshot["selected"] = "Parent/Sprite"
    expect_applied(frames, snapshot)
    edit = frames.read()
    assert edit["type"] == "edit" and edit["nodeId"] == "Parent/Sprite", edit
    assert edit["sceneId"] == snapshot["sceneId"] and edit["sequence"] == snapshot["sequence"], edit
    assert edit["operation"] == "move" and edit["property"] == "position", edit
    assert all(abs(a - b) < 0.6 for a, b in zip(edit["value"], [30, 15])), edit
    evidence["delayed_selection_move"] = edit
    # Accept the proposal as a new authoritative source revision and re-render.
    snapshot["nodes"][2]["transform"][4:] = edit["value"]
    snapshot["revision"] += 1
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert abs(layout["Parent/Sprite"]["corners"][0][0] - 92) < 1, layout

    snapshot["selected"] = "HUD/Colour"
    snapshot["tool"] = "resize"
    snapshot["sequence"] += 1
    expect_applied(frames, snapshot)
    move(118, 178)
    xd("mousedown", 1)
    time.sleep(0.04)
    move(138, 188)
    time.sleep(0.04)
    xd("mouseup", 1)
    edit = frames.read()
    assert edit["type"] == "edit" and edit["operation"] == "resize", edit
    assert edit["property"] == "offsets" and edit["nodeId"] == "HUD/Colour", edit
    assert all(abs(a - b) < 0.6 for a, b in zip(edit["value"], [40, 140, 140, 190])), edit
    assert edit["sequence"] == snapshot["sequence"] and edit["revision"] == snapshot["revision"], edit
    evidence["control_resize"] = edit

    # The camera is a distinct view-state protocol. Source revision and source
    # bytes stay fixed while actual donor geometry changes with its transform.
    snapshot["view"] = "2d"
    snapshot["camera"] = {"offset": [12, 8], "zoom": 1.25}
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert all(abs(a - b) < 0.01 for a, b in zip(layout["Parent/Sprite"]["corners"][0], [127, 73])), layout
    revision = snapshot["revision"]
    move(150, 100)
    xd("click", 4)
    camera = frames.read()
    assert camera["type"] == "camera" and camera["sequence"] == snapshot["sequence"], camera
    assert camera["revision"] == revision and camera["sceneId"] == snapshot["sceneId"], camera
    assert abs(camera["zoom"] - 1.5) < 0.001, camera
    assert all(abs(a - b) < 0.02 for a, b in zip(camera["offset"], [-15.6, -10.4])), camera
    # A second wheel event cannot emit against the same unacknowledged view.
    xd("click", 4)
    try:
        unexpected = frames.read(0.2)
        raise AssertionError(f"Camera bypassed its acknowledgement fence: {unexpected}")
    except TimeoutError:
        pass
    evidence["wheel_camera"] = camera
    snapshot["camera"] = {"offset": camera["offset"], "zoom": camera["zoom"]}
    snapshot["sequence"] += 1
    expect_applied(frames, snapshot)
    move(160, 110)
    xd("mousedown", 2)
    time.sleep(0.04)
    move(190, 125)
    time.sleep(0.04)
    xd("mouseup", 2)
    camera = frames.read()
    assert camera["type"] == "camera" and camera["sequence"] == snapshot["sequence"], camera
    assert camera["revision"] == revision and abs(camera["zoom"] - 1.5) < 0.001, camera
    assert all(abs(a - b) < 0.02 for a, b in zip(camera["offset"], [14.4, 4.6])), camera
    evidence["middle_drag_camera"] = camera
    snapshot["camera"] = {"offset": camera["offset"], "zoom": camera["zoom"]}
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert all(abs(a - b) < 0.02 for a, b in zip(layout["Parent/Sprite"]["corners"][0], [152.4, 82.6])), layout
    assert snapshot["revision"] == revision
    return {"window": window, "width": width, "height": height, "screen": screen, "move": move, "xd": xd}


def verify_canvas_layers(frames, sequence, environment, evidence, native=None):
    snapshot = canvas_layer_state(sequence)
    layer_id = "Clip/Overlay"
    badge_id = layer_id + "/Badge"
    nested_id = layer_id + "/Nested/Note"
    neutral_id = layer_id + "/Neutral/Badge"
    layout = expect_applied(frames, snapshot)
    assert layout[badge_id]["corners"] == [[200, 40], [280, 40], [280, 90], [200, 90]], layout
    assert layout[badge_id]["size"] == [80, 50] and layout[badge_id]["visible"], layout
    assert all(node["id"] not in layout for node in snapshot["nodes"] if node["type"] == "CanvasLayer"), layout
    fixed = {identity: layout[identity]["corners"] for identity in (badge_id, nested_id, neutral_id)}
    source_nodes = copy.deepcopy(snapshot["nodes"])

    snapshot["camera"] = {"offset": [37, -14], "zoom": 2}
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert layout["World"]["corners"][0] == [37, -14], layout
    assert all(layout[identity]["corners"] == corners for identity, corners in fixed.items()), layout
    assert snapshot["revision"] == 3 and snapshot["nodes"] == source_nodes
    evidence["checks"].append("actual fixed CanvasLayer bounds survive world pan/zoom and neutral/top-level boundaries")

    node_by_id(snapshot, layer_id)["visible"] = False
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert not layout[badge_id]["visible"] and layout[nested_id]["visible"], layout
    node_by_id(snapshot, layer_id)["visible"] = True
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert layout[badge_id]["visible"] and snapshot["nodes"] == source_nodes, layout
    evidence["checks"].append("actual CanvasLayer visibility hides direct items without hiding nested CanvasLayers")

    invalid = []
    for label, identity, key, value in (
        ("zero-layer", layer_id, "layer", 0),
        ("layer-above-limit", layer_id, "layer", 1025),
        ("layer-below-limit", layer_id, "layer", -1025),
        ("layer-handles", layer_id, "editable", True),
        ("nonidentity-layer", layer_id, "transform", [1, 0, 0, 1, 20, 10]),
        ("following-layer", layer_id, "followViewportEnabled", True),
        ("canvas-item-field-on-layer", layer_id, "zIndex", 0),
        ("layer-field-on-control", badge_id, "layer", 1)
    ):
        candidate = copy.deepcopy(snapshot)
        node_by_id(candidate, identity)[key] = value
        invalid.append((label, candidate))
    candidate = copy.deepcopy(snapshot)
    node_by_id(candidate, layer_id).pop("layer")
    invalid.append(("missing-layer", candidate))
    candidate = copy.deepcopy(snapshot)
    candidate["nodes"].append({"id": "DuplicateLayer", "parent": ".", "type": "CanvasLayer", "layer": 1024})
    invalid.append(("duplicate-layer", candidate))
    for label, candidate in invalid:
        snapshot["sequence"] += 1
        candidate["sequence"] = snapshot["sequence"]
        frames.send(candidate)
        rejected = frames.read()
        assert rejected["type"] == "error", (label, rejected)
        assert all(rejected[key] == candidate[key] for key in ("sceneId", "sequence", "revision")), (label, rejected)
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert all(layout[identity]["corners"] == corners for identity, corners in fixed.items()), layout
    assert snapshot["nodes"] == source_nodes and snapshot["revision"] == 3
    evidence["canvas_layer_rejections"] = [label for label, _ in invalid]
    evidence["checks"].append("ten invalid CanvasLayer states refused; admitted layer data and measured HUD unchanged")

    if native is not None:
        move, xd = native["move"], native["xd"]
        # Pan with real input while the HUD remains in its actual fixed canvas.
        move(100, 100); xd("mousedown", 2)
        time.sleep(0.04)
        move(125, 115)
        time.sleep(0.04)
        xd("mouseup", 2)
        camera = frames.read()
        assert camera["type"] == "camera" and camera["zoom"] == 2, camera
        assert all(camera[key] == snapshot[key] for key in ("sceneId", "sequence", "revision")), camera
        assert all(abs(a - b) < 0.6 for a, b in zip(camera["offset"], [62, 1])), camera
        snapshot["camera"] = {"offset": camera["offset"], "zoom": camera["zoom"]}
        snapshot["sequence"] += 1
        layout = expect_applied(frames, snapshot)
        assert all(layout[identity]["corners"] == corners for identity, corners in fixed.items()), layout
        assert snapshot["nodes"] == source_nodes and snapshot["revision"] == 3
        evidence["fixed_hud_pan"] = camera

        # The HUD has z=-4096, while the overlapping world item has z=4096.
        # Its layer must win; the outer 1x1 Control must not clip this canvas.
        move(230, 60); xd("click", 1)
        selected = frames.read()
        assert selected["type"] == "select" and selected["id"] == badge_id, selected
        assert all(selected[key] == snapshot[key] for key in ("sceneId", "sequence", "revision")), selected
        snapshot["selected"] = badge_id
        snapshot["sequence"] += 1
        expect_applied(frames, snapshot)
        pixels = capture_native_pixels(native, environment, {"fixed_hud": (230, 60), "selection": (200, 65)})
        red, green, blue = pixels["fixed_hud"]
        assert green > 220 and red < 40 and blue < 40, pixels
        red, green, blue = pixels["selection"]
        assert blue > 170 and red < 100 and green < 100, pixels
        evidence["canvas_layer_pixels"] = pixels

        move(230, 60); xd("mousedown", 1)
        time.sleep(0.04)
        move(250, 75)
        time.sleep(0.04)
        xd("mouseup", 1)
        edit = frames.read()
        assert edit["type"] == "edit" and edit["nodeId"] == badge_id, edit
        assert edit["operation"] == "move" and edit["property"] == "offsets", edit
        assert all(edit[key] == snapshot[key] for key in ("sceneId", "sequence", "revision")), edit
        assert all(abs(a - b) < 0.6 for a, b in zip(edit["value"], [220, 55, 300, 105])), edit
        assert snapshot["nodes"] == source_nodes and snapshot["revision"] == 3
        node_by_id(snapshot, badge_id)["offsets"] = edit["value"]
        snapshot["revision"] += 1
        snapshot["sequence"] += 1
        layout = expect_applied(frames, snapshot)
        assert all(abs(a - b) < 0.6 for a, b in zip(layout[badge_id]["corners"][0], [220, 55])), layout
        evidence["fixed_hud_move"] = edit
        evidence["checks"].append("native fixed HUD pan/pixels/selection/move, layer-before-Z picking, clipping boundary and top-layer outline")
    return snapshot


def verify_editor_overlays(frames, sequence, environment, evidence, native=None):
    snapshot = editor_overlay_state(sequence)
    layout = expect_applied(frames, snapshot)
    assert layout["Body/Collider"]["corners"] == [[140, 80], [180, 80], [180, 140], [140, 140]], layout
    assert layout["Circle"]["corners"] == [[226, 26], [254, 26], [254, 54], [226, 54]], layout
    assert layout["Capsule"]["corners"] == [[250, 115], [270, 115], [270, 165], [250, 165]], layout
    assert layout["Capsule"]["visible"] and "size" not in layout["Capsule"], layout
    assert layout["Camera"]["corners"] == [[60, 152], [86, 152], [86, 168], [60, 168]], layout
    sprite_corners = layout["Body/Sprite"]["corners"]
    camera = snapshot["nodes"].pop()
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert "Camera" not in layout and layout["Body/Sprite"]["corners"] == sprite_corners, layout
    snapshot["nodes"].append(camera)
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert layout["Body/Sprite"]["corners"] == sprite_corners and snapshot["revision"] == 0, layout
    evidence["checks"].append("native primitive resources report exact transformed rectangle/circle/capsule bounds; camera marker never changes world camera")

    invalid = []
    for label, identity, key, value in (
        ("active-camera-type", "Camera", "type", "Camera2D"),
        ("camera-marker-on-sprite", "Body/Sprite", "cameraMarker", True),
        ("camera-runtime-field", "Camera", "enabled", True),
        ("missing-shape", "Circle", "shape", None),
        ("unknown-shape", "Circle", "shape", {"type": "WorldBoundaryShape2D"}),
        ("nonpositive-radius", "Circle", "shape", {"type": "CircleShape2D", "radius": 0}),
        ("nonpositive-size", "Body/Collider", "shape", {"type": "RectangleShape2D", "size": [20, 0]}),
        ("shape-outside-limit", "Circle", "shape", {"type": "CircleShape2D", "radius": 1000001}),
        ("capsule-normalization", "Capsule", "shape", {"type": "CapsuleShape2D", "radius": 10, "height": 19}),
        ("resource-path", "Circle", "shape", {"type": "CircleShape2D", "radius": 14, "path": "res://Canary.gd"}),
        ("unused-shape-dimension", "Circle", "shape", {"type": "CircleShape2D", "radius": 14, "height": 30}),
        ("collision-field-on-node", "Camera", "disabled", True)
    ):
        candidate = copy.deepcopy(snapshot)
        node_by_id(candidate, identity)[key] = value
        invalid.append((label, candidate))
    for label, candidate in invalid:
        snapshot["sequence"] += 1
        candidate["sequence"] = snapshot["sequence"]
        frames.send(candidate)
        rejected = frames.read()
        assert rejected["type"] == "error", (label, rejected)
        assert all(rejected[key] == candidate[key] for key in ("sceneId", "sequence", "revision")), (label, rejected)
    snapshot["sequence"] += 1
    layout = expect_applied(frames, snapshot)
    assert layout["Body/Sprite"]["corners"] == sprite_corners, layout
    evidence["editor_overlay_rejections"] = [label for label, _ in invalid]

    if native is not None:
        pixels = capture_native_pixels(native, environment, {
            "rectangle": (160, 110), "circle": (240, 40), "circle_outside": (228, 28),
            "disabled_capsule": (255, 140), "disabled_strike": (251, 116),
            # The disabled strike crosses bounds TL (250,115) -> BR (270,165).
            # Its opposite upper corner is outside both that line and the capsule.
            "capsule_outside": (269, 116), "camera_marker": (78, 160)})
        for identity in ("rectangle", "circle"):
            red, green, blue = pixels[identity]
            assert red < 40 and green > 30 and blue > 30, (identity, pixels)
        assert max(pixels["circle_outside"]) < 25 and max(pixels["capsule_outside"]) < 25, pixels
        disabled = pixels["disabled_capsule"]
        assert min(disabled) > 10 and max(disabled) - min(disabled) < 8, pixels
        red, green, blue = pixels["disabled_strike"]
        assert red < 40 and green > 60 and blue > 60, pixels
        red, green, blue = pixels["camera_marker"]
        assert red < 50 and green > 150 and blue > 150, pixels
        evidence["editor_overlay_pixels"] = pixels

        move, xd = native["move"], native["xd"]
        proposals = []
        for identity, start, end, expected in (
            ("Body/Collider", (160, 110), (180, 120), [70, 45]),
            ("Capsule", (255, 140), (265, 140), [270, 140]),
            ("Camera", (70, 160), (80, 150), [80, 150])
        ):
            move(*start); xd("click", 1)
            selected = frames.read()
            assert selected["type"] == "select" and selected["id"] == identity, selected
            assert all(selected[key] == snapshot[key] for key in ("sceneId", "sequence", "revision")), selected
            snapshot["selected"] = identity
            snapshot["sequence"] += 1
            expect_applied(frames, snapshot)
            move(*start); xd("mousedown", 1)
            time.sleep(0.04)
            move(*end)
            time.sleep(0.04)
            xd("mouseup", 1)
            edit = frames.read()
            assert edit["type"] == "edit" and edit["nodeId"] == identity, edit
            assert edit["operation"] == "move" and edit["property"] == "position", edit
            assert all(edit[key] == snapshot[key] for key in ("sceneId", "sequence", "revision")), edit
            assert all(abs(a - b) < 0.6 for a, b in zip(edit["value"], expected)), edit
            node_by_id(snapshot, identity)["transform"][4:] = edit["value"]
            snapshot["revision"] += 1
            snapshot["sequence"] += 1
            layout = expect_applied(frames, snapshot)
            assert layout["Body/Sprite"]["corners"] == sprite_corners, layout
            proposals.append(edit)
        evidence["editor_overlay_moves"] = proposals
        evidence["checks"].append("actual primitive curved pixels, disabled selectable overlay, parent-local collider move and inactive camera marker move")
    return snapshot


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--godot", type=Path, required=True)
    parser.add_argument("--parent", type=Path, required=True, help="Owned disposable evidence parent")
    parser.add_argument("--native", action="store_true")
    parser.add_argument("--display")
    parser.add_argument("--xauthority", type=Path)
    arguments = parser.parse_args()
    if arguments.native and (not arguments.display or arguments.display in (":0", ":0.0") or not arguments.xauthority):
        parser.error("Native tests require an explicit private non-:0 display and authority")
    os.umask(0o077)
    arguments.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix="bridge-verification-", dir=arguments.parent))
    bundle = Path(__file__).resolve().parent
    evidence = {"stage": str(stage), "native": arguments.native, "checks": [], "bundle_sha256": {}}
    for name in ("project.godot", "Bridge.tscn", "Bridge.gd"):
        data = (bundle / name).read_bytes()
        (stage / name).write_bytes(data)
        evidence["bundle_sha256"][name] = hashlib.sha256(data).hexdigest()
    (stage / "assets").mkdir()
    (stage / "assets/red.png").write_bytes(png(8, 8, [255, 0, 0, 255]))
    # Merely being in the private project or appearing in text must never load it.
    (stage / "Canary.gd").write_text('extends Node\nstatic func _static_init():\n\tFileAccess.open("res://executed-marker", FileAccess.WRITE).store_string("executed")\n')
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    listener.listen(1)
    listener.settimeout(8)
    token = secrets.token_hex(32)
    (stage / "bridge-config.json").write_text(json.dumps({"protocol": 1, "port": listener.getsockname()[1], "token": token}))
    environment = os.environ.copy()
    for key in ("XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME"):
        environment[key] = str(stage / key.lower())
    if arguments.native:
        environment.update(DISPLAY=arguments.display, XAUTHORITY=str(arguments.xauthority))
        # ctypes XOpenDisplay reads the calling process's authority environment;
        # subprocess-specific environment alone only configures Godot/xdotool.
        os.environ["XAUTHORITY"] = str(arguments.xauthority)
    else:
        environment.pop("DISPLAY", None)
        environment.pop("WAYLAND_DISPLAY", None)
    log = (stage / "engine.log").open("wb")
    process = None
    connection = None
    try:
        command = [str(arguments.godot), "--path", str(stage)]
        if not arguments.native:
            command.append("--headless")
        process = subprocess.Popen(command, env=environment, stdout=log, stderr=subprocess.STDOUT)
        evidence["pid"] = process.pid
        connection, _ = listener.accept()
        frames = Frames(connection)
        hello = frames.read()
        assert hello["type"] == "hello" and hello["protocol"] == 1 and hello["token"] == token
        evidence["engine_version"] = hello["engineVersion"]
        evidence["checks"].append("authenticated actual engine")
        snapshot = state()
        layout = expect_applied(frames, snapshot)
        assert layout["HUD"]["size"] == [320, 200], layout
        assert layout["Parent/Sprite"]["corners"] == [[72, 42], [88, 42], [88, 58], [72, 58]], layout
        assert layout["HUD/Colour"]["size"] == [80, 40], layout
        evidence["checks"].append("original ten built-in types, image decode, real hierarchy and Control layout")
        invalid = []
        candidate = copy.deepcopy(snapshot); candidate["nodes"][0]["script"] = "res://Canary.gd"; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["nodes"][2]["texture"] = "../Canary.gd"; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["nodes"][2]["texture"] = "assets/missing.png"; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["nodes"][0]["parent"] = "Parent/Sprite"; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["nodes"].append(candidate["nodes"][0]); invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["canvas"] = [320.5, 200]; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["revision"] = 6; invalid.append(candidate)
        candidate = copy.deepcopy(snapshot); candidate["camera"] = {"offset": [0, 0], "zoom": 1}; invalid.append(candidate)
        for candidate in invalid:
            snapshot["sequence"] += 1
            candidate["sequence"] = snapshot["sequence"]
            frames.send(candidate)
            rejected = frames.read()
            assert rejected["type"] == "error" and isinstance(rejected["sequence"], int), rejected
            assert rejected["sequence"] == candidate["sequence"] and rejected["revision"] == candidate["revision"], rejected
        snapshot["sequence"] += 1
        expect_applied(frames, snapshot)
        evidence["checks"].append("eight invalid states rejected, old source preserved, valid retry applied")
        snapshot["view"] = "2d"
        snapshot["camera"] = {"offset": [10, 20], "zoom": 2}
        snapshot["sequence"] += 1
        layout = expect_applied(frames, snapshot)
        assert layout["Parent/Sprite"]["corners"][0] == [154, 104], layout
        snapshot["view"] = "ui"
        del snapshot["camera"]
        snapshot["sequence"] += 1
        expect_applied(frames, snapshot)
        evidence["checks"].append("camera transforms actual donor bounds while preserving source revision")
        native = None
        if arguments.native:
            native = native_probe(frames, snapshot, process, environment, evidence)
            evidence["checks"].append("actual native texture/Control/text pixels and move/resize/camera proposals")
        snapshot = verify_canvas_layers(frames, snapshot["sequence"] + 1, environment, evidence, native)
        snapshot = verify_editor_overlays(frames, snapshot["sequence"] + 1, environment, evidence, native)
        snapshot["sceneId"] = "fixture_scene_b"
        snapshot["revision"] = 0
        snapshot["sequence"] += 1
        expect_applied(frames, snapshot)
        evidence["checks"].append("new scene identity can restart source revision")
        assert not (stage / "executed-marker").exists(), "Source-like text or unsupported field executed script"
        for name, expected in evidence["bundle_sha256"].items():
            assert hashlib.sha256((stage / name).read_bytes()).hexdigest() == expected, "Renderer modified its scene/source bundle"
        frames.send({"type": "close"})
        assert frames.read()["type"] == "bye"
        assert process.wait(timeout=5) == 0
        evidence["checks"].append("orderly engine exit; no source-like script executed")
        log.flush()
        engine_log = (stage / "engine.log").read_text(errors="replace")
        assert "SCRIPT ERROR" not in engine_log and "ERROR:" not in engine_log and "Unicode parsing error" not in engine_log, engine_log
        evidence["success"] = True
    finally:
        if connection is not None:
            connection.close()
        listener.close()
        if process is not None and process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=3)
        log.close()
        evidence["exit_code"] = None if process is None else process.returncode
        (stage / "evidence.json").write_text(json.dumps(evidence, indent=2) + "\n")
        print(json.dumps(evidence, indent=2))


if __name__ == "__main__":
    main()
