#!/usr/bin/env python3
"""Compare trusted Games Control projection with actual Godot scene loading.

Owned headless component evidence only: normal property setters, actual geometry
and PackedScene persistence. This does not qualify native pointer/CUI routing.
"""

import sys

from check_games_control_resize import main


HARNESS = r'''extends "res://Bridge.gd"

var _failures: Array[String] = []
var _cases: Array[Dictionary] = []
const KEYS := ["anchor_left", "anchor_top", "anchor_right", "anchor_bottom"]
const OFFSETS := ["offset_left", "offset_top", "offset_right", "offset_bottom"]

func _ready() -> void:
    set_process(false)
    set_process_input(false)
    call_deferred("_run_cases")

func _check(condition: bool, message: String) -> void:
    if not condition:
        _failures.append(message)
        push_error(message)

func _values(node: Control, keys: Array) -> Array:
    var result: Array = []
    for key in keys:
        result.append(node.get(key))
    return result

func _same_values(actual: Array, expected: Array) -> bool:
    if actual.size() != expected.size():
        return false
    for index in range(actual.size()):
        if absf(float(actual[index]) - float(expected[index])) > 0.000001:
            return false
    return true

func _same_rect(left: Control, right: Control) -> bool:
    return left.position.distance_to(right.position) <= 0.001 and left.size.distance_to(right.size) <= 0.001

func _reference_scene(name: String, anchors: Array, offsets: Array) -> PackedScene:
    var source := "[gd_scene format=3]\n[node name=\"OffsetScaledParent\" type=\"Control\"]\noffset_left = 70.0\noffset_top = 45.0\noffset_right = 470.0\noffset_bottom = 285.0\nscale = Vector2(1.5, 0.75)\n\n[node name=\"Target\" type=\"Control\" parent=\".\"]\ncustom_minimum_size = Vector2(100, 40)\n"
    for side in range(4):
        source += KEYS[side] + " = " + str(anchors[side]) + "\n"
    for side in range(4):
        source += OFFSETS[side] + " = " + str(offsets[side]) + "\n"
    var path := "res://reference_" + name + ".tscn"
    var file := FileAccess.open(path, FileAccess.WRITE)
    if file == null:
        return null
    file.store_string(source)
    file.close()
    return ResourceLoader.load(path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene

func _run_cases() -> void:
    var specifications := [
        {"name": "top_left", "anchors": [0.0, 0.0, 0.0, 0.0]},
        {"name": "top_right", "anchors": [1.0, 0.0, 1.0, 0.0]},
        {"name": "bottom_left", "anchors": [0.0, 1.0, 0.0, 1.0]},
        {"name": "bottom_right", "anchors": [1.0, 1.0, 1.0, 1.0]},
        {"name": "fractional_center", "anchors": [0.5, 0.5, 0.5, 0.5]},
        {"name": "fractional_stretch", "anchors": [0.25, 0.2, 0.8, 0.9]},
        {"name": "full_stretch", "anchors": [0.0, 0.0, 1.0, 1.0]},
        {"name": "crossed_uses_donor_property_semantics", "anchors": [0.75, 0.75, 0.25, 0.25], "crossed": true},
    ]
    for specification in specifications:
        await _qualify_projection(specification)
    for specification in [
        {"name": "negative_anchor_refused", "anchors": [-0.1, 0.0, 1.0, 1.0]},
        {"name": "beyond_one_anchor_refused", "anchors": [0.0, 0.0, 1.1, 1.0]},
    ]:
        var before := _failures.size()
        var record := {"id": "rejected", "type": "Control", "anchors": specification.anchors}
        _check(not _node_error(record).is_empty(), specification.name + ": existing wire admission remains closed")
        _cases.append({"name": specification.name, "passed": _failures.size() == before, "rejectedBeforeConfiguration": true})
    var result := {"status": "passed" if _failures.is_empty() else "failed",
        "scope": "actual trusted Control projection versus real Godot scene property loading and save/free/reload",
        "engine": Engine.get_version_info(), "cases": _cases, "failures": _failures}
    var file := FileAccess.open("res://geometry-receipt.json", FileAccess.WRITE)
    if file == null:
        push_error("Could not retain the owned anchor receipt.")
        get_tree().quit(2)
        return
    file.store_string(JSON.stringify(result, "\t") + "\n")
    file.close()
    print("GAMES_CONTROL_RESIZE_FIXTURE_FINISHED")
    get_tree().quit(0 if _failures.is_empty() else 1)

func _qualify_projection(specification: Dictionary) -> void:
    var name: String = specification.name
    var before := _failures.size()
    var anchors: Array = specification.anchors
    var offsets := [20.0, 30.0, 90.0, 80.0]
    var resource := _reference_scene(name, anchors, offsets)
    _check(resource != null, name + ": actual TSCN reference must load")
    if resource == null:
        _cases.append({"name": name, "passed": false})
        return
    var reference_parent := resource.instantiate() as Control
    add_child(reference_parent)
    var reference := reference_parent.get_node("Target") as Control
    var parent := Control.new()
    parent.name = "OffsetScaledParent"
    add_child(parent)
    parent.position = Vector2(70, 45)
    parent.size = Vector2(400, 240)
    parent.scale = Vector2(1.5, 0.75)
    var projected := Control.new()
    projected.name = "Target"
    parent.add_child(projected)
    projected.owner = parent
    var record := {"id": "target", "type": "Control", "anchors": anchors.duplicate(),
        "offsets": offsets.duplicate(), "minimum": [100.0, 40.0], "grow": [1, 1]}
    _check(_node_error(record).is_empty(), name + ": use the current admitted projection contract")
    _configure_node(projected, record)
    await get_tree().process_frame
    _check(_same_values(_values(projected, KEYS), _values(reference, KEYS)), name + ": actual anchors must match Godot scene loading")
    _check(_same_values(_values(projected, OFFSETS), offsets), name + ": retain all authored offsets after setting anchors")
    _check(_same_rect(projected, reference), name + ": actual local rectangle must match the saved scene")
    _check(projected.get_global_transform_with_canvas() == reference.get_global_transform_with_canvas(),
        name + ": nonzero scaled-parent canvas transform")
    if not specification.get("crossed", false):
        _check(_same_values(_values(projected, KEYS), anchors), name + ": all valid corner/fractional anchors remain exact")
    _check(record.anchors == anchors and record.offsets == offsets, name + ": source projection data remains unchanged")
    var actual_anchors := _values(projected, KEYS)
    var expected_position := reference.position
    var expected_size := reference.size
    var packed := PackedScene.new()
    var saved := packed.pack(parent) == OK
    var path := "res://projected_" + name + ".tscn"
    if saved:
        saved = ResourceSaver.save(packed, path) == OK
    _check(saved, name + ": save actual projected scene")
    parent.free()
    if saved:
        var reopened := ResourceLoader.load(path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
        _check(reopened != null, name + ": reload after freeing the projected tree")
        if reopened != null:
            var restored_parent := reopened.instantiate() as Control
            add_child(restored_parent)
            await get_tree().process_frame
            var restored := restored_parent.get_node("Target") as Control
            _check(restored.get_script() == null and restored.position.distance_to(expected_position) <= 0.001
                and restored.size.distance_to(expected_size) <= 0.001, name + ": persisted donor rectangle without a script")
            _check(_same_values(_values(restored, KEYS), actual_anchors) and _same_values(_values(restored, OFFSETS), offsets),
                name + ": saved/reopened anchors and original offsets")
            restored_parent.free()
    _cases.append({"name": name, "passed": _failures.size() == before, "authoredAnchors": anchors,
        "actualAnchors": actual_anchors, "offsets": offsets,
        "position": [expected_position.x, expected_position.y], "size": [expected_size.x, expected_size.y],
        "savedAndReopened": saved})
    reference_parent.free()
    await get_tree().process_frame
'''


if __name__ == "__main__":
    sys.exit(main(harness=HARNESS, expected_names=[
        "top_left", "top_right", "bottom_left", "bottom_right", "fractional_center", "fractional_stretch",
        "full_stretch", "crossed_uses_donor_property_semantics", "negative_anchor_refused", "beyond_one_anchor_refused",
    ], scope=__doc__))
