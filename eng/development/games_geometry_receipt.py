"""Validate the existing Games donor-geometry receipt, not native UI acceptance."""

NOOP = frozenset(("minimum_shrink_is_noop", "return_to_origin_is_noop", "cancel_restores_authored_offsets"))
RESIZE = NOOP | frozenset(("custom_minimum_both_axes", "stretched_center_grow_x_only", "bottom_right_begin_grow_y_only", "intrinsic_label", "one_axis_clamped", "move_preserves_raw_offset_semantics", "large_minimum_one_pixel_edit"))
REJECTED = frozenset(("negative_anchor_refused", "beyond_one_anchor_refused"))
ANCHORS = frozenset(("top_left", "top_right", "bottom_left", "bottom_right", "fractional_center", "fractional_stretch", "full_stretch", "crossed_uses_donor_property_semantics"))


def validate_geometry_receipt(geometry, expected_names):
    """Return (case count, refusal reason or None); malformed data fails closed."""
    if not isinstance(geometry, dict):
        return 0, "Geometry receipt must be an object"
    cases = geometry.get("cases")
    if not isinstance(cases, list):
        return 0, "Geometry cases must be an array"
    count = len(cases)
    if geometry.get("status") != "passed" or geometry.get("failures") != []:
        return count, "Geometry receipt reports failure or lacks an empty failure list"
    if not all(isinstance(case, dict) for case in cases):
        return count, "Every geometry case must be an object"
    names = [case.get("name") for case in cases]
    if not expected_names or names != list(expected_names) or len(set(expected_names)) != len(expected_names):
        return count, "Geometry cases do not match the complete ordered fixture contract"
    for name, case in zip(names, cases):
        if case.get("passed") is not True:
            return count, f"{name}: missing successful case result"
        if name in RESIZE:
            proposals = case.get("proposalCount")
            if type(proposals) not in (int, float) or proposals != (0 if name in NOOP else 1):
                return count, f"{name}: incorrect proposal count"
            if case.get("savedAndReopened") is not (name not in NOOP):
                return count, f"{name}: incorrect save/reopen evidence"
        elif name in ANCHORS:
            if case.get("savedAndReopened") is not True:
                return count, f"{name}: missing save/reopen evidence"
        elif name in REJECTED:
            if case.get("rejectedBeforeConfiguration") is not True:
                return count, f"{name}: missing rejection evidence"
        else:
            return count, f"{name}: no registered geometry evidence contract"
    return count, None
