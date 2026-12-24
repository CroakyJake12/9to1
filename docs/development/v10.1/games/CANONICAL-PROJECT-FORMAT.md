# Canonical `.9to1game` / `.scene` codec and GFA staging

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Status:** implemented and exercised on a disposable project, **engine-independent only**. No UE6
editor has opened these projects; no UE6-native file is produced.

This is the engine-independent part of P3. It gives 9to1 a single authoritative authored form
(G-PROJ-01..08 / G-SG-01..08) and a derived GFA staging map (GFA-01..04) that the UE6 editor bridge
can consume once an editor build exists. It does **not** claim UE6 editor, Play, C# runtime or rendering
parity.

## Files and owned code

| Layer | Path | Responsibility |
| --- | --- | --- |
| Domain model | `Haven.Application/Games/GamesCanonicalProject.cs` | Canonical project, scene, entity, component, asset, UI and stage records; format constants; the store interface. |
| Persistence and GFA | `Haven.Infrastructure/Games/GamesCanonicalProjectStore.cs` | Bounded file IO, validation, atomic canonical saves, rollback on failed scaffold, deterministic staging and mapping. |
| Acceptance driver | `tools/games/canonical/` | A real operational CLI that creates, edits, reopens, stages and verifies a disposable project. Not a unit-test suite. |
| Existing legacy manifest | `Haven.Infrastructure/Games/GameProjectManifest.cs` | Unchanged version 1 Godot-compatible sidecar. Version 2 is handled only by the new store. |

The new format does not write `project.godot`, `.tscn`, `.uproject` or any engine-native file. The
legacy Godot project creation path is unchanged for existing compatible projects; it was not migrated
or removed.

## Version 2 project: `project.9to1game`

```json
{
  "schema": "9to1.game-project",
  "version": 2,
  "id": "c8e86a0360044d8cbb94880be9b317fa",
  "name": "Orbit Foundry",
  "engine": {
    "kind": "unreal-ue6",
    "revision": "8c550612d0b46732436a612bab768486ff220838",
    "adapter": "unreal-ue6/1"
  },
  "mainScene": "fe2a679828c64c81b5695189c27911a3",
  "scenes": [
    { "id": "fe2a679828c64c81b5695189c27911a3", "name": "Main", "path": "scenes/main.scene", "dimension": "3d" }
  ],
  "assets": [
    { "id": "0b82cbcb4b9241feac62e1ab1f30dfdd", "name": "Star Texture",
      "path": "assets/star-texture.png", "kind": "texture",
      "sha256": "5b5cf2cd8b23e229f0360a051ceb25fa0af288159ab0add7f6e1d603693beeaa" }
  ],
  "ui": []
}
```

- `id` is the stable project identity; `mainScene` is a **scene identity**, not a path, so renaming
  or moving a scene file does not break it.
- `engine.kind` must be `unreal-ue6` and the adapter `unreal-ue6/1`. Recording the pinned revision
  does not establish that the engine is built, installed or has opened the project.
- `scenes[].id` and `[].path` are unique; every scene file is opened and checked for matching id,
  name and dimension before a project is accepted.
- Asset `sha256` is the imported content hash. This version accepts `texture`, `mesh`, `audio`, `material`
  or another letters/digits/`-`/`_` kind; it does not interpret the asset bytes.
- Version 1 (legacy `project.9to1game`) is **not** parsed as version 2 and is not converted here.

## Scene: `.scene`

```json
{
  "schema": "9to1.game-scene",
  "version": 1,
  "id": "fe2a679828c64c81b5695189c27911a3",
  "name": "Main",
  "dimension": "3d",
  "lightingStyle": "In World",
  "entities": [
    {
      "id": "f714b2b0a7a0431f9c173eea1efcad9b",
      "name": "Player",
      "parent": "137ee1efc34347f68ac02a3374a8f7ac",
      "transform": { "position": [0, 0, 0], "rotation": [0, 0, 0], "scale": [1, 1, 1] },
      "components": [
        {
          "id": "499a80da54584df985d862a8c8255d03",
          "type": "csharp",
          "name": "Spinner",
          "script": "scripts/Spinner.cs",
          "properties": { "RotationSpeedDegreesPerSecond": 180, "Label": "Orbit", "Enabled": true }
        }
      ]
    }
  ]
}
```

- Entities have stable ids, an optional parent (validated for existence and acyclic), a finite 3D
  transform and unique component names. Components also have scene-unique ids.
- Component `type` is `csharp` (requires a relative `scripts/*.cs`; scalar exposed properties) or
  `cui` (requires a relative `ui/*.cui` resource; no script). Unknown types are refused.
- Exposed properties are scalar JSON strings, numbers or booleans. Arrays/objects are refused rather
  than reinterpreted. `lightingStyle` is `In World` or `Lit` (G-ASSET-04).
- Dimensions are `2d` or `3d`; there is no viewport control that switches an open scene's dimension.
- The C# starter script is generated only when the script file does not exist. It is plain C# source
  owned by Games; it has not been compiled or executed by any C# host yet.

## GFA staging

`StageAsync` reads and validates the canonical project and all its scene/asset/UI files, computes one
canonical digest (project file + assets + UI + scenes, sorted by relative path) and writes two derived
files under `<project>/.9to1/staging/ue6/`:

- `stage.json` — `9to1.game-stage` v1 with `projectId`, `canonicalDigest`, `engineRevision`,
  `materialized:false`, a truthful note and the map.
- `mapping.json` — `9to1.game-stage-mapping` v1 with the same map.

Each map row has `canonicalId`, `kind` (`scene`, `entity`, `component`, `asset`, `ui`), `path`,
`engineObjectPath`, `canonicalRevision` and `materialized:false`. The `engineObjectPath` values are
**9to1 staging keys** (`/Game/9to1/Scenes/<id>`, `#entity/<id>`, `/Game/9to1/Assets/<id>`); no UE6
package is created and no engine object path is claimed as existing.

- Staging is derived state, regenerated from canonical files. Deleting `.9to1/staging/ue6` and staging
  again produced byte-identical `stage.json` and `mapping.json` in the acceptance run.
- No engine-only changes are represented yet, so no reconciliation/conflict flow is implemented. When
  the UE6 editor bridge materialises objects, reconciliation and stale-write conflict handling must be
  added before staging can be regenerated over unsaved engine changes (GFA-02/GFA-04).
- No staging files are loaded by an engine.

## Acceptance run — actual output

Command (fresh disposable project under `/tmp/opencode`):

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll ...
```

`tools/games/canonical/bin/.../GamesCanonicalAcceptance.dll create /tmp/opencode/games-canonical-run "Orbit Foundry" 3d`, then `add-scene Hangar 2d`, `add-entity Player` under the root, `attach-csharp Spinner scripts/Spinner.cs RotationSpeedDegreesPerSecond=180 Label="Orbit" Enabled=true`, `set-property RotationSpeedDegreesPerSecond 225`, `import-asset star.png "Star Texture" texture`, `show`, `stage`, delete `.9to1/staging/ue6`, `stage` again, `verify`.

Observed (`evidence/canonical-codec-acceptance.txt`):

```text
ACCEPTANCE=PASS project=Orbit Foundry scenes=2 entities=2 components=1 assets=1 digest=2c6eae2917f5b6d9f099e90fa731495d9bd5cb20682e980ce7fb2adefa4d6345
regenerationByteIdentical True
verify=ok project=Orbit Foundry scenes=2 sceneEntities=3 assets=1 map=7 digest=2c6eae2917f5b6d9f099e90fa731495d9bd5cb20682e980ce7fb2adefa4d6345
```

Files created in the disposable project:

```text
.9to1/staging/ue6/mapping.json   2799 bytes
.9to1/staging/ue6/stage.json     3176 bytes
assets/star-texture.png             74 bytes
project.9to1game                   885 bytes
scenes/hangar.scene                 531 bytes
scenes/main.scene                  1252 bytes
scripts/Spinner.cs                   381 bytes
```

The generated `scripts/Spinner.cs` has the three scalar properties and was not compiled. `project.godot`,
`.tscn`, `.uproject` and any engine file were absent. The property was reopened as `225` after the CLI
process exited and a new process read the scene.

## What remains

- The store is now wired into the Games product UI for UE6 canonical project creation, entity add,
  C# component attach and staging (23 December, see "Product UI wiring" below). It is **not** wired into
  `GamesService` or the V10 runtime; those remain platform-owned. The legacy Godot project path is
  unchanged and remains available for compatible existing projects.
- No engine consumes `stage.json` yet. The UE6 editor-bridge plugin (see
  `Source/Unreal/GamesEditorBridge` and `UE6-EDITOR-BRIDGE.md`) currently implements only
  status/Play/Pause/Resume/Stop/save; it does not read this stage, create Scene Graph entities or
  attach C# components.
- Project rename/move of the whole folder, references across project resources and external-canonical-change
  conflict detection are not implemented. The stable scene id and main-scene-by-id are implemented.
- UI assets (`ui` list, CUI components) are modelled and validated but not authored by this codec; the
  shared CUI editor remains their authoring owner.

## 23 December — product UI wiring (disposable project)

The canonical store is now wired into the Games **New game** dialog and a **UE6 canonical project**
panel in the Projects view:

- The engine entry **Unreal Engine 6 — canonical only (editor not built)** is selected by default;
  **Create game** is enabled for the canonical path. Help and notice say plainly that only canonical
  data is created and staged, and that the project cannot open in an editor or Play while no UE6 editor
  binary exists.
- `CreateCanonicalProjectFromDialogAsync` validates the name/destination, calls the canonical store to
  create the project and stage it, then shows the canonical panel. It never calls the Godot scaffold.
- The panel shows project name/id, path, scene/entity/C# component counts, staging map size, canonical
  digest and `materialized false`. Its buttons call the same store:
  - **Add entity** adds an entity to the main scene, restages and refreshes counts;
  - **Attach C# component** creates `scripts/Spinner*.cs` with three scalar exposed properties on the
    first non-empty entity, restages and refreshes counts;
  - **Stage again** regenerates the derived GFA map and digest;
  - **Close** hides the panel and keeps the files on disk. Nothing is deleted.
- The legacy Godot option remains for compatible existing projects. The empty Saved projects list does
  not show the empty-state card while a canonical panel is open.
- Changes: `GamesWorkspace.cui`, `GamesWorkspacePage.cs`, `GameEngineCapability.CanCreateCanonicalProject`
  in `GameEngineFoundation.cs`, `GamesWorkspacePage.ProjectCreation.cs` and the new partial
  `GamesWorkspacePage.Canonical.cs`.

### Real product interaction — observed 23 December

Private Xvfb `:94`, fresh HOME `/tmp/opencode/games-home9`, data `/tmp/opencode/games-profile9`,
`NINE_TO_ONE_UE6_ROOT` set to the pinned UE6 checkout, rebuilt Release product:

1. Continue locally → Apps → Games → New game project. Observed **Engine: Unreal Engine 6 — canonical
   only (editor not built)**, **Create game** enabled, notice "Canonical project only. No UE6 editor
   binary is built, so it cannot open in the editor or Play yet." (`evidence/canonical-dialog.png`).
2. Typed `Canonical Slice` and pressed Return. Observed the canonical panel with project id, path,
   `Scenes 1 (Main · 2d) · entities 1 · C# components 0`, `Staging 2 items · digest 946ce7a0cc39 ·
   materialized false · no UE6 editor object exists` (`evidence/canonical-ui-created.png`). On disk:
   only `project.9to1game` v2, `scenes/main.scene`, `.9to1/staging/ue6/stage.json` and `mapping.json`.
3. Clicked **Add entity**, **Attach C# component**, **Stage again**. Observed the panel update to
   `entities 2 · C# components 1`, `Staging 4 items · digest e4893c6594b2`, and the notice
   "Regenerated the derived GFA staging from canonical files. Staged 4 items; materialized=false (no
   engine object)." (`evidence/canonical-ui-entity-component-staged.png`). On disk: `scenes/main.scene`
   now has `Root` with the `Spinner` C# component (`scripts/Spinner.cs`, three scalar properties) and
   `Entity 2`; the stage map has 4 rows: `scene`, two `entity` rows and one `component` row, all
   `materialized:false`. No `.godot`, `.tscn`, `.uproject` or engine file existed.
4. Clicked **Close**. Observed the panel hide and the status say the files remain
   (`evidence/canonical-ui-closed.png`). No files were deleted.

Two real defects were found by the interaction and fixed before the passing run:

- CUI `<Text>` elements are plain text until mounted: the first run threw
  `KeyNotFoundException: The given key 'canonical-name' was not present in the dictionary` and the
  window closed. `MountCanonicalControls` now mounts the five text controls as `TextBlock`s.
- The first successful create then reported "The calling thread cannot access this object because a
  different thread owns it." because the UI awaits used `ConfigureAwait(false)`. Those await
  continuations now resume on the UI thread; the rebuilt product shows no cross-thread error.

### Still not delivered by this UI wiring

- No UE6 editor open, no Scene editor view of a v2 `.scene`, no viewport/rendering, no C# compilation
  or execution, no Play/Stop, no asset import from the UI and no packaging. The panel is a canonical
  project/staging surface, not a fake engine editor.
- No project listing/opening across relaunch or preferences for canonical projects: closing the app
  leaves files on disk, but the panel is not restored automatically on next launch. That needs a
  canonical project picker/scan and is the next product step.
- The C# starter script is not compiled; the TIB contract (`CSHARP-HOST-TIB-CONTRACT.md`) is not wired
  to the panel or to Play. It is an independent fail-closed contract.

## 23 December (second pass) — discovery, listing, relaunch and property editor

The Games UI now lists canonical projects and edits exposed C# properties on the 9to1 side. This is
still engine-independent; no UE6 editor or C# runtime is claimed.

- **Discovery.** `ListAsync(managedFolder)` scans at most 128 immediate child folders for a v2
  `project.9to1game`; `DescribeAsync(root)` validates one project, skips a legacy version 1 manifest and
  returns an unreadable listing (`IsValid=false` with the error) when a v2 project file exists but cannot
  be opened. Symlinked folders/files are skipped. The profile scans its managed Games folder plus the
  saved `CanonicalProjects` roots (including custom destinations).
- **Preferences.** `CanonicalProjects` (max 100 full paths, unique) and `CanonicalRoot` are saved in the
  existing `workspace-*.json` with merge/validation. Closing the panel keeps the list and sets
  `CanonicalRoot=null`; killing the app with the panel open reopens that project on relaunch.
- **Listing UI.** The **Canonical UE6 projects** list appears above the panel. Choosing a valid project
  opens it, stages it and shows the panel; an unreadable project reports its error and leaves the
  current panel unchanged.
- **Property editor.** The panel lists every exposed C# property as `Entity · Component.Key = value`.
  Selecting one fills the value field; **Set value** parses a JSON string/number/boolean (unquoted text
  is a string, `225` is a number, `true` is a boolean; arrays/objects are refused), writes through
  `SetPropertyAsync`, restages and refreshes the list/digest. It edits canonical data only and does not
  compile or run the C# source.
- **TIB boundary in the panel.** **Check TIB boundary** runs the production unqualified contract and
  shows `code=UnclassifiedSymbol; bridgeQualified=false; manifestEntries=0; deferred=discarded;
  dispatched=false`. This is a non-engine boundary check, not Verse or C# execution.

### Real product interaction — observed 23 December

Private Xvfb `:92`, fresh profile then the same profile for relaunch checks, with
`NINE_TO_ONE_UE6_ROOT` set to the pinned UE6 checkout, rebuilt Release product:

1. Created `Canonical Slice` (project id `302d56769afe470b80ec4c9dffdd9dd6`), clicked **Attach C#
   component**, then **Check TIB boundary**. The panel status showed `code=UnclassifiedSymbol;
   bridgeQualified=false; manifestEntries=0; deferred=discarded; dispatched=false`
   (`evidence/canonical-tib-check.png`).
2. Selected `Root · Spinner.RotationSpeedDegreesPerSecond`, changed `180` → `225`, clicked **Set
   value**. The panel then showed `Root · Spinner.RotationSpeedDegreesPerSecond = 225` and
   `Staging 3 items · digest 7f75bf41e30b`
   (`evidence/canonical-property-editor-225.png`). The scene file on disk had
   `{"Enabled": true, "Label": "Orbit", "RotationSpeedDegreesPerSecond": 225}`.
3. A real defect was found and fixed here: the first set wrote **180** instead of **225** because a
   `Present()` triggered by focus loss reset the value field from the selected property. The field is now
   populated only when the selected property object changes; the rebuilt product set **225** and the
   digest changed.
4. Killed and relaunched the same profile. Observed the canonical list and the panel **reopened
   automatically** with the saved property 225 (`evidence/canonical-relaunch-reopened.png`).
5. Clicked **Close**, then read the preferences: `CanonicalRoot=None`,
   `CanonicalProjects=['/…/Games/Canonical Slice']`. Killed and relaunched the same profile: observed the
   **Canonical UE6 projects** list with **no panel**
   (`evidence/canonical-list-after-close-relaunch.png`). Clicked `Canonical Slice` in the list: the
   project **reopened** with property 225 (`evidence/canonical-list-open-reopened.png`).
6. Full operation text is in `evidence/canonical-ui-relaunch-property.txt`. No `project.godot`, `.tscn`,
   `.uproject` or engine file existed in the project.

### Limits of this step

- An unreadable v2 project listing is implemented but was not exercised in this interaction run; QA must
  test it with a disposable malformed `project.9to1game` (expected: listed as unreadable, error shown, no
  panel change, no crash).
- There is no general project search/filter for canonical projects, no project rename/move from the UI,
  and no asset import button in the panel (asset import remains CLI-only).
- The property editor edits the canonical record and the C# source starter is not regenerated on later
  property changes; there is no C# compile or runtime. No UE6 editor object exists.
- No Play/Stop, Scene editor view of `.scene`, or engine-consumed staging.

## 23 December (third pass) — asset import and refusal paths in the UI

### Asset import action

The canonical panel now has an **Import asset** section with a path field, **Choose file…** and
**Import asset**. **Import asset** validates the path, copies the file into `assets/<slug><ext>` through
`ImportAssetAsync`, records the content hash/kind in `project.9to1game`, restages and refreshes the panel.
Kind is inferred from the extension: png/jpg/webp/bmp/tga/gif/tif/hdr/exr → texture; glb/gltf/fbx/obj/dae/usd/
usdz → mesh; wav/mp3/ogg/flac/aiff/m4a → audio; mat/mtl → material; otherwise asset. The original source
file is retained. **Choose file…** uses the native picker when `CanOpen` and fills the path field; it is not
required.

Real rebuilt product on fresh Xvfb `:91` (profile `/tmp/opencode/games-profile11`): created **Import Slice**,
typed `/tmp/opencode/asset-fixture.png`, clicked **Import asset**. Observed:

```text
Imported asset-fixture (texture) as assets/asset-fixture.png with sha256 02cbe4457af9. The original file was retained. Staged 3 items; materialized=false (no engine object).
Scenes 1 (Main · 2d) · entities 1 · C# components 0 · assets 1
Staging 3 items · digest 27682b984278 · materialized false · no UE6 editor object exists
```

Project asset record: `id c9777eff5bfb4d98baddd21f024b658a`, `kind texture`,
`path assets/asset-fixture.png`, `sha256 02cbe4457af958451f129b1f843af8736bf14318b15b27f6826aa1c7b27d16b7`.
The file hash on disk equals the recorded hash; the original `/tmp/opencode/asset-fixture.png` remained.
Staging map kinds were `[asset, entity, scene]`. No `.godot`, `.tscn`, `.uproject` or engine file existed.
Evidence: `evidence/canonical-asset-import.png`.

### Invalid property value refusal

With a C# component attached, selected `Root · Spinner.RotationSpeedDegreesPerSecond`, entered `[1]` and
clicked **Set value**. Observed:

```text
Exposed properties accept only a string, number or boolean. For text containing JSON punctuation, wrap it in quotes.
```

The scene stayed `{"Enabled": true, "Label": "Orbit", "RotationSpeedDegreesPerSecond": 180}` and the staging
digest stayed `5ac3b86b8ea4374394fb55d9ba107af335505dc60bc35b6fe8444dfb2f435988` (`map=4`).
No file was written. Evidence: `evidence/canonical-invalid-property-refused.png`.

### Malformed v2 project listing and selection

Created a disposable folder `Games/Broken Canonical/project.9to1game` containing only
`{"schema":"9to1.game-project","version":2,"name":"Broken Canonical"}`, then relaunched the same profile.
Observed the list:

```text
Broken Canonical · unreadable: The project identity must be a canonical 32-character GUID.
Import Slice · /tmp/opencode/games-home11/Documents/9to1/Games/Import Slice
```

The valid **Import Slice** panel reopened automatically. Selecting **Broken Canonical** showed the same error
in the status bar and panel notice; the process stayed alive, the valid panel remained open and the scene was
unchanged. Evidence: `evidence/canonical-malformed-v2-listed.png`,
`evidence/canonical-malformed-v2-selected.png`. The broken folder was disposable test data under
`/tmp/opencode/games-home11` and is not part of any repository fixture.

### Still not done

No native-picker import was exercised (the typed path was used); no C# compilation/execution, authored CUI HUD
button with a runtime connection, Scene editor view of `.scene`, engine-consumed staging or UE6 Play/Stop.
No UE6 editor exists; the engine slice remains blocked on a dedicated build host with ≥300 GB free.

## 23 December (fourth pass) — HUD UI asset, buttons, events and methods

- `GamesCanonicalComponent` now supports `methods` on `csharp` components and `bindings` on `cui`
  components; each binding is `{ sourceId, event, targetComponentId, targetMethod }`.
- `ValidateScene` validates method identifiers/uniqueness, requires every CUI binding target to be a
  declared method of a C# component in the same scene, and rejects bindings on C# components or methods
  on CUI components.
- `AddHudButtonAsync` creates `ui/main.cui` with a `spin` Button, a C# `ButtonHandler` component with
  `OnSpinClicked`, a `cui` `Hud` component with `Resource = ui/main.cui` and the binding
  `spin.Clicked -> ButtonHandler.OnSpinClicked`, adds the UI asset to `project.9to1game`, and restages.
  A failed write restores the prior scene/project and removes created files.
- `GetHudButtonAsync` resolves the authored CUI button and wiring through `GamesHudHostContract`
  (`ReadButtons`/`Resolve`), refusing unknown buttons, unsupported events (only `Clicked`), unknown
  C# targets/methods and invalid CUI.
- `scripts/ButtonHandler.cs` gets `ClickCount`, `LastAction` and `OnSpinClicked()`; its canonical
  `methods` list is `["OnSpinClicked"]`. The C# host compiles/executes that method in-process
  (see `CUI-HUD-AND-CSHARP-HOST.md`); this is an ordinary 9to1 host, not UE6/Verse/TIB.

## 23 December — 9to1 canonical scene-graph data preview

The canonical panel now shows a read-only **Scene graph preview — 9to1 data preview, not UE6 rendering**
above Exposed C# properties. `scene-graph <projectRoot>` prints the same main-scene data in the CLI.

- 2D maps X horizontally and Y vertically; 3D maps X horizontally and Z vertically (top-down) in code.
- Each entity is a box showing its name, components as `Name:type` and x/y/z transform position; parent-child
  links are drawn as lines. Root boxes use an accent border; child boxes use a neutral border.
- The note states the scene name, dimension, entity count, parent-link count, mapped axes and explicitly
  says this is not a UE6 render, engine Scene Graph object or Play session.
- Missing/empty scenes show an explicit empty state. The preview refreshes after Open/Add entity/Attach
  C#/property/asset/Add HUD/Stage.
- Entities sharing a transform position are offset side by side and wrap at **4 per row** (amber
  background/border, transform line adds `shared N/M`); the note states `N entities share M transform
  position(s) and wrap side by side at 4 per row (marked shared N/M)` when a group is larger than four.
  Vertical transform levels become ordered row bands; canvas height grows as max(220, bands + gaps), so the
  panel scrolls instead of clipping larger groups. They no longer hide under one another.
- Real UI verified on the two-UI CUI fixture `Two Ui`: `Main · 2d · 2 entities · 1 parent link` with Root
  (0,0,0; ButtonHandler:csharp · Hud:cui) connected to Counter (1,0,0; ResetHandler:csharp · Hud2:cui).
  After Add entity, preview showed 3 entities/digest b04000742f51; Root and Entity 3 (both 0,0,0) were
  offset side by side as shared 1/2 and 2/2, with Counter at right and the note updated to 3 entities/
  1 parent link and the shared-position offset.
- 3D real UI verified on disposable `Three D` (project 16ff1ee3b54d48948cb8ec93d7c34a0a, digest
  02dd38788c9b, 4 entities, 3 parent links): HighZ and Twin at `0,5,4` appeared side by side at top-left
  (shared 1/2, 2/2; Y=5 ignored by top-down X/Z mapping), LateralX at `3,0,1` at right lower, Root at
  `0,0,0` at bottom-left, with blue parent links and note `positions mapped X/Z`.
- Large shared group real UI verified on disposable `Shared Five` (5 entities, 4 parent links, all at
  `0,0,0`, digest 8606ca50b917…): preview showed row 1 with Root/Child1/Child2/Child3 (`shared 1/5`…
  `4/5`) across x=14..798, row 2 with Child4 (`shared 5/5`) at x=315..505, no clipping; note
  `Main · 2d · 5 entities · 4 parent links · positions mapped X/Y · 5 entities share 1 transform position
  and wrap side by side at 4 per row (marked shared N/M) …`.
- Evidence: `evidence/canonical-scene-preview-two-entities.png`,
  `evidence/canonical-scene-preview-after-add-entity.png`,
  `evidence/canonical-scene-preview-3d.png`,
  `evidence/canonical-scene-preview-2d-offset-shared.png`,
  `evidence/canonical-scene-preview-shared-five.png`,
  `evidence/canonical-scene-preview-shared-five-note.png`,
  `evidence/canonical-scene-graph-preview.txt`.
- Limits: 9to1-side data preview only; no UE6 viewport, materials, lighting, camera, engine Scene Graph
  object, editor or Play/Stop. Vertical levels are ordered row bands rather than proportional spacing;
  larger shared groups wrap at 4 per row and grow the canvas height (panel scrolls), all within 820 px width.

## 23 December — canonical entity transform position editing

- Store/interface: `SetEntityPositionAsync(projectRoot, scenePath, entityId, x, y, z, token)`. It
  validates finite X/Y/Z within ±1,000,000, checks the scene belongs to the project and the entity exists,
  atomically writes the updated transform position to the canonical `.scene`, and returns the updated
  entity. Unchanged positions do not rewrite the file. No engine object/viewport/Play state is touched.
- CLI: `set-position <projectRoot> <scenePath> <entityId> <x> <y> <z>` prints
  `entity <id> <name> pos=x,y,z`. Invalid numbers/finite/range fail with
  `ERROR: Transform position X, Y and Z must be finite numbers within ±1000000.`
- Canonical panel: new **Entity transform position** section after the scene graph preview: an entity
  list for the main scene (`Name · root/child of Parent · x/y/z`), X/Y/Z inputs and **Set position**.
  Selecting an entity fills the inputs; setting writes only the canonical `.scene`, restages and
  refreshes the entity list, inputs and preview. The note states the selected entity/scene/position and
  that only the canonical `.scene` file is written (materialized=false, no UE6 object).
- Real UI verified on `Position UI` (Root + Child at 0,0,0): selecting Child, entering X=2 Y=1 Z=0 and
  clicking Set position wrote Child [2,1,0] to `scenes/main.scene`, changed the staging digest from
  735597165944 to 062c64724f5a, updated the list row/inputs, removed the shared-position amber marking
  and moved Child to top-right in the preview while Root stayed bottom-left. Entering `NaN` showed the
  finite-number refusal and left the `.scene`, digest and preview unchanged.
- Evidence: `evidence/canonical-position-editor-selected.png`,
  `evidence/canonical-position-editor-moved.png`, `evidence/canonical-position-editor-invalid.png`,
  `evidence/canonical-entity-position-edit.txt`.
- Limits: main-scene entity position only; rotation/scale editing not added. 9to1 canonical file editing
  and data preview only — no UE6 editor, engine Scene Graph object, viewport/render, Play/Stop, Verse/TIB
  bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom.

## 23 December — canonical rotation and scale editing

- Store/interface: `SetEntityRotationAsync` and `SetEntityScaleAsync` (same signature as
  `SetEntityPositionAsync`). They share an atomic `.scene` helper, validate finite X/Y/Z within
  ±1,000,000, preserve the other transform vectors, return the updated entity and are no-ops when
  unchanged. Error text names the field: `Transform rotation/scale X, Y and Z must be finite numbers
  within ±1000000.`
- CLI: `set-rotation` and `set-scale <projectRoot> <scenePath> <entityId> <x> <y> <z>` print
  `entity <id> <name> rot=x,y,z` / `scale=x,y,z`. Verified on `Position Ed`: rotation [0,90,15] and
  scale [2,0.5,3] were written while position [2,-1.5,3] was preserved; NaN/2000000 were refused.
- Canonical panel: the section is now **Entity transform** with Position / Rotation / Scale rows (X/Y/Z
  inputs and Set position / Set rotation / Set scale buttons) and a note showing the selected entity's
  full position, rotation and scale. Selecting fills all nine inputs; each button writes only its vector
  to the canonical `.scene`, restages and refreshes the list, inputs and note.
- Real UI verified on `Position UI`: selected Child (pos 2/1/0, rot 0/0/0, scale 1/1/1); Set rotation
  with Y=90 Z=15 wrote rotation [0,90,15] preserving position/scale; Set scale with 2/0.5/3 wrote
  scale [2,0.5,3] preserving position/rotation; Rotation X=NaN was refused with the rotation error
  and left the `.scene`, preview and digest unchanged (process alive). Final verify digest
  `fcce5cbac84a…`; scene JSON has Child position [2,1,0], rotation [0,90,15], scale [2,0.5,3].
- The scene preview still maps position only (rotation/scale are canonical data shown in the list/note,
  not rendered transforms). Evidence: `evidence/canonical-transform-editor-selected.png`,
  `evidence/canonical-transform-editor-rotation-set.png`,
  `evidence/canonical-transform-editor-scale-set.png`,
  `evidence/canonical-transform-editor-invalid-rotation.png`,
  `evidence/canonical-entity-transform-edit.txt`.
- Limits: main-scene entity transforms only; 9to1 canonical editing/data preview only — no UE6 editor,
  engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build
  remains gated on a dedicated host with RAM/swap headroom.

## 23 December — scene preview visualizes rotation and scale markers

- Each scene-preview entity box (190×100) now shows its transform values on a compact line
  (`r rx ry rz · s sx sy sz`) plus a 26×8 marker bar inside the box.
- The marker uses `RenderTransformOrigin = Center` and `TransformGroup`:
  `ScaleTransform(clamp(scaleX, 0.35, 2.25), clamp(scaleYorZ, 0.35, 2.25))` then
  `RotateTransform(angle)`. 2D maps **Z rotation and X/Y scale**; 3D maps **Y rotation (yaw) and X/Z
  scale**. Marker colour: root accent blue, child slate, shared-position amber.
- The preview note adds `marker rotation Z / scale X,Y` (2D) or `marker rotation Y / scale X,Z` (3D)
  before the shared-position note and still explicitly disclaims UE6 render/Scene Graph/Play.
- Other components (rotation X/Y in 2D or X/Z in 3D; scale Z in 2D or Y in 3D) remain canonical data
  shown in the value line/entity note, not in the 2D marker; marker scale is clamped for readability.
- Real UI verified on `Position UI` (profile `games-profile21`): initial Child rotation [0,90,15] and
  scale [2,0.5,3] rendered a wide thin marker rotated 15°; editing Rotation Z to 90 refreshed the
  preview to a vertical marker and `.scene` [0,90,90]; editing Scale X/Y to 1.5/1.5 refreshed the preview
  to a shorter/thicker vertical marker and `.scene` [1.5,1.5,3], preserving position/rotation.
- Evidence: `evidence/canonical-preview-marker-rot15-scale2x05.png`,
  `evidence/canonical-preview-marker-rot90.png`,
  `evidence/canonical-preview-marker-scale15.png`,
  `evidence/canonical-scene-preview-rotation-scale.txt`.
- Limits: markers are illustrative 2D indicators, not a UE6 viewport/material/lighting/camera render,
  engine Scene Graph runtime object, editor or Play session. UE6 build remains gated on a dedicated host
  with RAM/swap headroom.

## 23 December — 3D marker axes and 3D shared-position wrapping verified

- 3D scene preview markers use **Y rotation (yaw) and X/Z scale** (clamped 0.35..2.25); 3D position maps
  X horizontally and Z vertically, ignoring Y. Rotation X/Z and scale Y remain canonical data in the value
  line/note only.
- Real UI verified on disposable `Three D Wrap` (profile `games-profile21`, 3d, 7 entities, 6 parent links,
  digest `ed32d164e41f…`):
  - Root at (0,0,0) with blue horizontal marker.
  - Shared1..Shared5 all at (0,5,4) data-wrapped at 4 per row: Shared1..4 on row 1 (shared 1/5..4/5,
    amber) and Shared5 on row 2 (shared 5/5), proving 3D shared wrapping and Y ignored in X/Z mapping.
  - Yawed at (4,0,2), rotation [10,60,20], scale [2,1,0.5] drew a wide thin marker rotated about 60°,
    proving 3D marker uses Y yaw and X/Z scale (ignoring rotation X/Z 10/20 and scale Y 1).
- UI refresh verified: changing Rotation Y 60→0 and clicking Set rotation wrote `[10,0,20]` and refreshed the
  marker to horizontal thin; changing Scale X/Z 2/0.5→1/1.5 and clicking Set scale wrote `[1,1,1.5]` and
  refreshed the marker to shorter/thicker horizontal while preserving position/rotation.
- Evidence: `evidence/canonical-preview-3d-wrap-yawed-initial.png`,
  `evidence/canonical-preview-3d-wrap-yawed-selected.png`,
  `evidence/canonical-preview-3d-yaw-zero.png`,
  `evidence/canonical-preview-3d-scale-xz.png`,
  `evidence/canonical-scene-preview-3d-wrap-yaw.txt`.
- Limits: 9to1 data preview only; not UE6 viewport/material/lighting/camera render, engine Scene Graph
  runtime object, editor or Play session. UE6 build remains gated on a dedicated host with RAM/swap headroom.

## 23 December — multi-scene selection, preview and editing

- Panel scene selector **Scene** (`games-canonical-scene-select`) lists every project scene as
  `Name · dimension · entities`; Main is the default. Switching updates the scene preview, preview note
  and **Entity transform** list for the selected scene without writing canonical files.
- Add entity and Attach C# target the selected scene (Attach C# refuses an empty scene clearly).
  Exposed C# property choices carry `ScenePath`, so Set value writes the property's own scene.
- CLI `scenes <projectRoot>` prints `SCENES count/main` and one `SCENE id/name/dimension/entities/path`
  line (`main=true` on the main scene). `set-position`/`set-rotation`/`set-scale` already accept any
  scene path.
- Real UI verified on disposable `Multi Scene` (Main + Hangar, 4 entities, digest `5bda75a8a2e5…`):
  - Main preview showed Root + MainChild at (1,1,0); switching selector to Hangar showed Root +
    HangarChild at (0,0,0) shared 1/2, 2/2 with rotation 45°/scale 1.5/0.5/1 and the Hangar note.
  - Editing HangarChild position to [2,1,0], rotation Z to 90 and scale Y to 1.5 updated only
    `scenes/hangar.scene` (position [2,1,0], rotation [0,0,90], scale [1.5,1.5,1]); `scenes/main.scene`
    stayed unchanged; preview refreshed to top-right vertical thick marker; switching back to Main showed
    MainChild unchanged at (1,1,0).
  - Final `verify`: scenes=2 sceneEntities=4 map=6 digest `38e7b3585a36…`.
- Evidence: `evidence/canonical-multiscene-main-preview.png`,
  `evidence/canonical-multiscene-hangar-preview.png`,
  `evidence/canonical-multiscene-hangar-position-set.png`,
  `evidence/canonical-multiscene-hangar-rotation-scale.png`,
  `evidence/canonical-multiscene-switched-back-main.png`,
  `evidence/canonical-multiscene-editing.txt`.
- Limits: 9to1 canonical multi-scene editing/data preview only; no UE6 editor, engine Scene Graph runtime
  object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated
  host with RAM/swap headroom.

## 23 December — canonical Scene Tree rename and reparent

- Store/interface:
  - `SetEntityNameAsync(projectRoot, scenePath, entityId, newName, token)` validates 1..80-char names,
    refuses unsafe characters and duplicate names in the same scene (case-insensitive), writes the scene
    atomically, preserves the stable id/parent/transform/components, and is a no-op when unchanged.
  - `SetEntityParentAsync(projectRoot, scenePath, entityId, parentEntityId?, token)` reparents within one
    scene (null = scene root), preserving id/name/transform/components. Refuses unknown parent ids
    (including ids from another scene), self-parenting, and cycles by walking the parent chain. Atomic
    scene write; other scenes untouched.
  - `ValidateScene` now enforces unique entity names per scene (case-insensitive) in addition to ids.
- CLI: `entities <root> <scenePath>` prints `ENTITY id= name= parent= components=`; `rename-entity` and
  `reparent-entity <root> <scenePath> <entityId> <parentId|->` perform the operations. Verified on
  `Tree Ops`: rename B→Named B preserved id/parent, reparent C under Named B wrote only main scene; cycle,
  self-parent, duplicate name and cross-scene parent were refused; Other scene stayed unchanged.
- Canonical panel: new **Entity hierarchy** section under Entity transform with a name field +
  **Rename entity**, a parent selector (No parent + scene entities) + **Set parent**, and a note showing
  selected id/name/parent name+id and that both actions write only the canonical `.scene` file
  (materialized=false, no UE6 object). Name input and parent selector populate on entity selection; list,
  note and preview refresh after each action.
- Real UI verified on disposable `Tree UI` (Main + Other): renamed B to Named B (id d18bddf6… preserved,
  Spinner component/properties and transform preserved), reparented C under Named B (C id 3aa841cf…
  preserved; preview/list updated), cycle A-under-Named-B refused with `Reparenting A under Named B would
  create a cycle in the scene hierarchy.`, duplicate rename C→A refused with `An entity named A already
  exists in scenes/main.scene.`, both leaving the scene unchanged; closed and reopened the project with
  edits persisted; Other scene unchanged. Final verify digest
  `f271ef510816e3aa271ffb3523e7a94e50ee8e99a41e71d86f46f8c48502c59f`.
- Evidence: `evidence/canonical-tree-b-selected.png`, `canonical-tree-renamed.png`,
  `canonical-tree-c-parent-chosen.png`, `canonical-tree-reparented.png`,
  `canonical-tree-cycle-rejected.png`, `canonical-tree-duplicate-name-rejected.png`,
  `canonical-tree-closed.png`, `canonical-tree-reopened.png`,
  `evidence/canonical-tree-rename-reparent.txt`.
- This is a 9to1 canonical data workflow only — not UE6 editor/Scene Graph runtime/render, Play/Stop,
  Verse/TIB bridge or packaging. UE6 build remains gated on dedicated host RAM/swap headroom.

## 23 December — component inspector: remove component with stable entity IDs

- Store: `RemoveComponentAsync(projectRoot, scenePath, entityId, componentId, token)` validates the scene is
  in the project, the entity/component exist on that entity, refuses components referenced by CUI HUD
  bindings (`Component X is referenced by HUD Y wiring; remove the HUD binding or HUD component before
  removing it.`), removes only that component, preserves entity id/name/parent/transform and other
  components, validates the scene and atomically writes only that scene. Unrelated scenes untouched.
- CLI: `remove-component <projectRoot> <scenePath> <entityId> <componentId>` →
  `entity <id> name="<name>" removed=<componentId> remaining=<Name:type,...>`.
- Panel: new **Components on selected entity** section under Entity hierarchy with a component ListBox
  (`Name · type · script/resource · N properties · N bindings`), **Remove component** button and a note
  showing component id/type/reference/properties/bindings/entity/scene and the canonical-only
  (`materialized=false`, no UE6 object) statement. Removing refreshes list, Exposed C# properties and the
  scene preview; selecting another entity reloads its component list.
- Verified CLI on `Inspector CLI`: removed Spinner (id fff423ef…) from Widget, preserved Widget id
  299d603b…, parent, transform, Mover component and Speed=4; removing again reports missing component;
  removing HUD-bound ButtonHandler on Inspector Hud refused with the HUD wiring message.
- Real UI verified on `Inspector UI` (Widget id 112d14ec…, Spinner id 54da739b…, Mover id b5f5d7ff…):
  selected Widget showed Spinner/Mover; removed Spinner via Remove component (notice named the removed
  component/entity ids and `Staged 4 items; materialized=false`); `.scene` kept Widget id/parent/transform
  and Mover + Speed=4; panel list/properties/preview updated; close/reopen persisted Mover-only state.
  On `Inspector Hud`, selecting ButtonHandler and Remove component displayed the HUD wiring refusal and
  scene remained unchanged (digest 8cab0386… unchanged). Final Inspector UI digest
  `5bf1cd2a8bdb1fe9c7c00190d4d3a84e0d2883d35188a59555bb58e3f18c9b60`.
- Evidence: `evidence/canonical-components-list.png`, `canonical-components-spinner-selected.png`,
  `canonical-components-after-remove.png`, `canonical-components-remove-notice.png`,
  `canonical-components-reopened.png`, `canonical-components-hud-refused.png`,
  `evidence/canonical-component-remove.txt`.
- Scope: 9to1 canonical data workflow only; not UE6 editor/Scene Graph runtime/render, Play/Stop, Verse/TIB
  bridge or packaging. UE6 build remains gated on dedicated host RAM/swap headroom.

## 23 December — component inspector: add a supported component to the selected entity

- Store: `AddComponentAsync(projectRoot, scenePath, entityId, type, name, reference, token)` adds one
  registered `csharp` or `cui` component with a fresh stable component id. Unknown types are refused
  (`Component type '<type>' is not supported. Supported authoring component types are csharp and cui.`).
  The name must be a valid identifier unique on the entity. A `csharp` reference is a
  `scripts/*.cs` path: an existing script is reused (its public parameterless `void` methods are
  declared on the component) and a missing script gets the canonical starter template with
  `OnSpinClicked`; the template is removed if the scene write fails. A `cui` reference must be an
  existing UI asset listed in `project.9to1game`, valid CUI markup and not a link. Only the target
  `.scene` is written atomically after `ValidateScene`; the entity id/name/parent/transform and
  other components are preserved; unrelated entities and other scenes are untouched.
- CLI: `add-component <projectRoot> <scenePath> <entityId> <type> <name> <reference>` →
  `component <id> name="<name>" type=<type> reference=<path>` plus component JSON.
- Panel (existing shared inspector): new **Add component to selected entity** section under
  Components with a type Selector limited to `C# script (csharp)` and `CUI HUD resource (cui)`,
  component name field, reference field (`scripts/Name.cs` or `ui/main.cui`), **Add component**
  button and a note naming the target entity id/scene, the current type's reference rule, stable id,
  preservation and canonical-only `materialized=false` statement. Disabled/read-only without a
  selected entity; selects the new component after refresh and clears inputs on success (retains
  them on refusal).
- Verified CLI on `Add Builder`: added `Ticker` (`scripts/Ticker.cs`, new starter) and `Reuse`
  (existing script reused) and `OverlayHud` (`cui`, `ui/main.cui`, no bindings) to Widget, preserving
  Widget id/parent/transform/Mover (`Speed=4`), Sibling and the Other scene file byte-identical;
  rejected unknown type `verse`, duplicate name `ticker`, invalid name `9Bad`, unlisted UI resource
  `ui/missing.cui`, wrong UI path `scripts/x.cui`, unsafe script path `scripts/../evil.cs` and a
  missing entity with no file changes. Adding to OtherChild left `scenes/main.scene` byte-identical.
  `acceptance.py` `ACCEPTANCE=PASS`.
- Real UI verified on `Add Component UI` (Root + Widget/Mover + Sibling in Main, Other scene):
  selected Widget, added `Ticker` with `scripts/Ticker.cs` (id `8bca1ab9…`, starter created) and
  `OverlayHud` with `ui/main.cui` (id `ee1565c0…`); list/properties/preview refreshed and the new
  component was selected; duplicate-name, unlisted-UI-resource and invalid-name refusals showed the
  exact messages with scene hashes unchanged and no script created; close/reopen persisted Mover,
  Ticker and OverlayHud; final `scenes/main.scene` sha256 `feac9722…`, `scenes/other.scene` unchanged
  `a10b915a…` (baseline `a10b915a…`), verify digest
  `c732cefbaff31bcfde8d35a7a446494d4c82c07e77af7cc019cc39ce3c587092`, staging 13 entries all
  `materialized=false`.
- Evidence: `evidence/canonical-component-add-form.png`, `canonical-component-add-filled.png`,
  `canonical-component-added-csharp.png`, `canonical-component-added-cui.png`,
  `canonical-component-add-duplicate-refused.png`, `canonical-component-add-missing-ui-refused.png`,
  `canonical-component-add-invalid-name-refused.png`, `canonical-component-add-reopened.png`,
  `canonical-component-add-summary.png`, `evidence/canonical-component-author.txt`.
- Scope: 9to1 canonical data workflow only; not UE6 editor/Scene Graph runtime/render, Play/Stop,
  Verse/TIB bridge or packaging. UE6 build remains gated on dedicated host RAM/swap headroom.

## 24 December — shared Scene Graph components, templates, prefabs, scripts, assets and capabilities

The version 2 canonical format now accepts a third component type:

- `"component"` references a versioned shared Scene Graph definition (`definition`, `definitionVersion`)
  from `Haven.SceneGraph`; `properties` are validated against rich shared property metadata and
  `eventBindings` store typed `sourceEvent -> targetComponentId.targetMethod` bindings with argument
  mappings (`$`, `$payload.<field>`, `literal:<json>`, `property:<component>.<property>`). The source
  component must be `component`; targets are shared components. Built-in capabilities are referenced,
  never copied as generated C# source into the project. `csharp` and `cui` are unchanged.
- `project.9to1game` metadata may contain `sceneGraphCapabilities` with `enabledFeatures` and
  `enabledComponents`. Feature enablement resolves dependencies and enables provided components; disabling
  a feature required by another enabled feature is refused. Creating a template/component enables missing
  required capabilities and reports them.
- Templates (`main.blank`, `main.object`, `main.player`, `main.user-interface`, `systems.npc`,
  `systems.creature`, `systems.physics-object`, `systems.vehicle`, `inventory.system`, `inventory.item`,
  `inventory.ranged-hitscan`, `inventory.ranged-projectile`, `inventory.ranged-pellet`,
  `inventory.melee-weapon`, `utilities.object-spawner`, `utilities.trigger-zone`,
  `utilities.audio-player`, `utilities.sequence-player`, `utilities.barrier`) expand to ordinary entities
  and typed bindings via `apply-template`. The hidden `systems.fort-character` template is refused until
  its Epic capability exists.
- `create-prefab` writes a reusable shared Scene Graph prefab JSON asset at
  `assets/prefabs/<name>.prefab` and lists it in `assets` with kind `prefab` and its SHA-256.
- Scripts created by `create-script` live under `scripts/` with their real language extension
  (`.9s`, `.verse`, `.cpp`, `.rs`, `.py`, `.9to1graph.json` for the shared Automations Graph, `.cs`).
  Runtime capability is reported per language; a file is never claimed compiled or executed merely
  because it exists.
- Assets created by `create-asset` live under `assets/<kind>/`: imports for imported mesh/video/font/
  optional texture/sound/animation sources, and real generated files otherwise (structured JSON
  descriptors for materials, MetaSound, Niagara, animations/sequences/data/physical materials, a valid
  OBJ cube for modelled mesh, a valid 32×32 PNG for 2D texture, valid PCM WAV for sound effect/looping
  audio). `create-script`/`create-asset` are canonical project resources, not live UE6 native package
  creation yet.
