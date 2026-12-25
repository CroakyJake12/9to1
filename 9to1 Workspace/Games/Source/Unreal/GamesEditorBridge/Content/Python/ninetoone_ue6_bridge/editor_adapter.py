"""Unreal Engine 6 editor adapter for the 9to1 Games bridge.

Imported only inside the Unreal Editor 6 process by init_unreal.py. It calls
real UE6 editor subsystems on the Slate game thread:

- LevelEditorSubsystem for NewLevel/LoadLevel/SaveCurrentLevel and PIE
  begin/end/pause/resume state;
- SceneGraphEditorSubsystem (PythonCallable API from UE6 EntityEditor) for
  DescribeWorld/ListEntities/ListEntityClasses/ListComponentClasses,
  CreateEntity, DeleteEntity, RenameEntity, ReparentEntity, DuplicateEntity,
  AddComponent/RemoveComponent, GetComponents, Get/SetEntityTransform and
  Get/SelectEntities (Create/Add/Transform/Delete are wrapped in real
  FScopedTransaction by the engine).

Undo/Redo use the engine's console TRANSACTION UNDO/REDO command. Direct
property reads/writes use UE Python reflection; they are stored in the UE
object on the editor side and do not claim a C# host or Verse transaction.
Anything outside the advertised capability list is refused.
"""
from __future__ import annotations

import json
import os
import queue
import threading

import unreal

from .protocol import CommandError

ENGINE_NAME = "Unreal Engine 6"
CAPABILITIES = (
    "status", "play", "stop", "pause", "resume", "save",
    "level.create", "level.open", "level.save", "level.current",
    "scene.describe", "scene.entities", "scene.entityClasses", "scene.componentClasses",
    "entity.create", "entity.delete", "entity.rename", "entity.reparent", "entity.duplicate",
    "entity.getTransform", "entity.setTransform",
    "component.add", "component.remove", "component.list",
    "property.get", "property.set",
    "selection.get", "selection.set",
    "asset.factories", "asset.create",
    "scene.materialize",
    "undo", "redo", "quit",
)


def _get(obj, *names, default=None):
    for name in names:
        if hasattr(obj, name):
            value = getattr(obj, name)
            if value is not None:
                return value
    return default


def _vec(value):
    return [float(value.x), float(value.y), float(value.z)]


def _rot(value):
    if hasattr(value, "pitch") and hasattr(value, "yaw") and hasattr(value, "roll"):
        return {"pitch": float(value.pitch), "yaw": float(value.yaw), "roll": float(value.roll)}
    if hasattr(value, "x") and hasattr(value, "y") and hasattr(value, "z") and hasattr(value, "w"):
        # UE6 FTransform stores Rotation as FQuat; mirror FQuat::Rotator().
        import math
        x = float(value.x); y = float(value.y); z = float(value.z); w = float(value.w)
        singularity = z * x - w * y
        if singularity < -0.4999995:
            pitch = -90.0
            yaw = -2.0 * math.atan2(x, w) * 180.0 / math.pi
            roll = 0.0
        elif singularity > 0.4999995:
            pitch = 90.0
            yaw = 2.0 * math.atan2(x, w) * 180.0 / math.pi
            roll = 0.0
        else:
            yaw_y = 2.0 * (w * z + x * y)
            yaw_x = 1.0 - 2.0 * (y * y + z * z)
            pitch = math.asin(max(-1.0, min(1.0, 2.0 * singularity))) * 180.0 / math.pi
            yaw = math.atan2(yaw_y, yaw_x) * 180.0 / math.pi
            roll = math.atan2(-2.0 * (w * x + y * z), 1.0 - 2.0 * (x * x + y * y)) * 180.0 / math.pi
        return {"pitch": pitch, "yaw": yaw, "roll": roll}
    raise ValueError("rotation value is neither a Rotator nor a Quat")


def _transform_to_data(value):
    translation = _get(value, "translation", "location")
    rotation = _get(value, "rotation")
    scale = _get(value, "scale3d", "scale")
    return {
        "location": _vec(translation) if translation is not None else [0.0, 0.0, 0.0],
        "rotation": _rot(rotation) if rotation is not None else {"pitch": 0.0, "yaw": 0.0, "roll": 0.0},
        "scale": _vec(scale) if scale is not None else [1.0, 1.0, 1.0],
    }


def _make_transform(data):
    if not isinstance(data, dict):
        raise CommandError("invalid_argument", "transform must be an object with location/rotation/scale.")
    location = data.get("location", [0.0, 0.0, 0.0])
    rotation = data.get("rotation", {"pitch": 0.0, "yaw": 0.0, "roll": 0.0})
    scale = data.get("scale", [1.0, 1.0, 1.0])
    if not (isinstance(location, list) and len(location) == 3 and isinstance(scale, list) and len(scale) == 3):
        raise CommandError("invalid_argument", "transform location/scale must be [x, y, z] arrays.")
    try:
        if isinstance(rotation, dict):
            pitch = float(rotation.get("pitch", 0.0))
            yaw = float(rotation.get("yaw", 0.0))
            roll = float(rotation.get("roll", 0.0))
        elif isinstance(rotation, list) and len(rotation) == 3:
            pitch, yaw, roll = (float(v) for v in rotation)
        else:
            raise ValueError("rotation must be {pitch,yaw,roll} or [pitch,yaw,roll]")
        loc = unreal.Vector(float(location[0]), float(location[1]), float(location[2]))
        try:
            rot = unreal.Rotator(pitch=pitch, yaw=yaw, roll=roll)
        except TypeError:
            rot = unreal.Rotator(pitch, yaw, roll)
        scl = unreal.Vector(float(scale[0]), float(scale[1]), float(scale[2]))
        try:
            return unreal.Transform(location=loc, rotation=rot, scale=scl)
        except TypeError:
            return unreal.Transform(loc, rot, scl)
    except CommandError:
        raise
    except Exception as error:
        raise CommandError("invalid_argument", f"transform is not valid: {error}") from error


def _object_path(value):
    if value is None:
        return None
    try:
        if hasattr(value, "get_path_name"):
            return str(value.get_path_name())
        if hasattr(value, "get_name"):
            return str(value.get_name())
    except Exception:
        pass
    return None


def _soft_path(value):
    """Reads FSoftClassPath/FSoftObjectPath as its asset path string."""
    if value is None:
        return None
    if isinstance(value, str):
        return value
    for method in ("export_text", "to_string"):
        candidate = getattr(value, method, None)
        if callable(candidate):
            try:
                text = str(candidate())
                if text:
                    return text
            except Exception:
                pass
    if hasattr(value, "get_path_name"):
        try:
            return str(value.get_path_name())
        except Exception:
            pass
    return str(value)


def _class_info(value):
    if value is None:
        return None
    if isinstance(value, str):
        return {"path": value, "name": value.rsplit(".", 1)[-1]}
    path = _object_path(value)
    name = None
    try:
        name = str(value.get_name()) if hasattr(value, "get_name") else None
    except Exception:
        pass
    if name is None and path:
        name = path.rsplit(".", 1)[-1].rsplit("/", 1)[-1]
    return {"path": path, "name": name}


def _entity_info_data(info):
    if info is None:
        return None
    entity = _get(info, "entity")
    entity_class = _get(info, "entity_class", "entity_class_path")
    return {
        "id": _object_path(entity),
        "name": _get(info, "name", default=""),
        "uniqueName": _get(info, "unique_name", "uniqueName", default=""),
        "class": _class_info(entity_class) if entity_class is not None else None,
    }


def _component_info_data(info):
    if info is None:
        return None
    component = _get(info, "component")
    component_class = _get(info, "component_class", "component_class_path")
    return {
        "id": _object_path(component),
        "name": _get(info, "component_name", "componentName", default=""),
        "class": _class_info(component_class) if component_class is not None else None,
    }


def _class_entry_data(entry):
    return {
        "path": _soft_path(_get(entry, "class_path", "classPath")) or "",
        "name": str(_get(entry, "class_name", "className", default="")),
        "isPrefab": bool(_get(entry, "is_prefab", "b_is_prefab", "bIsPrefab", default=False)),
    }


def _property_data(entry):
    return {
        "name": str(_get(entry, "name", default="")),
        "rawName": str(_get(entry, "raw_name", "rawName", default="")),
        "type": str(_get(entry, "type", default="")),
        "value": str(_get(entry, "value", default="")),
        "overridden": bool(_get(entry, "overridden", "b_overridden", "is_overridden", default=False)),
    }


def _component_desc_data(desc):
    component = _get(desc, "component")
    return {
        "component": _component_info_data(component),
        "outerPath": _get(desc, "outer_path", "outerPath", default=""),
        "properties": [_property_data(p) for p in (_get(desc, "properties", default=[]) or [])],
        "isMesh": bool(_get(desc, "is_mesh", "b_is_mesh", default=False)),
        "isReplication": bool(_get(desc, "is_replication", "b_is_replication", default=False)),
        "collidable": bool(_get(desc, "collidable", "b_collidable", default=False)),
        "queryable": bool(_get(desc, "queryable", "b_queryable", default=False)),
    }


def _entity_desc_data(desc):
    info = _entity_info_data(_get(desc, "entity"))
    translation = _get(desc, "translation")
    rotation = _get(desc, "rotation")
    scale = _get(desc, "scale")
    return {
        "entity": info,
        "id": info["id"] if info else None,
        "parentId": _object_path(_get(desc, "parent_entity", "parentEntity")),
        "parentIndex": int(_get(desc, "parent_id", "parentId", default=-1)),
        "index": int(_get(desc, "id", default=0)),
        "depth": int(_get(desc, "depth", default=0)),
        "hasTransform": bool(_get(desc, "has_transform_component", "b_has_transform_component", default=False)),
        "hasLocalTransform": bool(_get(desc, "has_local_transform", "b_has_local_transform", default=False)),
        "translation": _vec(translation) if translation is not None else None,
        "rotation": _rot(rotation) if rotation is not None else None,
        "scale": _vec(scale) if scale is not None else None,
        "components": [_component_desc_data(c) for c in (_get(desc, "components", default=[]) or [])],
        "properties": [_property_data(p) for p in (_get(desc, "properties", default=[]) or [])],
        "packageName": _get(desc, "package_name", "packageName", default=""),
    }


def _level_info_data(tree):
    return [{
        "levelPackage": _get(level, "level_package", "levelPackage", default=""),
        "root": _entity_info_data(_get(level, "root")),
        "numChildren": int(_get(level, "num_children", "numChildren", default=0)),
        "numEntitiesExpanded": int(_get(level, "num_entities_expanded", "numEntitiesExpanded", default=0)),
    } for level in (_get(tree, "levels", default=[]) or [])]


def _safe_asset_name(value):
    text = "".join(ch if (ch.isalnum() or ch == "_") else "_" for ch in str(value or "").strip())
    if not text:
        raise CommandError("invalid_argument", "asset name must be non-empty.")
    if text[0].isdigit():
        text = "A_" + text
    if len(text) > 80:
        text = text[:80]
    return text


def _starter_png_bytes(width=32, height=32):
    import struct
    import zlib
    rows = []
    for y in range(height):
        row = bytearray([0])
        for x in range(width):
            border = x in (0, width - 1) or y in (0, height - 1)
            check = ((x // 4) + (y // 4)) % 2 == 0
            row += bytes((240, 130, 70, 255) if border else ((86, 156, 214, 255) if check else (30, 42, 60, 255)))
        rows.append(bytes(row))
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))


def _starter_wav_bytes(duration_seconds, frequency_hz, one_shot):
    import io
    import math
    import struct
    import wave
    rate = 22050
    frames = int(rate * duration_seconds)
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(2)
        output.setframerate(rate)
        data = bytearray()
        for index in range(frames):
            t = index / rate
            envelope = 1.0
            if one_shot:
                envelope = max(0.0, 1.0 - t / max(duration_seconds, 0.001))
            data += struct.pack("<h", int(11000 * envelope * math.sin(2.0 * math.pi * frequency_hz * t)))
        output.writeframes(bytes(data))
    return buffer.getvalue()


class EditorAdapter:
    """Runs on the editor game thread through EditorDispatch.pump."""

    def __init__(self) -> None:
        self.capabilities = CAPABILITIES
        self._entity_cache: dict[str, object] = {}
        self._component_cache: dict[str, object] = {}
        self._property_name_cache: dict[str, dict[str, str]] = {}

    # ---- subsystems -----------------------------------------------------
    @staticmethod
    def _level_subsystem():
        subsystem = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem)
        if subsystem is None:
            raise CommandError("editor_unavailable", "The Level Editor subsystem is not available in this editor session.")
        return subsystem

    @staticmethod
    def _scene_graph():
        subsystem = getattr(unreal, "SceneGraphEditorSubsystem", None)
        if subsystem is None:
            raise CommandError("editor_unavailable", "SceneGraphEditorSubsystem is not available in this editor build (enable EntityFramework).")
        instance = unreal.get_editor_subsystem(subsystem)
        if instance is None:
            raise CommandError("editor_unavailable", "The Scene Graph editor subsystem is not available in this editor session.")
        return instance

    def _current_level_path(self):
        try:
            level = self._level_subsystem().get_current_level()
            if level is None:
                return None
            return _object_path(level)
        except Exception:
            return None

    # ---- entity/component resolution -----------------------------------
    def _remember_entity(self, value):
        if value is None:
            return None
        path = _object_path(value)
        if path:
            self._entity_cache[path] = value
        return path

    def _remember_component(self, value):
        if value is None:
            return None
        path = _object_path(value)
        if path:
            self._component_cache[path] = value
        return path

    def _resolve_entity(self, identifier):
        if not isinstance(identifier, str) or not identifier:
            raise CommandError("invalid_argument", "entityId must be a non-empty entity path from entity.create/scene.describe.")
        cached = self._entity_cache.get(identifier)
        if cached is not None:
            try:
                if not hasattr(cached, "is_valid") or cached.is_valid():
                    return cached
            except Exception:
                pass
            self._entity_cache.pop(identifier, None)
        sg = self._scene_graph()
        try:
            listing = sg.list_entities(None, "", None, True, 5000, "")
        except Exception as error:
            raise CommandError("editor_failed", f"Could not list Scene Graph entities: {error}") from error
        for info in (_get(listing, "entities", default=[]) or []):
            entity = _get(info, "entity")
            path = self._remember_entity(entity)
            if path == identifier:
                return entity
        raise CommandError("entity_missing", f"No Scene Graph entity exists with id '{identifier}' in the open editor world.")

    def _resolve_component(self, entity, identifier, class_path=None):
        if isinstance(identifier, str) and identifier:
            cached = self._component_cache.get(identifier)
            if cached is not None:
                return cached
        sg = self._scene_graph()
        components = sg.get_components(entity) or []
        for info in components:
            component = _get(info, "component")
            path = self._remember_component(component)
            if path == identifier:
                return component
        if class_path:
            component_class = self._load_class(class_path)
            for info in components:
                component = _get(info, "component")
                component_class_obj = _get(info, "component_class")
                if component_class_obj is not None and _object_path(component_class_obj) == _object_path(component_class):
                    self._remember_component(component)
                    return component
        raise CommandError("component_missing", f"No component '{identifier or class_path}' exists on entity {_object_path(entity)}.")

    @staticmethod
    def _load_class(class_path):
        if not isinstance(class_path, str) or not class_path:
            raise CommandError("invalid_argument", "classPath must be a non-empty class path.")
        path = class_path.strip()
        if path.startswith("<Struct"):
            raise CommandError("class_missing", f"Unreal class path '{class_path}' is not a valid asset path.")
        candidates = [path]
        if path.startswith("/Script/") is False and "." not in path:
            candidates.append(path)
        for candidate in candidates:
            for loader in (getattr(unreal, "load_class", None), getattr(unreal, "load_object", None)):
                if callable(loader):
                    try:
                        loaded = loader(None, candidate)
                    except Exception:
                        loaded = None
                    if loaded is not None:
                        return loaded
            try:
                loaded = unreal.SystemLibrary.load_class(None, candidate, None, True)
                if loaded is not None:
                    return loaded
            except Exception:
                pass
        # Some Scene Graph classes are loaded already but have no asset path form; ask the subsystem's class list by name.
        raise CommandError("class_missing", f"Unreal class '{class_path}' could not be loaded.")

    # ---- status ---------------------------------------------------------
    def status(self) -> dict:
        subsystem = self._level_subsystem()
        playing = bool(subsystem.is_in_play_in_editor())
        paused = bool(subsystem.is_play_session_paused()) if playing else False
        scene_graph_enabled = None
        try:
            sg = self._scene_graph()
            enabled = getattr(sg, "is_scene_graph_enabled", None)
            if callable(enabled):
                try:
                    scene_graph_enabled = bool(enabled())
                except Exception:
                    scene_graph_enabled = False
        except CommandError:
            pass
        project_dir = str(unreal.Paths.project_dir())
        content_dir = str(unreal.Paths.project_content_dir())
        if not os.path.isabs(project_dir):
            project_dir = os.path.abspath(project_dir)
            content_dir = os.path.abspath(content_dir)
        return {
            "engine": ENGINE_NAME,
            "engineVersion": str(unreal.SystemLibrary.get_engine_version()),
            "projectDir": project_dir,
            "contentDir": content_dir,
            "currentLevel": self._current_level_path(),
            "sceneGraphEnabled": scene_graph_enabled,
            "isPlaying": playing,
            "isPaused": paused,
            "capabilities": list(CAPABILITIES),
            "sceneGraphAuthoring": True,
            "csharpHosting": False,
            "viewportEmbedding": False,
            "ue6Editor": True,
            "verifiedBy": "unreal-editor-api",
        }

    # ---- dispatch -------------------------------------------------------
    def execute(self, command: str, args: dict) -> dict:
        if command == "status":
            return self.status()
        if command == "quit":
            unreal.SystemLibrary.quit_editor()
            return {"requested": "quit"}
        if command == "undo":
            unreal.SystemLibrary.execute_console_command(None, "TRANSACTION UNDO")
            return {"requested": "undo"}
        if command == "redo":
            unreal.SystemLibrary.execute_console_command(None, "TRANSACTION REDO")
            return {"requested": "redo"}
        if command == "play":
            self._level_subsystem().editor_request_begin_play()
            return {"requested": "play"}
        if command == "stop":
            self._level_subsystem().editor_request_end_play()
            return {"requested": "stop"}
        if command == "pause":
            try:
                self._level_subsystem().set_play_session_paused(True)
            except Exception as error:
                raise CommandError("not_playing", "Start Play before pausing the session.") from error
            return {"paused": True}
        if command == "resume":
            try:
                self._level_subsystem().set_play_session_paused(False)
            except Exception as error:
                raise CommandError("not_playing", "Start Play before resuming the session.") from error
            return {"paused": False}
        if command == "save":
            return {"saved": bool(self._level_subsystem().save_all_dirty_levels()),
                    "current": bool(self._level_subsystem().save_current_level())}
        if command == "level.current":
            return {"level": self._current_level_path()}
        if command == "level.create":
            return self._level_create(args)
        if command == "level.open":
            return self._level_open(args)
        if command == "level.save":
            return {"saved": bool(self._level_subsystem().save_current_level()),
                    "level": self._current_level_path()}
        if command == "scene.describe":
            return self._scene_describe(args)
        if command == "scene.entities":
            return self._scene_entities(args)
        if command == "scene.entityClasses":
            return self._scene_classes(args, entity=True)
        if command == "scene.componentClasses":
            return self._scene_classes(args, entity=False)
        if command == "entity.create":
            return self._entity_create(args)
        if command == "entity.delete":
            entity = self._resolve_entity(args.get("entityId"))
            self._scene_graph().delete_entity(entity)
            self._entity_cache.pop(_object_path(entity) or "", None)
            return {"deleted": _object_path(entity)}
        if command == "entity.rename":
            entity = self._resolve_entity(args.get("entityId"))
            name = args.get("name")
            if not isinstance(name, str) or not name:
                raise CommandError("invalid_argument", "name must be a non-empty string.")
            info = self._scene_graph().rename_entity(entity, name)
            data = _entity_info_data(info)
            if data and data.get("id"):
                self._remember_entity(_get(info, "entity"))
            return {"entity": data}
        if command == "entity.reparent":
            entity = self._resolve_entity(args.get("entityId"))
            parent_id = args.get("parentId")
            parent = self._resolve_entity(parent_id) if parent_id else None
            info = self._scene_graph().reparent_entity(entity, parent)
            return {"entity": _entity_info_data(info)}
        if command == "entity.duplicate":
            entity = self._resolve_entity(args.get("entityId"))
            info = self._scene_graph().duplicate_entity(entity)
            data = _entity_info_data(info)
            if data and data.get("id"):
                self._remember_entity(_get(info, "entity"))
            return {"entity": data}
        if command == "entity.getTransform":
            entity = self._resolve_entity(args.get("entityId"))
            world_space = bool(args.get("worldSpace", True))
            transform = self._scene_graph().get_entity_transform(entity, world_space)
            return {"transform": _transform_to_data(transform), "worldSpace": world_space,
                    "entityId": _object_path(entity)}
        if command == "entity.setTransform":
            entity = self._resolve_entity(args.get("entityId"))
            transform = _make_transform(args.get("transform"))
            world_space = bool(args.get("worldSpace", True))
            self._scene_graph().set_entity_transform(entity, transform, world_space)
            return {"entityId": _object_path(entity), "transform": _transform_to_data(
                self._scene_graph().get_entity_transform(entity, world_space)), "worldSpace": world_space}
        if command == "component.add":
            entity = self._resolve_entity(args.get("entityId"))
            component_class = self._load_class(args.get("classPath"))
            info = self._scene_graph().add_component(entity, component_class)
            data = _component_info_data(info)
            if data and data.get("id"):
                self._remember_component(_get(info, "component"))
            return {"component": data}
        if command == "component.remove":
            entity = self._resolve_entity(args.get("entityId"))
            identifier = args.get("componentId")
            class_path = args.get("classPath")
            if identifier:
                component = self._resolve_component(entity, identifier, class_path)
                component_class = component.get_class() if hasattr(component, "get_class") else self._load_class(class_path)
            elif class_path:
                component = self._resolve_component(entity, None, class_path)
                component_class = self._load_class(class_path)
            else:
                raise CommandError("invalid_argument", "component.remove needs componentId or classPath.")
            self._scene_graph().remove_component(entity, component_class)
            self._component_cache.pop(_object_path(component) or "", None)
            return {"removed": _object_path(component), "entityId": _object_path(entity)}
        if command == "component.list":
            entity = self._resolve_entity(args.get("entityId"))
            components = self._scene_graph().get_components(entity) or []
            result = []
            for info in components:
                data = _component_info_data(info)
                if data and data.get("id"):
                    self._remember_component(_get(info, "component"))
                result.append(data)
            return {"entityId": _object_path(entity), "components": result}
        if command == "property.get":
            entity = self._resolve_entity(args.get("entityId"))
            component = self._resolve_component(entity, args.get("componentId"), args.get("classPath"))
            name = args.get("name")
            if not isinstance(name, str) or not name:
                raise CommandError("invalid_argument", "property.get needs a property name.")
            raw_name = self._resolve_property_name(component, name)
            try:
                value = component.get_editor_property(raw_name)
            except Exception as direct_error:
                raise CommandError("property_missing", f"Property '{name}' could not be read on component {_object_path(component)}: {direct_error}") from direct_error
            return {"entityId": _object_path(entity), "componentId": _object_path(component),
                    "name": name, "rawName": raw_name, "value": _json_value(value)}
        if command == "property.set":
            entity = self._resolve_entity(args.get("entityId"))
            component = self._resolve_component(entity, args.get("componentId"), args.get("classPath"))
            name = args.get("name")
            value = args.get("value")
            if not isinstance(name, str) or not name:
                raise CommandError("invalid_argument", "property.set needs a property name.")
            raw_name = self._resolve_property_name(component, name)
            try:
                component.set_editor_property(raw_name, value)
                actual = component.get_editor_property(raw_name)
            except Exception as direct_error:
                raise CommandError("property_failed", f"Property '{name}' could not be written on component {_object_path(component)}: {direct_error}") from direct_error
            return {"entityId": _object_path(entity), "componentId": _object_path(component),
                    "name": name, "rawName": raw_name, "value": _json_value(actual), "written": _json_value(value)}
        if command == "selection.get":
            sg = self._scene_graph()
            selected = sg.get_selected_entities(None) or []
            entities = []
            for item in selected:
                if item is None:
                    continue
                path = self._remember_entity(item)
                entities.append({"id": path, "name": _safe_name(item), "class": _class_info(item.get_class() if hasattr(item, "get_class") else None)})
            return {"entities": entities}
        if command == "selection.set":
            ids = args.get("entityIds", [])
            if not isinstance(ids, list):
                raise CommandError("invalid_argument", "entityIds must be an array.")
            entities = [self._resolve_entity(item) for item in ids]
            self._scene_graph().select_entities(entities, None)
            return {"selected": [_object_path(item) for item in entities]}
        if command == "asset.factories":
            return self._asset_factories()
        if command == "asset.create":
            return self._asset_create(args)
        if command == "scene.materialize":
            return self._scene_materialize(args)
        raise CommandError("unsupported_command", f"The editor bridge does not implement '{command}' in this version.")

    def _resolve_property_name(self, component, name):
        """Map a descriptor property name (e.g. 'radius') to the reflected UPROPERTY name
        (Verse properties are exposed as __verse_0x..._Radius). The descriptor owns this
        mapping; Python reflection only accepts the real reflected name."""
        cls = _component_class_obj(component)
        class_path = _object_path(cls) or ""
        cached = self._property_name_cache.get(class_path)
        if cached is not None and name in cached:
            return cached[name]
        if cached is not None and name.startswith("__verse_"):
            # A raw name supplied directly is still accepted by reflection below.
            return name
        sg = self._scene_graph()
        try:
            tree = sg.describe_world(None, -1, 5000, False, False, True, False)
        except Exception:
            return name
        component_path = _object_path(component)
        for desc in (_get(tree, "entities", default=[]) or []):
            for cdesc in (_get(desc, "components", default=[]) or []):
                cobj = _get(_get(cdesc, "component"), "component")
                if _object_path(cobj) != component_path:
                    continue
                mapping = {}
                for prop in (_get(cdesc, "properties", default=[]) or []):
                    logical = str(_get(prop, "name", default=""))
                    raw = str(_get(prop, "raw_name", "rawName", default=""))
                    if logical and raw:
                        mapping[logical] = raw
                        mapping[logical.lower()] = raw
                if class_path:
                    self._property_name_cache[class_path] = mapping
                return mapping.get(name, mapping.get(name.lower(), name))
        return name

    def _level_create(self, args):
        path = args.get("path")
        if not isinstance(path, str) or not path.startswith("/") or ".." in path.split("/"):
            raise CommandError("invalid_argument", "level.create needs an asset path like '/GamesSandbox/Maps/Main'.")
        level_sub = self._level_subsystem()
        try:
            created = bool(level_sub.new_level(path, False))
        except Exception as error:
            raise CommandError("level_failed", f"Unreal Editor refused to create level {path}: {error}") from error
        if not created:
            raise CommandError("level_failed", f"Unreal Editor did not create level {path}.")
        saved = bool(level_sub.save_current_level())
        enabled = None
        try:
            enabled = bool(self._scene_graph().is_scene_graph_enabled(path))
        except Exception:
            enabled = False
        return {"created": path, "saved": saved, "level": self._current_level_path(), "sceneGraphEnabled": enabled}

    def _level_open(self, args):
        path = args.get("path")
        if not isinstance(path, str) or not path.startswith("/"):
            raise CommandError("invalid_argument", "level.open needs an asset path like '/GamesSandbox/Maps/Main'.")
        level_sub = self._level_subsystem()
        policy = None
        if args.get("discardUnsaved", False):
            enum = getattr(unreal, "LevelEditorUnsavedChangesPolicy", None)
            policy = getattr(enum, "DISCARD", None) if enum is not None else None
        else:
            enum = getattr(unreal, "LevelEditorUnsavedChangesPolicy", None)
            policy = getattr(enum, "FAIL", None) if enum is not None else None
        try:
            opened = bool(level_sub.load_level(path, policy)) if policy is not None else bool(level_sub.load_level(path))
        except Exception as error:
            raise CommandError("level_failed", f"Unreal Editor refused to open level {path}: {error}") from error
        if not opened:
            raise CommandError("level_failed", f"Unreal Editor did not open level {path}.")
        return {"opened": path, "level": self._current_level_path()}

    def _scene_describe(self, args):
        sg = self._scene_graph()
        max_depth = int(args.get("maxDepth", -1))
        max_entities = int(args.get("maxEntities", 2000))
        options = {
            "max_depth": max_depth, "max_entities": max_entities,
            "include_overrides": False, "descend_into_nested_instances": False,
            "include_properties": bool(args.get("includeProperties", False)),
            "include_subobjects": False,
        }
        try:
            try:
                tree = sg.describe_world(None, **options)
            except TypeError:
                tree = sg.describe_world(None, max_depth, max_entities, False, False,
                                        bool(args.get("includeProperties", False)), False)
        except Exception as error:
            raise CommandError("scene_failed", f"Unreal could not describe the editor Scene Graph: {error}") from error
        entities = []
        for desc in (_get(tree, "entities", default=[]) or []):
            data = _entity_desc_data(desc)
            if data.get("id"):
                self._entity_cache[data["id"]] = _get(_get(desc, "entity"), "entity")
                for component_desc in (_get(desc, "components", default=[]) or []):
                    component = _get(_get(component_desc, "component"), "component")
                    if component is not None:
                        self._remember_component(component)
            entities.append(data)
        return {
            "levels": _level_info_data(tree),
            "entities": entities,
            "coverageGaps": [str(gap) for gap in (_get(tree, "coverage_gaps", "coverageGaps", default=[]) or [])],
            "sceneGraphEnabled": bool(sg.is_scene_graph_enabled()),
        }

    def _scene_entities(self, args):
        sg = self._scene_graph()
        root_id = args.get("rootEntityId")
        root = self._resolve_entity(root_id) if root_id else None
        name_filter = str(args.get("nameFilter", ""))
        recursive = bool(args.get("recursive", True))
        max_results = int(args.get("maxResults", 1000))
        try:
            listing = sg.list_entities(root, name_filter, None, recursive, max_results, "")
        except Exception as error:
            raise CommandError("scene_failed", f"Unreal could not list Scene Graph entities: {error}") from error
        entities = []
        for info in (_get(listing, "entities", default=[]) or []):
            data = _entity_info_data(info)
            if data and data.get("id"):
                self._remember_entity(_get(info, "entity"))
            entities.append(data)
        return {"entities": entities, "matching": int(_get(listing, "num_matching_entities", "numMatchingEntities", default=len(entities))),
                "coverageGaps": [str(gap) for gap in (_get(listing, "coverage_gaps", "coverageGaps", default=[]) or [])]}

    def _scene_classes(self, args, entity):
        sg = self._scene_graph()
        name_filter = str(args.get("nameFilter", ""))
        max_results = int(args.get("maxResults", 200))
        try:
            listing = (sg.list_entity_classes if entity else sg.list_component_classes)(name_filter, max_results)
        except Exception as error:
            kind = "entity" if entity else "component"
            raise CommandError("scene_failed", f"Unreal could not list Scene Graph {kind} classes: {error}") from error
        classes = [_class_entry_data(entry) for entry in (_get(listing, "classes", default=[]) or [])]
        return {"classes": classes, "matching": int(_get(listing, "num_matching_classes", "numMatchingClasses", default=len(classes))),
                "coverageGaps": [str(gap) for gap in (_get(listing, "coverage_gaps", "coverageGaps", default=[]) or [])]}

    # ---- canonical Scene Graph materialisation onto native entities -----
    @staticmethod
    def _default_entity_class(sg):
        entries = sg.list_entity_classes("", 50)
        classes = [_class_entry_data(entry) for entry in (_get(entries, "classes", default=[]) or [])]
        classes = [entry for entry in classes if entry.get("path") and not entry.get("isPrefab")]
        base = next((entry for entry in classes if str(entry["path"]).lower().endswith(
            ("/script/entityframework.entity", "/script/entityframework.baseentity", ".entity"))), None)
        chosen = base or (classes[0] if classes else None)
        if chosen is None:
            raise CommandError("class_missing", "No Scene Graph entity class is available in this editor session.")
        return EditorAdapter._load_class(chosen["path"])

    @staticmethod
    def _native_property_value(value):
        if isinstance(value, list) and len(value) == 3 and all(isinstance(item, (int, float)) and not isinstance(item, bool) for item in value):
            return unreal.Vector(float(value[0]), float(value[1]), float(value[2]))
        if isinstance(value, dict):
            keys = set(value.keys())
            if keys == {"pitch", "yaw", "roll"}:
                try:
                    return unreal.Rotator(pitch=float(value["pitch"]), yaw=float(value["yaw"]), roll=float(value["roll"]))
                except TypeError:
                    return unreal.Rotator(float(value["pitch"]), float(value["yaw"]), float(value["roll"]))
            if keys == {"x", "y", "z", "w"}:
                return unreal.Quat(float(value["x"]), float(value["y"]), float(value["z"]), float(value["w"]))
            if keys == {"r", "g", "b", "a"}:
                return unreal.LinearColor(float(value["r"]), float(value["g"]), float(value["b"]), float(value["a"]))
        return value

    def _scene_materialize(self, args):
        entities = args.get("entities")
        if not isinstance(entities, list) or not entities:
            raise CommandError("invalid_argument", "scene.materialize needs a non-empty 'entities' array.")
        if len(entities) > 2000:
            raise CommandError("invalid_argument", "scene.materialize accepts at most 2000 entities per call.")
        sg = self._scene_graph()
        prepared = []
        keys = {}
        for index, raw in enumerate(entities):
            if not isinstance(raw, dict):
                raise CommandError("invalid_argument", f"entities[{index}] must be an object.")
            name = str(raw.get("name", "")).strip()
            if not name:
                raise CommandError("invalid_argument", f"entities[{index}] needs a non-empty name.")
            key = str(raw.get("key") or name)
            if key in keys:
                raise CommandError("invalid_argument", f"Duplicate entity key '{key}'.")
            keys[key] = index
            prepared.append({
                "key": key,
                "name": name,
                "parent_key": raw.get("parentKey"),
                "transform": _make_transform(raw.get("transform") or {
                    "location": [0.0, 0.0, 0.0], "rotation": {"pitch": 0.0, "yaw": 0.0, "roll": 0.0}, "scale": [1.0, 1.0, 1.0]}),
                "components": raw.get("components") or [],
            })
        for item in prepared:
            parent_key = item["parent_key"]
            if parent_key is not None and parent_key not in keys:
                raise CommandError("invalid_argument", f"Entity '{item['key']}' references unknown parentKey '{parent_key}'.")
        # Stable topological order for parent/child creation.
        ordered = []
        done = set()
        remaining = list(prepared)
        while remaining:
            progressed = False
            for item in list(remaining):
                parent_key = item["parent_key"]
                if parent_key is None or parent_key in done:
                    ordered.append(item)
                    done.add(item["key"])
                    remaining.remove(item)
                    progressed = True
            if not progressed:
                raise CommandError("invalid_argument", "Entity parentKey references form a cycle.")
        entity_class = self._default_entity_class(sg)
        existing = {}
        try:
            tree = sg.describe_world(None, -1, 5000, False, False, False, False)
            counts = {}
            for desc in (_get(tree, "entities", default=[]) or []):
                info = _get(desc, "entity")
                if info is None:
                    continue
                entity_obj = _get(info, "entity")
                path = _object_path(entity_obj)
                name = str(_get(info, "name", default=""))
                if path and name:
                    existing.setdefault(name, []).append((path, entity_obj))
                    counts[name] = counts.get(name, 0) + 1
            existing = {name: items[0] for name, items in existing.items() if len(items) == 1}
        except Exception:
            existing = {}
        by_key = {}
        report = []
        totals = {"created": 0, "reused": 0, "nativeComponentsAdded": 0, "nativeComponentsExisting": 0, "canonicalOnly": 0}
        for item in ordered:
            parent = by_key.get(item["parent_key"]) if item["parent_key"] is not None else None
            path_existing = existing.get(item["name"])
            if path_existing is not None and item["parent_key"] is None:
                entity = path_existing[1]
                created = False
                sg.set_entity_transform(entity, item["transform"], True)
                totals["reused"] += 1
            else:
                parent_id = _object_path(parent) if parent is not None else None
                try:
                    info = sg.create_entity(entity_class, item["transform"], item["name"], parent, True)
                except Exception as error:
                    raise CommandError("materialize_failed", f"Unreal refused to create entity '{item['name']}': {error}") from error
                entity = _get(info, "entity")
                if entity is None or not _object_path(entity):
                    raise CommandError("materialize_failed", f"Unreal created no handle for entity '{item['name']}' (parent={parent_id}).")
                self._remember_entity(entity)
                created = True
                totals["created"] += 1
            by_key[item["key"]] = entity
            entity_id = _object_path(entity)
            current_components = []
            for comp_info in (sg.get_components(entity) or []):
                comp_obj = _get(comp_info, "component")
                comp_class = _get(comp_info, "component_class")
                current_components.append((comp_obj, _object_path(comp_class) or "", comp_obj.get_class() if hasattr(comp_obj, "get_class") else None))
            entry = {
                "key": item["key"], "name": item["name"], "id": entity_id, "created": created,
                "componentsAdded": [], "componentsExisting": [], "canonicalOnly": [],
                "componentIssues": [], "propertyIssues": [],
            }
            for component in item["components"]:
                if not isinstance(component, dict):
                    continue
                native_path = component.get("nativeClassPath")
                definition = str(component.get("definition") or "")
                if not native_path:
                    entry["canonicalOnly"].append(definition)
                    totals["canonicalOnly"] += 1
                    continue
                native_path = str(native_path)
                found = None
                for comp_obj, comp_path, comp_class_obj in current_components:
                    if comp_path == native_path or (comp_class_obj is not None and _object_path(comp_class_obj) == native_path):
                        found = comp_obj
                        break
                if found is None:
                    try:
                        loaded_class = self._load_class(native_path)
                        comp_info = sg.add_component(entity, loaded_class)
                        found = _get(comp_info, "component")
                        if found is not None:
                            self._remember_component(found)
                            current_components.append((found, native_path, loaded_class))
                            entry["componentsAdded"].append(native_path)
                            totals["nativeComponentsAdded"] += 1
                    except Exception as error:
                        entry["componentIssues"].append({"component": native_path, "error": str(error)[:400]})
                        continue
                else:
                    entry["componentsExisting"].append(native_path)
                    totals["nativeComponentsExisting"] += 1
                properties = component.get("properties") or {}
                if isinstance(component.get("propertiesJson"), str) and component.get("propertiesJson").strip():
                    try:
                        decoded = json.loads(component.get("propertiesJson"))
                        if isinstance(decoded, dict):
                            properties = decoded
                    except Exception as error:
                        entry["propertyIssues"].append({"component": native_path, "property": "(propertiesJson)", "error": str(error)[:300]})
                if isinstance(properties, dict):
                    for prop_name, prop_value in list(properties.items())[:200]:
                        try:
                            raw_name = self._resolve_property_name(found, str(prop_name))
                            found.set_editor_property(raw_name, self._native_property_value(prop_value))
                        except Exception as error:
                            entry["propertyIssues"].append({"component": native_path, "property": str(prop_name), "error": str(error)[:300]})
            report.append(entry)
        return {
            "entities": report,
            "created": totals["created"],
            "reused": totals["reused"],
            "nativeComponentsAdded": totals["nativeComponentsAdded"],
            "nativeComponentsExisting": totals["nativeComponentsExisting"],
            "canonicalOnly": totals["canonicalOnly"],
            "level": self._current_level_path(),
        }

    # ---- native assets (AssetTools factories) ---------------------------
    def _asset_factories(self):
        factories = sorted(name for name in dir(unreal) if "Factory" in name and name[:1].isupper())
        classes = {}
        for name in ("Material", "MaterialInstanceConstant", "SoundWave", "SoundCue", "MetaSoundSource",
                     "NiagaraSystem", "StaticMesh", "AnimSequence", "AnimComposite", "LevelSequence",
                     "DataAsset", "DataTable", "Texture2D", "FileMediaSource", "Font", "FontFace",
                     "PhysicalMaterial"):
            classes[name] = hasattr(unreal, name)
        return {"factories": factories, "assetClasses": classes,
                "assetTools": hasattr(unreal, "AssetToolsHelpers"),
                "editorAssetLibrary": hasattr(unreal, "EditorAssetLibrary")}

    def _asset_create(self, args):
        kind = str(args.get("kind", "")).strip().lower()
        name = _safe_asset_name(args.get("name"))
        package_path = str(args.get("packagePath", "/OrbitForgeGame/9to1/Assets")).strip().rstrip("/")
        parts = package_path.split("/")
        if (not package_path.startswith("/") or ".." in parts or package_path.startswith(("/Engine", "/Script"))
                or any(not part for part in parts[1:])):
            raise CommandError("invalid_argument",
                               "packagePath must be a project asset folder such as '/OrbitForgeGame/9to1/Assets'.")
        source = args.get("sourcePath")
        if source is not None:
            if not isinstance(source, str) or not source or not os.path.isfile(source):
                raise CommandError("invalid_argument", f"sourcePath does not exist as a file: {source}")
        if not hasattr(unreal, "AssetToolsHelpers"):
            raise CommandError("editor_unavailable", "AssetToolsHelpers is not exposed by this UE6 build.")
        tools = unreal.AssetToolsHelpers.get_asset_tools()
        library = getattr(unreal, "EditorAssetLibrary", None)
        full_path = package_path + "/" + name
        if library is not None and hasattr(library, "does_asset_exist") and library.does_asset_exist(full_path):
            raise CommandError("asset_exists", f"An Unreal asset already exists at {full_path}.")
        import tempfile

        def save(asset_path):
            try:
                if library is not None and hasattr(library, "save_asset"):
                    return bool(library.save_asset(asset_path, False))
            except Exception:
                pass
            try:
                return bool(unreal.EditorLoadingAndSavingUtils.save_packages([unreal.load_asset(asset_path)], False, True))
            except Exception:
                return False

        def finish(asset, factory_name, support=None, extra=None):
            if asset is None:
                raise CommandError("asset_failed", f"Unreal did not create {full_path} with {factory_name}.")
            saved = save(full_path)
            class_name = ""
            try:
                class_name = str(asset.get_class().get_name())
            except Exception:
                class_name = type(asset).__name__
            data = {"assetPath": full_path, "className": class_name, "factory": factory_name, "saved": saved}
            if support:
                data["supportAssets"] = support
            if extra:
                data.update(extra)
            return data

        def create_new(asset_class_name, factory_name, properties=None):
            asset_class = getattr(unreal, asset_class_name, None)
            factory_type = getattr(unreal, factory_name, None)
            if asset_class is None or factory_type is None:
                raise CommandError("factory_missing",
                                   f"This UE6 build does not expose {asset_class_name} / {factory_name} to Python.")
            factory = factory_type()
            for key, value in (properties or {}).items():
                try:
                    factory.set_editor_property(key, value)
                except Exception:
                    pass
            try:
                asset = tools.create_asset(name, package_path, asset_class, factory)
            except Exception as error:
                raise CommandError("asset_failed", f"UE6 refused to create {full_path}: {error}") from error
            return finish(asset, factory_name)

        def import_file(filename, factory_type_name=None, accepted_classes=None):
            task = unreal.AssetImportTask()
            task.set_editor_property("filename", filename)
            task.set_editor_property("destination_path", package_path)
            task.set_editor_property("destination_name", name)
            task.set_editor_property("automated", True)
            task.set_editor_property("replace_existing", True)
            task.set_editor_property("save", True)
            factory_name = "Interchange"
            if factory_type_name:
                factory_type = getattr(unreal, factory_type_name, None)
                if factory_type is None:
                    raise CommandError("factory_missing", f"This UE6 build does not expose {factory_type_name} to Python.")
                task.set_editor_property("factory", factory_type())
                factory_name = factory_type_name
            try:
                tools.import_asset_tasks([task])
            except Exception as error:
                raise CommandError("asset_import_failed", f"UE6 refused to import {os.path.basename(filename)}: {error}") from error
            paths = []
            try:
                paths = [str(item) for item in (task.get_editor_property("imported_asset_paths") or [])]
            except Exception:
                paths = []
            # Some UE6 import factories populate imported_asset_paths only after the
            # task has been processed by the asset tools, and Interchange-based
            # imports leave the array empty while still writing the package to the
            # requested destination path. Verify the destination and list the folder
            # as a fallback instead of trusting the empty array alone.
            if not paths and library is not None and hasattr(library, "does_asset_exist") and library.does_asset_exist(full_path):
                paths = [full_path]
            if not paths and library is not None and hasattr(library, "list_assets"):
                try:
                    for item in library.list_assets(package_path, False, False) or []:
                        item_text = str(item)
                        if item_text.rsplit("/", 1)[-1].rsplit(".", 1)[0] == name:
                            paths.append(item_text)
                except Exception:
                    pass
            valid = [item for item in paths if library is None or not hasattr(library, "does_asset_exist") or library.does_asset_exist(item)]
            chosen = None
            for item in valid:
                try:
                    loaded = library.load_asset(item) if library is not None and hasattr(library, "load_asset") else unreal.load_asset(item)
                except Exception:
                    loaded = None
                if loaded is None:
                    continue
                if chosen is None:
                    chosen = (item, loaded)
                if accepted_classes and type(loaded).__name__ in accepted_classes:
                    chosen = (item, loaded)
                    break
            if chosen is None:
                raise CommandError("asset_import_failed",
                                   f"Unreal imported {os.path.basename(filename)} but reported no asset at {full_path} (paths={paths}).")
            item_path, asset = chosen
            data = finish(asset, factory_name)
            data["assetPath"] = item_path
            data["requestedPath"] = full_path
            return data

        def temp_file(extension, bytes_value):
            handle = tempfile.NamedTemporaryFile(prefix="9to1-ue6-", suffix=extension, delete=False)
            try:
                handle.write(bytes_value)
                handle.flush()
            finally:
                handle.close()
            return handle.name

        if kind == "material.base":
            return create_new("Material", "MaterialFactoryNew")
        if kind == "material.object":
            parent_path = args.get("parentPath")
            support = []
            parent = None
            if isinstance(parent_path, str) and parent_path.strip():
                parent_path = parent_path.strip()
                parent = library.load_asset(parent_path) if (library is not None and hasattr(library, "load_asset")) else None
                if parent is None:
                    raise CommandError("parent_missing", f"Parent material {parent_path} could not be loaded.")
            else:
                parent_name = "M_" + name + "_Base"
                parent_full = package_path + "/" + parent_name
                if library is not None and library.does_asset_exist(parent_full):
                    parent = library.load_asset(parent_full)
                elif hasattr(unreal, "MaterialFactoryNew") and hasattr(unreal, "Material"):
                    parent = tools.create_asset(parent_name, package_path, unreal.Material, unreal.MaterialFactoryNew())
                    if parent is None:
                        raise CommandError("asset_failed", "Could not create a parent base material for the instance.")
                    save(parent_full)
                    support.append(parent_full)
                if parent is None:
                    raise CommandError("parent_missing", "No parent material exists and MaterialFactoryNew is unavailable.")
            factory_type = getattr(unreal, "MaterialInstanceConstantFactoryNew", None)
            if factory_type is None or not hasattr(unreal, "MaterialInstanceConstant"):
                raise CommandError("factory_missing", "MaterialInstanceConstantFactoryNew is not exposed by this UE6 build.")
            factory = factory_type()
            try:
                factory.set_editor_property("initial_parent", parent)
            except Exception:
                pass
            asset = tools.create_asset(name, package_path, unreal.MaterialInstanceConstant, factory)
            data = finish(asset, "MaterialInstanceConstantFactoryNew")
            if support:
                data["supportAssets"] = support
            return data
        if kind == "sound.pgc":
            return create_new("MetaSoundSource", "MetaSoundSourceFactory")
        if kind == "vfx.niagara":
            return create_new("NiagaraSystem", "NiagaraSystemFactoryNew")
        if kind == "animation.sequence":
            return create_new("LevelSequence", "LevelSequenceFactoryNew")
        if kind == "animation.skeletal":
            if source:
                return import_file(source, None, {"AnimSequence"})
            raise CommandError("source_required",
                               "A native UE6 AnimSequence needs a skeleton, so Skeletal Animation requires a source animation file (.fbx). "
                               "The project's canonical .9animation.json resource was still created.")
        if kind == "animation.object":
            raise CommandError("canonical_only",
                               "Object Animation is a 9to1 Scene Graph transform-channel resource (canonical .9animation.json); "
                               "UE6 exposes no generic object animation asset factory without a skeleton.")
        if kind == "animation.graph":
            raise CommandError("canonical_only",
                               "Animation Graph is a 9to1 parameter-driven graph resource (canonical .9animation-graph.json); "
                               "UDataAsset is abstract in UE6 and cannot be saved as a generic asset.")
        if kind == "data.table":
            raise CommandError("canonical_only",
                               "Data tables need a concrete row struct in UE6; the 9to1 Data resource is stored as canonical .9data.json. "
                               "Use a project-defined row type when a native DataTable is required.")
        if kind == "other.data-asset":
            raise CommandError("canonical_only",
                               "UDataAsset is abstract in UE6 and requires a concrete C++ or Blueprint subclass; "
                               "the 9to1 Data Asset is stored as canonical .9data-asset.json.")
        if kind == "other.physical-material":
            return create_new("PhysicalMaterial", "PhysicalMaterialFactoryNew")
        if kind == "texture.2d":
            if source:
                return import_file(source, "TextureFactory", {"Texture2D"})
            generated = temp_file(".png", _starter_png_bytes())
            try:
                return import_file(generated, "TextureFactory", {"Texture2D"})
            finally:
                try: os.remove(generated)
                except Exception: pass
        if kind in ("sound.effect", "sound.looping"):
            if source:
                return import_file(source, "SoundFactory", {"SoundWave"})
            generated = temp_file(".wav", _starter_wav_bytes(0.25 if kind == "sound.effect" else 1.0,
                                                              440.0 if kind == "sound.effect" else 220.0,
                                                              kind == "sound.effect"))
            try:
                return import_file(generated, "SoundFactory", {"SoundWave"})
            finally:
                try: os.remove(generated)
                except Exception: pass
        if kind in ("mesh.imported", "mesh.modelled"):
            if not source:
                raise CommandError("invalid_argument", "Mesh creation needs a sourcePath mesh file (for example the project's generated cube OBJ).")
            return import_file(source, None, {"StaticMesh"})
        if kind == "other.video":
            if not source:
                raise CommandError("invalid_argument", "Video creation needs a sourcePath video file.")
            data = create_new("FileMediaSource", "FileMediaSourceFactoryNew")
            try:
                asset = library.load_asset(full_path) if library is not None else None
                if asset is not None:
                    asset.set_editor_property("file_path", source)
                    save(full_path)
                    data["sourcePath"] = source
            except Exception as error:
                raise CommandError("asset_failed", f"Created FileMediaSource but could not set its file path: {error}") from error
            return data
        if kind == "other.font":
            if not source:
                raise CommandError("invalid_argument", "Font creation needs a sourcePath .ttf or .otf font file.")
            return import_file(source, "FontFileImportFactory", {"FontFace", "Font"})
        raise CommandError("unsupported_kind", f"No native UE6 asset factory mapping exists for '{kind}'.")

    def _entity_create(self, args):
        sg = self._scene_graph()
        class_path = args.get("classPath")
        if class_path:
            entity_class = self._load_class(class_path)
        else:
            entity_class = None
            try:
                entries = sg.list_entity_classes("", 50)
                classes = [_class_entry_data(entry) for entry in (_get(entries, "classes", default=[]) or [])]
                classes = [entry for entry in classes if entry.get("path")]
                base = next((entry for entry in classes if str(entry["path"]).lower().endswith(
                    ("/script/entityframework.entity", "/script/entityframework.baseentity", ".entity"))), None)
                chosen = base or (classes[0] if classes else None)
                if chosen is not None:
                    entity_class = self._load_class(chosen["path"])
            except Exception:
                entity_class = None
            if entity_class is None:
                raise CommandError("class_missing", "No Scene Graph entity class is available; check EntityFramework and EnableSceneGraph on the project plugin.")
        transform = _make_transform(args.get("transform", {
            "location": [0.0, 0.0, 0.0], "rotation": {"pitch": 0.0, "yaw": 0.0, "roll": 0.0}, "scale": [1.0, 1.0, 1.0]}))
        name = str(args.get("name", ""))
        parent_id = args.get("parentId")
        parent = self._resolve_entity(parent_id) if parent_id else None
        world_space = bool(args.get("worldSpace", True))
        try:
            try:
                info = sg.create_entity(entity_class, transform, name, parent, world_space)
            except TypeError:
                info = sg.create_entity(entity_class, transform, name, parent, world_space)
        except Exception as error:
            raise CommandError("entity_failed", f"Unreal refused to create the Scene Graph entity: {error}") from error
        data = _entity_info_data(info)
        if not data or not data.get("id"):
            raise CommandError("entity_failed", "Unreal created an entity but returned no handle.")
        self._remember_entity(_get(info, "entity"))
        return {"entity": data}


def _component_class_obj(component):
    return component.get_class() if hasattr(component, "get_class") else None


def _safe_name(value):
    try:
        return str(value.get_name())
    except Exception:
        return _object_path(value)


def _json_value(value):
    if value is None or isinstance(value, (bool, int, float, str)):
        return value
    if isinstance(value, (list, tuple)):
        return [_json_value(item) for item in value[:500]]
    if isinstance(value, dict):
        return {str(key): _json_value(item) for key, item in list(value.items())[:500]}
    if hasattr(value, "x") and hasattr(value, "y") and hasattr(value, "z"):
        return [float(value.x), float(value.y), float(value.z)]
    if hasattr(value, "pitch") and hasattr(value, "yaw") and hasattr(value, "roll"):
        return {"pitch": float(value.pitch), "yaw": float(value.yaw), "roll": float(value.roll)}
    if hasattr(value, "get_path_name"):
        return str(value.get_path_name())
    return str(value)


class EditorDispatch:
    """Marshals requests from socket worker threads to the Slate game thread."""

    def __init__(self, adapter: EditorAdapter) -> None:
        self._adapter = adapter
        self._requests: queue.Queue = queue.Queue()

    def submit(self, command: str, args: dict, timeout: float) -> dict:
        event = threading.Event()
        holder: dict = {}
        self._requests.put((command, args, event, holder))
        if not event.wait(timeout):
            raise TimeoutError("The Unreal editor game thread did not drain the request before the timeout.")
        if "error" in holder:
            raise holder["error"]
        return holder["result"]

    def pump(self, _delta_seconds: float = 0.0) -> None:
        # Runs on the Slate/game thread only. Never call the editor API from a socket thread.
        while True:
            try:
                command, args, event, holder = self._requests.get_nowait()
            except queue.Empty:
                return
            try:
                holder["result"] = self._adapter.execute(command, args)
            except CommandError as error:
                holder["error"] = error
            except Exception as error:  # noqa: BLE001 - a correlated failure, never fake success
                holder["error"] = CommandError("editor_failed", f"{type(error).__name__}: {error}")
            finally:
                event.set()
