# Games level runtime

Games stores a level's lighting model as ordinary metadata on the scene root node:

```text
[node name="Main" type="Node2D"]
metadata/_9to1_level = true
metadata/_9to1_lighting_style = "in_world"
```

Godot requires metadata identifiers to start with a letter or underscore, so
the keys carry a leading `_`; a digit-leading `9to1_*` identifier is rejected by
`set_meta`. Games still recognises the old keys in existing files, and applying
a lighting style migrates those lines to the valid keys.

`in_world` keeps the engine's normal lighting. `lit` is 9to1's intentional flat
style: the level runtime renders visual nodes unshaded, so world lights and
light-dependent shadows do not change their appearance. Textures, alpha, cameras,
physics and asset identity are left in place. On a mesh whose own
`material_override` is a `BaseMaterial3D`, the runtime copies that override and
marks the copy unshaded, because a geometry override otherwise wins over the
per-surface materials. A custom shader override is left unchanged and reported
rather than claimed as flat. Existing engine projects have no metadata until an
owner explicitly applies a style, so their lighting is unchanged.

## Installing

Choosing **Lit** when creating a level, or applying any level lighting style in the
level inspector, installs a project-contained runtime when it is not already present:

- `res://addons/9to1_level_runtime/level_runtime.gd`
- the `Level` autoload in `project.godot`

The installer never replaces a different runtime script or a conflicting `Level`
autoload. It reports the conflict instead. The generated files are plain project
files and are included in normal engine exports.

## Runtime API

`Level` is available to game scripts while play and export run:

```gdscript
var level := Level.Load("res://levels/forest.tscn")
if level == null:
    # Level.Load already reported the specific error to the output panel.
    pass
```

- The reference must stay inside the project and name a `.tscn` scene. Rooted
  paths, `user://` paths, parent traversal and non-scene files are refused.
- Exactly one level is active. Loading a new level removes and frees the previous
  level root; autoload game services remain available.
- Missing or unreadable levels return `null` and emit `level_failed`.
- `Level.Current()` returns the active level root, or `null` before the first level
  is adopted. `level_loaded` is emitted after the new level is in the tree.
- The runtime never writes files, starts processes or executes data from project
  metadata.

The runtime reads the saved lighting style when it adopts the start-up scene and
when `Level.Load` replaces a level, so the saved choice affects actual play and
export rather than only the editor label.
