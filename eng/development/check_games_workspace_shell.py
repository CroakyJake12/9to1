#!/usr/bin/env python3
"""Check the native Games workspace shell against the owner's product shape.

This is a structural source check, not rendered-pixel or pointer-routing evidence.
It reads the authored CUI and the native viewport source so the compact editor
toolbar, hierarchy/inspector panes, docked asset browser, contextual add dialog,
live draft/undo contract and honest scrolling cannot silently regress. Native
appearance and interaction still require the desktop harness.
"""

from __future__ import annotations

import re
import sys
import xml.etree.ElementTree as ElementTree
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
GAMES = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Games"
CUI = GAMES / "GamesWorkspace.cui"
VIEWPORT = GAMES / "GamesSceneViewport.cs"
AUTHORING = GAMES / "GamesWorkspacePage.Authoring.cs"
ENGINE_AUTHORING = GAMES / "GamesWorkspacePage.EngineAuthoring.cs"
EDITOR_SHELL = GAMES / "GamesWorkspacePage.EditorShell.cs"
RUNNER = ROOT / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/GodotProcessRunner.cs"
HOST = GAMES / "GodotEmbeddedGameHost.cs"

DESTINATIONS = {"games-projects", "games-scene", "games-contents", "games-settings"}
VIEWPORT_OPTIONS = {"games-3d", "games-2d", "games-ui",
                    "games-projection-perspective", "games-projection-orthographic"}
TOOLS = {"games-tool-select", "games-tool-move", "games-tool-rotate", "games-tool-scale"}
TOOLBAR_REQUIRED = {"games-new-scene", "games-open-scene", "games-save-scene",
                    "games-history-undo", "games-history-redo",
                    "games-preview-toggle", "games-preview-restart", "games-stop-preview",
                    "games-fit-scene", "games-asset-drawer-toggle", "games-outliner-toggle",
                    "games-details-toggle", "games-output-toggle", "games-scene-picker"}
FORBIDDEN_DESTINATIONS = {"games-development", "games-play"}
# Create level is a page-level contextual dialog, opened from Contents or Scene,
# so it can create without changing the Manage Game destination. Its entry point
# belongs to Contents body; the dialog itself must not be a permanent overlay.
CREATE_DIALOG = {"games-scene-create-panel", "games-scene-create-path"}
ICON_FIRST = {"games-new-scene", "games-open-scene", "games-save-scene", "games-history-undo",
              "games-history-redo", "games-preview-toggle", "games-preview-restart",
              "games-stop-preview", "games-tool-select", "games-tool-move", "games-tool-rotate",
              "games-tool-scale", "games-3d", "games-2d", "games-ui", "games-fit-scene",
              "games-asset-drawer-toggle", "games-outliner-toggle", "games-details-toggle",
              "games-output-toggle", "games-hierarchy-add"}
COMPACT_FIELDS = {"games-position-x", "games-position-y", "games-position-z",
                  "games-rotation-x", "games-rotation-y", "games-rotation-z",
                  "games-scale-x", "games-scale-y", "games-scale-z"}


def check_project_formats(cui_text: str) -> list[str]:
    """The open route accepts both project formats and ordinary UI text stays
    engine-neutral. This is a source contract, not native picker evidence."""
    failures: list[str] = []
    page_path = GAMES / "GamesWorkspacePage.cs"
    creation_path = GAMES / "GamesWorkspacePage.ProjectCreation.cs"
    workspace_path = ROOT / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/LocalGodotProjectWorkspace.cs"
    manifest_path = ROOT / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/GameProjectManifest.cs"
    page = page_path.read_text(encoding="utf-8")
    creation = creation_path.read_text(encoding="utf-8")
    route = page + creation
    workspace = workspace_path.read_text(encoding="utf-8")
    manifest = manifest_path.read_text(encoding="utf-8")
    for required, text, description in (
        ('Patterns = ["project.9to1game"]', route, "the Open picker lists the 9to1 game project file"),
        ('Patterns = ["project.godot"]', route, "the Open picker lists the compatible engine project file"),
        ("Native game project", route, "the Open filter names the native game project"),
        ("Compatible engine project", route, "the Open filter names the compatible engine project"),
        ("project.9to1game", creation, "new projects report the 9to1 manifest they write"),
        ("IGodotProjectManifestWriter", workspace, "the explicit conversion route is unavailable"),
        ('FileName = "project.9to1game"', manifest, "the manifest file name is not the 9to1 one"),
        ("DemandEngineEntry", workspace, "the manifest engine entry point is not validated"),
    ):
        if required not in text:
            failures.append("missing " + description)
    for element in ElementTree.fromstring(cui_text).iter():
        for attribute in ("Text", "Content", "AccessibleName", "PlaceholderText", "ToolTip.Tip"):
            if "Godot" in (element.get(attribute) or ""):
                failures.append("user-facing Godot wording remains on " + (element.get("id") or attribute))
    for forbidden in ('"Create a new Godot project', '"Open a Godot project', '"Godot project files"',
                      '"Godot source editor"'):
        if forbidden in page:
            failures.append("user-facing engine wording remains: " + forbidden)
    return failures


def main() -> int:
    failures: list[str] = []
    text = CUI.read_text(encoding="utf-8")
    try:
        document = ElementTree.fromstring(text)
    except ElementTree.ParseError as error:
        print("Games workspace CUI is not well-formed: " + str(error), file=sys.stderr)
        return 1

    ids = re.findall(r'id="([^"]+)"', text)
    duplicates = sorted({item for item in ids if ids.count(item) > 1})
    if duplicates:
        failures.append("duplicate authored ids: " + ", ".join(duplicates))
    by_id = {element.get("id"): element for element in document.iter() if element.get("id")}
    parents = {child: parent for parent in document.iter() for child in parent}

    for identifier in sorted(DESTINATIONS - by_id.keys()):
        failures.append("missing primary destination " + identifier)
    for identifier in sorted(FORBIDDEN_DESTINATIONS & by_id.keys()):
        failures.append("permanent view destination remains " + identifier)

    navigation = next((element for element in document.iter()
                       if element.get("AccessibleName") == "Games destinations"), None)
    if navigation is None:
        failures.append("destination row has no accessible name")
    else:
        navigation_ids = {child.get("id") for child in navigation}
        for identifier in sorted((VIEWPORT_OPTIONS | TOOLS | TOOLBAR_REQUIRED) & navigation_ids):
            failures.append("toolbar control sits in the destination row: " + identifier)
        for identifier in sorted(DESTINATIONS - navigation_ids):
            failures.append("destination is not in the destination row: " + identifier)

    toolbar = next((element for element in document.iter()
                    if element.get("AccessibleName") == "Scene editor toolbar"), None)
    if toolbar is None:
        failures.append("compact editor toolbar is missing")
    else:
        toolbar_ids = {element.get("id") for element in toolbar.iter() if element.get("id")}
        for identifier in sorted((TOOLBAR_REQUIRED | VIEWPORT_OPTIONS | TOOLS) - toolbar_ids):
            failures.append("missing toolbar control " + identifier)
        for identifier in sorted(ICON_FIRST & toolbar_ids):
            element = by_id[identifier]
            if element.tag != "Button":
                failures.append(identifier + " is not a toolbar button")
            elif not any(child.tag == "Image" for child in element.iter() if child is not element):
                failures.append(identifier + " is not icon-first")
        if "AccessibleName" not in (toolbar.attrib or {}):
            failures.append("the editor toolbar has no accessible name")

    for identifier in ("games-outliner-toggle", "games-details-toggle", "games-source-pane",
                       "games-output-toggle"):
        if identifier not in by_id:
            failures.append("missing contextual control " + identifier)
    for identifier in ("games-settings-summary", "games-open-project-config",
                       "games-open-export-config", "games-files", "games-asset-preview",
                       "games-asset-info", "games-file-search"):
        if identifier not in by_id:
            failures.append("missing destination content " + identifier)
    # Contents is a project-scoped browser with always-available Add and Import,
    # folder navigation and the same tile model as the docked drawer.
    for identifier in ("games-contents-add", "games-contents-import", "games-contents-up",
                       "games-contents-folders", "games-contents-path", "games-set-main-level",
                       "games-level-badge"):
        if identifier not in by_id:
            failures.append("missing Contents browser control " + identifier)
    if by_id.get("games-contents") is not None and by_id["games-contents"].get("Selected") != "{Binding Games.ContentsView}":
        failures.append("Contents destination is not selected from Games.ContentsView")
    if "games-new-project" not in by_id:
        failures.append("Projects has no native new-project action")
    if "games-create-project" not in by_id:
        failures.append("the Build template hand-off remains part of the Projects actions")
    for identifier, binding in (("games-outliner-toggle", "Games.Outliner"),
                                ("games-details-toggle", "Games.Details"),
                                ("games-source-pane", "Games.SourcePane"),
                                ("games-asset-drawer-toggle", "Games.AssetDrawer")):
        if by_id.get(identifier) is not None and by_id[identifier].get("Selected") != "{Binding " + binding + "}":
            failures.append(identifier + " is not bound to " + binding)

    page = next((element for element in document.iter() if element.get("id") == "games-page"), None)
    if page is None:
        failures.append("Games page is missing")
    elif page.get("VerticalScrolling") == "True":
        failures.append("the whole Games page scrolls globally")

    scene_grid = next((element for element in document.iter()
                       if element.get("ColumnSizes") == "{Binding Games.SceneColumns}"), None)
    if by_id.get("games-scene") is not None and by_id["games-scene"].get("Selected") != "{Binding Games.Scene}":
        failures.append("Scene destination is not selected from Games.Scene")
    if scene_grid is None:
        failures.append("scene editor grid is missing")
    else:
        if scene_grid.get("RowSizes") not in {"1fr", "{Binding Games.SceneRows}"}:
            failures.append("scene editor grid does not fill the available height")
        if scene_grid.get("VerticalScrolling") == "True":
            failures.append("the scene editor scrolls globally")
        for identifier in ("games-hierarchy-title", "games-entity-name"):
            if identifier not in by_id:
                failures.append("missing hierarchy/inspector content " + identifier)
        for identifier, binding in (("games-authoring-nodes", "Games.Outliner"),
                                    ("games-entity-name", "Games.Details")):
            element = by_id.get(identifier)
            if element is None:
                failures.append("missing pane control " + identifier)
                continue
            ancestor = parents.get(element)
            pane = None
            while ancestor is not None and ancestor is not scene_grid:
                if ancestor.get("IsVisible") == "{Binding " + binding + "}":
                    pane = ancestor
                ancestor = parents.get(ancestor)
            if pane is None:
                failures.append(identifier + " is not inside a collapsible " + binding + " pane")
        if by_id.get("games-hierarchy-add") is None or by_id.get("games-hierarchy-search") is None:
            failures.append("the hierarchy has no contextual add/search controls")

    for identifier in ("games-scene-viewport", "games-play-host"):
        element = by_id.get(identifier)
        if element is None:
            failures.append("missing viewport surface " + identifier)
        elif element.get("Height") is not None or element.get("MinHeight") is not None:
            failures.append(identifier + " keeps a fixed viewport height instead of filling the pane")

    for identifier, binding in (("games-position-z", "Games.Axis3D"),
                                ("games-scale-z", "Games.Axis3D")):
        if by_id.get(identifier) is None:
            failures.append("missing compact axis field " + identifier)
        elif by_id[identifier].get("IsVisible") != "{Binding " + binding + "}":
            failures.append(identifier + " does not hide outside the 3D view")

    for identifier in sorted(COMPACT_FIELDS):
        element = by_id.get(identifier)
        if element is None:
            failures.append("missing compact transform field " + identifier)
        elif element.get("Height") != "26":
            failures.append(identifier + " is not a dense single-line field")

    component_dialog = next((element for element in document.iter() if element.get("id") == "games-component-name"), None)
    ancestor = parents.get(component_dialog) if component_dialog is not None else None
    dialog_visible = False
    while ancestor is not None:
        if ancestor.get("IsVisible") == "{Binding Games.ComponentDialog}":
            dialog_visible = True
            break
        ancestor = parents.get(ancestor)
    if not dialog_visible:
        failures.append("the add-component form is not a contextual dialog")

    drawer = by_id.get("games-asset-tiles")
    if drawer is None:
        failures.append("the docked asset browser tiles are missing")
    else:
        ancestor = parents.get(drawer)
        drawer_visible = False
        while ancestor is not None:
            if ancestor.get("IsVisible") == "{Binding Games.AssetDrawer}":
                drawer_visible = True
                break
            ancestor = parents.get(ancestor)
        if not drawer_visible:
            failures.append("the asset browser is not a collapsible drawer")
    for identifier in ("games-asset-search", "games-asset-kind", "games-asset-folders",
                       "games-asset-drawer-resize", "games-hierarchy-resize", "games-inspector-resize"):
        if identifier not in by_id:
            failures.append("missing resizable/filterable asset browser control " + identifier)

    scene_destination = None
    picker = by_id.get("games-scene-picker")
    ancestor = parents.get(picker) if picker is not None else None
    while ancestor is not None:
        if ancestor.get("IsVisible") == "{Binding Games.Scene}":
            scene_destination = ancestor
            break
        ancestor = parents.get(ancestor)
    if scene_destination is None:
        failures.append("the Scene destination body is missing")

    contents_destination = None
    contents_button = by_id.get("games-contents-create-level")
    contents_probe = by_id.get("games-contents-add")
    ancestor = parents.get(contents_probe) if contents_probe is not None else None
    while ancestor is not None:
        if ancestor.get("IsVisible") == "{Binding Games.ContentsView}":
            contents_destination = ancestor
            break
        ancestor = parents.get(ancestor)
    if contents_destination is None:
        failures.append("the Contents destination body is missing")
    elif contents_button is None:
        failures.append("Contents has no Create level action")
    else:
        ancestor, inside = parents.get(contents_button), False
        while ancestor is not None:
            if ancestor is contents_destination:
                inside = True
                break
            ancestor = parents.get(ancestor)
        if not inside:
            failures.append("games-contents-create-level does not live in the Contents body")

    # The Create level dialog is contextual: it is opened from Contents or the
    # Scene toolbar, stays out of the destination bodies and disappears when
    # Games.SceneCreation is false. A page-level overlay is the shared dialog,
    # not a permanent form covering another destination.
    layer = by_id.get("games-scene-create-layer")
    if layer is None:
        failures.append("the Create level dialog layer is missing")
    elif layer.get("IsVisible") != "{Binding Games.SceneCreation}":
        failures.append("the Create level dialog is not bound to Games.SceneCreation")
    else:
        for identifier in sorted(CREATE_DIALOG - by_id.keys()):
            failures.append("missing Create level dialog control " + identifier)
        ancestor, inside_scene = parents.get(layer), False
        while ancestor is not None:
            if ancestor is scene_destination:
                inside_scene = True
                break
            ancestor = parents.get(ancestor)
        if inside_scene:
            failures.append("the Create level dialog is trapped in the Scene body instead of being shared")
        for identifier in sorted(CREATE_DIALOG & by_id.keys()):
            element = by_id[identifier]
            ancestor, inside = parents.get(element), False
            while ancestor is not None:
                if ancestor is layer:
                    inside = True
                    break
                ancestor = parents.get(ancestor)
            if not inside:
                failures.append(identifier + " is outside the Create level dialog")

    accents = text.count('AccentRole="Primary"')
    if accents > 4:
        failures.append(str(accents) + " primary accent actions; the Games chrome must stay restrained")

    viewport = VIEWPORT.read_text(encoding="utf-8")
    if "public bool Orthographic" not in viewport or "CreateOrthographic(" not in viewport:
        failures.append("the 3D viewport has no real orthographic projection option")

    authoring = AUTHORING.read_text(encoding="utf-8")
    for required, description in (
        ("ShowButtonSpinner = false", "compact numeric fields still show tall steppers"),
        ("_bindings.Set(\"Games.Axis3D\"", "the editor never hides 3D-only axis fields"),
        ("PushUndo(", "scene edits do not record undo history"),
        ("QueueLiveEdit(", "transform/UI fields do not apply to the draft live"),
    ):
        if required not in authoring:
            failures.append("missing editor contract: " + description)
    # A dropped PNG is referenced after the renderer session was started with its
    # own texture set. Publishing the new scene against the stale set failed the
    # admission check and retired a working preview, so admission must run first.
    engine = ENGINE_AUTHORING.read_text(encoding="utf-8")
    if "AdmitEngineAuthoringTexturesAsync(bridge, document, token)" not in engine:
        failures.append("a newly dropped texture is not admitted before the live scene is published")
    if engine.find("AdmitEngineAuthoringTexturesAsync(bridge, document, token)") > engine.find(
            "BuildEngineAuthoringProjection(current, _authoringSceneId, _authoringTextures)"):
        failures.append("the live scene is projected before its newly referenced textures are admitted")
    shell = EDITOR_SHELL.read_text(encoding="utf-8")
    for required, description in (
        ("UndoScene", "scene undo is not implemented"),
        ("RedoScene", "scene redo is not implemented"),
        ("BeginAssetDrag", "asset tiles cannot be dragged into the scene"),
        ("PlaceAssetAsync", "a dropped asset is not placed"),
        ("_assetTiles", "the asset browser has no tile model"),
        ("SavePreferencesAsync", "the editor layout is not persisted"),
    ):
        if required not in shell:
            failures.append("missing editor contract: " + description)
    # Native authoring hides the managed viewport. Measuring the drop there
    # reported every real drop as outside the scene, so the drop must follow
    # the projection that is actually visible.
    if "AssetDropSurface(_authoringVisible, _embeddedHost, _sceneViewportHost)" not in shell:
        failures.append("an asset drop is not measured against the surface the pointer sees")

    browsing = (GAMES / "GamesWorkspacePage.Browsing.cs").read_text(encoding="utf-8")
    for required, description in (
        ("DragDrop.SetAllowDrop", "a file-manager drop cannot target Contents"),
        ("ImportDroppedFilesAsync", "a dropped file is not imported"),
        ("ImportAssetAsync", "a dropped file bypasses the non-overwriting writer"),
    ):
        if required not in browsing:
            failures.append("missing drop-import contract: " + description)

    runner = RUNNER.read_text(encoding="utf-8")
    for required, description in (("VerifyExecutable", "the engine install is not verified"),
                                  ("EnumerateExecutableCandidates", "the engine install is not discovered")):
        if required not in runner:
            failures.append("missing engine discovery contract: " + description)

    # X11 shape kinds (shapeconst.h): the pointer region is ShapeInput=2.
    # ShapeClip=1 only clips paint, so a wrong kind silently leaves the
    # embedded child accepting input outside the visible viewport.
    host = HOST.read_text(encoding="utf-8")
    if "ShapeInput = 2" not in host:
        failures.append("X11 ShapeInput is not the ABI value 2")
    if "window, ShapeInput," not in host:
        failures.append("the embedded child's input region never uses ShapeInput")
    if "1 /* ShapeInput */" in host or "window, ShapeClip," in host:
        failures.append("a paint-only ShapeClip constant is used as the input region")

    browsing_source = (GAMES / "GamesWorkspacePage.Browsing.cs").read_text(encoding="utf-8")
    page_source = (GAMES / "GamesWorkspacePage.cs").read_text(encoding="utf-8")
    if "PrepareImportedAssetsAsync(displayed.RelativePath" not in page_source:
        failures.append("Play does not prepare newly imported assets before the engine run")
    if "GodotAssetImports.Outstanding" not in browsing_source:
        failures.append("Play cannot tell whether the scene's assets were imported")

    failures.extend(check_project_formats(text))

    if failures:
        for failure in failures:
            print("FAIL " + failure)
        return 1
    print("Games workspace shell: compact toolbar, hierarchy/inspector panes, docked asset "
          "browser, contextual add dialog, live draft/undo, resizable panes, verified engine "
          "discovery and local scrolling are structurally present.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
