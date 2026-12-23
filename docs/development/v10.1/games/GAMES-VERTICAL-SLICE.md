# Games vertical slice — status and roadmap

**Recorded:** 2026-12-22 (evening)  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Commit under test:** `games/unreal-20261222` on the build 0-error candidate described in
`GAMES-HANDOFF.md`; base `832e484bc760d383faaca9cdf96e4e82536f9125`. The main checkout had moved to
`13edda9d8` when this was recorded; this branch was not rebased during the interaction test.

**Headline:** the 9to1 authoring experience is usable on the **Godot 4.7 legacy compatibility**
engine; the **Unreal Engine 6** target is source-qualified only. No UE6 editor build exists, so the
UE6 branch of the acceptance milestone is **not met**. The product now refuses to mislabel a new game
as UE6 or to fall through to Godot when UE6 is selected.

## 1. What this pass changed in the product

- Added `GameEngineFoundation.cs` (`Haven.Application.Games`): engine identity, the truthful UE6
  qualification record, fail-closed transactional-interop classification (GAMES-UE6-05) and an engine
  catalog whose Unreal entry is derived from a machine probe instead of a hardcoded claim.
- Added `Ue6EngineProbe.cs` (`Haven.Infrastructure.Games`): read-only inspection of the configured
  UE6 checkout — `Engine/Build/Build.version`, the source revision, the host editor binary, the
  toolchain and `Build/OneTimeSetupPerformed`. It never runs the editor, a compiler or a project.
- Changed the New game dialog (`GamesWorkspace.cui` + `GamesWorkspacePage.ProjectCreation.cs`):
  - **Engine** is now the first selection. **Unreal Engine 6 — not available** is selected by default,
    with the measured reason shown in the dialog, and **Create game is disabled**.
  - The second entry is **Godot 4.7 — legacy compatibility**, labelled as the legacy route rather
    than the new-work target. Choosing it enables the existing create path.
  - `CreateProjectFromDialogAsync` refuses a UE6 selection before creating any folder or file, so
    pressing Enter in the name field cannot bypass the disabled button or silently create a Godot project.
- No change was made to `NineToOne.V10` foundations, `Verification.cs`, `V10Runtime.cs`, shared CUI,
  the Godot engine bridge or the EPIC UE6 checkout.

### What this does not do

It does **not** create a UE6 project, open a UE6 editor, import an asset into UE6, attach a C# component
to a UE6 entity, render a UE6 viewport, run Verse or Play/Stop on UE6. Those remain blocked by the
missing UE6 editor build. The new code makes that state visible and non-substitutable; it is not a
substitute for them.

## 2. Initial acceptance milestone — step by step

The numbers are the milestone in the role brief. "Legacy baseline" means the existing Godot 4.7.2 mono
path exercised on a private Xvfb (`:96`) with a disposable HOME and data directory. "UE6" means the
required target. A legacy pass is **not** a UE6 pass.

| # | Step | Legacy baseline observed this pass | UE6 target status |
| --- | --- | --- | --- |
| 1 | Launch Games from Home | Start → Continue locally → Apps → Games opened Manage Game. This is the Home/Apps shell; a separate Games Home destination was not verified. | Not verified on UE6. |
| 2 | Create a project | Earlier candidate: created **Meadow Slice** and opened Manage Game > Contents; six matching files: `scripts/Main.cs`, `Hud/main.cui`, `scenes/main.tscn`, `Meadow_Slice.csproj`, `project.9to1game`, `project.godot`, plus `addons/9to1_level_runtime`. New candidate: created **Baseline Slice** with the same files after selecting Godot 4.7. | **Blocked.** UE6 is the default engine entry; Create game is disabled and the dialog states that no UE6 editor exists at the pinned checkout. **Verified 23 Dec** on the rebuilt product with a fresh profile (`h6-03`): the auto-focused Name field accepted `Should Not Exist`, and pressing `Return` kept the dialog open, kept Create game disabled and created no folder (only the empty `Games` directory existed). The status bar reported the refusal and the dialog notice kept the measured reason. Evidence: `evidence/ue6-enter-guard.png`. |
| 3 | Create a scene | Existing path opened `scenes/main.tscn` in the Scene editor tab (`Scene · main`), Entity (2D), Scene Tree and Inspector with the In World lighting choice. This was a scene created by project scaffolding; a second, explicit scene creation was not run this pass. | **Blocked** on no editor. Canonical `.scene` and UE6 staging are not implemented. |
| 4 | Import an asset | Not run this pass. The existing Contents view and Import action are present. | **Blocked**; no UE6 import path. |
| 5 | Create and manipulate an entity | Not run this pass. The scene editor shows the Main entity, Move/Rotate/Scale tools and transform fields (Position, Rotation, Scale). | **Blocked**; Scene Graph authoring in UE6 is not compiled or driven. |
| 6 | Attach a C# component | Not run this pass. The Inspector has Attach C# script and a `scripts/Main.cs` starter on the legacy project. | **Blocked twice**: no UE6 editor, and no C# host against UE6 Scene Graph. |
| 7 | Modify an exposed property | Not run this pass; the Inspector exposes Name, Position, Rotation, Scale and the scene property. | **Blocked**. |
| 8 | Create a CUI button | Not run this pass; `Hud/main.cui` is a starter CUI HUD on the legacy project. | **Blocked**; the shared CUI editor exists in 9to1, but a UE6 viewport/runtime binding does not. |
| 9 | Connect the button to runtime behaviour | Not run this pass. | **Blocked**; no UE6 runtime session. |
| 10 | Save the project | Confirmed for the legacy project: after creating Baseline Slice, `project.9to1game` existed with schema `9to1.game-project`, version 1 and the correct name; the project folder contained the scene, C# script, CUI HUD, Godot project and managed project files. | **Not reached**; no UE6 project is created. |
| 11 | Close and reopen | The legacy project was listed as a saved project after creation. A full close/relaunch/reopen was not performed on this candidate. | **Not reached**. |
| 12 | Enter Play mode | Observed on the earlier candidate: pressing **Run** in the Scene tab started the staged Godot 4.7.2 mono engine as `godot --wid 2097192 … --path …/Meadow Slice res://scenes/main.tscn`; the editor showed **Playing · engine** and the status said the project executes inside Games. The scene viewport was dark, so no game content was claimed as visually verified. | **Blocked**; no UE6 editor or PIE session. |
| 13 | Observe expected behaviour | Not verified. Play reached the Playing state; no authored gameplay was added or observed in this pass. | **Blocked**. |
| 14 | Stop and return to the preserved editing state | Pressing **Stop engine** stopped the game process; an authoring engine process then started for the scene view, and the editor reported Scene runtime ready. Full state equality after Stop was not checked. | **Blocked**. |

### 2.1 Engine selector verification (new code, real product)

Environment: `NINE_TO_ONE_UE6_ROOT=/home/jacob/Documents/GitHub/9to1-games-unreal`, private Xvfb `:96`,
fresh `HOME=/tmp/opencode/games-home4`, `HAVEN_DATA_DIR=/tmp/opencode/games-profile4`.

| Check | Observed | Evidence |
| --- | --- | --- |
| Default engine entry | **Unreal Engine 6 — not available**; Create game disabled; notice names the pinned revision and the missing editor binary. | `evidence/ue6-default-not-available.png` |
| Engine list | Unreal Engine 6 — not available; Godot 4.7 — legacy compatibility. | `evidence/ue6-engine-options.png` |
| UE6 selection | Create game disabled; help says new games target UE6 and that the Godot entry is the legacy route. | `evidence/ue6-selected-create-disabled.png` |
| Godot selection | Create game enabled; notice clears; help labels Godot as legacy compatibility. | `evidence/godot-legacy-selected.png` |
| Create on Godot | **Baseline Slice** created; project files present on disk. | `evidence/legacy-project-contents.png` |
| No UE6 project | After selecting UE6 and pressing Enter in the name field with **Should Not Exist** typed, the Games folder contained only `Baseline Slice`. | same candidate; folder listing in `GAMES-HANDOFF.md` |
| Scene editor and Play (earlier candidate) | Scene tab opened; Play reached **Playing · engine**; Stop ended the game process. | `evidence/legacy-scene-editor.png`, `evidence/legacy-playing.png` |

The scene editor first showed *"Game rendering requires the native X11 host on this build. The declarative
viewport is limited to admitted scene geometry."* after the project opened, before Play was pressed. Play then
started the engine successfully. That message was not investigated in this pass; it is recorded as an
observation, not as a diagnosed defect.

### 2.2 Why the legacy pass is not parity

The legacy route does not satisfy GAMES-UE6-01 or the role's engine requirement: it is Godot, not Unreal
Engine 6; its project entry is `project.godot` with `project.9to1game` as a 9to1 manifest sidecar rather than
the sole canonical project; its C# gameplay is UnrealSharp/Godot, not a UE6 host; and it cannot establish
UE6 rendering, Scene Graph runtime, Verse, editor transactions or packaging. It is retained because it is
the only runnable engine in this environment and because existing compatible projects must remain openable.

## 3. Roadmap

| Step | Work | Exit criterion |
| --- | --- | --- |
| **P0** | Build environment: agree capacity, clear ≥300 GB, complete `Setup.sh` (219.98 GB dependency footprint), build the Linux editor with UBT under a memory guard. | `Engine/Binaries/Linux/UnrealEditor` exists at `8c550612d0b4`, reports UE 6.0.0 and starts on a disposable empty project; no 9to1 code is required for this step. |
| **P1** | UE6 editor extension and local control channel: the `SEAM.md` seam — viewport surface, `UTypedElementSelectionSet`, `GEditor->Trans`/`FScopedTransaction`, `ULevelEditorSubsystem` play/pause/stop, `Editor.UE6` profile; authenticated local IPC; 9to1 CUI host embedding of the native surface. | A disposable map opens in the real editor hosted by a 9to1 CUI container; selection and one undo entry are observed in both; Play/Pause/Stop are driven only through the editor. |
| **P2** | Canonical authoring: `.9to1game` and `.scene` as the sole authored form for new UE6 projects; GFA staging/reconcile/conflict handling; imported mesh/texture/audio as canonical assets; no `project.godot` for new projects. | Create a new project in the product → canonical resources exist → staging is generated → engine edits reconcile or conflict per GFA; original and unsupported content are preserved. |
| **P3** | C# gameplay host on UE6: a 9to1-owned managed host or a supported Epic bridge; component registration, exposed property, lifecycle events and CUI button → runtime handler; TIB-01..06 classification and fail-closed behaviour. | A C# component on an entity changes an exposed property from the Inspector and a CUI button invokes a runtime handler in a real Play session; abort/retry/deferred effects match TIB; no ordinary P/Invoke is claimed transaction-aware. |
| **P4** | Play/Stop isolation and first slice: authored HUD in Play, no transient write-back, Stop returns the same draft; save, close, relaunch, reopen; then the 14 acceptance steps run by QA on Linux x64. | Every row of §2 passes on UE6 with the real editor; ARM64 is tracked separately and not implied. |
| **P5** | Breadth: prefabs and composition, 2D/3D parity, materials, animation, audio, physics, networking, diagnostics/profiling, packaging, Automations Graph, Freefall/Beam/Dulche/Ember integration. | Only after the first slice is verified, one capability at a time, with runnable evidence per target. |

## 4. Immediate next action

P0 cannot start on this shared machine without displacing other workers and exhausting disk. The next
productive action is therefore either (a) agree a dedicated build host with ≥300 GB free, or (b) have the
other workers finish and release capacity, then run the guarded P0 build. P1 and P3 source work cannot be
verified before P0. Product work that does not depend on the engine can continue in parallel: canonical
`.9to1game`/`.scene` codec, GFA staging, graph authoring and the CUI editor surfaces.

The exact dependencies and the machine capacity measurements are in `UE6-ENGINE-QUALIFICATION.md`.

## 5. 23 December update — engine-independent work now implemented

The UE6 editor position is unchanged: no editor binary exists, so **UE6 rows 2–14 remain blocked**.
This pass did not try to make a UE6 claim. It added and exercised the two engine-independent pieces
that do not require the editor.

### 5.1 Canonical `.9to1game` / `.scene` codec and GFA staging — P2/P3 partial

- New `GamesCanonicalProject.cs` (Application) + `GamesCanonicalProjectStore.cs` (Infrastructure):
  version 2 `.9to1game`, `.scene`, entities/components, scalar exposed C# properties, asset import
  and deterministic GFA staging/mapping.
- `tools/games/canonical/GamesCanonicalAcceptance.dll` exercised a fresh disposable project:
  create → add Hangar scene → add Player entity under Root → attach `Spinner` C# component with three
  exposed properties → change `RotationSpeedDegreesPerSecond` to 225 → import a PNG asset →
  reopen all → stage → delete `.9to1/staging/ue6` → stage again → verify.
- Observed (`evidence/canonical-codec-acceptance.txt`):
  `ACCEPTANCE=PASS … scenes=2 entities=2 components=1 assets=1`,
  `regenerationByteIdentical True`, and `verify=ok … sceneEntities=3 assets=1 map=7`.
- The generated `scripts/Spinner.cs` is a plain C# starter; no C# host compiled or ran it.
  No `project.godot`, `.tscn`, `.uproject` or engine-native file was produced.
- **Not done:** the codec is not wired into the Games product UI, `GamesService`, or the UE6
  editor bridge. No engine consumes the staging map. No engine-only reconciliation/conflict flow yet.

### 5.2 UE6 editor bridge — P1 first source slice

- Added a UE6 content plugin `GamesEditorBridge` (Python): per-launch token + `0600` handshake file,
  loopback-only ephemeral TCP server, bounded JSON-lines framing, Slate game-thread dispatch and a
  conservative adapter over real `ULevelEditorSubsystem` methods for `status`, `play`, `stop`, `pause`,
  `resume`, `save`. It does not implement viewport embedding, selection, transactions, Scene Graph
  authoring, C# hosting, project opening, asset import or packaging; those are refused/not advertised.
- Added the real 9to1 C# client `Ue6EditorBridgeClient` and a `bridge` command in the acceptance tool.
- Contract run (`tools/games/ue6-bridge/acceptance.py`) started the real Python server and drove the
  real C# client against a fixture handler: handshake `0600`, wrong token refused, `status` →
  `play` → `status` (playing) → `pause` → `status` (paused) → `resume` → `save` → `stop` → `status`
  (not playing), and an advertised-but-unhandled `selection` command refused with
  `unsupported_command`. Observed `BRIDGE_ACCEPTANCE=PASS`.
- **Not done:** the plugin has not been loaded/run inside a UE6 editor; the adapter calls are
  source-derived and unexecuted. No real UE6 editor/PIE state was observed.

### 5.3 Build

- `Haven.Desktop` Release rebuild after the additions: **0 errors**, 1 pre-existing warning.
- `GamesCanonicalAcceptance` Release build: **0 errors**, 1 pre-existing warning.
- Python `py_compile` for the plugin modules: passed.
- This is still **not** UE6 editor verification. P0 remains the dependency for the 14-step UE6 slice.

The details are in `CANONICAL-PROJECT-FORMAT.md` and `UE6-EDITOR-BRIDGE.md`.

### 5.4 Enter-gate verification in the real product (23 December)

Rebuilt product, fresh profile on Xvfb `:95`, `NINE_TO_ONE_UE6_ROOT` set to the UE6 checkout:
Continue locally → Apps → Games → New game project → the auto-focused Name field accepted
`Should Not Exist` → `Return`. Observed: dialog stayed open, `Create game` remained disabled, the
status bar showed the short refusal and the dialog notice kept the full measured reason, and no folder
was created under `<fresh HOME>/Documents/9to1/Games`. Evidence: `evidence/ue6-enter-guard.png`.
This closes the previously unverified Enter path for the gating change; it does not change the UE6
milestone status.

## 6. 23 December (second pass) — canonical codec wired into the Games UI; C# host contract

The UE6 editor position is unchanged: **no editor binary; UE6 Play/editor steps remain blocked.** The
canonical project/staging codec and a fail-closed C# host contract are now usable on the 9to1 side.

### 6.1 What the UI now actually does

- New game defaults to **Unreal Engine 6 — canonical only (editor not built)** and **Create game** is
  enabled for the canonical path. It creates `project.9to1game` v2, `scenes/main.scene`, stages
  `.9to1/staging/ue6/stage.json` + `mapping.json` and shows a **UE6 canonical project** panel in the
  Projects view. It does not call the Godot scaffold.
- The panel's **Add entity**, **Attach C# component**, **Stage again** and **Close** actions are wired
  to the canonical store. In the real rebuilt product on fresh Xvfb `:94`: created `Canonical Slice`;
  added `Entity 2`; attached `Spinner` (`scripts/Spinner.cs`, three scalar properties) to `Root`;
  restaged to 4 map rows (scene, 2 entities, 1 component); closed the panel without deleting files.
  Only the canonical and derived files existed; no `.godot`, `.tscn`, `.uproject` or engine file.
- Evidence: `evidence/canonical-dialog.png`, `evidence/canonical-ui-created.png`,
  `evidence/canonical-ui-entity-component-staged.png`, `evidence/canonical-ui-closed.png`.
- The interaction found and fixed two real defects: missing `TextBlock` mounts for the canonical text
  controls (`KeyNotFoundException` closed the window), and cross-thread UI updates caused by
  `ConfigureAwait(false)` in the page's awaits. The final run had no crash and no cross-thread notice.

### 6.2 C# gameplay host contract — TIB-01..06 fail-closed

- New `GamesCsharpHostContract.cs`: versioned interop manifest; declared-symbol check; attempt-local
  handles; engine-write refusal; deferred-effect records (Abort → Discarded; unconfirmed Commit →
  Uncertain; nothing dispatched); all six TIB-06 refusal codes.
- Production bridge is `UnsupportedGameEngineTransactionalBridge`; `BridgeQualified=false`; manifest is
  intentionally empty. `tib` acceptance exercised every refusal code:
  `TIB_ACCEPTANCE=PASS codes=UnclassifiedSymbol,IllegalPhase,EscapedHandle,UnqualifiedWrite,DeferredEffectUncertain,ToolchainIncompatible bridgeQualified=false dispatched=0 scope=contract-fail-closed-not-verse-runtime`.
- Evidence: `evidence/tib-01-06-fail-closed.txt`; details: `CSHARP-HOST-TIB-CONTRACT.md`.

### 6.3 Milestone steps — updated truth

| # | Step | Now |
| --- | --- | --- |
| 1 | Launch Games from Home | Apps → Games observed in the real product; no separate Games Home destination. |
| 2 | Create a project | **UE6 canonical project created through the real New game dialog** (name/destination validation, canonical files, staging). It is not opened in an editor. |
| 3 | Create a scene | A main scene is created with the project; adding another scene is CLI-only, not in the UI. |
| 4 | Import an asset | CLI-only in the canonical store; not wired to the UI. |
| 5 | Create and manipulate an entity | **Add entity** works in the UI on the canonical model; no viewport/gizmo manipulation and no UE6 entity. |
| 6 | Attach a C# component | **Attach C# component** writes canonical component data and a C# source starter; it is not compiled, instantiated or run on UE6. |
| 7 | Modify an exposed property | CLI-only; the UI shows the properties but has no property editor yet. |
| 8 | Create a CUI button | The panel buttons are 9to1 UI, not an authored CUI HUD button for the project. Not done. |
| 9 | Connect the button to runtime behaviour | Not done; the TIB contract has no real runtime. |
| 10 | Save the project | Confirmed on disk for the canonical project and each UI action. |
| 11 | Close and reopen | Panel Close keeps files; CLI reopen verified. The app does not restore/list canonical projects on relaunch. |
| 12 | Enter Play mode | **Blocked** (no UE6 editor). |
| 13 | Observe expected behaviour | **Blocked** (no UE6 runtime). |
| 14 | Stop and return to preserved state | **Blocked** (no UE6 runtime). |

The C# contract is not wired into the panel or Play; it is a testable fail-closed boundary. The next
UI step is canonical project discovery/listing and a property editor; the next engine step is still the
P0 UE6 editor build.

## 7. 23 December (third pass) — canonical listing/relaunch and property editor

Still **no UE6 editor binary**; UE6 Play/editor steps remain blocked. The canonical UI now covers
discovery/listing across relaunch and property editing.

| # | Step | Now |
| --- | --- | --- |
| 2 | Create a project | UE6 canonical project created in the real dialog, listed and staged. Still no editor open. |
| 3 | Create a scene | Main scene auto-created; adding another scene is CLI-only. |
| 4 | Import an asset | CLI-only; not in the UI. |
| 5 | Create and manipulate an entity | Add entity works on the canonical model; no viewport/gizmo or UE6 entity. |
| 6 | Attach a C# component | Writes canonical component + `scripts/Spinner.cs`; no compile/instantiate/run. |
| 7 | Modify an exposed property | **Verified in the UI**: selected `Root · Spinner.RotationSpeedDegreesPerSecond`, changed 180 → 225, Set value wrote 225 and restaged (digest `7f75bf41e30b`). |
| 8 | Create a CUI button | The panel buttons are 9to1 UI, not an authored game CUI HUD button. Not done. |
| 9 | Connect the button to runtime behaviour | Not done; TIB boundary check is fail-closed only. |
| 10 | Save the project | Confirmed after property edit; scene contains 225. |
| 11 | Close and reopen | **Verified in the UI**: relaunch with the panel open reopened the last project; Close kept the listing with `CanonicalRoot=None`; relaunch showed the list without the panel; choosing the list item reopened the project with 225 preserved. |
| 12 | Enter Play mode | **Blocked** (no UE6 editor). |
| 13 | Observe expected behaviour | **Blocked**. |
| 14 | Stop and return to preserved state | **Blocked**. |

Evidence: `evidence/canonical-property-editor-225.png`,
`evidence/canonical-relaunch-reopened.png`,
`evidence/canonical-list-after-close-relaunch.png`,
`evidence/canonical-list-open-reopened.png`, `evidence/canonical-tib-check.png`,
`evidence/canonical-ui-relaunch-property.txt`.

A real defect found during property editing was fixed: focus-change `Present()` was overwriting the
typed value with 180; the field now updates only when the selected property object changes. The rebuilt
product stored 225.

Still not delivered: UE6 editor/engine entity, C# compilation/execution, authored CUI HUD button and
runtime connection, Play/Stop, asset import in UI, canonical project search/rename and an engine consumer
of staging. P0 UE6 editor build remains the gate.

## 8. 23 December (fourth pass) — asset import and refusal paths

The UI now has a verified canonical asset import and both previously unexercised refusal paths.

| # | Step | Now |
| --- | --- | --- |
| 4 | Import an asset | **Verified in the UI**: imported `/tmp/opencode/asset-fixture.png` via the panel's **Import asset**. Project recorded `assets/asset-fixture.png`, kind `texture`, sha256 `02cbe4457a…b7`; file hash matched; panel showed `assets 1`; staging map gained an `asset` row. Original file retained; no engine import. |
| 7 | Modify an exposed property | Verified earlier (`180 → 225`) and **invalid `[1]` refused**: error explains scalar-only values; scene stayed 180 and digest stayed `5ac3b86b8ea4`. |
| 2/11 | Listing/relaunch | Malformed v2 `Broken Canonical` was listed as unreadable, did not crash or replace the valid panel, and selecting it showed its error. |

Evidence: `evidence/canonical-asset-import.png`,
`evidence/canonical-invalid-property-refused.png`,
`evidence/canonical-malformed-v2-listed.png`,
`evidence/canonical-malformed-v2-selected.png`,
`evidence/canonical-ui-asset-and-refusals.txt`.

Still not delivered: authored CUI HUD button and runtime connection, C# compilation/execution, engine asset
import, Scene editor view of `.scene`, and UE6 Play/Stop (blocked: no editor binary). P0 UE6 build remains
the engine gate.

## 9. 23 December (fifth pass) — authored CUI HUD button, event wiring and 9to1 C# host

| # | Step | Now |
| --- | --- | --- |
| 8 | Create a CUI button | **Canonical HUD button created in the UI**: `Add HUD button` writes `ui/main.cui` with Button `spin` (Content `Spin`), adds a `cui` component and the UI asset to the project. It is **not rendered** by the shared CUI runtime yet. |
| 9 | Connect the button to runtime behaviour | **Explicit wiring + real 9to1 C# host**: `spin.Clicked -> ButtonHandler.OnSpinClicked` is validated and `Click HUD button` sends that event through the contract to the in-process Roslyn host, which compiles `scripts/ButtonHandler.cs`, invokes `OnSpinClicked` and shows `ClickCount = 1, LastAction = Spin clicked` (`transactional=false`). No UE6 engine state, rendered HUD pointer click or Verse transaction was involved. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked** (no UE6 editor binary). |

The panel now has a canonical HUD button and a working 9to1 C# event path, but the shared CUI HUD is
not displayed and no engine/rendered game session exists. P0 UE6 build remains the gate.


## 10. 23 December (sixth pass) — authored CUI HUD rendered; real pointer click; error paths

| # | Step | Now |
| --- | --- | --- |
| 8 | Create a CUI button | **Created and now rendered by the shared CUI runtime**: `ui/main.cui` with Button `spin` (Content `Spin`) loads through `CuiControlLoader.LoadMarkup` into the canonical panel preview; `Hud Render` title and `Spin` button are visible. Verified on the rebuilt product after relaunch. |
| 9 | Connect the button to runtime behaviour | **Real pointer click on the rendered CUI Spin button**: `xdotool` click at the rendered button fires its own `Click` event -> `ClickCanonicalHudAsync(pressedRenderedButton: true)` -> host wiring contract `spin.Clicked` -> `ButtonHandler.OnSpinClicked` in the ordinary 9to1 C# host. Notice: `Rendered HUD button clicked. … ClickCount = 1, LastAction = Spin clicked. No UE6 engine state was touched.` (`transactional=false`). |
| 8/9 errors | Refusals | Invalid CUI XML shows the CUI/XML diagnostic, hides the preview and disables Click HUD; removing `ui/main.cui` keeps the app alive and reports the missing file on reopen; removing the UI manifest entry shows `ui_not_listed`, hides the preview and disables Click HUD. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked** (no UE6 editor binary). |

The 9to1 panel now renders the authored CUI HUD and executes a click on the rendered 9to1 button
through its 9to1 C# host, but there is still no UE6 editor, engine Scene Graph, Play/Stop or Verse
runtime, and the C# host is fresh-per-click and non-transactional. P0 UE6 build remains the gate.


## 11. 23 December (seventh pass) — persistent 9to1 C# host session; two rendered pointer clicks

| # | Step | Now |
| --- | --- | --- |
| 8 | Create a CUI button | Unchanged: authored `ui/main.cui` renders through the shared CUI runtime in the canonical panel. |
| 9 | Connect the button to runtime behaviour | **Persistent session + two real pointer clicks**: `GamesCsharpComponentHost.StartSession` compiles/loads/instantiates one `ButtonHandler` and applies canonical properties once; `GamesCsharpComponentSession.Invoke` reuses that instance and `Dispose` unloads the collectible ALC. Two real pointer clicks on the rendered Spin button produced `session invocation 1: ClickCount = 1` then `session invocation 2: ClickCount = 2`, both `LastAction = Spin clicked`, `transactional=false`. The session is released on open/Close/render/act/dispose and on host error. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked** (no UE6 editor binary). |

The 9to1 side now has a rendered canonical CUI HUD and a persistent, non-transactional in-process C#
host session whose component state survives consecutive HUD clicks. It is still not UE6: no editor,
Scene Graph entity/render, Play/Stop, Verse transaction, multi-component/event runtime, lifecycle
callbacks or state persistence across relaunch. P0 UE6 build remains the gate.


## 12. 23 December (eighth pass) — multi-component event dispatch and lifecycle

| # | Step | Now |
| --- | --- | --- |
| 8 | Create a CUI button | The shared CUI runtime renders every wired button in the first authored CUI HUD asset (e.g. `spin` and `reset`); multiple CUI assets are validated but only the first is placed in the preview. |
| 9 | Connect the button to runtime behaviour | **Multi-component dispatch**: two CUI Buttons dispatch to two distinct C# components (`ButtonHandler.OnSpinClicked` and `ResetHandler.OnResetClicked`), each with its own persistent session. Real UI pointer clicks showed `ButtonHandler` invocation 1/2 (`ClickCount` 1/2) independently of `ResetHandler` invocation 1/2 (`ResetCount` 1/2). |
| 9 lifecycle | Host lifecycle | Declared `OnReady` runs once when a session starts (`ReadyCount = 1` across repeated clicks); declared `OnExit` runs once on release (`ExitCount = 1`, `LastAction = "Exited"` in CLI `hud-dispatch`). Missing `OnReady` refuses session start (`method_missing`); missing `OnExit` is recorded as an exit error and unload still happens; duplicate button events are refused (`duplicate_binding`). These are ordinary 9to1 host lifecycle calls, not UE6 callbacks. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked.** UE6 checkout rechecked: disk 316 GB free, but no `UnrealEditor` binary, 31 GiB RAM with ~20 GiB available and swap ~3.9/4 GiB full alongside other workers; no Setup/UBT started. |

The 9to1 side now has rendered CUI buttons dispatching to multiple persistent C# component sessions with
`OnReady`/`OnExit` lifecycle calls. It is still not UE6: no editor, Scene Graph entity/render,
Play/Stop, Verse transaction, multi-UI-asset preview stacking, state persistence across relaunch or
packaging. P0 UE6 build remains the gate and needs a dedicated host with enough RAM/headroom.


## 13. 23 December (ninth pass) — every listed CUI HUD asset rendered

| # | Step | Now |
| --- | --- | --- |
| 8 | Create a CUI button | `GetHudAssetsAsync` reads/validates every UI entry listed in `project.9to1game`; `RenderCanonicalHudAsync` loads one `CuiControlLoader` per asset and stacks every rendered root in the preview. Two-UI fixture rendered `Main Hud` + `Spin` and `Second Hud` + `Reset`; malformed second asset fails closed naming `ui/secondary.cui`. |
| 9 | Connect the button to runtime behaviour | Buttons in both rendered roots dispatch to their bound components with independent persistent sessions: real pointer clicks showed `ButtonHandler` session 1/2 (`ClickCount` 1/2) and `ResetHandler` session 1/2 (`ResetCount` 1/2), each `ReadyCount = 1`; no counters crossed between components. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked**: no UE6 editor binary, no Play/Stop or Scene Graph render. Disk rechecked at 316 GB free, but host RAM/swap headroom is insufficient and other workers are active; no UE6 Setup/UBT started. |

The 9to1 side now renders every listed CUI HUD asset and dispatches buttons from each rendered root to
its bound C# component session. It is still not UE6: no editor, Play/Stop, engine Scene Graph/render,
Verse transaction, TIB-qualified bridge, packaging or state persistence across relaunch. P0 UE6 build
remains the gate.


## 14. 23 December (tenth pass) — runtime C# component state across relaunch

| # | Step | Now |
| --- | --- | --- |
| 9 state | Runtime component state | Public scalar component values are saved under the profile-owned `Games/RuntimeState/<projectId>/<componentId>.json`, separate from canonical project/staging files, and restored before `OnReady` on relaunch when the script SHA-256 and canonical exposed-property hash still match. Verified CLI: `ClickCount 1` then `2` (`restored=true`); lifecycle/multi fixture restored `ReadyCount`/`ExitCount` values and ended with `ReadyCount 2`/`ExitCount 2`. Real UI across app relaunch showed `stateRestored=true`, `ClickCount = 2`, unchanged digest. |
| 9 errors | State refusal | Corrupt state fails closed with `state_invalid`; script/canonical-property edits make saved state stale (ignored, fresh start) so canonical edits never apply old runtime values. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked**: no UE6 editor binary, Play/Stop, Scene Graph render or UE6 SaveGame/engine state. |

The 9to1 side now keeps ordinary profile-local runtime C# state across relaunch while preserving
canonical files and staging truth. It is still not UE6: no editor, Play/Stop, engine Scene Graph/render,
Verse transaction, TIB-qualified bridge or packaging. P0 UE6 build remains the gate.


## 15. 23 December (eleventh pass) — real UI state recovery and visible Reset runtime state

| # | Step | Now |
| --- | --- | --- |
| 9 state | Real UI recovery | Corrupt profile state showed `The saved C# component state is not valid JSON: …` in the real panel with the process alive; the new visible **Reset runtime state** button removed the 1 saved state file, left canonical files/staging unchanged, and the next rendered Spin click started fresh (`stateRestored=false, stateStale=false, ClickCount = 1`). A script edit made saved state stale in the real UI (`stateRestored=false, stateStale=true, ClickCount = 1` fresh). |
| 9 CLI | Reset/stale | `hud-state` reports `stale=true` after script edits; `hud-state-reset` removes project RuntimeState files (`removed=1`) without touching canonical/staging files. |
| 12–14 | Play / observe / stop on UE6 | **Still blocked**: no UE6 editor binary, Play/Stop, Scene Graph render or UE6 SaveGame/engine state. |

The 9to1 side now has saved runtime component state with visible recovery from corrupt/stale state in
the real Games UI. It is still not UE6: no editor, Play/Stop, engine Scene Graph/render, Verse
transaction, TIB-qualified bridge or packaging. P0 UE6 build remains the gate.


## 16. 23 December (twelfth pass) — 9to1 canonical scene-graph data preview

| # | Step | Now |
| --- | --- | --- |
| 3/5 | Scene graph data preview | The canonical panel renders the main scene as a read-only 9to1 data preview: entity boxes show name, `Component:type` list and x/y/z position, parent-child links are drawn as lines; 2D maps X/Y, 3D maps X/Z. Shared-position entities are offset side by side and wrap at 4 per row with amber borders and `shared N/M` markers; vertical levels become ordered row bands and the canvas height grows as needed (panel scrolls). Real UI verified on `Two Ui` (Root/Entity 3 at 0,0,0 side by side shared 1/2, 2/2; Counter at 1,0,0), `Three D` (3d, 4 entities: HighZ/Twin at 0,5,4 top-left shared 1/2, 2/2; LateralX 3,0,1 right; Root 0,0,0 bottom; note `positions mapped X/Z`; canvas 252px) and `Shared Five` (5 entities all at 0,0,0: 4 in row 1, Child4 shared 5/5 in row 2, all visible; note `wrap side by side at 4 per row`). Empty scenes show explicit empty state. |
| 6/7 | Scene editor / engine render | **Still blocked**: this is not a UE6 viewport, material/lighting/camera render, engine Scene Graph object, editor or Play session. No UE6 editor binary; build gated on dedicated host with RAM/swap headroom. |

The 9to1 side now previews canonical scene-graph data (hierarchy, transforms, components, parent links)
and updates after canonical edits. The full UE6 Games objective still requires the real UE6 editor,
Scene Graph runtime/render, Play/Stop, Verse/TIB-qualified bridge and packaging.


## 17. 23 December (thirteenth pass) — canonical entity position editing

| # | Step | Now |
| --- | --- | --- |
| 5 edit | Transform position editing | **Store/CLI:** `SetEntityPositionAsync` / `set-position <projectRoot> <scenePath> <entityId> <x> <y> <z>` validates finite ±1,000,000, writes the canonical `.scene` atomically and returns the updated entity. **UI:** **Entity transform position** lists main-scene entities, fills X/Y/Z on selection, **Set position** writes the `.scene`, restages and refreshes the list, inputs and preview. Verified on `Position UI`: Child 0,0,0 -> 2,1,0 wrote `[2,1,0]` to `scenes/main.scene`, changed digest 735597165944 -> 062c64724f5a, moved Child to top-right in the preview while Root stayed bottom-left, and removed the shared-position amber state/note. `NaN` was refused with the `.scene`/preview unchanged. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 canonical editing + data preview only; no UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom; no Setup/UBT was started. |

The 9to1 side now edits entity transform positions in canonical `.scene` files and reflects them in the
scene preview and staging. Rotation/scale editing is not added yet. The full UE6 objective still requires
the real UE6 editor, Play/Stop, engine Scene Graph runtime/render, Verse/TIB-qualified bridge and
packaging.


## 18. 23 December (fourteenth pass) — canonical rotation and scale editing

| # | Step | Now |
| --- | --- | --- |
| 5 edit | Full transform editing | Store/CLI: `SetEntityRotationAsync`/`set-rotation` and `SetEntityScaleAsync`/`set-scale` validate finite ±1,000,000, atomically write only their vector to the canonical `.scene` and preserve the other vectors. UI: **Entity transform** shows Position / Rotation / Scale rows with Set buttons and a note with all vectors. Verified on `Position UI`: Child pos 2/1/0, rot 0/0/0, scale 1/1/1 -> Set rotation Y=90 Z=15 -> rot [0,90,15]; Set scale 2/0.5/3 -> scale [2,0.5,3]; position/rotation preserved; digest restaged (`fcce5cbac84a…`); `NaN` rotation refused with file/digest/preview unchanged. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 canonical editing + data preview only; the preview maps position only (not rotation/scale rendering). No UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 side now edits full canonical transform position, rotation and scale with validation,
atomic `.scene` writes and UI refresh. The full UE6 objective still requires the real UE6 editor,
Play/Stop, engine Scene Graph runtime/render, Verse/TIB-qualified bridge and packaging.


## 19. 23 December (fifteenth pass) — preview markers for rotation and scale

| # | Step | Now |
| --- | --- | --- |
| 5/8 preview | Rotation/scale visualization | Preview entity boxes now include `r rx ry rz · s sx sy sz` and a transform marker bar (ScaleTransform clamped 0.35..2.25 then RotateTransform at centre). 2D marker shows Z rotation and X/Y scale; 3D shows Y yaw and X/Z scale; root/child/shared colours blue/slate/amber. Real UI verified on `Position UI`: rotation [0,90,15] + scale [2,0.5,3] drew a wide thin 15° marker; editing Rotation Z to 90 refreshed to vertical; editing Scale X/Y to 1.5/1.5 refreshed to shorter/thicker vertical; `.scene`, node text, inputs and note all refreshed while position/rotation were preserved. |
| 6/7 | Scene editor / engine render | **Still blocked**: markers are illustrative 2D indicators (2D shows Z rotation/X-Y scale, 3D shows Y rotation/X-Z scale; other components are data only). No UE6 editor, Play/Stop, engine Scene Graph runtime/render, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 scene preview now reflects canonical position, rotation and scale changes as a data preview.
The full UE6 Games objective still requires the real UE6 editor, Play/Stop, engine Scene Graph
runtime/render, Verse/TIB-qualified bridge and packaging.


## 20. 23 December (sixteenth pass) — 3D marker axes and 3D shared wrapping verified

| # | Step | Now |
| --- | --- | --- |
| 5/8 preview | 3D marker + wrapping | Real UI verified on `Three D Wrap` (7 entities, 6 links): Shared1..4 at (0,5,4) wrap in row 1 shared 1/5..4/5 and Shared5 in row 2 shared 5/5 (Y ignored in X/Z mapping); Yawed at (4,0,2) with rotation [10,60,20] and scale [2,1,0.5] drew a wide thin marker rotated 60°, proving 3D marker uses Y yaw and X/Z scale. UI edits Rotation Y 60→0 and Scale X/Z 2/0.5→1/1.5 refreshed the marker and `.scene` while preserving position/rotation; note reports `marker rotation Y / scale X,Z`. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 data preview only; no UE6 editor binary, Play/Stop, engine Scene Graph runtime object/render, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 scene preview now reflects both 2D (Z rotation / X-Y scale) and 3D (Y yaw / X-Z scale)
canonical rotation/scale changes and wraps large shared groups in both dimensions. The full UE6 objective
still requires the real UE6 editor, Play/Stop, engine Scene Graph runtime/render, Verse/TIB-qualified
bridge and packaging.


## 21. 23 December (seventeenth pass) — 3D UI edit refresh re-verified; UE6 gate rechecked

- In the real UI on `Three D Wrap`, selected Yawed, changed Rotation Y 60→0 and clicked Set rotation:
  `.scene` read immediately showed rotation [10,0,20] with scale [2,1,0.5] preserved and the preview marker
  refreshed from 60° diagonal to horizontal thin. Then changed Scale X/Z 2/0.5→1/1.5 and clicked Set scale:
  `.scene` read showed scale [1,1,1.5] with rotation/position preserved and the marker refreshed to
  shorter/thicker horizontal; Shared1..5 wrapping and Root unchanged. Evidence:
  `evidence/canonical-preview-3d-edit-initial.png`,
  `evidence/canonical-preview-3d-edit-rotation-y0.png`,
  `evidence/canonical-preview-3d-edit-scale-xz.png`,
  `evidence/canonical-scene-preview-3d-ui-edit-refresh.txt`.
- UE6 readiness rechecked: no `UnrealEditor` binary (only EpicClang, UnrealBuildAccelerator, WhyInclude);
  disk 315 GB free; RAM 22 GiB available but swap 3.9/4 GiB used and other workers active. No Setup/UBT
  started; build/launch/Play remains gated on a dedicated host with RAM/swap headroom.


## 22. 23 December (eighteenth pass) — multi-scene selection, preview and editing

| # | Step | Now |
| --- | --- | --- |
| 5 edit | Multi-scene editing | Panel **Scene** selector switches preview, note and Entity transform list among all project scenes (Main default); Add entity/Attach C# target the selected scene; C# property details carry ScenePath so Set value writes the right scene. CLI `scenes` lists scenes. Real UI verified on `Multi Scene` (Main + Hangar): switched to Hangar, edited HangarChild to position [2,1,0], rotation [0,0,90], scale [1.5,1.5,1]; only `scenes/hangar.scene` changed, `scenes/main.scene` unchanged, preview refreshed from 45°/1.5×0.5 to vertical/thicker; switching back showed Main unchanged. Verify digest `38e7b3585a36…`. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 canonical multi-scene editing + data preview only; no UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 side now previews and edits entities/transforms in any canonical scene independently.
The full UE6 objective still requires the real UE6 editor, Play/Stop, engine Scene Graph runtime/render,
Verse/TIB-qualified bridge and packaging.


## 23. 23 December (nineteenth pass) — canonical Scene Tree rename and reparent

| # | Step | Now |
| --- | --- | --- |
| 5 tree | Rename/reparent with stable IDs | Store `SetEntityNameAsync`/`SetEntityParentAsync` validate names (unique in scene), same-scene parents, self-parent and cycles, atomically write only the scene and preserve id/parent/transform/components. CLI `entities`/`rename-entity`/`reparent-entity`; panel **Entity hierarchy** name field + Rename entity, parent selector + Set parent, note with id/parent. Real UI verified on `Tree UI`: B→Named B (id d18bddf6… preserved, Spinner component + transform preserved), C reparented under Named B (id 3aa841cf… preserved), cycle and duplicate-name attempts refused with precise messages and file unchanged, close/reopen persisted state, Other scene unchanged. Final verify digest `f271ef510816…`. |
| 6/7 | Scene editor / engine render | **Still blocked**: canonical data workflow only; no UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 side now supports canonical Scene Tree rename/reparent with stable IDs and validation. The full
UE6 objective still requires the real UE6 editor, Play/Stop, engine Scene Graph runtime/render,
Verse/TIB-qualified bridge and packaging.


## 24. 23 December (twentieth pass) — component inspector removal

| # | Step | Now |
| --- | --- | --- |
| 5 inspector | Remove component with stable IDs | Store `RemoveComponentAsync` removes one component from its entity, preserving entity id/name/parent/transform and other components, validating the scene and writing only that scene atomically; HUD-referenced components are refused with a clear error. CLI `remove-component`; panel **Components on selected entity** list + Remove component + note. Real UI verified on `Inspector UI`: removed Spinner (id 54da739b…) from Widget (id 112d14ec…), leaving Mover (id b5f5d7ff…) and Speed=4 plus Widget transform/parent; list/properties/preview refreshed; close/reopen persisted. On `Inspector Hud`, removing HUD-bound ButtonHandler showed `Component ButtonHandler is referenced by HUD Hud wiring; remove the HUD binding or HUD component before removing it.` and left the scene unchanged. Final Inspector UI digest `5bf1cd2a8bdb…`. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 canonical data workflow only; no UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The 9to1 component inspector now lists and removes components with stable entity IDs, validation and
persistence. The full UE6 objective still requires the real UE6 editor, Play/Stop, engine Scene Graph
runtime/render, Verse/TIB-qualified bridge and packaging.


## 25. 23 December (twenty-first pass) — generic component authoring in the shared inspector

| # | Step | Now |
| --- | --- | --- |
| 6 component authoring | Add a supported component to the selected entity | Store `AddComponentAsync` adds one registered `csharp` or `cui` component with a fresh stable id, validated type/name/reference, atomic write of only that `.scene`, preserving entity id/name/parent/transform/other components and leaving other entities/scenes untouched; CUI references must be existing listed valid UI assets; C# references reuse an existing script or create the canonical starter; unknown types/duplicate names/invalid names/unsafe paths/unlisted UI refused. CLI `add-component`; panel **Add component to selected entity** with registered type selector, name, reference, Add component and live note. Real UI verified on `Add Component UI`: added `Ticker` (id `8bca1ab9…`, starter script created) and `OverlayHud` (id `ee1565c0…`, `ui/main.cui`); duplicate/invalid-name/unlisted-UI refusals showed exact messages with files unchanged; close/reopen persisted; final digest `c732cefbaff3…`; other scene hash unchanged. |
| 6/7 | Scene editor / engine render | **Still blocked**: 9to1 canonical data workflow only; no UE6 editor, engine Scene Graph runtime object, viewport/render, Play/Stop, Verse/TIB bridge or packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom. |

The shared inspector now supports adding registered purposeful components (csharp and cui) to the
selected entity with stable identity, validated references and atomic persistence. The full UE6
objective still requires the real UE6 editor, Play/Stop, engine Scene Graph runtime/render,
Verse/TIB-qualified bridge and packaging.


## 26. 23 December (priority update) — Unreal-powered vertical slice; dedicated host handoff

The objective priority is now the working Unreal-powered 9to1 Games scene. The canonical authoring
work through `f8472c44b` remains engine-independent progress; the 14-step UE6 acceptance is still
**not met** and no UE6 editor/Play claim is made.

- **P0 build viability rechecked read-only:** source at `8c550612d0b46732436a612bab768486ff220838`,
  252,273 tracked files, `UnrealEditor` absent, `OneTimeSetupPerformed`/SDK absent. VM has 31.3 GiB
  RAM (minimum 64), 4.0 GiB swap (3.8 used, minimum 32), VMware SVGA II GPU (`0x15ad`, no hardware
  Vulkan), 311.9 GiB free disk; shared host with other workers active. `tools/games/ue6/preflight.py
  --stage host` reports `PREFLIGHT=FAIL failed=4 warnings=3`. No Setup.sh/UBT/download started.
- **Dependency footprint corrected:** 131,600 files / 86,952 blobs = 91.33 GB unpacked, 34.30 GB
  compressed pack downloads, 125.63 GB peak with cache (earlier 219.98 GB double-counted overlapping
  manifest sizes).
- **Delegation:** no remote/physical-host interface or credentials exist in this environment; no
  host access or bypass attempted. Request `R-0027` filed to Compute (`gemini-compute`), with
  `platform-engineering` and `qa-engineering` notified; precise host spec, commands, expected
  outputs and receipt are in `UE6-DEDICATED-HOST-HANDOFF.md`.
- **Next gate:** an authorised dedicated physical Linux host with ≥64 GiB RAM, ≥32 GiB free swap,
  ≥300–500 GiB free disk and a hardware GPU/Vulkan display runs the handoff (P0 build + empty
  project launch, then P1 bridge status/play/stop). Until then P1 source work cannot be verified and
  P2–P4 engine sync, viewport, C# host and Play/Stop remain blocked.
