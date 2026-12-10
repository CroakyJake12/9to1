using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>
/// The trusted, project-contained level runtime that Games installs beside an engine
/// project when an owner configures a level. It is plain GDScript with no network,
/// file writing or process execution: it resolves only project-relative scenes and
/// applies the saved level lighting style at runtime. The same script provides the
/// documented <c>Level.Load("res://levels/name.tscn")</c> callable API.
/// </summary>
internal static class GodotLevelRuntimeScript
{
    public const string Directory = "addons/9to1_level_runtime";
    public const string RelativePath = Directory + "/level_runtime.gd";
    public const string AutoloadName = "Level";
    public const string AutoloadPath = "*res://" + RelativePath;

    // The exact script text written by Games before the metadata identifiers
    // were corrected. Only this byte-identical generated file may be upgraded;
    // any other existing script still requires the owner's review.
    public static string LegacyText { get; } = Text
        .Replace("## Godot requires metadata identifiers to start with a letter or underscore.\n"
            + "const STYLE_METADATA := \"_9to1_lighting_style\"\n"
            + "const LEVEL_METADATA := \"_9to1_level\"\n"
            + "const LEGACY_STYLE_METADATA := \"9to1_lighting_style\"",
            "const STYLE_METADATA := \"9to1_lighting_style\"\nconst LEVEL_METADATA := \"9to1_level\"")
        .Replace("func _apply_lighting(root: Node) -> void:\n"
            + "\tvar style := \"in_world\"\n"
            + "\tif root.has_meta(STYLE_METADATA):\n"
            + "\t\tstyle = str(root.get_meta(STYLE_METADATA))\n"
            + "\telif root.has_meta(LEGACY_STYLE_METADATA):\n"
            + "\t\tstyle = str(root.get_meta(LEGACY_STYLE_METADATA))\n"
            + "\tif style != STYLE_LIT:",
            "func _apply_lighting(root: Node) -> void:\n"
            + "\tif str(root.get_meta(STYLE_METADATA, \"in_world\")) != STYLE_LIT:");

    public const string Text = """
extends Node
## 9to1 level runtime. Installed by Games as the `Level` autoload.
##
## Data-only and project-bound: this script never writes files, starts processes or
## reads arbitrary paths. It exposes one callable API:
##
##     Level.Load("res://levels/forest.tscn")
##
## Load returns the new level root Node, or null after reporting a clear error.
## Exactly one level is active at a time; the previous level is removed from the
## scene tree. Autoload game services remain available across a level change.

signal level_loaded(level: Node)
signal level_failed(reason: String)

## Godot requires metadata identifiers to start with a letter or underscore.
const STYLE_METADATA := "_9to1_lighting_style"
const LEVEL_METADATA := "_9to1_level"
const LEGACY_STYLE_METADATA := "9to1_lighting_style"
const STYLE_LIT := "lit"
const MAX_WARNINGS := 16

var _current: Node = null
var _loading := false
var _warnings := {}

func _ready() -> void:
	call_deferred("_adopt_startup_scene")

func _adopt_startup_scene() -> void:
	var scene := get_tree().current_scene
	if scene == null:
		await get_tree().process_frame
		scene = get_tree().current_scene
	if scene != null:
		_adopt(scene)

## Loads one project-relative .tscn level and makes it the active playable level.
## The reference must stay inside the project: rooted paths, user:// paths, parent
## traversal and non-scene files are refused before any resource is requested.
func Load(level_reference: String) -> Node:
	var path := _level_path(level_reference)
	if path.is_empty():
		_fail("Level.Load needs a project-relative .tscn level.")
		return null
	if _loading:
		_fail("A level is already loading.")
		return null
	if not ResourceLoader.exists(path, "PackedScene"):
		_fail("The level does not exist or is not a scene: " + path)
		return null
	_loading = true
	var packed := ResourceLoader.load(path, "PackedScene", ResourceLoader.CACHE_MODE_REUSE) as PackedScene
	_loading = false
	if packed == null:
		_fail("The level could not be loaded: " + path)
		return null
	var next := packed.instantiate()
	if next == null:
		_fail("The level could not be instantiated: " + path)
		return null
	var tree := get_tree()
	if tree == null:
		next.free()
		_fail("Level.Load requires a running scene tree.")
		return null
	var previous := _current
	if previous != null and is_instance_valid(previous):
		var parent := previous.get_parent()
		if parent != null:
			parent.remove_child(previous)
		previous.queue_free()
	tree.root.add_child(next)
	tree.current_scene = next
	_adopt(next)
	level_loaded.emit(next)
	return next

## The active level root, or null before the first level is adopted.
func Current() -> Node:
	return _current

func _adopt(level: Node) -> void:
	_current = level
	_apply_lighting(level)

## Reads the style saved on the level root by Games. Only an explicit `lit` value
## changes rendering; imported levels without the metadata keep engine lighting.
func _apply_lighting(root: Node) -> void:
	var style := "in_world"
	if root.has_meta(STYLE_METADATA):
		style = str(root.get_meta(STYLE_METADATA))
	elif root.has_meta(LEGACY_STYLE_METADATA):
		style = str(root.get_meta(LEGACY_STYLE_METADATA))
	if style != STYLE_LIT:
		return
	_apply_unshaded(root)

func _apply_unshaded(node: Node) -> void:
	if node is CanvasItem:
		_apply_unshaded_canvas(node as CanvasItem)
	elif node is MeshInstance3D:
		_apply_unshaded_mesh(node as MeshInstance3D)
	for child in node.get_children():
		_apply_unshaded(child)

func _apply_unshaded_canvas(item: CanvasItem) -> void:
	if item.material == null:
		var material := CanvasItemMaterial.new()
		material.light_mode = CanvasItemMaterial.LIGHT_MODE_UNSHADED
		item.material = material
	elif item.material is CanvasItemMaterial:
		var copy := item.material.duplicate() as CanvasItemMaterial
		if copy == null:
			_warn_once("A canvas material could not be copied for " + str(item.get_path()) + ".")
			return
		copy.light_mode = CanvasItemMaterial.LIGHT_MODE_UNSHADED
		item.material = copy
	else:
		_warn_once("Lit left a custom canvas material unchanged on " + str(item.get_path()) + ".")

func _apply_unshaded_mesh(mesh: MeshInstance3D) -> void:
	# GeometryInstance3D.material_override wins over every per-surface material,
	# so copy it unshaded instead of setting surface overrides that would be
	# ignored and would leave a Lit mesh lit by the world.
	if mesh.material_override != null:
		if mesh.material_override is BaseMaterial3D:
			var override_material := mesh.material_override.duplicate() as BaseMaterial3D
			if override_material == null:
				_warn_once("A 3D material override could not be copied for " + str(mesh.get_path()) + ".")
				return
			override_material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
			mesh.material_override = override_material
		else:
			_warn_once("Lit left a custom 3D material override unchanged on " + str(mesh.get_path()) + ".")
		return
	for index in range(mesh.get_surface_override_material_count()):
		var active := mesh.get_active_material(index)
		if active == null:
			var material := StandardMaterial3D.new()
			material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
			mesh.set_surface_override_material(index, material)
		elif active is BaseMaterial3D:
			var copy := active.duplicate() as BaseMaterial3D
			if copy == null:
				_warn_once("A 3D material could not be copied for " + str(mesh.get_path()) + ".")
				continue
			copy.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
			mesh.set_surface_override_material(index, copy)
		else:
			_warn_once("Lit left a custom 3D material unchanged on " + str(mesh.get_path()) + ".")

func _level_path(reference: String) -> String:
	var value := reference.strip_edges()
	if value.is_empty() or value.contains("\\") or value.contains(".."):
		return ""
	if value.contains("\n") or value.contains("\r") or value.contains("\t"):
		return ""
	if value.begins_with("res://"):
		value = value.substr(6)
	if value.is_empty() or value.begins_with("/") or value.contains("://") or value.contains(":"):
		return ""
	if not value.ends_with(".tscn"):
		return ""
	for part in value.split("/"):
		if part.is_empty() or part == "." or part.begins_with(".9to1"):
			return ""
	return "res://" + value

func _fail(reason: String) -> void:
	push_error("Level.Load: " + reason)
	level_failed.emit(reason)

func _warn_once(reason: String) -> void:
	if _warnings.has(reason) or _warnings.size() >= MAX_WARNINGS:
		return
	_warnings[reason] = true
	push_warning("Level lighting: " + reason)
""";

    // The exact handling added for a mesh's own BaseMaterial3D override. Derive
    // the prior generated runtime from the current text so a project that Games
    // already configured upgrades in place instead of being refused as if the
    // runtime were owner-authored.
    private const string MaterialOverrideHandling = """
	# GeometryInstance3D.material_override wins over every per-surface material,
	# so copy it unshaded instead of setting surface overrides that would be
	# ignored and would leave a Lit mesh lit by the world.
	if mesh.material_override != null:
		if mesh.material_override is BaseMaterial3D:
			var override_material := mesh.material_override.duplicate() as BaseMaterial3D
			if override_material == null:
				_warn_once("A 3D material override could not be copied for " + str(mesh.get_path()) + ".")
				return
			override_material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
			mesh.material_override = override_material
		else:
			_warn_once("Lit left a custom 3D material override unchanged on " + str(mesh.get_path()) + ".")
		return
""";

    /// <summary>The exact script written by the immediately preceding Games
    /// build, before a mesh's own material override was handled. Only this
    /// byte-identical generation may be upgraded; owner edits still refuse.</summary>
    public static string PreviousText { get; } = Text.Replace(MaterialOverrideHandling, "");

    /// <summary>Adds the `Level` autoload to project.godot while preserving every
    /// other section byte-for-byte where possible. An existing `Level` autoload with
    /// a different script is a conflict, not something to replace silently.</summary>
    public static string EnsureAutoload(string projectText)
    {
        ArgumentNullException.ThrowIfNull(projectText);
        var lines = projectText.Replace("\r\n", "\n").Split('\n').ToList();
        var autoload = lines.FindIndex(line => line.Trim() == "[autoload]");
        if (autoload < 0)
        {
            var text = projectText;
            if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
            return text + "[autoload]\n" + AutoloadName + "=\"" + AutoloadPath + "\"\n";
        }
        var end = lines.FindIndex(autoload + 1, line => line.TrimStart().StartsWith("[", StringComparison.Ordinal));
        if (end < 0) end = lines.Count;
        var existing = lines.FindIndex(autoload + 1,
            line => line.TrimStart().StartsWith(AutoloadName + "=", StringComparison.Ordinal));
        if (existing >= 0 && existing < end)
        {
            var line = lines[existing];
            var equals = line.IndexOf('=');
            var value = equals < 0 ? "" : line[(equals + 1)..].Trim().Trim('"');
            if (!string.Equals(value, AutoloadPath, StringComparison.Ordinal))
                throw new InvalidDataException("This project already uses the Level autoload for a different script. " +
                    "Review project.godot; Games did not replace it.");
            return projectText;
        }
        // Insert before the section's trailing blank lines but after its settings.
        while (end > autoload + 1 && lines[end - 1].Length == 0) end--;
        lines.Insert(end, AutoloadName + "=\"" + AutoloadPath + "\"");
        var result = string.Join('\n', lines);
        if (!result.EndsWith('\n')) result += "\n";
        return result;
    }
}
