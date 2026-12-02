#!/usr/bin/env python3
"""Check the native Games workspace shell against the owner's product shape.

This is a structural source check, not rendered-pixel or pointer-routing evidence.
It reads the authored CUI and the native viewport source so the permanent
destination, viewport-option, toolbar, outliner/details and scrolling contracts
cannot silently regress. Native appearance and interaction still require the desktop
harness.
"""

from __future__ import annotations

import re
import sys
import xml.etree.ElementTree as ElementTree
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
CUI = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Games/GamesWorkspace.cui"
VIEWPORT = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Games/GamesSceneViewport.cs"

DESTINATIONS = {"games-projects", "games-scene", "games-assets", "games-settings"}
VIEWPORT_OPTIONS = {"games-3d", "games-2d", "games-ui",
                    "games-projection-perspective", "games-projection-orthographic"}
TOOLBAR = {"games-preview-toggle", "games-preview-restart", "games-stop-preview"}
FORBIDDEN_DESTINATIONS = {"games-development", "games-play"}
SCENE_UTILITY = {"games-scene-create-path", "games-graph-attach-scene"}


def check_project_formats(cui_text: str) -> list[str]:
    """The open route accepts both project formats and ordinary UI text stays
    engine-neutral. This is a source contract, not native picker evidence."""
    failures: list[str] = []
    page_path = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Games/GamesWorkspacePage.cs"
    creation_path = ROOT / "9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Games/GamesWorkspacePage.ProjectCreation.cs"
    workspace_path = ROOT / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/LocalGodotProjectWorkspace.cs"
    manifest_path = ROOT / "9to1 Workspace/shared/src/Haven.Infrastructure/Games/GameProjectManifest.cs"
    page = page_path.read_text(encoding="utf-8")
    creation = creation_path.read_text(encoding="utf-8")
    # The picker route and new-project reporting are partial page sources.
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
        for identifier in sorted((VIEWPORT_OPTIONS | TOOLBAR) & navigation_ids):
            failures.append("viewport option or toolbar action sits in the destination row: " + identifier)
        for identifier in sorted(DESTINATIONS - navigation_ids):
            failures.append("destination is not in the destination row: " + identifier)

    toolbar = next((element for element in document.iter()
                    if element.get("AccessibleName") == "Scene viewport options and play controls"), None)
    if toolbar is None:
        failures.append("toolbar/viewport-option row is missing")
    else:
        toolbar_ids = {child.get("id") for child in toolbar}
        for identifier in sorted(TOOLBAR - toolbar_ids):
            failures.append("missing toolbar action " + identifier)
        for identifier in sorted(VIEWPORT_OPTIONS - toolbar_ids):
            failures.append("missing viewport option " + identifier)

    for identifier in ("games-outliner-toggle", "games-details-toggle", "games-source-pane",
                       "games-output-toggle"):
        if identifier not in by_id:
            failures.append("missing contextual control " + identifier)
    for identifier in ("games-settings-summary", "games-open-project-config",
                       "games-open-export-config", "games-files", "games-asset-preview",
                       "games-asset-info", "games-file-search"):
        if identifier not in by_id:
            failures.append("missing destination content " + identifier)
    if "games-new-project" not in by_id:
        failures.append("Projects has no native new-project action")
    if "games-create-project" not in by_id:
        failures.append("the Build template hand-off remains part of the Projects actions")
    for identifier, binding in (("games-outliner-toggle", "Games.Outliner"),
                                ("games-details-toggle", "Games.Details"),
                                ("games-source-pane", "Games.SourcePane")):
        if by_id.get(identifier) is not None and by_id[identifier].get("Selected") != "{Binding " + binding + "}":
            failures.append(identifier + " is not bound to " + binding)

    page = next((element for element in document.iter() if element.get("id") == "games-page"), None)
    if page is None:
        failures.append("Games page is missing")
    elif page.get("VerticalScrolling") == "True":
        failures.append("the whole Games page scrolls globally")

    body = next((element for element in document.iter()
                 if element.get("Row") == "3" and element.get("Type") == "Grid"), None)
    if body is None:
        failures.append("Games body is not an independent scrolling grid at row 3")
    elif body.get("VerticalScrolling") == "True":
        failures.append("the Games editor body scrolls globally")

    parents = {child: parent for parent in document.iter() for child in parent}
    scene = by_id.get("games-scene")
    scene_grid = next((element for element in document.iter()
                       if element.get("ColumnSizes") == "{Binding Games.SceneColumns}"), None)
    if scene is None or scene.get("Selected") != "{Binding Games.Scene}":
        failures.append("Scene destination is not selected from Games.Scene")
    if scene_grid is None:
        failures.append("scene editor grid is missing")
    else:
        if scene_grid.get("RowSizes") not in {"1fr", "{Binding Games.SceneRows}"}:
            failures.append("scene editor grid does not fill the available height")
        for identifier in ("games-hierarchy-title", "games-entity-name"):
            element = by_id.get(identifier)
            if element is None:
                failures.append("missing Outliner/Details content " + identifier)
        for identifier, binding in (("games-authoring-nodes", "Games.Outliner"),
                                    ("games-position-x", "Games.Details")):
            element = by_id.get(identifier)
            if element is None:
                failures.append("missing pane control " + identifier)
            else:
                ancestor = parents.get(element)
                pane = None
                while ancestor is not None and ancestor is not scene_grid:
                    if ancestor.get("IsVisible") == "{Binding " + binding + "}": pane = ancestor
                    ancestor = parents.get(ancestor)
                if pane is None:
                    failures.append(identifier + " is not inside a collapsible " + binding + " pane")

    for element in document.iter():
        identifier = element.get("id") or ""
        if identifier in {"games-scene-viewport", "games-play-host"}:
            if element.get("Height") is not None or element.get("MinHeight") is not None:
                failures.append(identifier + " keeps a fixed viewport height instead of filling the pane")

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
    else:
        for identifier in sorted(SCENE_UTILITY):
            element = by_id.get(identifier)
            if element is None:
                failures.append("missing scene utility control " + identifier)
                continue
            ancestor, inside = parents.get(element), False
            while ancestor is not None:
                if ancestor is scene_destination:
                    inside = True
                    break
                ancestor = parents.get(ancestor)
            if not inside:
                failures.append(identifier + " overlays other destinations instead of living in the Scene body")

    accents = text.count('AccentRole="Primary"')
    if accents > 4:
        failures.append(str(accents) + " primary accent actions; the Games chrome must stay restrained")

    viewport = VIEWPORT.read_text(encoding="utf-8")
    if "public bool Orthographic" not in viewport or "CreateOrthographic(" not in viewport:
        failures.append("the 3D viewport has no real orthographic projection option")

    failures.extend(check_project_formats(text))

    if failures:
        for failure in failures:
            print("FAIL " + failure)
        return 1
    print("Games workspace shell: destinations, viewport options, toolbar, outliner/details, "
          "local scrolling and orthographic projection are structurally present.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
