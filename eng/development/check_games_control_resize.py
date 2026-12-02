#!/usr/bin/env python3
"""Qualify the trusted Games resize code with an actual disposable Godot scene.

This is a headless donor-geometry and PackedScene persistence check, not native
pointer/framebuffer qualification. It never opens an owner's project or profile.
The caller owns executable admission and execution. Failed fixtures are retained.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from games_geometry_receipt import validate_geometry_receipt


HARNESS = r'''extends "res://Bridge.gd"

var _test_failures: Array[String] = []
var _test_cases: Array[Dictionary] = []
var _test_proposals: Array[Dictionary] = []

func _ready() -> void:
    # Exercise the exact donor drag implementation without its networking owner.
    # No source project, script, texture or external resource is admitted here.
    set_process(false)
    set_process_input(false)
    _overlay = SelectionOverlay.new()
    _overlay.visible = false
    add_child(_overlay)
    _scene_id = "owned-control-resize-fixture"
    _sequence = 1
    _revision = 1
    _admitted_selected = "target"
    _selected = "target"
    call_deferred("_run_geometry_cases")

func _send(message: Dictionary) -> void:
    _test_proposals.append(message.duplicate(true))

func _check(condition: bool, detail: String) -> void:
    if not condition:
        _test_failures.append(detail)
        push_error(detail)

func _offsets(node: Control) -> Array:
    return [node.offset_left, node.offset_top, node.offset_right, node.offset_bottom]

func _anchors(node: Control) -> Array:
    return [node.anchor_left, node.anchor_top, node.anchor_right, node.anchor_bottom]

func _pair(value: Vector2) -> Array:
    return [value.x, value.y]

func _same_vector(actual: Vector2, expected: Vector2) -> bool:
    # Absolute tolerance: a real one-pixel edit at 500,000 must not disappear.
    return actual.distance_to(expected) <= 0.001

func _run_geometry_cases() -> void:
    var cases := [
        {"name": "custom_minimum_both_axes", "delta": Vector2(20, 10), "size_delta": Vector2(20, 10)},
        {"name": "stretched_center_grow_x_only", "delta": Vector2(20, 0), "size_delta": Vector2(20, 0), "stretch": true, "grow": 2},
        {"name": "bottom_right_begin_grow_y_only", "delta": Vector2(0, 10), "size_delta": Vector2(0, 10), "corner": true, "grow": 0},
        {"name": "intrinsic_label", "delta": Vector2(20, 10), "size_delta": Vector2(20, 10), "label": true},
        {"name": "minimum_shrink_is_noop", "delta": Vector2(-20, -10), "size_delta": Vector2.ZERO, "noop": true},
        {"name": "one_axis_clamped", "delta": Vector2(-20, 10), "size_delta": Vector2(0, 10)},
        {"name": "return_to_origin_is_noop", "delta": Vector2(20, 10), "size_delta": Vector2.ZERO, "return": true, "noop": true},
        {"name": "cancel_restores_authored_offsets", "delta": Vector2(20, 10), "size_delta": Vector2.ZERO, "cancel": true, "noop": true},
        {"name": "move_preserves_raw_offset_semantics", "delta": Vector2(12, -7), "size_delta": Vector2.ZERO, "move": true},
        {"name": "large_minimum_one_pixel_edit", "delta": Vector2(1, 0), "size_delta": Vector2(1, 0), "large": true},
    ]
    for specification in cases:
        await _run_geometry_case(specification)
    var receipt := {"status": "passed" if _test_failures.is_empty() else "failed",
        "scope": "actual headless Godot Control geometry, real bridge proposals and PackedScene save/reload; no native pointer or owner project",
        "engine": Engine.get_version_info(), "cases": _test_cases, "failures": _test_failures}
    var file := FileAccess.open("res://geometry-receipt.json", FileAccess.WRITE)
    if file == null:
        push_error("Could not retain the owned geometry receipt.")
        get_tree().quit(2)
        return
    file.store_string(JSON.stringify(receipt, "\t") + "\n")
    file.close()
    print("GAMES_CONTROL_RESIZE_FIXTURE_FINISHED")
    get_tree().quit(0 if _test_failures.is_empty() else 1)

func _run_geometry_case(specification: Dictionary) -> void:
    var name: String = specification.name
    var previous_failures := _test_failures.size()
    var parent := Control.new()
    parent.name = "OffsetScaledParent"
    add_child(parent)
    parent.position = Vector2(70, 45)
    parent.size = Vector2(400, 240)
    parent.scale = Vector2(1.5, 0.75)
    var node: Control = Label.new() if specification.get("label", false) else ColorRect.new()
    node.name = "Target"
    parent.add_child(node)
    node.owner = parent
    if node is Label:
        node.text = "Real donor intrinsic minimum"
    else:
        node.custom_minimum_size = Vector2(500000, 40) if specification.get("large", false) else Vector2(100, 40)
    node.grow_horizontal = int(specification.get("grow", 1))
    node.grow_vertical = int(specification.get("grow", 1))
    var authored_anchors := [0.25, 0.25, 0.25, 0.25]
    var authored_offsets := [20.0, 30.0, 20.0, 30.0]
    if specification.get("stretch", false):
        authored_anchors = [0.25, 0.25, 0.75, 0.75]
        # Both authored spans are zero despite different anchor endpoints.
        authored_offsets = [20.0, 30.0, -180.0, -90.0]
    elif specification.get("corner", false):
        authored_anchors = [1.0, 1.0, 1.0, 1.0]
    # With push_opposite_anchor=false, LEFT/TOP cannot pass a still-zero
    # RIGHT/BOTTOM. Establish the trailing anchors first, then the leading pair.
    for side in [2, 3, 0, 1]:
        node.set_anchor_and_offset(side, authored_anchors[side], authored_offsets[side], false)
    await get_tree().process_frame
    var original_offsets := _offsets(node)
    var original_anchors := _anchors(node)
    var original_size := node.size
    var original_position := node.position
    var parent_position := parent.position
    var parent_size := parent.size
    var parent_scale := parent.scale
    _check(original_size.x > 0 and original_size.y > 0, name + ": the actual donor minimum must create a visible rectangle")
    _check(original_anchors == authored_anchors, name + ": retain the intended corner or stretched anchors")
    _check(original_offsets == authored_offsets, name + ": retain the authored zero-span offsets before the gesture")
    _instances = {"target": node}
    _test_proposals.clear()
    _pending_sequence = 0
    _tool = "move" if specification.get("move", false) else "resize"
    var point: Vector2 = node.get_global_transform_with_canvas() * node.size
    var delta: Vector2 = specification.delta
    var pointer_delta := parent.get_global_transform_with_canvas().basis_xform(delta)
    _start_drag("target", point)
    _move_drag(point + pointer_delta)
    if specification.get("return", false):
        _move_drag(point)
    if specification.get("cancel", false):
        _cancel_drag()
    else:
        _finish_drag()
    # A proposal is transient until the owning host accepts it. The donor must
    # restore the exact authored baseline even after a real resize.
    _check(_offsets(node) == original_offsets, name + ": finish/cancel must restore every original offset")
    _check(_anchors(node) == original_anchors, name + ": drag must never change anchors")
    _check(_same_vector(node.position, original_position) and _same_vector(node.size, original_size),
        name + ": transient geometry must be restored")
    var noop: bool = specification.get("noop", false)
    _check(_test_proposals.size() == (0 if noop else 1), name + ": exact edit proposal count")
    var saved := false
    var original_freed := false
    var accepted_offsets: Array = original_offsets
    if not noop and _test_proposals.size() == 1:
        var proposal: Dictionary = _test_proposals[0]
        _check(proposal.get("property") == "offsets" and proposal.get("operation") == _tool
            and proposal.get("sceneId") == _scene_id and proposal.get("nodeId") == "target"
            and proposal.get("sequence") == _sequence and proposal.get("revision") == _revision,
            name + ": original proposal identity and operation")
        accepted_offsets = proposal.value
        var expected_position := original_position + delta if specification.get("move", false) else original_position
        var expected_size: Vector2 = original_size + specification.size_delta
        if specification.get("move", false):
            _check(accepted_offsets == [original_offsets[0] + delta.x, original_offsets[1] + delta.y,
                original_offsets[2] + delta.x, original_offsets[3] + delta.y], name + ": existing move offset semantics")
        else:
            if specification.size_delta.x == 0:
                _check(accepted_offsets[0] == original_offsets[0] and accepted_offsets[2] == original_offsets[2],
                    name + ": untouched/clamped horizontal source pair")
            if specification.size_delta.y == 0:
                _check(accepted_offsets[1] == original_offsets[1] and accepted_offsets[3] == original_offsets[3],
                    name + ": untouched/clamped vertical source pair")
        _set_offsets(node, accepted_offsets)
        _check(_same_vector(node.size, expected_size), name + ": applying proposed source offsets must produce the expected visible size")
        _check(_same_vector(node.position, expected_position), name + ": applying proposed source offsets must preserve the expected top-left")
        _check(_anchors(node) == original_anchors, name + ": source reapplication preserves anchors")
        var packed := PackedScene.new()
        var path := "res://" + name + ".tscn"
        var packed_ok := packed.pack(parent) == OK
        _check(packed_ok, name + ": pack the actual accepted scene")
        if packed_ok:
            var save_ok := ResourceSaver.save(packed, path) == OK
            _check(save_ok, name + ": save the actual PackedScene")
            if save_ok:
                _check(parent.position == parent_position and parent.size == parent_size and parent.scale == parent_scale,
                    name + ": original parent is unchanged before retirement")
                _instances.clear()
                parent.free()
                original_freed = true
                var reopened := ResourceLoader.load(path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
                _check(reopened != null, name + ": reopen the saved scene")
                if reopened != null:
                    var restored_parent := reopened.instantiate() as Control
                    add_child(restored_parent)
                    await get_tree().process_frame
                    var restored := restored_parent.get_node("Target") as Control
                    _check(restored != null and restored.get_script() == null, name + ": reload only the owned declarative Control")
                    if restored != null:
                        _check(_same_vector(restored.size, expected_size) and _same_vector(restored.position, expected_position),
                            name + ": saved/reopened donor geometry")
                        _check(_offsets(restored) == accepted_offsets and _anchors(restored) == original_anchors,
                            name + ": saved/reopened authored offsets and anchors")
                    _check(restored_parent.position == parent_position and restored_parent.size == parent_size
                        and restored_parent.scale == parent_scale, name + ": saved/reopened offset and scaled parent")
                    restored_parent.queue_free()
                    saved = true
    if not original_freed:
        _check(parent.position == parent_position and parent.size == parent_size and parent.scale == parent_scale,
            name + ": original parent is unchanged")
    _test_cases.append({"name": name, "passed": _test_failures.size() == previous_failures,
        "initialPosition": _pair(original_position), "initialSize": _pair(original_size),
        "localPointerDelta": _pair(delta), "initialOffsets": original_offsets, "acceptedOffsets": accepted_offsets,
        "anchors": original_anchors, "proposalCount": _test_proposals.size(), "savedAndReopened": saved})
    _instances.clear()
    if not original_freed:
        parent.queue_free()
    await get_tree().process_frame
'''


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def file_digest(path: Path) -> str:
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(64 * 1024), b""):
            value.update(block)
    return value.hexdigest()


def main(harness: str = HARNESS, expected_names: list[str] | None = None, scope: str | None = None) -> int:
    parser = argparse.ArgumentParser(description=scope or __doc__)
    parser.add_argument("--godot", required=True, type=Path, help="Admitted actual Godot executable.")
    parser.add_argument("--evidence", required=True, type=Path, help="New owned directory; existing paths are refused.")
    parser.add_argument("--bridge", type=Path, default=Path(__file__).resolve().parents[2]
                        / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/EngineBridge/Bridge.gd")
    parser.add_argument("--timeout-seconds", type=int, default=40)
    args = parser.parse_args()
    if not args.godot.is_absolute() or not args.godot.is_file():
        parser.error("--godot must be an existing absolute executable path")
    if not args.evidence.is_absolute() or args.evidence.exists():
        parser.error("--evidence must be a new absolute owned directory")
    if not args.bridge.is_file() or not 1 <= args.timeout_seconds <= 60:
        parser.error("Use an existing bridge source and a timeout from 1 to 60 seconds")
    bridge = args.bridge.read_bytes()
    args.evidence.mkdir(parents=True, exist_ok=False)
    project = args.evidence / "project"
    project.mkdir()
    (project / "Bridge.gd").write_bytes(bridge)
    (project / "Regression.gd").write_text(harness, encoding="utf-8")
    (project / "Regression.tscn").write_text(
        '[gd_scene load_steps=2 format=3]\n[ext_resource type="Script" path="res://Regression.gd" id="1"]\n'
        '[node name="OwnedResizeFixture" type="Node"]\nscript = ExtResource("1")\n', encoding="utf-8")
    (project / "project.godot").write_text(
        'config_version=5\n[application]\nconfig/name="Owned Games resize qualification"\n'
        'run/main_scene="res://Regression.tscn"\n[display]\nwindow/size/viewport_width=640\n'
        'window/size/viewport_height=360\n[rendering]\nrenderer/rendering_method="gl_compatibility"\n',
        encoding="utf-8")
    environment = os.environ.copy()
    for name, suffix in (("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data"), ("XDG_CACHE_HOME", "cache")):
        owned = args.evidence / suffix
        owned.mkdir()
        environment[name] = str(owned)
    environment["LIBGL_ALWAYS_SOFTWARE"] = "1"
    command = [str(args.godot), "--headless", "--path", str(project)]
    started = time.monotonic()
    timed_out = False
    with (args.evidence / "stdout.log").open("wb") as stdout, (args.evidence / "stderr.log").open("wb") as stderr:
        process = subprocess.Popen(command, cwd=project, env=environment, stdin=subprocess.DEVNULL,
                                   stdout=stdout, stderr=stderr)
        try:
            exit_code = process.wait(timeout=args.timeout_seconds)
        except subprocess.TimeoutExpired:
            timed_out = True
            process.kill()  # Only the exact child acquired above; no global process or display operation.
            exit_code = process.wait(timeout=5)
    paths = [args.evidence / "stdout.log", args.evidence / "stderr.log"]
    oversized = any(path.stat().st_size > 1024 * 1024 for path in paths)
    logs = []
    for path in paths:
        with path.open("rb") as stream:
            logs.append(stream.read(1024 * 1024))
    diagnostics = any(marker in data for data in logs for marker in
                      (b"SCRIPT ERROR:", b"Parse Error", b"ERROR:"))
    receipt_path = project / "geometry-receipt.json"
    geometry = None
    receipt_error = None
    if receipt_path.exists():
        try:
            if receipt_path.stat().st_size > 1024 * 1024:
                raise ValueError("The owned geometry receipt exceeded the expected fixture size")
            geometry = json.loads(receipt_path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            receipt_error = str(error)
    expected_names = expected_names if expected_names is not None else [
        "custom_minimum_both_axes", "stretched_center_grow_x_only", "bottom_right_begin_grow_y_only",
        "intrinsic_label", "minimum_shrink_is_noop", "one_axis_clamped", "return_to_origin_is_noop",
        "cancel_restores_authored_offsets", "move_preserves_raw_offset_semantics", "large_minimum_one_pixel_edit",
    ]
    case_count, validation_error = validate_geometry_receipt(geometry, expected_names)
    passed = (exit_code == 0 and not timed_out and not oversized and not diagnostics
              and receipt_error is None and validation_error is None
              and b"GAMES_CONTROL_RESIZE_FIXTURE_FINISHED" in logs[0])
    receipt = {
        "status": "passed" if passed else "failed", "scope": (scope or __doc__).strip(),
        "command": command, "processId": process.pid, "exitCode": exit_code, "timedOut": timed_out,
        "elapsedSeconds": round(time.monotonic() - started, 3), "diagnosticErrors": diagnostics,
        "geometryReceiptError": receipt_error,
        "geometryValidationError": validation_error,
        "outputTooLarge": oversized, "bridgeSource": str(args.bridge.resolve()), "bridgeSha256": digest(bridge),
        "harnessSha256": digest(harness.encode()), "geometry": geometry,
        "logs": [{"path": path.name, "bytes": path.stat().st_size,
                  "sha256": file_digest(path)} for path in paths],
        "retainedProject": str(project),
    }
    target = args.evidence / "qualification.json"
    target.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"status": receipt["status"], "receipt": str(target),
                      "bridgeSha256": receipt["bridgeSha256"], "cases": case_count}))
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
