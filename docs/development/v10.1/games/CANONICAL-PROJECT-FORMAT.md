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

- The store is not wired into the Games product UI or into `GamesService`; today's New Game dialog
  still uses the legacy Godot scaffold. Wiring is the next product-integration step and must keep the
  existing legacy project access intact.
- No engine consumes `stage.json` yet. The UE6 editor-bridge plugin (see
  `Source/Unreal/GamesEditorBridge` and `UE6-EDITOR-BRIDGE.md`) currently implements only
  status/Play/Pause/Resume/Stop/save; it does not read this stage, create Scene Graph entities or
  attach C# components.
- Project rename/move of the whole folder, references across project resources and external-canonical-change
  conflict detection are not implemented. The stable scene id and main-scene-by-id are implemented.
- UI assets (`ui` list, CUI components) are modelled and validated but not authored by this codec; the
  shared CUI editor remains their authoring owner.
