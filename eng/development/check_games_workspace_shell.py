#!/usr/bin/env python3
"""Check the authored Games controls and their UE6 admission boundaries.

This is structural evidence only. CUI input, visual layout, embedding, engine
handshake, play and rendering need their own evidence.
"""
from __future__ import annotations

from collections import Counter
from pathlib import Path
import re
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "9to1 Workspace/shared/src"
GAMES = SRC / "Haven.Desktop/Views/Pages/Games"
CUI = GAMES / "GamesWorkspace.cui"

REQUIRED = {
    "Button": (
        "new-project", "open", "project-create", "project-create-cancel", "dimension-flat",
        "dimension-depth", "level-select", "level-pan", "level-move", "level-rotate",
        "level-scale", "level-inspector", "level-outliner", "level-content", "level-run",
        "float-undo", "float-redo", "float-save", "canonical-open-ue6", "canonical-stage-again",
        "canonical-add-entity", "canonical-add-component", "canonical-create-visual-graph",
        "canonical-save-prefab", "canonical-import-asset", "canonical-check-tib", "canonical-close",
        "source-back", "source-save", "source-discard", "source-help", "source-build",
        "source-task", "agent-bind", "agent-submit", "agent-back", "agent-stop", "agent-open",
    ),
    "Input": (
        "project-search", "new-project-name", "level-search", "source", "agent-model",
        "agent-instruction", "agent-output", "canonical-scene-select",
        *(f"canonical-{channel}-{axis}" for channel in ("position", "rotation", "scale") for axis in "xyz"),
    ),
    "Container": (
        "home", "new-project-dialog", "level-editor", "level-assistant", "canonical-scene-preview",
        "creation-gallery-host", "source-panel", "resource-tasks", "component-directory-host", "ue6-editor-host",
    ),
    "Text": ("source-notice", "new-project-notice", "status", "agent-status"),
}


def check_document(text: str) -> list[str]:
    try:
        root = ET.fromstring(text)
    except ET.ParseError as error:
        return [f"GamesWorkspace.cui XML error {error}"]
    errors = []
    if root.tag != "Cui" or root.get("id") != "games.workspace" or root.get("version") != "1":
        errors.append("Expected the games.workspace CUI document")
    if root.find("./Theme[@Name='user_preference']/Page[@id='games-page']") is None:
        errors.append("The Games page must use the shared preference theme")
    counts = Counter(node.get("id") for node in root.iter() if node.get("id"))
    errors.extend(f"Duplicate CUI id {key}" for key, count in counts.items() if count > 1)
    by_id = {node.get("id"): node for node in root.iter() if node.get("id")}
    for tag, names in REQUIRED.items():
        for name in names:
            node = by_id.get("games-" + name)
            if node is None or node.tag != tag:
                errors.append(f"games-{name} must be a {tag}")
    for name, command in (("OpenSavedGame", "game.open"), ("PinSavedGame", "game.pin"),
                          ("SelectLevelNode", "level.pick")):
        actions = root.findall(f"./Actions/Action[@name='{name}']")
        if len(actions) != 1 or actions[0].get("command") != command or not actions[0].get("parameter"):
            errors.append(f"Missing or ambiguous {name} action")
        if root.find(f".//Button[@Action='{name}']") is None:
            errors.append(f"No control invokes {name}")
    for name, binding in (("source-panel", "SourceOpen"), ("source-save", "SourceEditable"),
                          ("source-help", "SourceHelp"), ("resource-tasks", "ResourceTasks"),
                          ("ue6-editor-layer", "Ue6Editor")):
        node = by_id.get("games-" + name)
        if node is None or node.get("IsVisible") != "{Binding Games." + binding + "}":
            errors.append(f"games-{name} lacks its {binding} visibility condition")
    if not any(text.get("Text") == "Unreal Engine 6" for text in root.iter("Text")):
        errors.append("Project creation must identify the engine")
    return errors


def check_sources() -> list[str]:
    errors = []

    def require(path: Path, *parts: str, ordered: bool = False) -> None:
        source = path.read_text(encoding="utf-8")
        start = 0
        for part in parts:
            index = source.find(part, start)
            if index == -1:
                errors.append(f"{path.name} missing or out of order: {part}")
            elif ordered:
                start = index + len(part)

    source = (SRC / "Haven.Application/Games/GameEngineFoundation.cs").read_text(encoding="utf-8")
    engine = re.search(r"enum GameEngineKind\s*\{([^}]*)}", source)
    if not engine or not re.fullmatch(r"\s*Unreal\s*=\s*1,?\s*", engine.group(1)):
        errors.append("The engine catalogue must have the sole persisted UE6 identity")
    require(GAMES / "GamesWorkspacePage.cs", "MountResourceControls();", "MountProjectTaskControls();",
            "CaptureCloseSnapshot()", "!HasDirtySource && !HasActiveWork")
    require(GAMES / "GamesWorkspacePage.Resources.cs", "WriteReviewedResourceAsync(", "committed = true;",
            "Saved the reviewed version", ordered=True)
    require(GAMES / "GamesWorkspacePage.Level.cs", "TransformProposed +=", "LevelInteractive",
            "await OpenUe6EditorSessionAsync();", "HasLiveUe6Session", 'RunUe6PlayAsync("play")')
    require(GAMES / "GamesWorkspacePage.Ue6Editor.cs", "await _authorize(token);", "CanAuthorProjects",
            "Ue6EngineProbe.Discover().Qualify()", "!verified.EditorAvailable", "OpenProjectAsync(root, token)",
            "IsQualifiedRevision(current.Engine.Revision)", "await _authorize(token);",
            "Ue6EditorProcess.Start(root, projectFile, verified.Root)", "WaitForHandshakeAsync(", ordered=True)
    require(GAMES / "GamesWorkspacePage.Ue6Editor.cs", "ReadConfirmedUe6Status(", '"isPlaying"', '"isPaused"',
            "Status unavailable", "ReferenceEquals(bridge, _ue6Bridge)")
    require(GAMES / "UnrealEmbeddedEditorHost.cs", "Parent(_child) != host", "Pid(_child) != pid")
    for file in ("GamesWorkspacePage.cs", "GamesWorkspacePage.Preferences.cs",
                 "GamesWorkspacePage.Resources.cs", "GamesWorkspacePage.Library.cs"):
        text = (GAMES / file).read_text(encoding="utf-8")
        if re.search(r"(?:Ue6EditorProcess\.Start|RunUe6PlayAsync|OpenUe6EditorSessionAsync)\s*\(", text):
            errors.append(f"{file} must not start an editor or Play during navigation or restore")
    return errors


def main() -> int:
    failures = check_document(CUI.read_text(encoding="utf-8")) + check_sources()
    for failure in failures:
        print("FAIL " + failure)
    if failures:
        return 1
    print("PASS Games CUI structure, project controls, source review and UE6 admission wiring (source only)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
