extends Node
## Trusted, data-only authoring renderer. The host owns source, admission and saves.
## No owner project, PackedScene, Script or arbitrary Resource is loaded here.

const PROTOCOL := 1
const MAX_FRAME := 1048576
const MAX_NODES := 512
const MAX_DEPTH := 32
const MAX_NUMBER := 1000000.0
const MAX_LAYOUT_NUMBER := 1000000000.0
const MAX_INTEGER := 9007199254740991
const MAX_TEXTURE_BYTES := 16777216
const MAX_TOTAL_TEXTURE_BYTES := 33554432
const MAX_TOTAL_PIXELS := 16777216
const MAX_AUTHORED_LAYER := 1024
const OVERLAY_LAYER := MAX_AUTHORED_LAYER + 1
const TYPES := ["Node", "CanvasLayer", "Node2D", "Sprite2D", "CollisionShape2D", "Control", "Label", "Button", "TextureRect", "ColorRect", "Panel", "TextEdit"]
const COMMON_FIELDS := ["id", "parent", "type", "name", "editable", "visible", "zIndex", "zAsRelative", "topLevel", "modulate"]
const LAYER_FIELDS := ["id", "parent", "type", "name", "editable", "visible", "layer"]
const CONTROL_FIELDS := ["anchors", "offsets", "minimum", "grow", "rotationRadians", "scale", "pivot", "clipContents", "fontSize", "fontColor", "backgroundColor"]

class SelectionOverlay extends Node2D:
	var bridge: Node
	func _draw() -> void:
		if is_instance_valid(bridge):
			bridge.draw_selection(self)

class CameraMarker extends Node2D:
	var bridge: Node
	func _draw() -> void:
		if is_instance_valid(bridge):
			bridge.draw_camera_marker(self)

class CollisionOverlay extends Node2D:
	var bridge: Node
	var shape: Shape2D
	var disabled := false
	func _draw() -> void:
		if is_instance_valid(bridge) and shape != null:
			bridge.draw_collision_shape(self)

var _peer := StreamPeerTCP.new()
var _incoming := PackedByteArray()
var _outgoing := PackedByteArray()
var _token := ""
var _connected := false
var _closing := false
var _connect_deadline := 0
var _close_deadline := 0
var _sequence := 0
var _revision := -1
var _scene_id := ""
var _pending_sequence := 0
var _selected: Variant = null
var _admitted_selected: Variant = null
var _tool := "select"
var _view := "2d"
var _fingerprint := ""
var _theme := {"background": [0.055, 0.065, 0.085, 1], "grid": [0.3, 0.35, 0.4, 0], "outline": [0.35, 0.72, 1, 1], "selection": [0.35, 0.72, 1, 0.12]}
var _records: Dictionary = {}
var _instances: Dictionary = {}
var _textures: Dictionary = {}
var _ordered_ids: Array[String] = []
var _drag: Dictionary = {}
var _release_pending := false
var _camera_offset := Vector2.ZERO
var _camera_zoom := 1.0
var _camera_drag: Dictionary = {}
var _camera_waiting := false
var _scene_root: Node
var _viewport: SubViewport
var _surface: TextureRect
var _overlay: SelectionOverlay
var _overlay_layer: CanvasLayer
var _canvas := Vector2(960, 600)
var _texture_path := RegEx.new()

func _ready() -> void:
	_texture_path.compile("^assets/[A-Za-z0-9_-]{1,100}\\.png$")
	var config: Variant = _read_config()
	if not config is Dictionary:
		_fail("The trusted bridge configuration is invalid.")
		return
	_token = config.token
	_viewport = SubViewport.new()
	_viewport.name = "AuthoringViewport"
	_viewport.size = Vector2i(960, 600)
	_viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	add_child(_viewport)
	_scene_root = Node.new()
	_viewport.add_child(_scene_root)
	_overlay = SelectionOverlay.new()
	_overlay.bridge = self
	_overlay.z_index = 4096
	# A default-canvas z_index cannot draw over an authored HUD CanvasLayer.
	# This trusted layer is outside the admitted authored range and never enters
	# the source manifest, picking candidates or measured-layout receipts.
	_overlay_layer = CanvasLayer.new()
	_overlay_layer.layer = OVERLAY_LAYER
	_viewport.add_child(_overlay_layer)
	_overlay_layer.add_child(_overlay)
	_surface = TextureRect.new()
	_surface.name = "DonorSurface"
	_surface.texture = _viewport.get_texture()
	_surface.expand_mode = TextureRect.EXPAND_IGNORE_SIZE
	_surface.stretch_mode = TextureRect.STRETCH_KEEP_ASPECT_CENTERED
	_surface.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(_surface)
	_surface.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	get_window().focus_exited.connect(_cancel_drag)
	_connect_deadline = Time.get_ticks_msec() + 8000
	if _peer.connect_to_host("127.0.0.1", int(config.port)) != OK:
		_fail("The owned bridge listener could not be reached.")

func _read_config() -> Variant:
	var result: Variant = null
	var file := FileAccess.open("res://bridge-config.json", FileAccess.READ)
	if file != null:
		if file.get_length() > 4096:
			return null
		result = JSON.parse_string(file.get_as_text())
		file.close()
	var arguments := OS.get_cmdline_user_args()
	if arguments.size() > 0:
		result = {"protocol": PROTOCOL}
		for argument in arguments:
			if argument.begins_with("--bridge-port="):
				var port_text := argument.substr(14)
				if not port_text.is_valid_int():
					return null
				result.port = port_text.to_int()
			elif argument.begins_with("--bridge-token="):
				result.token = argument.substr(15)
			else:
				return null
	if not result is Dictionary or result.get("protocol") != PROTOCOL:
		return null
	if not _integer(result.get("port"), 1, 65535) or not _text(result.get("token"), 128):
		return null
	if result.token.length() < 32:
		return null
	for key in result:
		if key not in ["protocol", "port", "token"]:
			return null
	return result

func _process(_delta: float) -> void:
	if _token.is_empty():
		return
	_peer.poll()
	var status := _peer.get_status()
	if not _connected:
		if status == StreamPeerTCP.STATUS_CONNECTED:
			_connected = true
			_peer.set_no_delay(true)
			_send({"type": "hello", "protocol": PROTOCOL, "token": _token,
				"engineVersion": str(Engine.get_version_info().get("string", "unknown"))})
		elif status == StreamPeerTCP.STATUS_ERROR or Time.get_ticks_msec() >= _connect_deadline:
			_fail("The owned bridge connection did not complete.")
			return
		else:
			return
	elif status != StreamPeerTCP.STATUS_CONNECTED:
		get_tree().quit(0)
		return
	if _closing:
		_flush_output()
		if _outgoing.is_empty() or Time.get_ticks_msec() >= _close_deadline:
			get_tree().quit(0)
		return
	var available := _peer.get_available_bytes()
	if available > 0:
		var received := _peer.get_data(mini(available, 65536))
		if received[0] != OK:
			_fail("The bridge connection could not be read.")
			return
		_incoming.append_array(received[1])
	if _incoming.size() > MAX_FRAME + 65536:
		_fail("The bridge input exceeds its frame limit.")
		return
	for ignored in range(32):
		var newline := _incoming.find(10)
		if newline < 0:
			break
		if newline > MAX_FRAME:
			_fail("The bridge input exceeds its frame limit.")
			return
		var bytes := _incoming.slice(0, newline)
		_incoming = _incoming.slice(newline + 1)
		if bytes.size() > 0 and bytes[bytes.size() - 1] == 13:
			bytes.resize(bytes.size() - 1)
		var line := bytes.get_string_from_utf8()
		if line.to_utf8_buffer() != bytes or not _bounded_json(line):
			_fail("The bridge requires valid UTF-8 JSON.")
			return
		var message: Variant = JSON.parse_string(line)
		if not message is Dictionary:
			_fail("The bridge requires JSON objects.")
			return
		_receive(message)
		if _closing:
			break
	if _incoming.find(10) < 0 and _incoming.size() > MAX_FRAME:
		_fail("The bridge input exceeds its frame limit.")
		return
	_flush_output()

func _bounded_json(line: String) -> bool:
	var quoted := false
	var escaped := false
	var depth := 0
	for index in range(line.length()):
		var character := line[index]
		if quoted:
			if escaped:
				if character == "u" and line.substr(index + 1, 4) == "0000":
					return false
				escaped = false
			elif character == "\\":
				escaped = true
			elif character == "\"":
				quoted = false
		elif character == "\"":
			quoted = true
		elif character in ["[", "{"]:
			depth += 1
			if depth > 16:
				return false
		elif character in ["]", "}"]:
			depth -= 1
			if depth < 0:
				return false
	return depth == 0 and not quoted and not escaped

func _send(message: Dictionary) -> void:
	var bytes := (JSON.stringify(message) + "\n").to_utf8_buffer()
	if bytes.size() > MAX_FRAME or _outgoing.size() + bytes.size() > MAX_FRAME:
		_fail("The bridge output exceeded its bounded queue.")
		return
	_outgoing.append_array(bytes)

func _flush_output() -> void:
	if _outgoing.is_empty():
		return
	var sent := _peer.put_partial_data(_outgoing.slice(0, mini(65536, _outgoing.size())))
	if sent[0] != OK:
		_fail("The bridge connection could not be written.")
	elif int(sent[1]) > 0:
		_outgoing = _outgoing.slice(int(sent[1]))

func _fail(message: String) -> void:
	push_error(message)
	_token = ""
	_peer.disconnect_from_host()
	get_tree().quit(2)

func _receive(message: Dictionary) -> void:
	if message.get("type") == "close":
		_send({"type": "bye", "sceneId": _scene_id, "sequence": _sequence, "revision": _revision})
		_closing = true
		_close_deadline = Time.get_ticks_msec() + 500
		return
	var error := _state_error(message)
	if not error.is_empty():
		_reject_state(message, error)
		return
	var camera: Dictionary = message.get("camera", {})
	var next_zoom := float(camera.get("zoom", 1)) if message.view == "2d" else 1.0
	var next_offset := _vector(camera.get("offset", [0, 0])) if message.view == "2d" else Vector2.ZERO
	var same_camera := next_zoom == _camera_zoom and next_offset == _camera_offset
	# Camera changes reuse real nodes and textures; only their canvas transform changes.
	var new_fingerprint := JSON.stringify([message.sceneId, message.nodes, message.canvas, message.view]).sha256_text()
	if new_fingerprint != _fingerprint:
		var prepared := _prepare_textures(message.nodes)
		if prepared.has("error"):
			_reject_state(message, prepared.error)
			return
		_restore_drag()
		_construct_state(message, prepared.textures)
		_fingerprint = new_fingerprint
	else:
		# Selection/tool acknowledgements must not destroy an in-progress gesture
		# whose exact source projection has not changed.
		if not _drag.is_empty() and same_camera and int(message.revision) == _revision and message.get("selected") == _drag.id and message.get("tool", "select") == _drag.operation:
			_drag.sequence = int(message.sequence)
		else:
			_restore_drag()
	_sequence = int(message.sequence)
	_revision = int(message.revision)
	_scene_id = message.sceneId
	_selected = message.get("selected")
	_admitted_selected = _selected
	_restore_camera_drag()
	_camera_waiting = false
	_camera_offset = next_offset
	_camera_zoom = next_zoom
	_set_canvas_camera(_camera_offset, _camera_zoom)
	_tool = message.get("tool", "select")
	if _tool == "select":
		_restore_drag()
	if message.has("theme"):
		for key in message.theme:
			_theme[key] = message.theme[key]
	for instance in _instances.values():
		if instance is CameraMarker or instance is CollisionOverlay:
			instance.queue_redraw()
	RenderingServer.set_default_clear_color(_colour(_theme.background))
	_pending_sequence = _sequence
	_overlay.queue_redraw()
	_finish_state.call_deferred(_sequence, _revision)

func _reject_state(message: Dictionary, error: String) -> void:
	var scene: String = message.sceneId if _scene_identity(message.get("sceneId")) else (_scene_id if not _scene_id.is_empty() else "invalid")
	var sequence := int(message.sequence) if _integer(message.get("sequence"), 1, MAX_INTEGER) else maxi(1, _sequence)
	var revision := int(message.revision) if _integer(message.get("revision"), 0, MAX_INTEGER) else maxi(0, _revision)
	_send({"type": "error", "sceneId": scene, "sequence": sequence, "revision": revision, "message": error.left(4096)})

func _state_error(message: Dictionary) -> String:
	if message.get("type") != "state":
		return "Unsupported bridge command."
	if not _integer(message.get("sequence"), 1, MAX_INTEGER) or int(message.sequence) <= _sequence:
		return "A state requires a new positive transport sequence."
	if not _scene_identity(message.get("sceneId")):
		return "The scene identity must contain one to 128 ASCII letters, digits, underscores or hyphens."
	if not _integer(message.get("revision"), 0, MAX_INTEGER) or (message.sceneId == _scene_id and int(message.revision) < _revision):
		return "The source revision is invalid or stale."
	if _pending_sequence != 0:
		return "Wait for the previous state acknowledgement."
	for key in message:
		if key not in ["type", "sequence", "revision", "sceneId", "view", "canvas", "selected", "tool", "camera", "theme", "nodes"]:
			return "Unsupported state field: " + str(key).left(128)
	if message.get("view") not in ["2d", "ui"] or message.get("tool", "select") not in ["select", "move", "resize", "pan", "rotate", "scale"]:
		return "Unsupported authoring view or tool."
	if not _numbers(message.get("canvas"), 2, 1, 8192):
		return "The canvas dimensions are outside the supported bounds."
	for size in message.canvas:
		if not _integer(size, 1, 8192):
			return "Canvas dimensions must be whole pixels."
	if float(message.canvas[0]) * float(message.canvas[1]) > MAX_TOTAL_PIXELS:
		return "The canvas exceeds the pixel budget."
	if message.has("camera"):
		var camera: Variant = message.camera
		if message.view != "2d":
			return "An authoring camera is supported only in the 2D view."
		if not camera is Dictionary or not _numbers(camera.get("offset", [0, 0]), 2) or not _number(camera.get("zoom", 1), 0.01, 100):
			return "The authoring camera is invalid."
		for key in camera:
			if key not in ["offset", "zoom"]:
				return "Unsupported camera field."
	if message.has("theme"):
		if not message.theme is Dictionary:
			return "The theme must contain bounded colour fields."
		for key in message.theme:
			if key not in ["background", "grid", "outline", "selection"] or not _numbers(message.theme[key], 4, 0, 1):
				return "The theme contains an unsupported field or colour."
	if not message.get("nodes") is Array or message.nodes.size() > MAX_NODES:
		return "The node list is invalid or exceeds 512 nodes."
	var ids: Dictionary = {}
	var layers: Dictionary = {}
	for record in message.nodes:
		var error := _node_error(record)
		if not error.is_empty():
			return error
		if ids.has(record.id):
			return "Duplicate node identity."
		ids[record.id] = record
		if record.type == "CanvasLayer":
			var layer_index := int(record.layer)
			if layers.has(layer_index):
				return "Authored CanvasLayer indices must be distinct."
			layers[layer_index] = record.id
	var selected: Variant = message.get("selected")
	if selected != null and (not selected is String or not ids.has(selected)):
		return "The selected node does not belong to this state."
	for id in ids:
		var current: Variant = id
		var seen: Dictionary = {}
		var depth := 0
		while current != null:
			if not ids.has(current) or seen.has(current):
				return "The hierarchy contains a missing parent or a cycle."
			seen[current] = true
			depth += 1
			if depth > MAX_DEPTH:
				return "The hierarchy exceeds depth 32."
			current = ids[current].get("parent")
	return ""

func _node_error(record: Variant) -> String:
	if not record is Dictionary or not _text(record.get("id"), 256) or record.id.is_empty():
		return "A node requires a bounded stable string identity."
	if record.get("parent") != null and (not _text(record.parent, 256) or record.parent.is_empty()):
		return "The node parent identity is invalid."
	if record.get("type") not in TYPES:
		return "Unsupported built-in node type."
	var kind: String = record.type
	var allowed: Array = LAYER_FIELDS.duplicate() if kind == "CanvasLayer" else COMMON_FIELDS.duplicate()
	var control := kind not in ["Node", "CanvasLayer", "Node2D", "Sprite2D", "CollisionShape2D"]
	if control:
		allowed.append_array(CONTROL_FIELDS)
	if kind in ["Node2D", "Sprite2D", "CollisionShape2D"]:
		allowed.append("transform")
	if kind == "Node2D":
		allowed.append("cameraMarker")
	if kind == "CollisionShape2D":
		allowed.append_array(["shape", "disabled"])
	if kind == "Sprite2D":
		allowed.append_array(["texture", "centered", "offset", "flipH", "flipV"])
	if kind == "TextureRect":
		allowed.append_array(["texture", "expandMode", "stretchMode", "flipH", "flipV"])
	if kind == "ColorRect":
		allowed.append("color")
	if kind in ["Label", "Button", "TextEdit"]:
		allowed.append("text")
	for key in record:
		if key not in allowed:
			return "Unsupported field for " + kind + ": " + str(key).left(128)
	for key in ["editable", "visible", "zAsRelative", "topLevel", "clipContents", "centered", "flipH", "flipV", "cameraMarker", "disabled"]:
		if record.has(key) and not record[key] is bool:
			return "A boolean node property is invalid."
	for key in ["name", "text"]:
		if record.has(key) and not _text(record[key], 4096 if key == "text" else 256):
			return "A node text value exceeds its supported limit."
	if kind == "CanvasLayer":
		if not _integer(record.get("layer"), -MAX_AUTHORED_LAYER, MAX_AUTHORED_LAYER) or int(record.layer) == 0:
			return "A CanvasLayer requires an integer layer from -1024 to 1024 excluding the default canvas layer zero."
		if record.get("editable", false):
			return "CanvasLayer itself has no authoring handles."
		return ""
	if kind == "CollisionShape2D":
		var shape_error := _shape_error(record.get("shape"))
		if not shape_error.is_empty():
			return shape_error
	if not _integer(record.get("zIndex", 0), -4096, 4096):
		return "The drawing order is invalid."
	for key in ["modulate", "fontColor", "backgroundColor", "color"]:
		if record.has(key) and not _numbers(record[key], 4, 0, 1):
			return "A colour must contain four finite channels from zero to one."
	for key in ["transform", "anchors", "offsets", "minimum", "grow", "scale", "pivot", "offset"]:
		if not record.has(key):
			continue
		var count := 6 if key == "transform" else (4 if key in ["anchors", "offsets"] else 2)
		if not _numbers(record[key], count):
			return "Invalid numeric vector: " + key
	if record.has("anchors") and not _numbers(record.anchors, 4, 0, 1):
		return "Anchors must be between zero and one."
	if record.has("minimum") and not _numbers(record.minimum, 2, 0, MAX_NUMBER):
		return "Minimum size cannot be negative."
	if record.has("grow"):
		for direction in record.grow:
			if not _integer(direction, 0, 2):
				return "Unsupported Control grow direction."
	if not _number(record.get("rotationRadians", 0)):
		return "Control rotation must be finite and bounded."
	if record.has("fontSize") and not _integer(record.fontSize, 1, 256):
		return "Font size must be between one and 256."
	if not _integer(record.get("expandMode", 0), 0, 5) or not _integer(record.get("stretchMode", 0), 0, 6):
		return "Unsupported TextureRect display mode."
	if record.has("texture") and (not record.texture is String or _texture_path.search(record.texture) == null):
		return "Textures must be admitted PNG files directly beneath assets/."
	return ""

func _shape_error(shape: Variant) -> String:
	if not shape is Dictionary or shape.get("type") not in ["RectangleShape2D", "CircleShape2D", "CapsuleShape2D"]:
		return "A collision overlay requires a supported typed primitive shape."
	var allowed: Array = ["type", "size"] if shape.type == "RectangleShape2D" else (["type", "radius", "height"] if shape.type == "CapsuleShape2D" else ["type", "radius"])
	for key in shape:
		if key not in allowed:
			return "Unsupported collision shape field."
	if shape.type == "RectangleShape2D":
		if not _numbers(shape.get("size"), 2, 0, MAX_NUMBER) or float(shape.size[0]) <= 0 or float(shape.size[1]) <= 0:
			return "Rectangle dimensions must be positive finite bounded numbers."
	else:
		if not _number(shape.get("radius"), 0, MAX_NUMBER) or float(shape.radius) <= 0:
			return "Collision radius must be a positive finite bounded number."
		if shape.type == "CapsuleShape2D" and (not _number(shape.get("height"), 0, MAX_NUMBER) or float(shape.height) < float(shape.radius) * 2):
			return "Capsule height must be finite, bounded and at least twice its radius."
	return ""

func _number(value: Variant, minimum: float = -MAX_NUMBER, maximum: float = MAX_NUMBER) -> bool:
	return (value is int or value is float) and is_finite(float(value)) and float(value) >= minimum and float(value) <= maximum

func _integer(value: Variant, minimum: int, maximum: int) -> bool:
	return _number(value, float(minimum), float(maximum)) and float(value) == floor(float(value))

func _numbers(value: Variant, count: int, minimum: float = -MAX_NUMBER, maximum: float = MAX_NUMBER) -> bool:
	if not value is Array or value.size() != count:
		return false
	for number in value:
		if not _number(number, minimum, maximum):
			return false
	return true

func _text(value: Variant, maximum: int) -> bool:
	return value is String and value.length() <= maximum and not value.to_utf8_buffer().has(0)

func _scene_identity(value: Variant) -> bool:
	if not value is String or value.is_empty() or value.length() > 128:
		return false
	for character in value:
		if not (character >= "a" and character <= "z" or character >= "A" and character <= "Z" or character >= "0" and character <= "9" or character in ["_", "-"]):
			return false
	return true

func _prepare_textures(records: Array) -> Dictionary:
	var textures: Dictionary = {}
	var total_bytes := 0
	var total_pixels := 0
	for record in records:
		if not record.has("texture") or textures.has(record.texture):
			continue
		var root := DirAccess.open("res://")
		var directory := DirAccess.open("res://assets")
		if root == null or directory == null or root.is_link("assets") or directory.is_link(record.texture.get_file()):
			return {"error": "The admitted texture directory or file is missing or linked."}
		var file := FileAccess.open("res://" + record.texture, FileAccess.READ)
		if file == null or file.get_length() < 24 or file.get_length() > MAX_TEXTURE_BYTES:
			return {"error": "The admitted PNG is missing or exceeds the encoded byte limit."}
		var bytes := file.get_buffer(file.get_length())
		file.close()
		if bytes.slice(0, 8) != PackedByteArray([137, 80, 78, 71, 13, 10, 26, 10]) or bytes.slice(12, 16).get_string_from_ascii() != "IHDR":
			return {"error": "The admitted texture is not a PNG with a bounded header."}
		var width := _big_u32(bytes, 16)
		var height := _big_u32(bytes, 20)
		if width < 1 or width > 8192 or height < 1 or height > 8192:
			return {"error": "The admitted PNG dimensions are outside the supported bounds."}
		total_bytes += bytes.size()
		total_pixels += width * height
		if total_bytes > MAX_TOTAL_TEXTURE_BYTES or total_pixels > MAX_TOTAL_PIXELS:
			return {"error": "The active texture set exceeds its byte or decoded-pixel budget."}
		var image := Image.new()
		if image.load_png_from_buffer(bytes) != OK or image.get_width() != width or image.get_height() != height:
			return {"error": "The admitted PNG could not be decoded consistently."}
		var texture := ImageTexture.create_from_image(image)
		if texture == null:
			return {"error": "The donor renderer could not create the admitted texture."}
		textures[record.texture] = texture
	return {"textures": textures}

func _big_u32(bytes: PackedByteArray, offset: int) -> int:
	return (int(bytes[offset]) << 24) | (int(bytes[offset + 1]) << 16) | (int(bytes[offset + 2]) << 8) | int(bytes[offset + 3])

func _construct_state(message: Dictionary, textures: Dictionary) -> void:
	var replacement := Node.new()
	var instances: Dictionary = {}
	var records: Dictionary = {}
	var order: Array[String] = []
	for record in message.nodes:
		var node := _new_node(record)
		node.name = "Authored" + str(instances.size())
		instances[record.id] = node
		records[record.id] = record
		order.append(record.id)
	for id in order:
		var parent: Variant = records[id].get("parent")
		if parent == null:
			replacement.add_child(instances[id])
		else:
			instances[parent].add_child(instances[id])
	_canvas = Vector2(float(message.canvas[0]), float(message.canvas[1]))
	_viewport.size = Vector2i(maxi(2, int(_canvas.x)), maxi(2, int(_canvas.y)))
	_viewport.size_2d_override = Vector2i(_canvas)
	_viewport.size_2d_override_stretch = true
	_view = message.view
	_viewport.remove_child(_scene_root)
	_scene_root.queue_free()
	_scene_root = replacement
	_viewport.add_child(_scene_root)
	_viewport.move_child(_overlay_layer, _viewport.get_child_count() - 1)
	_instances = instances
	_records = records
	_ordered_ids = order
	_textures = textures
	# Parents receive their layout before children, regardless of manifest order.
	var configured: Dictionary = {}
	for id in order:
		_configure_ancestry(id, configured)

func _configure_ancestry(id: String, configured: Dictionary) -> void:
	if configured.has(id):
		return
	var record: Dictionary = _records[id]
	var parent: Variant = record.get("parent")
	if parent != null:
		_configure_ancestry(parent, configured)
	_configure_node(_instances[id], record)
	configured[id] = true

func _new_node(record: Dictionary) -> Node:
	var kind: String = record.type
	match kind:
		"CanvasLayer": return CanvasLayer.new()
		"Node2D": return CameraMarker.new() if record.get("cameraMarker", false) else Node2D.new()
		"Sprite2D": return Sprite2D.new()
		"CollisionShape2D": return CollisionOverlay.new()
		"Control": return Control.new()
		"Label": return Label.new()
		"Button": return Button.new()
		"TextureRect": return TextureRect.new()
		"ColorRect": return ColorRect.new()
		"Panel": return Panel.new()
		"TextEdit": return TextEdit.new()
	return Node.new()

func _configure_node(node: Node, record: Dictionary) -> void:
	if node is CanvasLayer:
		# The closed layer contract admits no transform, custom viewport or follow
		# settings. Fresh native defaults provide an identity, fixed-screen canvas.
		node.layer = int(record.layer)
		node.visible = record.get("visible", true)
	if node is CanvasItem:
		node.visible = record.get("visible", true)
		node.z_index = int(record.get("zIndex", 0))
		node.z_as_relative = record.get("zAsRelative", true)
		node.set_as_top_level(record.get("topLevel", false))
		node.modulate = _colour(record.get("modulate", [1, 1, 1, 1]))
	if node is Node2D:
		var values: Array = record.get("transform", [1, 0, 0, 1, 0, 0])
		node.transform = Transform2D(Vector2(values[0], values[1]), Vector2(values[2], values[3]), Vector2(values[4], values[5]))
	if node is CameraMarker:
		node.bridge = self
	if node is CollisionOverlay:
		var definition: Dictionary = record.shape
		var shape: Shape2D = null
		match definition.type:
			"RectangleShape2D":
				var rectangle := RectangleShape2D.new()
				rectangle.size = _vector(definition.size)
				shape = rectangle
			"CircleShape2D":
				var circle := CircleShape2D.new()
				circle.radius = float(definition.radius)
				shape = circle
			"CapsuleShape2D":
				var capsule := CapsuleShape2D.new()
				capsule.radius = float(definition.radius)
				capsule.height = float(definition.height)
				shape = capsule
		node.shape = shape
		node.disabled = record.get("disabled", false)
		node.bridge = self
	if node is Control:
		node.mouse_filter = Control.MOUSE_FILTER_IGNORE
		node.focus_mode = Control.FOCUS_NONE
		node.custom_minimum_size = _vector(record.get("minimum", [0, 0]))
		node.grow_horizontal = int(record.get("grow", [1, 1])[0])
		node.grow_vertical = int(record.get("grow", [1, 1])[1])
		node.rotation = float(record.get("rotationRadians", 0))
		node.scale = _vector(record.get("scale", [1, 1]))
		node.pivot_offset = _vector(record.get("pivot", [0, 0]))
		node.clip_contents = record.get("clipContents", false)
		var anchors: Array = record.get("anchors", [0, 0, 0, 0])
		var offsets: Array = record.get("offsets", [0, 0, 0, 0])
		# Use the same property setters as Godot scene loading. Explicitly disabling
		# opposite-anchor adjustment clamps a positive leading anchor against zero.
		for side in range(4):
			node.set(["anchor_left", "anchor_top", "anchor_right", "anchor_bottom"][side], float(anchors[side]))
		_set_offsets(node, offsets)
		if record.has("fontSize"):
			node.add_theme_font_size_override("font_size", int(record.fontSize))
		if record.has("fontColor"):
			node.add_theme_color_override("font_color", _colour(record.fontColor))
		if record.has("backgroundColor"):
			var style := StyleBoxFlat.new()
			style.bg_color = _colour(record.backgroundColor)
			node.add_theme_stylebox_override("panel" if node is Panel else "normal", style)
	if node is Label or node is Button or node is TextEdit:
		node.text = record.get("text", "")
	if node is TextEdit:
		node.editable = false
	if node is ColorRect:
		node.color = _colour(record.get("color", [1, 1, 1, 1]))
	if node is Sprite2D or node is TextureRect:
		if record.has("texture"):
			node.texture = _textures[record.texture]
		node.flip_h = record.get("flipH", false)
		node.flip_v = record.get("flipV", false)
	if node is Sprite2D:
		node.centered = record.get("centered", true)
		node.offset = _vector(record.get("offset", [0, 0]))
	if node is TextureRect:
		node.expand_mode = int(record.get("expandMode", 0))
		node.stretch_mode = int(record.get("stretchMode", 0))

func _finish_state(sequence: int, revision: int) -> void:
	await get_tree().process_frame
	if _closing or sequence != _sequence:
		return
	var layout: Array = []
	for id in _ordered_ids:
		var node: Node = _instances[id]
		if node is CanvasItem:
			var corners := _corners(node)
			for corner in corners:
				if not _numbers(corner, 2, -MAX_LAYOUT_NUMBER, MAX_LAYOUT_NUMBER):
					_pending_sequence = 0
					_reject_state({"sceneId": _scene_id, "sequence": sequence, "revision": revision}, "The rendered geometry exceeds the finite layout bound.")
					return
			var entry := {"id": id, "corners": corners, "visible": node.is_visible_in_tree()}
			if node is Control:
				if not _numbers([node.position.x, node.position.y], 2, -MAX_LAYOUT_NUMBER, MAX_LAYOUT_NUMBER) or not _numbers([node.size.x, node.size.y], 2, 0, MAX_LAYOUT_NUMBER):
					_pending_sequence = 0
					_reject_state({"sceneId": _scene_id, "sequence": sequence, "revision": revision}, "The rendered Control layout exceeds its finite bound.")
					return
				entry["size"] = [node.size.x, node.size.y]
				entry["position"] = [node.position.x, node.position.y]
			layout.append(entry)
	_pending_sequence = 0
	_send({"type": "applied", "sceneId": _scene_id, "sequence": sequence, "revision": revision, "layout": layout})
	_overlay.queue_redraw()
	if _release_pending:
		_release_pending = false
		_finish_drag()

func _vector(values: Array) -> Vector2:
	return Vector2(float(values[0]), float(values[1]))

func _colour(values: Array) -> Color:
	return Color(float(values[0]), float(values[1]), float(values[2]), float(values[3]))

func _rect(node: CanvasItem) -> Rect2:
	if node is CameraMarker:
		return Rect2(Vector2(-10, -8), Vector2(26, 16))
	if node is CollisionOverlay and node.shape != null:
		return node.shape.get_rect()
	if node is Control:
		return Rect2(Vector2.ZERO, node.size)
	if node is Sprite2D and node.texture != null:
		return node.get_rect()
	return Rect2(Vector2(-5, -5), Vector2(10, 10))

func draw_camera_marker(node: Node2D) -> void:
	# This is a declared node-position marker, never a Camera2D or a view frustum.
	var colour := _colour(_theme.outline)
	node.draw_rect(Rect2(Vector2(-8, -6), Vector2(16, 12)), colour, false, 1.5)
	node.draw_polyline(PackedVector2Array([Vector2(8, -4), Vector2(14, -7), Vector2(14, 7), Vector2(8, 4)]), colour, 1.5, true)

func draw_collision_shape(node: CollisionOverlay) -> void:
	# Draw/get_rect use the native primitive resource. No CollisionObject2D,
	# owner resource loading, solver step or game collision callback is involved.
	var colour := _colour(_theme.outline)
	if node.disabled:
		colour = Color(0.6, 0.6, 0.6, 0.2 * colour.a)
	else:
		colour.a *= 0.3
	node.shape.draw(node.get_canvas_item(), colour)
	if node.disabled:
		var bounds := node.shape.get_rect()
		node.draw_line(bounds.position, bounds.end, _colour(_theme.outline), 1.5, true)

func _corners(node: CanvasItem) -> Array:
	var rect := _rect(node)
	var transform := node.get_global_transform_with_canvas()
	var points: Array = []
	for point in [rect.position, Vector2(rect.end.x, rect.position.y), rect.end, Vector2(rect.position.x, rect.end.y)]:
		var mapped: Vector2 = transform * point
		points.append([mapped.x, mapped.y])
	return points

func draw_selection(overlay: Node2D) -> void:
	var inverse := overlay.get_global_transform_with_canvas().affine_inverse()
	var grid := _colour(_theme.grid)
	if grid.a > 0:
		for x in range(0, int(_canvas.x) + 1, 64):
			overlay.draw_line(inverse * Vector2(x, 0), inverse * Vector2(x, _canvas.y), grid, 1)
		for y in range(0, int(_canvas.y) + 1, 64):
			overlay.draw_line(inverse * Vector2(0, y), inverse * Vector2(_canvas.x, y), grid, 1)
	if _selected == null or not _instances.has(_selected) or not _instances[_selected] is CanvasItem:
		return
	var node: CanvasItem = _instances[_selected]
	if not node.is_visible_in_tree():
		return
	var points := PackedVector2Array()
	for point in _corners(node):
		points.append(inverse * _vector(point))
	if _colour(_theme.selection).a > 0 and absf(node.get_global_transform_with_canvas().determinant()) > 0.000000001:
		overlay.draw_colored_polygon(points, _colour(_theme.selection))
	points.append(points[0])
	overlay.draw_polyline(points, _colour(_theme.outline), 2, true)
	if _tool == "resize" and node is Control and _records[_selected].get("editable", false):
		overlay.draw_rect(Rect2(points[2] - Vector2(4, 4), Vector2(8, 8)), _colour(_theme.outline))

func _canvas_point(window_point: Vector2) -> Variant:
	var screen := get_viewport().get_visible_rect().size
	var factor := minf(screen.x / _canvas.x, screen.y / _canvas.y)
	if factor <= 0:
		return null
	var origin := (screen - _canvas * factor) / 2.0
	var result := (window_point - origin) / factor
	return result if Rect2(Vector2.ZERO, _canvas).has_point(result) else null

func _contains(node: CanvasItem, point: Vector2) -> bool:
	var transform := node.get_global_transform_with_canvas()
	return absf(transform.determinant()) > 0.000000001 and _rect(node).has_point(transform.affine_inverse() * point)

func _unclipped(node: CanvasItem, point: Vector2) -> bool:
	var parent: Node = node.get_parent()
	while parent != null and parent != _scene_root:
		if parent is CanvasLayer:
			break
		if parent is Control and parent.clip_contents and not _contains(parent, point):
			return false
		parent = parent.get_parent()
	return true

func _draw_order(node: CanvasItem) -> int:
	var result := node.z_index
	var current: CanvasItem = node
	while current.z_as_relative and not current.is_set_as_top_level() and current.get_parent() is CanvasItem:
		current = current.get_parent()
		result += current.z_index
	return result

func _pick(point: Vector2) -> Variant:
	var picked: Variant = null
	var highest_layer := -MAX_AUTHORED_LAYER - 1
	var highest := -2147483648
	for id in _ordered_ids:
		var node: Node = _instances[id]
		if not node is CanvasItem or not node.is_visible_in_tree() or not _contains(node, point) or not _unclipped(node, point):
			continue
		var canvas_layer: CanvasLayer = node.get_canvas_layer_node()
		var layer_index: int = canvas_layer.layer if canvas_layer != null else 0
		var order := _draw_order(node)
		if layer_index > highest_layer or (layer_index == highest_layer and order >= highest):
			picked = id
			highest_layer = layer_index
			highest = order
	return picked

func _input(event: InputEvent) -> void:
	if _revision < 0 or _closing:
		return
	if event is InputEventMouseButton and event.pressed and event.button_index in [MOUSE_BUTTON_LEFT, MOUSE_BUTTON_MIDDLE, MOUSE_BUTTON_RIGHT]:
		_send({"type": "pointer-down", "sceneId": _scene_id, "sequence": _sequence, "revision": _revision})
	if event is InputEventKey and event.pressed and event.keycode == KEY_ESCAPE:
		_cancel_drag()
		_overlay.queue_redraw()
		return
	if event is InputEventMouseButton and event.button_index == MOUSE_BUTTON_LEFT and not event.pressed:
		if _tool == "pan" and _view == "2d":
			_finish_camera_drag()
			return
		if _pending_sequence != 0 and not _drag.is_empty():
			_release_pending = true
		else:
			_finish_drag()
		return
	if event is InputEventMouseButton and event.button_index == MOUSE_BUTTON_MIDDLE and not event.pressed:
		_finish_camera_drag()
		return
	if _pending_sequence != 0 or _camera_waiting:
		return
	if _view == "2d":
		if event is InputEventMouseButton and event.pressed and event.button_index in [MOUSE_BUTTON_WHEEL_UP, MOUSE_BUTTON_WHEEL_DOWN]:
			var point: Variant = _canvas_point(event.position)
			if point != null and _camera_drag.is_empty():
				_restore_drag()
				var direction := 1.0 if event.button_index == MOUSE_BUTTON_WHEEL_UP else -1.0
				var zoom := clampf(_camera_zoom * pow(1.2, direction * clampf(event.factor, 0.1, 8.0)), 0.01, 100.0)
				var offset: Vector2 = point - (point - _camera_offset) * (zoom / _camera_zoom)
				_propose_camera(offset, zoom)
			return
		if event is InputEventMouseButton and (event.button_index == MOUSE_BUTTON_MIDDLE or (_tool == "pan" and event.button_index == MOUSE_BUTTON_LEFT)) and event.pressed:
			var point: Variant = _canvas_point(event.position)
			if point != null:
				_restore_drag()
				_camera_drag = {"start": point, "offset": _camera_offset, "sceneId": _scene_id, "sequence": _sequence, "revision": _revision}
			return
		if event is InputEventMouseMotion and not _camera_drag.is_empty():
			var point: Variant = _canvas_point(event.position)
			if point != null:
				var offset: Vector2 = _camera_offset + point - _camera_drag.start
				if _number(offset.x) and _number(offset.y):
					_camera_drag.offset = offset
					_set_canvas_camera(offset, _camera_zoom)
			return
	if event is InputEventMouseButton and event.button_index == MOUSE_BUTTON_LEFT:
		var point: Variant = _canvas_point(event.position)
		if point == null:
			return
		_restore_camera_drag()
		_restore_drag()
		_selected = _pick(point)
		if _selected != _admitted_selected:
			_send({"type": "select", "sceneId": _scene_id, "id": _selected, "revision": _revision, "sequence": _sequence})
		_overlay.queue_redraw()
		if _selected != null and _tool in ["move", "resize", "rotate", "scale"] and _records[_selected].get("editable", false):
			_start_drag(_selected, point)
	elif event is InputEventMouseMotion and not _drag.is_empty() and not _release_pending:
		var point: Variant = _canvas_point(event.position)
		if point != null:
			_move_drag(point)

func _start_drag(id: String, point: Vector2) -> void:
	var node: CanvasItem = _instances[id]
	if not node is Node2D and not node is Control:
		return
	if _tool == "resize" and not node is Control:
		return
	var basis_tool := _tool in ["rotate", "scale"]
	if basis_tool and (_view != "2d" or not node is Node2D):
		return
	var parent_transform := node.get_canvas_transform()
	if not node.is_set_as_top_level() and node.get_parent() is CanvasItem:
		parent_transform = node.get_parent().get_global_transform_with_canvas()
	if absf(parent_transform.determinant()) < 0.000000001:
		return
	_drag = {"id": id, "sceneId": _scene_id, "revision": _revision, "sequence": _sequence, "operation": _tool, "start": point,
		"inverse": parent_transform.affine_inverse(), "position": node.position, "changed": false}
	if basis_tool:
		var node2d := node as Node2D
		_drag["basis"] = node2d.transform
		_drag["arm"] = parent_transform.affine_inverse() * point - node2d.position
		_drag["basis_value"] = 0.0 if _tool == "rotate" else 1.0
	if node is Control:
		_drag["offsets"] = [node.offset_left, node.offset_top, node.offset_right, node.offset_bottom]
		_drag["size"] = node.size

func _move_drag(point: Vector2) -> void:
	var delta: Vector2 = _drag.inverse.basis_xform(point - _drag.start)
	var node: CanvasItem = _instances[_drag.id]
	if node is Node2D and _drag.operation in ["rotate", "scale"]:
		_move_basis_drag(node, point)
		_overlay.queue_redraw()
		return
	if node is Control and _drag.operation == "resize":
		_resize_control_drag(node, delta)
		_overlay.queue_redraw()
		return
	if node is Control:
		var values: Array = _drag.offsets
		var moved := [values[0] + delta.x, values[1] + delta.y, values[2] + delta.x, values[3] + delta.y]
		if not _numbers(moved, 4):
			return
		_set_offsets(node, moved)
	else:
		var position: Vector2 = _drag.position + delta
		if not _number(position.x) or not _number(position.y):
			return
		node.position = position
	_drag.changed = delta.length_squared() > 0.000001
	_overlay.queue_redraw()

func _move_basis_drag(node: Node2D, point: Vector2) -> void:
	var inverse: Transform2D = _drag.inverse
	var baseline: Transform2D = _drag.basis
	var arm: Vector2 = _drag.arm
	var next_arm: Vector2 = inverse * point - baseline.origin
	# A centre click lacks a direction. Let the pointer acquire an arm without
	# jumping or producing an edit until the cursor moves away from the pivot.
	if arm.length_squared() < 4.0:
		if next_arm.length_squared() >= 4.0:
			_drag.arm = next_arm
		return
	var changed := baseline
	var value: float
	if _drag.operation == "rotate":
		if next_arm.length_squared() < 4.0:
			return
		var delta := arm.angle_to(next_arm)
		changed = baseline.rotated(delta)
		value = clampf(rad_to_deg(delta), -180.0, 180.0)
		_drag.changed = absf(value) > 0.01
	else:
		value = clampf(next_arm.length() / arm.length(), 0.05, 20.0)
		changed.x *= value
		changed.y *= value
		_drag.changed = absf(value - 1.0) > 0.001
	changed.origin = baseline.origin
	if not _numbers([changed.x.x, changed.x.y, changed.y.x, changed.y.y], 4):
		_drag.changed = false
		node.transform = baseline
		return
	_drag.basis_value = value
	node.transform = changed

func _resize_control_drag(node: Control, delta: Vector2) -> void:
	var baseline_size: Vector2 = _drag.size
	var baseline_position: Vector2 = _drag.position
	var requested_size := baseline_size + delta
	if not _number(requested_size.x, -MAX_LAYOUT_NUMBER, MAX_LAYOUT_NUMBER) or not _number(requested_size.y, -MAX_LAYOUT_NUMBER, MAX_LAYOUT_NUMBER):
		return
	# Offsets can describe a zero-sized rectangle while Godot renders a larger
	# intrinsic/custom minimum. Resize the actual visible rectangle through Godot,
	# then pin its actual top-left after the donor has applied its minimum/grow rules.
	node.set_size(requested_size)
	node.set_position(baseline_position)
	var resized_x := node.size.x != baseline_size.x
	var resized_y := node.size.y != baseline_size.y
	var values: Array = _drag.offsets
	var resized := [node.offset_left, node.offset_top, node.offset_right, node.offset_bottom]
	# An untouched axis, including a shrink clamped to its original minimum, must
	# retain its authored offset pair rather than materialise the resolved minimum.
	if not resized_x:
		resized[0] = values[0]
		resized[2] = values[2]
	if not resized_y:
		resized[1] = values[1]
		resized[3] = values[3]
	if not _numbers(resized, 4):
		_set_offsets(node, values)
		_drag.changed = false
		return
	_set_offsets(node, resized)
	# Exact donor float equality distinguishes a clamped no-op from a real pixel
	# change even at large coordinates, where relative approximate equality cannot.
	_drag.changed = node.position != baseline_position or node.size != baseline_size

func _finish_drag() -> void:
	if _drag.is_empty():
		return
	if _drag.changed and (_pending_sequence != 0 or _admitted_selected != _drag.id):
		# A fast click-drag can release before the host admits the new selection.
		# Keep only the transient gesture and wait for that exact selected state;
		# never emit an edit against a snapshot that selected a different node.
		_release_pending = true
		return
	var node: CanvasItem = _instances[_drag.id]
	var proposal := {"type": "edit", "sceneId": _drag.sceneId, "nodeId": _drag.id, "revision": _drag.revision, "sequence": _drag.sequence, "operation": _drag.operation}
	if _drag.operation in ["rotate", "scale"]:
		proposal["property"] = "degrees" if _drag.operation == "rotate" else "factor"
		proposal["value"] = [_drag.basis_value]
	elif node is Control:
		proposal["property"] = "offsets"
		proposal["value"] = [node.offset_left, node.offset_top, node.offset_right, node.offset_bottom]
	else:
		proposal["property"] = "position"
		proposal["value"] = [node.position.x, node.position.y]
	var changed: bool = _drag.changed
	_restore_drag()
	_overlay.queue_redraw()
	if changed:
		# The host must accept into its source draft and return a new state. Keeping
		# an unacknowledged moved copy here would imply a change that was not saved.
		_send(proposal)

func _restore_drag() -> void:
	if _drag.is_empty():
		return
	if _instances.has(_drag.id):
		var node: Node = _instances[_drag.id]
		if node is Control:
			_set_offsets(node, _drag.offsets)
		elif node is Node2D:
			if _drag.has("basis"):
				node.transform = _drag.basis
			else:
				node.position = _drag.position
	_drag.clear()
	_release_pending = false

func _cancel_drag() -> void:
	_restore_drag()
	_restore_camera_drag()
	if is_instance_valid(_overlay):
		_overlay.queue_redraw()

func _set_canvas_camera(offset: Vector2, zoom: float) -> void:
	_viewport.canvas_transform = Transform2D(Vector2(zoom, 0), Vector2(0, zoom), offset)
	_overlay.queue_redraw()

func _propose_camera(offset: Vector2, zoom: float) -> void:
	if _view != "2d" or _pending_sequence != 0 or _camera_waiting or not _number(offset.x) or not _number(offset.y) or not _number(zoom, 0.01, 100):
		return
	if offset.is_equal_approx(_camera_offset) and is_equal_approx(zoom, _camera_zoom):
		return
	_camera_waiting = true
	_send({"type": "camera", "sceneId": _scene_id, "sequence": _sequence, "revision": _revision,
		"offset": [offset.x, offset.y], "zoom": zoom})

func _finish_camera_drag() -> void:
	if _camera_drag.is_empty():
		return
	var offset: Vector2 = _camera_drag.offset
	var current: bool = _camera_drag.sceneId == _scene_id and _camera_drag.sequence == _sequence and _camera_drag.revision == _revision
	_restore_camera_drag()
	if current:
		_propose_camera(offset, _camera_zoom)

func _restore_camera_drag() -> void:
	if _camera_drag.is_empty():
		return
	_camera_drag.clear()
	_set_canvas_camera(_camera_offset, _camera_zoom)

func _set_offsets(control: Control, values: Array) -> void:
	control.offset_left = float(values[0])
	control.offset_top = float(values[1])
	control.offset_right = float(values[2])
	control.offset_bottom = float(values[3])
