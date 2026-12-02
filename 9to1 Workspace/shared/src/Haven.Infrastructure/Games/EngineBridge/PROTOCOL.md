# Trusted Games authoring bridge — protocol 1

This bundle runs a 9to1-owned Godot project that constructs an admitted render projection. It does not open an owner's Godot project, load their scripts/resources, execute gameplay, or write source. The C# host owns profile/project/scene admission, PNG staging, the native window/process, source revisions and explicit saves. `Bridge.gd` uses actual Godot nodes, textures and Control layout.

Bundle resources are exactly `project.godot`, `Bridge.tscn`, and `Bridge.gd`. Copy them into a fresh private staging directory. The host creates `bridge-config.json` with private permissions:

```json
{"protocol":1,"port":49152,"token":"a-random-per-launch-token-at-least-32-characters-long"}
```

The port belongs to an ephemeral listener on `127.0.0.1`; it is not a fixed service port. The configuration is bounded to 4 KiB. Alternatively, pass both `--bridge-port=<port>` and `--bridge-token=<token>` after Godot's `--` separator. The bridge connects to the listener; it never listens for arbitrary callers. Token authentication proves possession, not the peer's operating-system PID. Native child-window/process ownership is separately qualified by the host.

## Framing and lifetime

- UTF-8 JSON objects, one per LF-delimited line; CRLF is accepted. Maximum JSON content is 1,048,576 bytes and maximum nesting depth is 16. NUL escapes and invalid UTF-8 are rejected.
- Incoming/outgoing buffers are bounded. The bridge sends one `hello`, then accepts `state` and `close`. Send one state at a time and wait for its exact `applied` or `error` acknowledgement.
- Connection establishment has an eight-second deadline. Disconnection ends the renderer. `close` produces `bye`, then exits. The host must still observe actual process exit and drain owned output.
- Every state carries `sceneId`, `sequence` and `revision`. The opaque scene ID is 1–128 ASCII letters, digits, underscores or hyphens. The native page maps it to its exact profile/project/scene identity.
- `sequence` is a root-assigned positive transport generation that strictly increases for every snapshot, including selection/tool changes. `revision` is the source revision. Both are integers no larger than 9,007,199,254,740,991. Revision cannot decrease within the same scene ID; a new scene ID may start at revision zero.
- Proposals echo all three fields. The host rejects an event from an older state even if the NodePath also exists in a newly selected scene. Source SHA and exact text checks remain host responsibilities.

```json
{"type":"hello","protocol":1,"token":"...","engineVersion":"4.7.2-stable (official)"}
```

## State

```json
{
  "type":"state",
  "sceneId":"project_scene_session",
  "sequence":1,
  "revision":12,
  "view":"ui",
  "canvas":[1280,720],
  "selected":"HUD/Score",
  "tool":"move",
  "theme":{
    "background":[0.05,0.06,0.08,1],
    "grid":[0.3,0.35,0.4,0.1],
    "outline":[0.35,0.72,1,1],
    "selection":[0.35,0.72,1,0.12]
  },
  "nodes":[
    {"id":"HUD","parent":null,"type":"Control","anchors":[0,0,1,1]},
    {"id":"HUD/Score","parent":"HUD","type":"Label","editable":true,
     "anchors":[1,0,1,0],"offsets":[-220,24,-24,68],"text":"Collected toys"}
  ]
}
```

`view` is `2d` or `ui`; `tool` is `select`, `move` or `resize`. `selected` is null or a node ID present in the snapshot. `canvas` contains whole pixels from 1 to 8192 on each axis, with an aggregate cap of 16,777,216 pixels; a stricter host cap is acceptable. The surface keeps the authored canvas aspect ratio when its native window changes size. Optional `camera` has `offset:[x,y]` and `zoom` from 0.01 to 100 and is accepted only in `2d`; UI uses the authored canvas. Theme channels are finite RGBA values from zero to one.

A state contains at most 512 nodes, with depth at most 32. Missing parents, duplicate IDs and cycles are refused before replacing the current state. IDs and parent IDs are bounded to 256 characters. Names are optional metadata and do not become Godot object paths. Godot object names are generated; the host's IDs remain authoritative.

The admitted node kinds are `Node`, `CanvasLayer`, `Node2D`, `Sprite2D`, `CollisionShape2D`, `Control`, `Label`, `Button`, `TextureRect`, `ColorRect`, `Panel` and `TextEdit`. `Node` preserves a structural non-CanvasItem boundary. `CanvasLayer` creates an actual donor canvas layer and is neither a CanvasItem nor a Control. The collision kind is an explicit passive authoring overlay, described below. Unknown types and inapplicable fields are rejected, rather than silently interpreted as another type. The host must explicitly map or mark unsupported source nodes.

| Field group | Exact fields and defaults |
| --- | --- |
| CanvasLayer | Required `id`, `type:"CanvasLayer"`, `layer`; optional `parent:null`, `name`, `editable:false`, `visible:true`. `layer` is an integer from −1024 to 1024, excluding zero. No other fields or `editable:true` are accepted. |
| All other nodes | Required `id`, `type`; optional `parent:null`, `name`; `editable:false`, `visible:true`, `zIndex:0`, `zAsRelative:true`, `topLevel:false`, `modulate:[1,1,1,1]`. CanvasItem properties affect rendered types; a structural Node has no independent appearance. `layer` is never accepted on these types. |
| Node2D/Sprite2D/CollisionShape2D | `transform:[1,0,0,1,0,0]`, ordered basis X `(xx,xy)`, basis Y `(yx,yy)`, then origin `(tx,ty)`, matching Godot Transform2D. |
| Node2D | Optional boolean `cameraMarker:false`; true draws an inactive editor glyph at the node transform. No other kind accepts this field. |
| CollisionShape2D | Required closed `shape` object described below; optional `disabled:false`. It accepts no Control/sprite fields, camera marker, arbitrary color override or resource path. |
| Control family | `anchors:[0,0,0,0]`, `offsets:[0,0,0,0]`, both Left/Top/Right/Bottom; `minimum:[0,0]`, `grow:[1,1]`, `rotationRadians:0`, `scale:[1,1]`, `pivot:[0,0]`, `clipContents:false`. Optional `fontSize` 1–256, `fontColor` RGBA and `backgroundColor` RGBA. |
| Label/Button/TextEdit | `text:""`, at most 4096 characters. These are display content; TextEdit is read-only and controls do not execute user callbacks. |
| Sprite2D/TextureRect | Optional `texture:"assets/<admitted-name>.png"`; `flipH:false`, `flipV:false`. |
| Sprite2D | `centered:true`, `offset:[0,0]`. |
| TextureRect | `expandMode:0` in 0–5, `stretchMode:0` in 0–6, using the supported donor's native enum values. |
| ColorRect | `color:[1,1,1,1]`. |

All numeric components must be finite with absolute magnitude at most 1,000,000 unless a narrower limit is stated. Anchors are 0–1, minimum sizes are nonnegative, grow directions are integer 0–2, and z-index is integer −4096–4096. Unsupported source expressions, containers, inherited/custom resources, fonts and import-specific effects require an additional mapped capability; this renderer does not infer them.

### Fixed-screen CanvasLayers

Every authored CanvasLayer must have a distinct layer index, including hidden layers. Index zero is reserved for the default world canvas; indices above 1024 are reserved for trusted renderer infrastructure. A private overlay CanvasLayer at 1025 keeps selection outlines above all admitted authored layers. It is not selectable and never appears in the source manifest or layout receipt.

The first layer slice is identity-transform, fixed-screen only. The host must refuse source layers with nonidentity `offset`, `rotation`, `scale` or `transform`, enabled `follow_viewport_enabled`, nondefault `follow_viewport_scale`, or a custom viewport. It must not drop such values and claim equivalent rendering. The protocol does not accept layer transform/follow/custom-viewport fields, even when their values are defaults. Actual donor defaults supply this restricted layer behavior, and actual donor visibility and hierarchy remain authoritative.

```json
{"id":"Overlay","parent":".","type":"CanvasLayer","layer":1,"visible":true,"editable":false}
```

CanvasLayer itself has no position, resize handle or layout polygon. Its admitted children retain their normal CanvasItem/Control behavior. Picking compares the actual containing layer before CanvasItem Z order, and an outer Control's clipping does not cross a CanvasLayer boundary. A neutral Node or `topLevel` does not detach a descendant from its canvas layer. Nested layers remain actual independent donor layers; do not approximate their visibility using a generic all-ancestor rule.

### Inactive cameras and passive collision overlays

An authored Camera2D maps to `Node2D` with `cameraMarker:true`. The renderer constructs a trusted Node2D glyph, **never a Camera2D**, so no source camera can register with the viewport or take over the editor camera. Its inherited transform, parent, visibility and canvas ordering are retained. The glyph's local selection rectangle is `(-10,-8,26,16)`; it is editor geometry, not the camera's gameplay view or limits. Source enabled/zoom/offset/limits/smoothing/custom-viewport settings remain in the original text and produce an explicit inactive-camera notice. Godot documents why a runtime [Camera2D](https://docs.godotengine.org/en/stable/classes/class_camera2d.html) would otherwise control the viewport and why its node position alone does not describe its smoothed/limited view.

The passive collision kind accepts exactly one of:

```json
{"type":"RectangleShape2D","size":[24,40]}
{"type":"CircleShape2D","radius":10}
{"type":"CapsuleShape2D","radius":10,"height":30}
```

Dimensions must be positive finite numbers at most 1,000,000. Capsule height includes the semicircles and must be at least twice the radius; values requiring automatic property normalization are refused. Unused dimensions, resource paths and unknown shape fields are refused. The C# value contract is immutable `GodotAuthoringShape2D(Kind, Size, Radius, Height)`, with unused components required to retain zero. Shape and disabled fields belong only to the passive collision kind.

The renderer creates fresh native RectangleShape2D/CircleShape2D/CapsuleShape2D resources from those values and calls [Shape2D.draw and get_rect](https://docs.godotengine.org/en/stable/classes/class_shape2d.html). A trusted Node2D hosts the overlay. No CollisionObject2D is created, no shape enters a gameplay body, no physics step or collision callback is claimed, and no owner resource is loaded. Pointer selection uses the donor shape's bounding rectangle, not a physics intersection query. Drawing uses the editor theme; disabled collision remains visible/selectable with gray fill and a diagonal strike. This authoring state does not mean the disabled shape affects a running game.

The source adapter accepts only unambiguous format-3 inline `SubResource` declarations for those three built-ins. It preserves all source text and rejects external/script-bearing/unknown/ambiguous shapes rather than evaluating them. Defaults match the donor: [RectangleShape2D](https://docs.godotengine.org/en/stable/classes/class_rectangleshape2d.html) is 20×20; [CircleShape2D](https://docs.godotengine.org/en/stable/classes/class_circleshape2d.html) radius is 10; [CapsuleShape2D](https://docs.godotengine.org/en/stable/classes/class_capsuleshape2d.html) radius is 10 and full height is 30. Unsupported geometry produces an explicit source-only omission notice and a non-editable plain Node2D hierarchy/transform entry, allowing other representable scene visuals to remain available. It never substitutes a guessed rectangle. Runtime one-way/solver settings and source debug colors remain preserved with explicit diagnostics; they are not executed or represented as active collision behavior.

### Textures

Only flat relative names matching `assets/[A-Za-z0-9_-]{1,100}.png` are accepted. The host stages admitted, hash-addressed bytes inside its fresh private project; no owner path or `res://` resource reference is accepted over the protocol. The bridge rejects linked asset directories/files, checks the PNG header and byte limits, then uses `Image.load_png_from_buffer` and `ImageTexture.create_from_image`. It never calls ResourceLoader or loads script-bearing resources.

Limits are 16 MiB encoded per PNG, 32 MiB for the active unique encoded texture set, edges no larger than 8192, and 16,777,216 aggregate decoded pixels. A malformed/missing image rejects the state and retains the previous rendered state. Staged filenames must be immutable for the session; changed content receives a new content-derived name.

### Acknowledgement and measured layout

After construction and an engine frame for layout, the bridge replies:

```json
{"type":"applied","sceneId":"project_scene_session","sequence":1,"revision":12,"layout":[
  {"id":"HUD/Score","corners":[[1060,24],[1256,24],[1256,68],[1060,68]],
   "visible":true,"position":[1060,24],"size":[196,44]}
]}
```

`layout` contains actual viewport-canvas-space corners, including each item's donor canvas transform; fixed CanvasLayer contents do not follow the world camera. Control size/position comes from engine layout in the Control's parent space. The host validates at most 512 unique entries belonging to admitted CanvasItem node IDs, exactly four two-dimensional corners per entry, boolean visibility, and finite coordinates bounded to ±1,000,000,000. Structural Node and CanvasLayer IDs cannot have layout rows. Control size is nonnegative; only Controls may report both local `position` and `size`. Duplicate/unknown fields, foreign IDs and malformed geometry fail the session before its publish succeeds.

`GodotAuthoringBridge.LastAppliedLayout` exposes an immutable `GodotAuthoringAppliedLayout` with exact `SceneId`, `Sequence`, `Revision` and `Nodes`. It is null while publication is pending or the session is faulted/disposed. For compatibility, an omitted optional `layout` yields an empty list: the native Frame action must then report geometry unavailable. It must never invent substitute measurements. Framing in 2D excludes invisible entries and all fixed CanvasLayer descendants before inverting the acknowledged world camera; the host determines layer membership from this exact published hierarchy. If no world entries remain, Frame reports that world bounds are unavailable instead of moving a screen-fixed HUD. Do not use a rotated Control's axis-aligned rectangle as its picking polygon.

An `applied` reply proves state construction/layout, not displayed GPU pixels, engine physics, source saving or complete project fidelity. Those need separate observations. A scene whose composed engine geometry exceeds the finite layout bound fails authoring publication, even if each separate source component passed its own bound.

On refusal the bridge sends bounded text with the attempted identity:

```json
{"type":"error","sceneId":"project_scene_session","sequence":2,"revision":12,"message":"Unsupported field for Label: script"}
```

## Selection and editing proposals

Pointer selection and native hierarchy selection address the same host node ID. Selection-only states with unchanged node content preserve the current engine nodes so a selection acknowledgement does not cancel a drag. A fast release on a newly selected node waits for the host to admit that selection; its edit uses the acknowledged sequence. Already-selected drags do not send redundant selection requests. A different selected node, tool, source revision, scene, canvas or camera cancels transient dragging.

```json
{"type":"select","sceneId":"project_scene_session","sequence":1,"revision":12,"id":"HUD/Score"}
{"type":"edit","sceneId":"project_scene_session","sequence":1,"revision":12,
 "nodeId":"HUD/Score","operation":"move","property":"offsets","value":[-210,30,-14,74]}
```

- Node2D/Sprite2D move proposals use `operation:"move"`, `property:"position"`, two local coordinates. Parent canvas transforms are inverted to convert pointer motion.
- Passive CollisionShape2D uses the same local position proposal. It never proposes shape dimensions, resource assignment, physics changes or resize. Moving an inactive camera marker is an ordinary Node2D position proposal; it does not move the editor camera.
- Control moves use `operation:"move"`, `property:"offsets"`, four offsets, retaining the authored anchors.
- Control resize uses `operation:"resize"`, `property:"offsets"`, changing the right/bottom edges. Engine minimum sizing participates. Resize is not available for Node2D.
- CanvasLayer never proposes a transform or resize edit and never receives CanvasItem methods. Child drags use their actual donor canvas/parent transforms, so panning the world camera does not scale a fixed HUD's local movement.
- Only host-admitted `editable:true` nodes propose edits. The native host also validates current selection, tool, scene, sequence, revision, exact source hash/text and property support.
- Motion changes only a temporary renderer copy. On release it returns to the authoritative state while submitting the proposal; only a host-accepted new source state establishes the edit. Escape, focus loss or a source change cancels it.
- No proposal writes a file. Native Save remains explicit and retains the original workspace SHA conflict path.

## Two-dimensional camera proposals

Wheel input zooms around the pointer in the actual donor canvas. Middle-button dragging pans. Both use a distinct view-state message:

```json
{"type":"camera","sceneId":"project_scene_session","sequence":4,"revision":12,
 "offset":[-15.6,-10.4],"zoom":1.5}
```

The host receives `GodotAuthoringCameraProposal( SceneId, Sequence, Revision, Offset, Zoom )`. Offset components are finite and bounded to ±1,000,000; zoom is finite from 0.01 to 100. The proposal requires the exact applied 2D state, and accepts no node/source-edit fields. It does not require an editable node or change source revision, source text, dirty state or saved files. The native page owns the resulting view state and publishes it in a new monotonic sequence.

Pan motion is transient; release restores the acknowledged transform while proposing the new one. Escape, focus loss or an intervening state cancels the transient pan. Only one released camera proposal may await acknowledgement, so repeated wheel events cannot emit against an already pending camera. After the new state is applied, input resumes. Camera-only state changes update the real canvas transform and reuse the existing Godot nodes/textures.

`verify_bridge.py` creates its own disposable fixture and can run headless with `--godot <installed-engine> --parent <owned-evidence-directory>`. Native qualification additionally requires explicit `--native --display <private-display> --xauthority <private-authority>`; the probe refuses `:0`. It checks actual PNG/Control/text pixels, delayed selection admission, move/resize, camera anchoring and its acknowledgement fence, actual transformed layout, and owned process cleanup. A separate CanvasLayer fixture checks fixed HUD geometry under world pan/zoom, nested layer visibility, layer-before-Z selection, the trusted overlay above layer 1024, clipping boundaries and local HUD move proposals. Duplicate/zero/out-of-range layers, layer editing, transform/follow fields and layer fields on non-layer nodes are refused. It accepts no owner project path.

The camera/collision fixture additionally checks native primitive bounds and curved pixels, disabled selectable overlays, parent-local collision moves, and adding/removing/moving a camera marker without changing existing sprite bounds. Twelve malformed overlay states cover active-camera types, wrong-kind fields, unsupported resources, nonpositive/oversized dimensions, capsule normalization and unused shape values. These are qualification tests, not claims that unexecuted tests have passed.

Protocol qualification must cover actual donor rendering, pointer selection/drag, parent transforms, malformed/oversized/cyclic states, stale generations, escaped source-like text, missing/invalid assets, disconnect, orderly exit and normal application restart. A token-only loopback test does not establish peer-PID authentication or platform window embedding.
