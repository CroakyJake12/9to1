# Games / Unreal Engineer handoff — 22 December 2026

**Role:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/games-unreal-20261222`  
**Branch:** `games/unreal-20261222`, base `832e484bc760d383faaca9cdf96e4e82536f9125`  
**Implementation commit:** `39d3058c5` — *Games: qualify UE6 source and gate new games truthfully*  
(The main checkout advanced to `13edda9d8` while this work was in progress; this branch was not rebased.)

Read `UE6-ENGINE-QUALIFICATION.md` for the engine facts and `GAMES-VERTICAL-SLICE.md` for the
14-step status. Both are committed next to this file. This handoff adds the QA runnable checks,
the environment hazards and the next dependency.

## 1. What changed, compiled, ran and is independently verified

| Question | Answer |
| --- | --- |
| Changed | `Haven.Application/Games/GameEngineFoundation.cs` (new), `Haven.Infrastructure/Games/Ue6EngineProbe.cs` (new), `Haven.Desktop/Views/Pages/Games/GamesWorkspace.cui`, `GamesWorkspacePage.cs`, `GamesWorkspacePage.ProjectCreation.cs`. No change to `NineToOne.V10`, `Verification.cs`, `V10Runtime.cs`, shared CUI, the Godot bridge or any engine tree. |
| Compiled | `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4` — **Build succeeded, 0 errors**, 1 pre-existing WebRtcVadSharp native-DLL warning. |
| Ran | The native product (`dotnet Haven.dll`, Release) on a private Xvfb `:96` with fresh HOME/data; engine selected and New game dialog driven by real clicks/keys. Earlier candidate also ran the legacy Godot engine (`4.7.2.stable.mono.official.ed1daf0bf`) embedded with `--wid`. |
| Passed (observed) | Engine selector shows UE6 first with the measured unavailability reason and disables Create; Godot legacy selection enables Create; legacy project **Baseline Slice** created with its files; earlier **Meadow Slice** created; legacy Play reached **Playing · engine**. |
| Not verified | Any UE6 editor or Play behaviour; no UE6 engine build; no UE6 project creation; no C# component on a UE6 entity; no Verse transaction qualification; no ARM64 or Windows result. |
| Independent verification | **None yet.** This is a lead-run, interaction-based check; QA has not accepted it. |

The app was run with `NINE_TO_ONE_UE6_ROOT=/home/jacob/Documents/GitHub/9to1-games-unreal`.
It displayed:

> Unreal Engine 6.0.0 (UE6) source is present at …/9to1-games-unreal. The source is at the pinned
> revision 8c550612d0b4; no editor binary exists at …/Engine/Binaries/Linux/UnrealEditor. The engine
> dependency setup and Linux toolchain are absent (Engine/Build/OneTimeSetupPerformed is missing), so
> the editor, Verse compilation and Play are unavailable.

With the variable unset, the same entry says no UE6 source root is configured. Both are honest
unavailable states. The revision and binary checks are read-only file reads.

## 2. Runnable QA acceptance for this candidate

### 2.1 Build and launch (no destructive environment changes)

```bash
WT=/home/jacob/Documents/GitHub/9to1-worktrees/games-unreal-20261222
BIN="$WT/9to1 Workspace/shared/src/Haven.Desktop/bin/x64/Release/net10.0"
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH

# Optional rebuild. The built candidate already exists in $BIN.
# Fresh worktrees must initialise framework/CUI/vendor/Avalonia/external/Avalonia.DBus and XamlX
# first (git submodule update --init ...), or the vendored Avalonia build fails in XamlX types.
dotnet build "$WT/9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4

# Use a FREE display. Check `ls /tmp/.X11-unix/` first; do not reuse :97/:98.
Xvfb :96 -screen 0 1440x920x24 -nolisten tcp -ac &      # use the Xvfb found in
#   ~/.local/state/9to1-reconverge-20261130/test-display/extracted/usr/bin/Xvfb
export DISPLAY=:96
rm -rf /tmp/opencode/games-qa-home /tmp/opencode/games-qa-profile
mkdir -p /tmp/opencode/games-qa-home /tmp/opencode/games-qa-profile
cd "$BIN"
HOME=/tmp/opencode/games-qa-home HAVEN_DATA_DIR=/tmp/opencode/games-qa-profile \
  NINE_TO_ONE_UE6_ROOT=/home/jacob/Documents/GitHub/9to1-games-unreal \
  DOTNET_ROOT=$HOME/.dotnet10 DOTNET_gcServer=0 dotnet Haven.dll > /tmp/opencode/games-qa.log 2>&1 &
echo $! > /tmp/opencode/games-qa.pid
```

The built `engines/godot` directory (Godot 4.7.2 mono) is already staged in `$BIN` for the legacy
baseline; it is not tracked in Git. Launching as `dotnet Haven.dll` keeps the process name `dotnet`, so
another worker's `pkill -x Haven` will not kill it. Identify the window by the PID you started
(`xdotool search --onlyvisible --pid $(cat /tmp/opencode/games-qa.pid)`), **never** by `tail -1` of a
name search: more than one Haven instance has already collided on the same display.

### 2.2 New code checks

| ID | Steps (normal visible controls) | Expected | Status |
| --- | --- | --- | --- |
| T-G1 | Fresh profile → Continue locally → Apps → Games → New game project. | **Engine** is shown; default is **Unreal Engine 6 — not available**; **Create game is disabled**; the notice states the pinned revision and missing editor binary. | Lead-observed, passed. |
| T-G2 | Open the Engine list. | Exactly two entries: **Unreal Engine 6 — not available** and **Godot 4.7 — legacy compatibility**. | Lead-observed, passed. |
| T-G3 | With Unreal Engine 6 selected (the default), type a unique name in the auto-focused Name field and press Enter. | Dialog stays open; no new project folder is created; the status/notice reports the refusal with the measured UE6 reason. | **Lead-verified 23 Dec** on the rebuilt fresh-profile product: `Should Not Exist` was accepted, `Return` kept the dialog and Create game disabled, and no project folder was created. Evidence: `evidence/ue6-enter-guard.png`. QA should repeat independently. |
| T-G4 | Select Godot 4.7 — legacy compatibility. | Create game becomes enabled; notice clears; help labels Godot as legacy compatibility, not the new-work target. | Lead-observed, passed. |
| T-G5 | Enter a name and create. | Project folder and six files appear; Saved projects lists it; no UE6 project or engine was involved. | Lead-observed for **Baseline Slice**, passed. |
| T-G6 | Relaunch with `NINE_TO_ONE_UE6_ROOT` unset and open New game. | UE6 entry still first and disabled; reason says no UE6 source root is configured. | Not run in this pass; expected from `UnconfiguredUe6EngineProbe`. |
| T-G7 | Try to switch to UE6 after creating on Godot; press Enter then click Cancel. | No project is created on UE6; the existing legacy project is unchanged. | Partially lead-observed (no folder was created with UE6 selected; direct focus/Enter not isolated). |

### 2.3 Legacy baseline for regression (not UE6 parity)

Start at Continue locally → Apps → Games → New game project → Engine: **Godot 4.7 — legacy compatibility** →
name → Create game. Then exercise Scene / Run / Stop. The lead observed creation, scene editor opening and
Play reaching **Playing · engine** with the staged Godot engine. QA should independently verify:

- Save (`project.9to1game` has schema `9to1.game-project`, version 1 and the right project name), close the
  window, relaunch the same profile, reopen the project, and confirm the scene/entity survive.
- Play starts the authored scene, Stop returns to the scene editor without writing transient play state into
  the authored files.
- C# attach/property/CUI button/runtime behaviour are **not exercised by this handoff**; the existing
  legacy features still need independent end-to-end coverage.

## 3. Environment hazards and incident

- **Display collision on `:97`.** The Games lead launched on `:97` around 21:05. The QA worker later started a
  separate Haven (`HOME=/tmp/opencode/qa/home1`, `DISPLAY=:97`) at 21:14. The Games lead's automation then
  used `xdotool search --onlyvisible --name '9to1' | tail -1`, which resolved to the QA window. Clicks
  opened/hovered Apps and Manage Game tabs and a New game dialog, and text `Orbit Foundry` was typed into
  the QA document `QA Independent Document`. A Ctrl+Z undo, a Cancel click and a tab click were performed
  in that window while trying to clean up. **The QA worker should discard that disposable profile/run and
  repeat on a fresh profile/display.** The incident was recorded in the shared coordination register.
- **Product-worker process kill.** A product worker's shell ran `pkill -x Haven` at ~21:48, which killed the
  lead's legacy baseline `./Haven` process. This was not a defect in either candidate; it is why this
  handoff recommends launching as `dotnet Haven.dll` on an exclusive display.
- **Xvfb/openbox.** `openbox` could not start on `:96` (missing `libobrender`); without a window manager
  `xdotool windowactivate` fails. Clicks/keys still reach the only window on an exclusive display.
- **Popups.** The CUI ComboBox popup is a separate X window and can keep grabs; after keyboard selection
  the lead's click on Name reopened the list. QA should use human-visible focus and verify T-G3 carefully.
- **No resource-heavy build started.** No `Setup.sh`, UBT build or GitDependencies download was run; see
  `UE6-ENGINE-QUALIFICATION.md` §3 for the 219.98 GB/276 GB capacity finding.
- **Submodule workaround.** In this worktree the two Avalonia submodule paths are symlinks to the main
  checkout so the CUI build can compile. They are not staged or committed. Do not commit them.

## 4. Remaining gaps and next dependency

1. **UE6 editor build** (P0) — blocked by disk/RAM capacity on this shared machine and the outstanding
   131,600 dependency files (219.98 GB). Needs a dedicated build host or agreed capacity; then
   `Setup.sh` + UBT `UnrealEditor` and a versioned build receipt.
2. **9to1 UE6 editor bridge** (P1) — viewport surface, selection, transactions, Play/Stop through the real
   editor; no code exists beyond the protocol options in `SEAM.md`.
3. **UE6 C# gameplay host** (P3) — UnrealSharp does not support UE6; design/qualify a 9to1-owned host or
   an Epic-supported C# path; TIB-01..06 stay fail-closed until real Verse commit/abort/retry is verified.
4. **Canonical `.9to1game`/`.scene` authoring** — today's new game still writes a Godot project and a
   `project.9to1game` sidecar. For UE6 this must become the sole authoritative authored form with
   GFA-01..04 staging. Not implemented.
5. **The 14-step UE6 milestone** — steps 1–14 remain unverified on UE6. Steps 2–14 cannot be claimed from
   the legacy Godot run or from source alone.

**Next productive action:** agree the P0 build host/capacity, or work the independent canonical
`.9to1game`/`.scene` + GFA staging and the shared CUI authoring surfaces that do not require the UE6 editor.

## 6. 23 December continuation — runnable checks for the new independent work

The UE6 editor blocker and the 14-step status are unchanged. Two engine-independent slices were
added and are committed on this branch; this section is the runnable acceptance for them. None of these
commands starts Unreal Engine, and none is UE6 editor evidence.

### 6.1 Canonical project/scene codec + GFA staging (P2/P3 partial)

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
# Already built in the worktree; rebuild if needed:
dotnet build tools/games/canonical/GamesCanonicalAcceptance.csproj -c Release -m:4
# Run the full disposable operation driver (creates /tmp/opencode/games-canonical-run):
python3 tools/games/canonical/acceptance.py
# or drive it directly with the CLI:
dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll --help
```

Expected: `ACCEPTANCE=PASS … scenes=2 entities=2 components=1 assets=1 …`,
`regenerationByteIdentical True`, and `verify=ok … sceneEntities=3 assets=1 map=7`. The driver deletes
and recreates `/tmp/opencode/games-canonical-run`; do not point it at a real project. QA should
repeat the operations by hand on a different disposable project:

- **T-C1** create a project → `project.9to1game` v2, `scenes/main.scene`, no `project.godot`, `.tscn`,
  `.uproject` or engine file. **T-C2** add a 2D scene → new `.scene` and project entry. **T-C3** add an
  entity under Root → parent id recorded. **T-C4** attach a C# component with scalar properties →
  `scripts/*.cs` generated and properties stored. **T-C5** set a property → new value reopened by a
  new process. **T-C6** import an asset → hash + asset ref recorded. **T-C7** delete only
  `.9to1/staging/ue6` and stage again → byte-identical `stage.json`/`mapping.json`; `materialized:false`;
  no engine object exists. **T-C8** malformed schema/version 3/relative path escape → refused with a
  message, canonical files untouched.
- **Not verified/implemented:** the CLI is not the product UI; no UI wiring, engine consumer, engine-only
  reconciliation or C# runtime compile.

### 6.2 UE6 editor-bridge protocol contract (P1 source; fixture handler)

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
python3 tools/games/ue6-bridge/acceptance.py
```

Expected: `BRIDGE_ACCEPTANCE=PASS framing=bounded authentication=token correlation=id
commands=status/play/pause/resume/save/stop unsupported=refused engine=fixture-not-ue6`. This starts the
real Python server from the plugin and drives the real C# client. It uses a **protocol fixture handler**,
not an Unreal editor and not a shipping fallback. **Not verified:** loading `GamesEditorBridge` in any
UE6 editor, any `LevelEditorSubsystem` call, real Play/Pause/Stop/save or viewport/selection/transaction
behaviour. The plugin source, enabling steps and limitations are in
`9to1 Workspace/Games/Source/Unreal/GamesEditorBridge/README.md` and `PROTOCOL.md`.

### 6.3 Current files and build state

- New engine-independent code:
  `Haven.Application/Games/GamesCanonicalProject.cs`,
  `Haven.Infrastructure/Games/GamesCanonicalProjectStore.cs`,
  `Haven.Infrastructure/Games/Unreal/Ue6EditorBridgeClient.cs`.
- New tools: `tools/games/canonical/` (C# acceptance driver),
  `tools/games/ue6-bridge/acceptance.py` (bridge contract driver).
- New UE6 plugin source: `9to1 Workspace/Games/Source/Unreal/GamesEditorBridge/`.
- New docs/evidence: `CANONICAL-PROJECT-FORMAT.md`, `UE6-EDITOR-BRIDGE.md`,
  `evidence/canonical-codec-acceptance.txt`, `evidence/ue6-bridge-protocol-acceptance.txt`.
- Build after the additions: `Haven.Desktop` Release **0 errors**; `GamesCanonicalAcceptance` Release
  **0 errors**; Python `py_compile` passed.
- Still outstanding: P0 UE6 editor build, real plugin load/run in UE6, real adapter/Play verification,
  C# host on UE6, UI wiring of the canonical codec, engine consumer of staging, and all 14 UE6 steps.

### 6.4 New Game Enter guard — lead-verified 23 December

Rebuilt `Haven.Desktop` (0 errors) and launched a fresh profile on Xvfb `:95` with
`NINE_TO_ONE_UE6_ROOT=/home/jacob/Documents/GitHub/9to1-games-unreal`. From Continue locally →
Apps → Games → New game project, the auto-focused Name field received `Should Not Exist`; pressing
`Return` kept the dialog open, kept **Create game** disabled, showed the refusal in the status bar and
kept the full measured reason in the dialog notice. The fresh HOME's `Documents/9to1/Games` directory
was empty; no project folder was created. Screenshot: `evidence/ue6-enter-guard.png`.

The thrown message shown outside the dialog is now the short sentence "Creating a new game on Unreal
Engine 6 is not available in this build. The reason is shown in the New game dialog." The full detail
stays in the dialog's own notice. QA must repeat this independently and then run T-G5/T-G4 for the
legacy creation. This is still UE6 **gating** evidence, not UE6 editor creation.

## 7. 23 December (second pass) — QA checks for the new UI wiring and TIB contract

UE6 editor and Play remain blocked; no UE6 parity is claimed. Run on a fresh profile and a FREE display.

### 7.1 TIB contract acceptance

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
python3 -m py_compile tools/games/canonical/acceptance.py tools/games/ue6-bridge/acceptance.py
dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll tib
```

Expected last line: `TIB_ACCEPTANCE=PASS codes=UnclassifiedSymbol,IllegalPhase,EscapedHandle,
UnqualifiedWrite,DeferredEffectUncertain,ToolchainIncompatible bridgeQualified=false dispatched=0
scope=contract-fail-closed-not-verse-runtime`. This proves refusals and no advertising; it does not
prove UE6/Verse C# execution, AutoRTFM or real commit/abort/retry.

### 7.2 Canonical UI wiring — real product steps

Use a fresh disposable profile on a free display (e.g. `:94`) with the rebuilt Release product and
`NINE_TO_ONE_UE6_ROOT` set to the pinned checkout. Do not use `qa`/`oracle` shared displays.

1. Continue locally → Apps → Games → New game project. Expect **Engine: Unreal Engine 6 — canonical
   only (editor not built)**, **Create game enabled**, notice that opening the editor and Play are
   unavailable. (Evidence: `evidence/canonical-dialog.png`.)
2. Type a unique name and press Enter. Expect the **UE6 canonical project** panel with project id,
   path, `Scenes 1 (Main · <dim>) · entities 1 · C# components 0`, `Staging 2 items · digest … ·
   materialized false · no UE6 editor object exists`. On disk expect only `project.9to1game` (schema
   `9to1.game-project` v2), `scenes/main.scene`, `.9to1/staging/ue6/stage.json` and `mapping.json`;
   no `project.godot`, `.tscn`, `.uproject` or engine file. (`evidence/canonical-ui-created.png`.)
3. Click **Add entity** → `entities 2`. Click **Attach C# component** → `C# components 1`, and
   `scripts/Spinner.cs` exists with `RotationSpeedDegreesPerSecond = 180`, `Label = "Orbit"`,
   `Enabled = true`. Click **Stage again** → `Staging 4 items` and digest changes; the stage map has
   scene + 2 entity + 1 component rows, all `materialized:false`.
   (`evidence/canonical-ui-entity-component-staged.png`.)
4. Click **Close** → panel hides; status says files remain; files are still on disk.
   (`evidence/canonical-ui-closed.png`.) No deletion, no engine launch.
5. Negative checks: a name that already exists must be refused and leave the first project unchanged;
   switching to the legacy Godot option and creating a project must still write its own legacy project
   files and must not create canonical files; no canonical files may be created under `Games` when the
   user cancels the dialog.
6. Restart the app on the same profile: the canonical panel is **not** restored automatically yet.
   Record that as a known gap, not a failure of the engine bridge.

### 7.3 Builds and commits

- `Haven.Desktop` Release: 0 errors, 1 pre-existing warning (after the new UI and TIB additions).
- `GamesCanonicalAcceptance` Release: 0 errors, 1 pre-existing warning.
- `py_compile` passed for both acceptance drivers and the plugin modules.
- Commits on `games/unreal-20261222`: the latest commit contains the TIB contract, UI wiring, new
  evidence and docs. See `git log --oneline -3` in the worktree.

### 7.4 Still blocked / next dependency

P0 UE6 editor build remains the gate: **≥300 GB free disk and enough RAM** (the pinned source still has
~219.98 GB of git dependencies outstanding; this machine had 274 GB free and 20 GB available RAM).
Do not start Setup.sh/UBT on the shared machine. Once an editor exists: load `GamesEditorBridge`,
verify real `status → play → pause → resume → save → stop`, then wire the canonical project discovery
and property editor, C# hosting and the 14-step UE6 acceptance.

## 8. 23 December (third pass) — QA checks for listing, relaunch and property editor

Use a fresh disposable profile on a free display with the rebuilt Release product and
`NINE_TO_ONE_UE6_ROOT` set to the pinned checkout. No UE6 parity is claimed.

1. Continue locally → Apps → Games → New game project → type a unique name → Enter. Expect the
   **UE6 canonical project** panel. Click **Attach C# component**; expect `scripts/Spinner.cs` and three
   listed properties: `Spinner.RotationSpeedDegreesPerSecond = 180`, `Spinner.Label = Orbit`,
   `Spinner.Enabled = true`.
2. Select `Spinner.RotationSpeedDegreesPerSecond`, check the value field shows `180`, change it to
   `225` and click **Set value**. Expect the row to show `225`, the digest to change, `Staged 3 items;
   materialized=false`, the scene file to contain `225`, and `Stage again` to keep `225`. No engine file
   or C# execution. (`evidence/canonical-property-editor-225.png`.)
3. Click **Check TIB boundary**. Expect `code=UnclassifiedSymbol; bridgeQualified=false;
   manifestEntries=0; deferred=discarded; dispatched=false`. (`evidence/canonical-tib-check.png`.)
4. Kill/relaunch the same profile without closing the panel. Expect the project list and the panel to
   reopen automatically with property `225` preserved. (`evidence/canonical-relaunch-reopened.png`.)
5. Click **Close**. Check `workspace-*.json` keeps `CanonicalProjects` and has `CanonicalRoot=null`.
   Kill/relaunch the same profile. Expect the **Canonical UE6 projects** list without a panel
   (`evidence/canonical-list-after-close-relaunch.png`). Click the project in the list: expect the
   panel to reopen with `225` preserved (`evidence/canonical-list-open-reopened.png`).
6. Negative checks: malformed v2 `project.9to1game` must be listed as unreadable with its error and
   must not crash or replace the current panel; a legacy version 1 manifest must not appear in this list;
   typing `[1]` or `{}` in the property field must be refused; invalid JSON must not alter the scene.
   These negatives were not independently exercised by QA yet.
7. Existing legacy Godot creation must still work by selecting **Godot 4.7 — legacy compatibility** in
   New game; the canonical project and legacy project lists are separate.

Builds: `Haven.Desktop` Release 0 errors; `GamesCanonicalAcceptance` Release 0 errors; canonical and
TIB CLI acceptance pass; `py_compile` passes. Latest commit contains the listing, property editor and
evidence. Still blocked: P0 UE6 editor build (dedicated host with ≥300 GB free and enough RAM); then
load the bridge in UE6 and verify real editor/Play.

## 9. 23 December (fourth pass) — QA checks for asset import and refusals

The earlier §8 item 6 negative checks were exercised by the lead and passed; QA should repeat.

1. In the canonical panel, type a local asset path (or use **Choose file…** where the native picker is
   available) and click **Import asset**. Expect the panel to show assets 1, a new asset row in
   `project.9to1game` with matching sha256, the file copied to `assets/`, the original retained, the staging
   map to gain an `asset` row, and `materialized=false`. No engine file or C# execution.
   Lead evidence: `evidence/canonical-asset-import.png`.
2. Attach a C# component, select a numeric property and enter `[1]` (or `{}`), click **Set value**. Expect
   "Exposed properties accept only a string, number or boolean. For text containing JSON punctuation, wrap
   it in quotes." and no change to the scene or staging digest.
   Lead evidence: `evidence/canonical-invalid-property-refused.png`.
3. Put a disposable malformed v2 project under the managed Games folder (e.g.
   `Broken Canonical/project.9to1game` with only schema, version 2 and name), relaunch the same profile.
   Expect the list to show `Broken Canonical · unreadable: …GUID…` beside valid projects; the valid panel
   reopens; selecting the unreadable item shows its error without crashing or replacing the valid panel.
   Lead evidence: `evidence/canonical-malformed-v2-listed.png`,
   `evidence/canonical-malformed-v2-selected.png`. Remove the test folder afterwards.
4. Recheck 0-byte or oversized asset refusal (store limit 64 MiB) and invalid input path; not yet exercised
   in the UI.
5. Existing legacy Godot creation, property editing and TIB boundary check must still pass.

Build: `Haven.Desktop` Release 0 errors, 1 pre-existing warning. Commit contains the asset-import action
and evidence. Still blocked: no UE6 editor binary; UE6 Play/Steps 12–14 not delivered; authored CUI HUD
button/runtime connection not implemented.

## 10. 23 December (fifth pass) — QA checks for HUD button, wiring and C# host

Lead-verified; QA should repeat independently on a fresh disposable profile.

### CLI contract checks

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
BASE=/tmp/opencode/games-hud-qa; ROOT="$BASE/Hud QA"
rm -rf "$BASE"; mkdir -p "$BASE"
dotnet "$CLI" create "$BASE" "Hud QA" 2d
dotnet "$CLI" add-hud "$ROOT"
dotnet "$CLI" hud "$ROOT"
```

Expect `hud ui=ui/main.cui button=spin (Spin) -> ButtonHandler.OnSpinClicked`,
`HUD_EVENT spin.Clicked -> ButtonHandler.OnSpinClicked`, `transactional=false` and
`ClickCount=1`, `LastAction="Spin clicked"`. Mutating the binding event to `Hovered` must exit 1 with
`ERROR[unsupported_event]`; mutating `sourceId` to `spin9` must exit 1 with `ERROR[unknown_button]`.

### UI checks

1. Fresh profile → Games → New game project → name `Hud QA` → Enter. The HUD section says no HUD yet
   and `Click HUD button` is disabled.
2. Click **Add HUD button**. Expect `ui/main.cui`, `scripts/ButtonHandler.cs`, a C# `ButtonHandler`
   and CUI `Hud` component in the scene, Main HUD in `project.9to1game`, 5 staging rows including
   `ui`, and the resolved wiring line. Clicking **Add HUD button** again must refuse and leave files.
3. Kill/relaunch the same profile: the HUD wiring reopens automatically (`C# components 1`).
4. Click **Click HUD button**. Expect `HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the
   9to1 C# host (transactional=false): ClickCount = 1, LastAction = Spin clicked. No UE6 engine state
   was touched.` The panel is a test event, not a rendered CUI HUD pointer click.
5. Negative checks still required in UI: corrupt `ui/main.cui` (invalid XML) must show a HUD wiring
   error and disable Click; remove the CUI asset entry from `project.9to1game` must show `ui_not_listed`;
   TIB boundary check must still fail closed. CLI exercised unsupported event/unknown button, not these
   UI errors.
6. Still not implemented: shared CUI rendering of the HUD, a real pointer click on the rendered button,
   persistent C# host instances/lifecycle callbacks, engine/Scene Graph/Play/Stop, and UE6 editor.

Lead evidence: `evidence/canonical-hud-wired.png`, `evidence/canonical-hud-host-click.png`,
`evidence/canonical-ui-hud-and-csharp-host.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`. Still blocked:
no UE6 editor binary; a dedicated host with ≥300 GB free and enough RAM is required for P0.


## 11. 23 December (sixth pass) — QA checks for the rendered CUI HUD, pointer click and error paths

Lead-verified on the rebuilt Release product; QA should repeat independently on a fresh disposable
profile with its own Xvfb display. Do not reuse another worker's display.

1. Games → New game project → name `Hud QA` → Enter. Click **Add HUD button**.
2. In the panel's HUD preview (below **HUD button and event wiring**) the shared CUI runtime must now
   render the authored `ui/main.cui`: the project's HUD title and a full-width **Spin** button.
3. Click the rendered **Spin** button with the pointer (not the panel's **Click HUD button**). Expect the
   panel notice/status:
   `Rendered HUD button clicked. HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the 9to1 C# host (transactional=false): ClickCount = 1, LastAction = Spin clicked. No UE6 engine state was touched.`
   Clicking the panel's **Click HUD button** must produce the same result **without** the
   `Rendered HUD button clicked.` prefix.
4. Kill/relaunch the same profile: the project reopens, the rendered HUD renders again, and the pointer
   click on the rendered Spin button still works.
5. Error paths (restore the file/manifest afterward):
   - Corrupt `ui/main.cui` (invalid XML) and relaunch. Expect process alive, no preview, **Click HUD
     button** disabled, and `HUD wiring/rendering error: The HUD CUI document is not valid XML: …`.
   - Remove `ui/main.cui` while leaving its `ui` entry in `project.9to1game` and relaunch. Expect
     process alive, no panel opened, and `Canonical project discovery failed: The file does not exist:
     …/ui/main.cui.`
   - Restore `ui/main.cui`, remove the `ui` entry from `project.9to1game`, relaunch. Expect panel
     opens with 4 staging items, no preview, **Click HUD button** disabled, and `HUD wiring/rendering
     error: The HUD resource ui/main.cui is not listed in project.9to1game.`
6. Existing canonical CLI, TIB boundary check and legacy Godot creation must still pass. Still not
   delivered: UE6 editor/Play/Stop, engine Scene Graph/render, Verse transactions, persistent C# host
   instances/lifecycle, packaging.

Lead evidence: `evidence/canonical-hud-rendered.png`, `evidence/canonical-hud-rendered-click.png`,
`evidence/canonical-hud-malformed-cui.png`, `evidence/canonical-hud-missing-file.png`,
`evidence/canonical-hud-ui-not-listed.png`, `evidence/canonical-cui-hud-render-and-errors.txt`;
docs `CUI-HUD-AND-CSHARP-HOST.md`. Still blocked: no UE6 editor binary; a dedicated host with
≥300 GB free and enough RAM is required for P0.


## 12. 23 December (seventh pass) — QA checks for the persistent C# host session

Lead-verified; QA should repeat independently on a fresh disposable profile/display.

1. Games → New game project → name `Hud Session QA` → Enter → **Add HUD button**. The shared CUI
   runtime renders the project HUD with title and **Spin** button.
2. Click the rendered **Spin** button twice with the pointer. Expect:
   - First click: `Rendered HUD button clicked. HUD event spin.Clicked ran ButtonHandler.OnSpinClicked
     in the persistent 9to1 C# host (transactional=false, session invocation 1): ClickCount = 1,
     LastAction = Spin clicked. No UE6 engine state was touched.`
   - Second click (after locating the moved button if the notice wrapped): `… session invocation 2):
     ClickCount = 2, LastAction = Spin clicked. …`
   If ClickCount returns to 1 on the second click, the session was not reused — report it.
3. The panel **Click HUD button** shares the same session for the open project; its notice has no
   `Rendered HUD button clicked.` prefix. A canonical action that re-renders the HUD (**Stage again**,
   changing a property/asset, **Add entity**, **Attach C# component**) releases the session, so the next
   click starts at `ClickCount = 1` and `session invocation 1`. **Close** also releases it.
4. Relaunch the same profile: the rendered HUD returns and the session starts fresh (`ClickCount = 1`);
   `ClickCount` is in-memory only and is not saved to canonical files or the staging map.
5. CLI check on a disposable project:

   ```bash
   dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll create "$BASE" "Hud Session" 2d
   dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll add-hud "$ROOT"
   dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll hud-session "$ROOT" 2
   ```

   Expect `HUD_INVOCATION 1 reused=false` with `ClickCount: 1` and `HUD_INVOCATION 2 reused=true`
   with `ClickCount: 2`. The one-shot `hud "$ROOT"` still prints `ClickCount = 1`.
6. Recheck malformed CUI, missing `ui/main.cui`, unlisted UI entry and the TIB boundary check from
   §11; no regression. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph/render, Verse
   transactions/TIB-qualified bridge, multiple hosted components/events, lifecycle callbacks, state
   persistence across relaunch, packaging.

Lead evidence: `evidence/canonical-hud-rendered-before-click.png`,
`evidence/canonical-hud-persistent-click-1.png`, `evidence/canonical-hud-persistent-click-2.png`,
`evidence/canonical-cui-hud-persistent-host.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`. Still blocked:
no UE6 editor binary; a dedicated host with ≥300 GB free and enough RAM is required for P0.


## 13. 23 December (eighth pass) — QA checks for multi-component dispatch and lifecycle

Lead-verified; QA should repeat independently. Editor build was rechecked: disk is now 316 GB free but
the host has 31 GiB RAM / ~20 GiB available and swap ~3.9/4 GiB full with other workers active; no
UE6 editor binary exists and no UE6 Setup/UBT was started.

### CLI checks

Create a disposable two-component fixture (or copy `/tmp/opencode/games-multi-ui/Multi Hud`):
project `Multi Hud` with Root `ButtonHandler` (`OnReady`, `OnSpinClicked`, `OnExit`) and child entity
`Counter` `ResetHandler` (`OnReady`, `OnResetClicked`, `OnExit`), one CUI `Hud` with bindings
`spin.Clicked → ButtonHandler.OnSpinClicked` and `reset.Clicked → ResetHandler.OnResetClicked`, and
`ui/main.cui` with Buttons `spin` and `reset`.

```bash
dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll hud-dispatch \
  "$ROOT" spin reset spin reset
```

Expect, in order:
- `button=spin component=ButtonHandler … session=1 reused=false ready=true` with `ClickCount: 1`,
  `ReadyCount: 1`, `ExitCount: 0`;
- `button=reset component=ResetHandler … session=1 reused=false ready=true` with `ResetCount: 1`,
  `ReadyCount: 1`, `ExitCount: 0`;
- `button=spin … session=2 reused=true` with `ClickCount: 2`, `ReadyCount: 1`;
- `button=reset … session=2 reused=true` with `ResetCount: 2`, `ReadyCount: 1`;
- `HUD_EXIT component=ButtonHandler invoked=true error=none` with `ExitCount: 1`, `LastAction: "Exited"`;
- `HUD_EXIT component=ResetHandler invoked=true error=none` with `ExitCount: 1`, `LastAction: "Exited"`.

Also check:
- Remove `OnReady` from `ResetHandler.cs` while the component declares it → `ERROR[method_missing]` for
  `OnReady`, no click or `OnExit`.
- Duplicate the `spin.Clicked` binding → `ERROR[duplicate_binding]: HUD button 'spin' has more than one
  Clicked binding.` (Cross-component duplicate events on the same UI are also refused with
  `duplicate_binding`.)
- Remove `OnExit` from the script while declared → click succeeds, `HUD_EXIT … invoked=false error=The C#
  method 'OnExit' disappeared from ResetHandler.` Restore files after each check.
- `hud-session "$ROOT" 2` on the one-button project prints `HUD_READY invoked=false` and `HUD_EXIT …
  invoked=false error=none` when no lifecycle methods are declared; with a lifecycle script it prints
  `HUD_EXIT … invoked=true` and the post-exit values.

### UI checks

1. Fresh profile with a canonical project in `Documents/9to1/Games` having two CUI Buttons `spin` and
   `reset` wired to two different C# components. Open Manage Game and click the project row.
2. Expect the HUD line to end `(+1 more wired button). Wiring resolved; click a rendered button or Click
   HUD button for spin; each target component has its own persistent 9to1 C# session.` The preview shows
   the HUD title and both rendered buttons (`Spin`, `Reset`).
3. Click rendered **Spin**: expect `component=ButtonHandler`, `session invocation 1, ready=true`,
   `ClickCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
4. Click rendered **Reset**: expect `component=ResetHandler`, `session invocation 1, ready=true`,
   `ResetCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
5. Click rendered **Spin** again: `ButtonHandler` `session invocation 2`, `ClickCount = 2`, `ReadyCount = 1`.
6. Click rendered **Reset** again: `ResetHandler` `session invocation 2`, `ResetCount = 2`, `ReadyCount = 1`.
   Each notice begins `Rendered HUD button clicked.` and ends `No UE6 engine state was touched.` If one
   component's counter resets when the other is clicked, report it. `OnExit` is not shown in the panel
   notice; its CLI check above covers release.
7. Recheck §11 and §12 error/persistence checks (malformed CUI, missing file, ui_not_listed, TIB boundary
   check, single-button persistent session). Still not delivered: UE6 editor/Play/Stop, engine Scene Graph
   render, Verse/TIB transaction, rendering all multiple UI assets in the preview, state persistence
   across relaunch, packaging.

Lead evidence: `evidence/canonical-multi-hud-rendered.png`, `canonical-multi-hud-spin-1.png`,
`canonical-multi-hud-reset-1.png`, `canonical-multi-hud-spin-2.png`, `canonical-multi-hud-reset-2.png`,
`canonical-cui-multi-component-lifecycle.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`. Still blocked: no UE6
editor binary; host RAM/swap headroom is insufficient for a safe UE6 build even though disk now reports
316 GB free.


## 14. 23 December (ninth pass) — QA checks for every listed CUI HUD asset rendered

Lead-verified on the final rebuilt Release product; QA should repeat independently.

### CLI checks

Create/copy a two-UI fixture (e.g. `/tmp/opencode/games-two-ui/Two Ui`): `project.9to1game` lists
`Main HUD -> ui/main.cui` (Button `spin -> ButtonHandler.OnSpinClicked`) and
`Secondary HUD -> ui/secondary.cui` (Button `reset -> ResetHandler.OnResetClicked`), with two CUI
components referencing the two assets.

```bash
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
dotnet "$CLI" hud-assets "/tmp/opencode/games-two-ui/Two Ui"
dotnet "$CLI" hud-dispatch "/tmp/opencode/games-two-ui/Two Ui" spin reset spin reset
```

Expect `HUD_ASSETS count=2` with one `HUD_ASSET` line per listed path and its buttons; `hud-dispatch`
expects ButtonHandler session 1/`ClickCount 1`, ResetHandler session 1/`ResetCount 1`, ButtonHandler
session 2/`ClickCount 2`, ResetHandler session 2/`ResetCount 2`, both `ready=true`/`ReadyCount 1`, both
`HUD_EXIT … invoked=true` with `ExitCount 1`. Corrupt `ui/secondary.cui` → `ERROR[invalid_cui]: HUD
asset ui/secondary.cui: …` naming the path. Restore files afterward.

### UI checks

1. Fresh profile with the two-UI canonical project in `Documents/9to1/Games`. Open Games → Manage Game →
   click the project row. Expect the HUD label to include `(+1 more wired button) across 2 UI assets` and
   the preview to stack both rendered roots: first asset title and button, then second asset title and
   button (e.g. `Main Hud` + `Spin`, then `Second Hud` + `Reset`).
2. Click the rendered button from the first root: expect `ButtonHandler` session invocation 1,
   `ready=true`, `ClickCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
3. Click the rendered button from the second root: expect `ResetHandler` session invocation 1,
   `ready=true`, `ResetCount = 1`, `ReadyCount = 1`, `ExitCount = 0`. Locate buttons again if the notice
   wraps and moves the preview.
4. Click each again: first root `ButtonHandler` session invocation 2/`ClickCount = 2`; second root
   `ResetHandler` session invocation 2/`ResetCount = 2`; `ReadyCount` stays 1 for each. If one root's
   counters change when the other root's button is clicked, report it.
5. Malformed CUI should now name the offending asset path in the panel error; malformed second asset
   should hide the whole preview rather than show a partial first asset. Recheck §11–§13 error and
   persistence checks.
6. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph/render, Verse/TIB transaction,
   packaging, state persistence across relaunch. UE6 build remains blocked: 316 GB free disk but no editor
   binary and insufficient RAM/swap headroom on this shared host; no Setup/UBT was started.

Lead evidence: `evidence/canonical-two-ui-rendered.png`, `canonical-two-ui-spin-1.png`,
`canonical-two-ui-reset-1.png`, `canonical-two-ui-spin-2.png`, `canonical-two-ui-reset-2.png`,
`evidence/canonical-cui-two-ui-assets.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`.


## 15. 23 December (tenth pass) — QA checks for runtime component state across relaunch

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

Create a disposable one-button project and a separate state directory:

```bash
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
BASE=/tmp/opencode/games-state-qa; STATE=/tmp/opencode/games-runtime-state-qa
rm -rf "$BASE" "$STATE"; mkdir -p "$BASE"
dotnet "$CLI" create "$BASE" "State QA" 2d
dotnet "$CLI" add-hud "$BASE/State QA"
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin   # restored=false, ClickCount 1
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin   # restored=true,  ClickCount 2
```

- The state JSON must appear at `$STATE/<projectId>/<componentId>.json`, never inside `$BASE`.
- Re-running `verify "$BASE/State QA"` must keep the same digest; canonical files must not contain
  `ClickCount`.
- Corrupt the state JSON (`{not json`) → `ERROR[state_invalid]`; restore.
- Append a comment to `scripts/ButtonHandler.cs` → next run `restored=false` with `ClickCount 1` (stale
  state ignored); restore the script and run twice → first `restored=false`/`ClickCount 1`, second
  `restored=true`/`ClickCount 2`.
- With a two-component lifecycle fixture (see §13), `hud-state <root> <stateDir> spin reset` twice must
  persist `OnReady`/`OnExit`: run 1 ends `ExitCount 1`; run 2 starts `restored=true` with prior values,
  `OnReady` increments `ReadyCount` to 2, clicks increment counters to 2, exits save `ExitCount 2`.

### UI checks

1. Fresh or existing profile with one rendered HUD button; open the project. Click rendered Spin →
   notice includes `stateRestored=false` and `ClickCount = 1`. Check
   `<HAVEN_DATA_DIR>/Games/RuntimeState/<projectId>/<componentId>.json` exists.
2. Stop and relaunch the app; open the same project and click rendered Spin again → notice includes
   `stateRestored=true` and `ClickCount = 2`; state JSON shows `ClickCount = 2`; canonical digest and
   project folder files are unchanged.
3. Editing the script or a canonical exposed property must make saved state stale (`stateRestored=false`,
   counter restarts at 1). Recheck §11–§14.
4. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph/render, Verse/TIB transaction,
   UE6 SaveGame/engine state or packaging. UE6 build remains gated: no editor binary; 316 GB free disk
   but shared host RAM/swap headroom insufficient; no Setup/UBT started.

Lead evidence: `evidence/canonical-state-before.png`, `canonical-state-click-1.png`,
`canonical-state-relaunch-click-2.png`, `canonical-runtime-state-record.json`,
`evidence/canonical-cui-runtime-state-persistence.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`.


## 16. 23 December (eleventh pass) — QA checks for corrupt/stale state recovery and Reset runtime state

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

```bash
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
# using the disposable State QA project and state dir from §15
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin
# corrupt state:
printf '{not json' > "$(find "$STATE" -name '*.json' | head -1)"
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin    # ERROR[state_invalid]
# reset without manual deletion:
dotnet "$CLI" hud-state-reset "$BASE/State QA" "$STATE"    # HUD_STATE_RESET ... removed=1
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin      # restored=false stale=false ClickCount 1
# stale script:
append a comment to scripts/ButtonHandler.cs
dotnet "$CLI" hud-state "$BASE/State QA" "$STATE" spin      # restored=false stale=true ClickCount 1
```

Expect `verify` digest unchanged throughout; 0 files under `$STATE` after reset.

### UI checks

1. With a profile that has saved runtime state (click rendered Spin once or twice; state JSON exists
   under `<HAVEN_DATA_DIR>/Games/RuntimeState/<projectId>/`), replace the state JSON with `{not json`.
   Relaunch the app, open the project and click the rendered Spin button. Expect the process alive,
   preview/wiring still visible, and the panel/status showing `The saved C# component state is not valid
   JSON: …`. The corrupt state must not be silently replaced.
2. Click the visible **Reset runtime state** button beside **Add HUD button** / **Click HUD button**.
   Expect `Reset runtime C# state for <project>: removed N saved component state file(s) from the profile
   RuntimeState folder. Canonical files and staging were not changed; the next click starts fresh
   component instances.` The profile RuntimeState folder must have 0 project state files; canonical files
   and staging digest must be unchanged.
3. Click rendered Spin again: expect `stateRestored=false, stateStale=false` and `ClickCount = 1` fresh,
   with a new valid state file.
4. Stop the app, append a comment to `scripts/ButtonHandler.cs`, relaunch and click rendered Spin:
   expect process alive, `stateRestored=false, stateStale=true`, `ClickCount = 1` fresh, and the state file
   updated with the new script SHA-256. Restore the script; state becomes stale again and can be cleared
   with **Reset runtime state**. Recheck §11–§15; still not delivered: UE6 editor/Play/Stop, Scene Graph
   render, Verse/TIB transaction, UE6 SaveGame state or packaging. UE6 build remains gated on a dedicated
   host with RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-state-corrupt-ui-error.png`, `canonical-state-reset-action.png`,
`canonical-state-reset-fresh-click.png`, `canonical-state-stale-script-ui.png`,
`evidence/canonical-cui-state-recovery-ui.txt`; docs `CUI-HUD-AND-CSHARP-HOST.md`.


## 17. 23 December (twelfth pass) — QA checks for the canonical scene-graph preview

Lead-verified on the rebuilt Release product; QA should repeat independently.

1. CLI: `dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll scene-graph
   "<projectRoot>"` prints `SCENE_GRAPH name=... dimension=... entities=N links=M` and one `NODE` line per
   entity with `parent`, `pos=x,y,z` and `components=Name:type,...`. For `Two Ui` expect:
   `SCENE_GRAPH name=Main dimension=2d entities=2 links=1`,
   `NODE name=Root parent=- pos=0,0,0 components=ButtonHandler:csharp,Hud:cui`,
   `NODE name=Counter parent=Root pos=1,0,0 components=ResetHandler:csharp,Hud2:cui`.
2. UI: open a 2D canonical project with two entities and a parent link. Under `Scene graph preview —
   9to1 data preview, not UE6 rendering`, expect two boxes connected by a blue parent-child line:
   Root at left (`x 0 y 0 z 0`, `ButtonHandler:csharp · Hud:cui`, accent border) and Counter at right
   (`x 1 y 0 z 0`, `ResetHandler:csharp · Hud2:cui`, child border). The note must read
   `Main · 2d · 2 entities · 1 parent link · positions mapped X/Y into a 9to1 canonical data preview.
   This is not a UE6 render, engine Scene Graph object or Play session.`
3. Click **Add entity**: expect status `Added entity <name> to Main. Staged 10 items; materialized=false
   (no engine object).` and the preview to re-render with 3 boxes and `3 entities · 1 parent link`. Root
   and the added entity (both 0,0,0) must be offset side by side with amber borders and `shared 1/2` /
   `shared 2/2`; the note must state `2 entities share 1 transform position and are offset side by side
   (marked shared N/M)`. Neither box may hide the other. Remove the disposable project/entity if needed.
4. 3D scene check: create a disposable 3D project with four entities: Root at `0,0,0`; HighZ and Twin at
   `0,5,4`; LateralX at `3,0,1` (all children of Root). Expect `SCENE_GRAPH ... dimension=3d entities=4
   links=3`. In the preview, HighZ and Twin must be side by side at top-left (shared 1/2, 2/2; Z=4 is high
   and Y=5 is ignored by X/Z mapping), LateralX at right lower (Z=1), Root at bottom-left (Z=0), blue
   parent links, and note `positions mapped X/Z · 2 entities share 1 transform position and are offset
   side by side (marked shared N/M)`. Evidence: `canonical-scene-preview-3d.png`,
   `canonical-scene-preview-2d-offset-shared.png`.
5. Large shared-position group: create a disposable project with 5 entities (Root + 4 children) all at
   `0,0,0`. Expect `SCENE_GRAPH ... entities=5 links=4` and all five `NODE` lines at `pos=0,0,0`. In the
   preview, four boxes must fill row 1 (Root `shared 1/5`, Child1 `2/5`, Child2 `3/5`, Child3 `4/5`) and
   Child4 `shared 5/5` must appear on row 2, all amber and unclipped; the note must say `5 entities
   share 1 transform position and wrap side by side at 4 per row (marked shared N/M)`. The canvas height
   grows beyond 220px when wrapped rows or multiple vertical bands need it; the panel scrolls. Evidence:
   `canonical-scene-preview-shared-five.png`, `canonical-scene-preview-shared-five-note.png`.
6. Regression: recheck Three D (`positions mapped X/Z · 2 entities share 1 transform position and are
   offset side by side`; HighZ/Twin top-left, LateralX right middle, Root bottom-left; canvas 252px tall).
   Vertical levels are ordered row bands rather than proportional spacing. An empty scene shows the
   explicit empty-state message. This is a 9to1 data preview, not a UE6 renderer.
5. Recheck §11–§16 error/state checks. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph
   object, UE6 material/lighting/camera render, Verse/TIB transaction, packaging. UE6 build remains gated
   on a dedicated host with RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-scene-preview-two-entities.png`,
`evidence/canonical-scene-preview-after-add-entity.png`, `evidence/canonical-scene-preview-3d.png`,
`evidence/canonical-scene-preview-2d-offset-shared.png`, `evidence/canonical-scene-graph-preview.txt`;
docs `CANONICAL-PROJECT-FORMAT.md`.


## 18. 23 December (thirteenth pass) — QA checks for canonical entity position editing

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

On a disposable project with Root and a child entity (both at 0,0,0):

```bash
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
dotnet "$CLI" scene-graph "$ROOT"          # record the Child id
dotnet "$CLI" verify "$ROOT"                # record digest
dotnet "$CLI" set-position "$ROOT" scenes/main.scene <childId> 2 -1.5 3
# expect: entity <childId> Child pos=2,-1.5,3
dotnet "$CLI" scene-graph "$ROOT"           # Child pos=2,-1.5,3; Root unchanged 0,0,0
dotnet "$CLI" verify "$ROOT"                # digest changed because .scene changed
dotnet "$CLI" set-position "$ROOT" scenes/main.scene <childId> NaN 0 0
# expect ERROR: Transform position X, Y and Z must be finite numbers within ±1000000.
```

The `.scene` JSON must show Child `transform.position` = `[2, -1.5, 3]` and Root unchanged; the
transform rotation/scale must remain untouched.

### UI checks

1. Open a canonical main scene with Root and Child at 0,0,0. In **Entity transform position**, the
   list must show `Root · root · x 0 y 0 z 0` and `Child · child of Root · x 0 y 0 z 0`. Select Child:
   inputs fill `0 / 0 / 0` and the note reads `Editing Child in scenes/main.scene at x 0 y 0 z 0. Set
   position writes only the canonical .scene file; materialized=false and no UE6 object exists.`
2. Enter X=2, Y=1, Z=0 and click **Set position**. Expect status `Moved Child in scenes/main.scene to
   x 2 y 1 z 0. Staged 3 items; materialized=false (no engine object).` The `.scene` file must contain
   Child position `[2,1,0]`; staging digest must change; list row/inputs update to `x 2 y 1 z 0`; the
   preview must move Child to the right/up while Root stays at left/bottom; the amber shared-position
   marking and note disappear (they no longer share a position).
3. Enter `NaN` (or `2000000`) in any field and click **Set position**. Expect `Entity transform
   position X, Y and Z must be finite numbers within ±1000000.` The `.scene`, digest and preview must
   stay unchanged; the process stays alive.
4. Recheck §11–§17. Still not delivered: rotation/scale editing, UE6 editor/Play/Stop, engine Scene
   Graph runtime/render, Verse/TIB bridge, packaging. UE6 build remains gated on a dedicated host with
   RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-position-editor-selected.png`,
`evidence/canonical-position-editor-moved.png`, `evidence/canonical-position-editor-invalid.png`,
`evidence/canonical-entity-position-edit.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 19. 23 December (fourteenth pass) — QA checks for canonical rotation and scale editing

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

```bash
CLI=tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll
dotnet "$CLI" set-rotation "$ROOT" scenes/main.scene <entityId> 0 90 15
dotnet "$CLI" set-scale    "$ROOT" scenes/main.scene <entityId> 2 0.5 3
```

Expect `entity <id> <name> rot=0,90,15` and `scale=2,0.5,3`; the `.scene` transform must contain
position unchanged, rotation `[0,90,15]` and scale `[2,0.5,3]`. `verify`/`scene-graph` must restage and
keep the position unchanged. Invalid values:

- `set-rotation ... NaN 0 0` → `ERROR: Transform rotation X, Y and Z must be finite numbers within ±1000000.`
- `set-scale ... 2000000 1 1` → `ERROR: Transform scale X, Y and Z must be finite numbers within ±1000000.`

### UI checks

1. Open a project with Root and Child; select Child. Expect **Entity transform** with Position /
   Rotation / Scale rows filled from the canonical transform and the note showing all three vectors.
2. Set Rotation Y=90, Z=15 and click **Set rotation**. Expect `.scene` rotation `[0,90,15]`, position
   and scale unchanged; inputs/note update; preview mapping unchanged (it maps position only).
3. Set Scale X=2, Y=0.5, Z=3 and click **Set scale**. Expect `.scene` scale `[2,0.5,3]`, position and
   rotation unchanged; list/inputs/note update; digest changes.
4. Enter `NaN` in Rotation X and click **Set rotation**. Expect `Entity transform rotation X, Y and Z
   must be finite numbers within ±1000000.` and no `.scene`, digest or preview change; process alive.
5. Recheck §11–§18. Still not delivered: rotation/scale rendering in the preview, UE6 editor/Play/Stop,
   engine Scene Graph runtime/render, Verse/TIB bridge, packaging. UE6 build remains gated on a dedicated
   host with RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-transform-editor-selected.png`,
`evidence/canonical-transform-editor-rotation-set.png`,
`evidence/canonical-transform-editor-scale-set.png`,
`evidence/canonical-transform-editor-invalid-rotation.png`,
`evidence/canonical-entity-transform-edit.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 20. 23 December (fifteenth pass) — QA checks for rotation/scale preview markers

Lead-verified on the rebuilt Release product; QA should repeat independently.

1. Open a project with Root and Child whose Child transform has non-default rotation/scale (or set them
   via §19). In the scene preview each box must show `r rx ry rz · s sx sy sz` and a marker bar.
   For 2D, the marker shows Z rotation and X/Y scale (clamped 0.35..2.25): e.g. rotation [0,90,15] and
   scale [2,0.5,3] must draw a wide, thin bar rotated about 15°; default Root (0,0,0 / 1,1,1) draws a
   short horizontal blue bar.
2. Change Rotation Z (e.g. 15 → 90) and click **Set rotation**. Expect the `.scene` rotation to update
   and the preview marker to rotate to vertical while node text/note update. Change Scale X/Y (e.g. to
   1.5/1.5) and click **Set scale**. Expect the marker to become shorter/thicker and the `.scene`,
   node text and note to refresh; position/rotation must be preserved.
3. The note must include `marker rotation Z / scale X,Y` for 2D (or `marker rotation Y / scale X,Z`
   for 3D) and still say `not a UE6 render, engine Scene Graph object or Play session`.
4. Check shared-position groups: markers use amber colour with `shared N/M`; wrapping at 4 per row and
   shared_groups side-by-side offset must still work (§17). Rotation X/Y (or X/Z for 3D) and the unused
   scale axis are canonical data only in the value line/note; marker scale is clamped.
5. Recheck §11–§19. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph runtime/render,
   material/lighting/camera rendering, Verse/TIB bridge, packaging. UE6 build remains gated on a
   dedicated host with RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-preview-marker-rot15-scale2x05.png`,
`evidence/canonical-preview-marker-rot90.png`,
`evidence/canonical-preview-marker-scale15.png`,
`evidence/canonical-scene-preview-rotation-scale.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 21. 23 December (sixteenth pass) — QA checks for 3D marker axes and 3D shared wrapping

Lead-verified on the rebuilt Release product; QA should repeat independently.

Create a disposable 3D project with Root at (0,0,0); five children Shared1..Shared5 at (0,5,4); and child
Yawed at (4,0,2) with rotation [10,60,20] and scale [2,1,0.5]. `scene-graph` should report dimension=3d
entities=7 links=6 and those positions. In the UI:

1. Shared1..Shared4 must appear in row 1 (amber, shared 1/5..4/5); Shared5 must appear in row 2
   (shared 5/5), proving 3D shared-position wrapping at 4 per row. They must appear at the top (Z=4),
   not offset by Y=5.
2. Yawed must appear at right/middle with a wide thin marker rotated about 60° — the 3D marker uses
   **Y yaw rotation and X/Z scale**, ignoring rotation X/Z and scale Y. Its box text must show
   `x 4 y 0 z 2` and `r 10 60 20 · s 2 1 0.5`.
3. The note must include `positions mapped X/Z · marker rotation Y / scale X,Z · 5 entities share 1
   transform position and wrap side by side at 4 per row (marked shared N/M)`.
4. Select Yawed; change Rotation Y 60→0 and click **Set rotation**: `.scene` rotation becomes
   [10,0,20] and the marker refreshes to horizontal thin. Change Scale X/Z 2/0.5→1/1.5 and click
   **Set scale**: `.scene` scale becomes [1,1,1.5] and the marker refreshes shorter/thicker horizontal;
   position/rotation preserved. Root and Shared1..5 remain unchanged; process alive.
5. Recheck §11–§20. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph runtime/render,
   material/lighting/camera rendering, Verse/TIB bridge, packaging. UE6 build remains gated on a
   dedicated host with RAM/swap headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-preview-3d-wrap-yawed-initial.png`,
`evidence/canonical-preview-3d-wrap-yawed-selected.png`,
`evidence/canonical-preview-3d-yaw-zero.png`,
`evidence/canonical-preview-3d-scale-xz.png`,
`evidence/canonical-scene-preview-3d-wrap-yaw.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 22. 23 December (seventeenth pass) — re-verification of 3D UI edit refresh and UE6 gate

Lead re-verified the 3D marker refresh directly from **UI edits** (not just re-opening the initial scene) on
`Three D Wrap`, profile `games-profile21`:

1. Initial Yawed rotation [10,60,20], scale [2,1,0.5]: wide thin marker rotated 60°; box text
   `x 4 y 0 z 2 · r 10 60 20 · s 2 1 0.5`.
2. Selected Yawed, changed Rotation Y 60→0, clicked **Set rotation**: immediate `.scene` read gave
   rotation [10,0,20], scale [2,1,0.5] unchanged; preview marker refreshed to horizontal thin; box text
   `r 10 0 20 · s 2 1 0.5`; inputs/note updated (`rotation x 10 y 0 z 20`).
3. Changed Scale X 2→1 and Z 0.5→1.5, clicked **Set scale**: immediate `.scene` read gave scale
   [1,1,1.5], rotation [10,0,20] and position [4,0,2] preserved; preview marker refreshed to
   shorter/thicker horizontal; box text `r 10 0 20 · s 1 1 1.5`; inputs/note updated
   (`scale x 1 y 1 z 1.5`); Shared1..5 wrapping and Root unchanged; process alive.
4. Final `verify`: `verify=ok project=Three D Wrap scenes=1 sceneEntities=7 assets=0 map=8 digest
   9b0611858d7ccc943c8a228fee855bc3c4a204e31984aabc8a8d5e354ab92649`.

UE6 build readiness rechecked: the pinned checkout still has only `EpicClang`,
`UnrealBuildAccelerator`, `WhyInclude` under `Engine/Binaries/Linux` (no `UnrealEditor`). Disk is 315 GB
free, but memory is 31 GiB total / 22 GiB available with swap 3.9 GiB of 4 GiB used and other workers
active. No dedicated RAM/swap headroom; no UE6 Setup/UBT was started. Editor build/launch/Play/Stop remains
gated on a dedicated host.

Lead evidence: `evidence/canonical-preview-3d-edit-initial.png`,
`evidence/canonical-preview-3d-edit-rotation-y0.png`,
`evidence/canonical-preview-3d-edit-scale-xz.png`,
`evidence/canonical-scene-preview-3d-ui-edit-refresh.txt`.


## 23. 23 December (eighteenth pass) — QA checks for multi-scene selection and editing

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

- `dotnet ... scenes "<projectRoot>"` prints `SCENES count=N main=<id>` plus one `SCENE id= name= dimension=
  entities= path=` line per scene (`main=true` on the main scene).
- `set-position`/`set-rotation`/`set-scale <root> scenes/hangar.scene <id> ...` writes only that scene;
  `verify` should report `scenes=2 sceneEntities=...` and a changed digest.

### UI checks

1. Create a 2-scene project (Main + Hangar) with a child entity and distinct transforms in each. Open it:
   **Scene** selector must show `Main · 2d · …` or `3d`, and the preview/entity list must show Main's
   entities only. Open the selector and choose Hangar (mouse item or keyboard Down+Enter): selector,
   preview, preview note and Entity transform list must switch to Hangar.
2. Select a Hangar entity, change Position/Rotation/Scale and click the Set buttons: only
   `scenes/hangar.scene` must change; `scenes/main.scene` must be byte-identical; preview must refresh
   from the Hangar scene; status should name `scenes/hangar.scene`.
3. Switch back to Main: Main preview/entities must be unchanged by the Hangar edits. Add entity/Attach C#
   must operate on the currently selected scene; Exposed C# Set value must write the scene where the
   property lives.
4. Recheck §11–§22. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph runtime/render,
   Verse/TIB bridge, packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom; no
   Setup/UBT was started.

Lead evidence: `evidence/canonical-multiscene-main-preview.png`,
`evidence/canonical-multiscene-hangar-preview.png`,
`evidence/canonical-multiscene-hangar-position-set.png`,
`evidence/canonical-multiscene-hangar-rotation-scale.png`,
`evidence/canonical-multiscene-switched-back-main.png`,
`evidence/canonical-multiscene-editing.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 24. 23 December (nineteenth pass) — QA checks for canonical Scene Tree rename/reparent

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

- `entities <root> <scenePath>` prints `ENTITY id= name= parent= components=` for each entity.
- `rename-entity <root> <scenePath> <entityId> <newName>` -> `entity <id> name="<newName>" parent=<id|->`.
- `reparent-entity <root> <scenePath> <entityId> <parentId|->` -> `entity <id> <name> parent=<id|->`.
- On a hierarchy Root <- A <- B, plus C under Root, and a second scene Other:
  - rename B and reparent C under Named B: ids unchanged; transforms/components preserved; only main scene
    changes; verify digest changes.
  - reject cycle A under Named B: `ERROR: Reparenting A under Named B would create a cycle in the scene hierarchy.`
  - reject self-parent: `ERROR: Entity A cannot be its own parent.`
  - reject duplicate rename C -> A: `ERROR: An entity named A already exists in scenes/main.scene.`
  - reject cross-scene parent id: `ERROR: The parent entity <id> does not exist in scenes/main.scene. Parents
    must be in the same scene.`
  - reparent A to `-` makes it a scene root; Other scene stays unchanged.

### UI checks

1. Open a project with the hierarchy above. Select B in **Entity transform**: **Entity hierarchy** name
   field and parent selector must populate from B; note must show B's id, parent name+id and that actions
   write only the canonical `.scene`.
2. Rename B to `Named B` and click **Rename entity**. Expect status naming the stable id and
   `materialized=false (no engine object)`; entity id, parent, Spinner component properties and transform
   remain; preview/list update to Named B.
3. Select C, choose Named B in the parent selector, click **Set parent**. Expect C's parent id changes to
   Named B's id; preview connector/list update; all other data preserved.
4. Select A, choose Named B as parent, click **Set parent** → `Reparenting A under Named B would create a
   cycle in the scene hierarchy.` File unchanged. Select C, type A in name field, click **Rename entity** →
   `An entity named A already exists in scenes/main.scene.` File unchanged.
5. Click **Close**, reopen the project from the list; renamed/reparented state must persist; second scene
   must be unchanged. Recheck §11–§23. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph
   runtime/render, Verse/TIB bridge, packaging. UE6 build remains gated on a dedicated host with RAM/swap
   headroom; no Setup/UBT was started.

Lead evidence: `evidence/canonical-tree-b-selected.png`, `canonical-tree-renamed.png`,
`canonical-tree-c-parent-chosen.png`, `canonical-tree-reparented.png`,
`canonical-tree-cycle-rejected.png`, `canonical-tree-duplicate-name-rejected.png`,
`canonical-tree-closed.png`, `canonical-tree-reopened.png`,
`evidence/canonical-tree-rename-reparent.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 25. 23 December (twentieth pass) — QA checks for component inspector removal

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

- `remove-component <root> <scenePath> <entityId> <componentId>` prints
  `entity <id> name="<name>" removed=<componentId> remaining=<Name:type,...>`.
- On a disposable project with Widget carrying Spinner + Mover: remove Spinner -> Widget id, parent,
  transform, Mover and its properties stay; Spinner gone; verify digest changes. Repeating the same
  removal reports `ERROR: The component <id> does not exist on entity Widget in <scenePath>`.
- On a HUD project where ButtonHandler is bound to Hud: removing ButtonHandler reports
  `ERROR: Component ButtonHandler is referenced by HUD Hud wiring; remove the HUD binding or HUD component
  before removing it.` and leaves the scene unchanged.

### UI checks

1. Open a canonical project, select an entity with components. **Components on selected entity** must list
   each component as `Name · type · script/resource · N properties · N bindings`; selecting one shows its
   id/type/entity/scene note and enables **Remove component**.
2. Click **Remove component** on a non-HUD-bound component. Expect status naming the component/entity ids
   and `Staged N items; materialized=false (no engine object)`. The entity id, parent, transform and other
   components must persist in the `.scene`; component list, Exposed C# properties and preview must refresh.
3. Close and reopen the project; removed component must stay gone and remaining component/properties intact.
4. On a HUD-bound target (e.g., ButtonHandler referenced by Hud), selecting it and clicking Remove component
   must show the HUD wiring refusal and leave the `.scene` unchanged; process stays alive.
5. Recheck §11–§24. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph runtime/render, Verse/TIB
   bridge, packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom; no Setup/UBT
   started.

Lead evidence: `evidence/canonical-components-list.png`,
`evidence/canonical-components-spinner-selected.png`, `evidence/canonical-components-after-remove.png`,
`evidence/canonical-components-remove-notice.png`, `evidence/canonical-components-reopened.png`,
`evidence/canonical-components-hud-refused.png`, `evidence/canonical-component-remove.txt`;
docs `CANONICAL-PROJECT-FORMAT.md`.


## 26. 23 December (twenty-first pass) — QA checks for generic component authoring

Lead-verified on the rebuilt Release product; QA should repeat independently.

### CLI checks

- `add-component <root> <scenePath> <entityId> <type> <name> <reference>` prints
  `component <id> name="<name>" type=<type> reference=<path>` and the component JSON.
- On a disposable project with an entity Widget (existing Mover, Speed=4) and a listed UI asset
  `ui/main.cui`:
  - `add-component ... Widget csharp Ticker scripts/Ticker.cs` creates `scripts/Ticker.cs`, adds a new
    `Ticker` component with a fresh 32-hex id and `methods` `["OnSpinClicked"]`; Widget id/parent/
    transform and Mover stay; other entities and the other scene file stay byte-identical.
  - `add-component ... Widget csharp Reuse scripts/Ticker.cs` reuses the existing script without
    creating a new file and gives the component a distinct id.
  - `add-component ... Widget cui OverlayHud ui/main.cui` adds a `cui` component with that resource
    and no bindings.
  - Rejections (no file changes, no script created): type `verse`; duplicate name (case-insensitive);
    name `9Bad`; `cui` reference not listed in `project.9to1game` (`ui/missing.cui`); `cui` path not
    under `ui/*.cui`; `scripts/../evil.cs`; missing entity id. Expected exact messages are in
    `evidence/canonical-component-author.txt`.
  - Adding a component to an entity in another scene leaves `scenes/main.scene` byte-identical.
- `verify <root>` digest changes and `stage` map includes every component id with
  `materialized=false`; `acceptance.py` must print `ACCEPTANCE=PASS`.

### UI checks

1. Open a canonical project, select an entity. **Components on selected entity** lists existing
   components; **Add component to selected entity** offers only `C# script (csharp)` and
   `CUI HUD resource (cui)`, a Component name field, a reference field, **Add component** and a note
   naming the target entity id/scene and the current type's reference rule.
2. With `C# script (csharp)` choose a name (e.g. `Ticker`) and reference `scripts/Ticker.cs`; click
   **Add component**. Expect the new component selected with its new id/type/reference note, the
   component list/properties/preview refreshed, inputs cleared, `scripts/Ticker.cs` created if it was
   missing, and the entity id/parent/transform/other components intact.
3. Switch to `CUI HUD resource (cui)`, choose a name (e.g. `OverlayHud`) and reference an existing
   listed UI asset (`ui/main.cui`); click **Add component**. Expect the new `cui` component selected
   and listed.
4. Rejections (scene hashes unchanged; process alive):
   - duplicate component name on the same entity → `Entity Widget already has a component named
     Ticker. Choose another name.`
   - unlisted UI resource (`ui/missing.cui`) → `The UI resource ui/missing.cui is not listed in
     project.9to1game. A CUI component must reference an existing listed UI asset; Add HUD button
     creates the starter ui/main.cui.`
   - invalid name (`9bad`) → `The component name must start with a letter or '_' and contain only
     letters, digits or '_'.` and no `scripts/Bad.cs` file.
5. Close and reopen the project; added components, properties and preview must persist; the other
   scene and sibling entities must be unchanged; staging remains `materialized=false` and no UE6
   editor object exists.
6. Recheck §11–§25. Still not delivered: UE6 editor/Play/Stop, engine Scene Graph runtime/render,
   Verse/TIB bridge, packaging. UE6 build remains gated on a dedicated host with RAM/swap headroom;
   no Setup/UBT started.

Lead evidence: `evidence/canonical-component-add-form.png`,
`evidence/canonical-component-add-filled.png`, `evidence/canonical-component-added-csharp.png`,
`evidence/canonical-component-added-cui.png`, `evidence/canonical-component-add-duplicate-refused.png`,
`evidence/canonical-component-add-missing-ui-refused.png`,
`evidence/canonical-component-add-invalid-name-refused.png`,
`evidence/canonical-component-add-reopened.png`, `evidence/canonical-component-add-summary.png`,
`evidence/canonical-component-author.txt`; docs `CANONICAL-PROJECT-FORMAT.md`.


## 27. 23 December — UE6 dedicated-host handoff and read-only preflight (not UE6 acceptance)

Product direction now prioritises the real Unreal-powered vertical slice; the next dependency is
the P0 UE6 editor build. No UE6 Setup.sh, UBT build, editor launch or Play was started here.

- Read-only preflight: `python3 tools/games/ue6/preflight.py --stage host` (also
  `--stage build-ready`, `--stage runtime-ready`, `--json`, `--help`). It only measures OS/CPU/RAM/
  swap/disk/GPU/tools, git revision, `Build.version`, dependency manifest rows and build artefacts;
  it never downloads, installs, builds, edits or launches UE6. Exit 0 = PASS, 2 = FAIL.
- Current VM result: `PREFLIGHT=FAIL stage=host failed=4 warnings=3` — 31.3 GiB RAM (minimum 64),
  21.6 GiB available (minimum 48), 4.0 GiB swap / 3.8 GiB used (minimum 32), VMware SVGA II GPU
  `0x15ad` (no hardware GPU/Vulkan). Disk passes at 311.9 GiB free (floor 300 GiB). `--stage
  runtime-ready` additionally fails `engine.setup`, `engine.sdk`, `engine.editor-binary`.
- Dependency footprint correction: `Commit.gitdeps.xml` has 131,600 files / 86,952 blobs / 12,349
  packs; blobs are 91.33 GB (85.05 GiB), compressed packs 34.30 GB (peak with cache 125.63 GB).
  The earlier 219.98 GB figure double-counted overlapping `Blob Size`, `Pack Size` and
  `Pack CompressedSize` rows.
- Handoff: `docs/development/v10.1/games/UE6-DEDICATED-HOST-HANDOFF.md` gives host minimums
  (64 GiB RAM minimum/128 recommended, 32 GiB swap, 300–500 GiB free disk, physical GPU + Vulkan,
  X/Wayland display, authorised Epic source/CDN access), exact checkout/Setup/UBT/launch/bridge
  commands, expected outputs and the return receipt. Coordination request `R-0027` filed to
  `gemini-compute`; `platform-engineering` and `qa-engineering` notified.
- QA-repeatable check (read-only): run `python3 tools/games/ue6/preflight.py --stage host --json`
  on this VM and confirm the same failures and the source facts (`revision
  8c550612d0b46732436a612bab768486ff220838`, `252273` tracked files, version `6.0.0 (UE6)`,
  no `UnrealEditor`, no `OneTimeSetupPerformed`, no SDK). Do not run Setup.sh/UBT on this shared VM.
- Unchanged acceptance status: UE6 steps 2–14 remain blocked; prior canonical authoring commits
  (`f8472c44b`) are engine-independent data workflows, not UE6 editor/render/Play evidence. The
  P1 bridge plugin remains source/contract-only until loaded in a real UE6 editor.

## 28. 24 December (twenty-second pass) — shared Scene Graph foundation, Content Browser creation gallery, template chooser and Component & Feature Directory

**Direction incorporated:** the 24 December clarifications treat the Scene Graph as a shared 9to1
foundation used by both Build's CUI editor and Games, with Games integrating Epic's Entity Framework;
built-in components are registered, versioned canonical capabilities (not generated C# copies per
project); and the Content Browser creation experience and Component & Feature Directory are core
product architecture, not extras.

### 28.1 Shared Scene Graph foundation (R-0035 / C-0025)

- Filed coordination request `R-0035` (`foundation-request`, critical, owner `platform-engineering`,
  requester `games-unreal`) and interface proposal `C-0025` (`interface-proposal`, CONTRACT_READY)
  proposing shared `Haven.SceneGraph` contracts, versioned registry, reflection, prefabs/templates,
  typed event bindings, serialisation and engine provider adapters. Notified `platform-engineering`,
  `deepseek`, `product-engineering`, `qa-engineering` (`N-00233`). Awaiting Foundations agreement on
  ownership/namespace; the candidate lives in a new shared assembly outside platform-owned
  `NineToOne.V10` files.
- New shared assembly `9to1 Workspace/shared/src/Haven.SceneGraph` (no engine, CUI, Avalonia or Games
  dependency) contains:
  - engine-independent documents: `SceneGraphDocument`, `SceneGraphEntity`,
    `SceneGraphComponentInstance`, `SceneGraphEventBinding`, `SceneGraphPrefab`, transforms and rich
    property value types (primitives, enums, arrays, nested structs, asset/entity/component refs,
    optional, vector, colour, validation ranges);
  - versioned `SceneGraphComponentDefinition` metadata (methods, typed events with payload fields,
    configurable/runtime properties, defaults, required/optional dependencies, environments, language
    bindings with truthful capability flags, native mappings, docs/examples) and `SceneGraphFeatureDefinition`
    bundles (provided components, dependencies, real UE6 plugin names);
  - `SceneGraphComponentRegistry`: provider registration, version resolution (`exact`, `>=`, `^`, `~`),
    dependency and feature resolution with missing/conflict reporting, provider/source-kind tracking;
  - `SceneGraphTemplateBuilder`: expands templates into ordinary entities and prefabs, resolves
    definitions, validates overrides and remaps bindings;
  - `SceneGraphDocumentValidator` + `SceneGraphBindingPlanner`: document/entity/cycle/property/binding
    validation, payload/parameter type compatibility, argument planning (`$`, `$payload.<field>`,
    `literal:`, `property:`);
  - `SceneGraphSerialization`: bounded canonical JSON for documents/prefabs and prefab instantiation
    with fresh ids and remapped binding targets;
  - `SceneGraphRuntime`: a real engine-independent canonical runtime implementing methods, typed event
    dispatch through bindings, time advancement, transforms/hierarchy, projectiles, hitscan/pellet/melee
    resolution, vehicle drive/drift/jump, character movement, AI/nav/perception, inventory/equipment/pickup,
    health/shield/damage receiver, physics/wind, trigger/spawner/timer/barrier/teleporter/sequence,
    camera/reticle/sound/animation/VFX/UI, capabilities, prefabs/templates, property edits, undo/redo
    and document export. Its capability flags truthfully report that it does not render frames or play audio.
- Built-in 9to1 provider: **50 components** across 19 visible categories (20th Fort Character category
  hidden and empty), **19 features**, and **20 templates** (19 visible; Fort Character hidden).
  - Categories: Core (2), Rendering (2), Character (1), Vehicle (7), Inventory (5), Combat (7),
    Physics (2), AI (2), Navigation (1), Input (2), Animation (2), Sound (2), VFX (1), UI (2), Camera (1),
    Networking (1), Utilities (6), Environment (1), Gameplay Systems (3). Fort Character is hidden and
    exposes zero components until Epic APIs exist.
  - APIs include the required depth for `Hitscan_Weapon` (fire mode/rate/range, magazine/starting
    ammunition/infinite/automatic reload/reload duration, damage + per-entity-type overrides + falloff +
    critical options, burst count/interval/cooldown, hip/ADS/movement spread + first-shot accuracy,
    recoil pattern/behaviour/recovery, runtime state and all listed methods/events), equivalent depth for
    projectile/pellet/melee weapons, health/shield/damage receiver, modular vehicle body/wheels/suspension/
    drive/window/drift/jump, inventory/item/item stack/pickup/equipment, input actions/configuration,
    animation/animation graph, sound/MetaSound PGC audio, Niagara effects, reticle/UI element, camera,
    networked identity, utilities and gameplay systems.
  - Native mappings are declared for real UE6 class paths observed in the live editor (transform,
    mesh, directional light, physics, replication, vehicle body/suspension/drive).
  - Built-in components are canonical capability references (`type: "component"`, `definition`,
    `definitionVersion`, `properties`, `eventBindings`); no source is copied into projects. User-authored
    C# components remain source resources.
- Templates: Main (`Blank` default, `Object`, `Player`, `User Interface`), Systems (`NPC`, `Creature`,
  hidden `Fort Character`, `Physics Object`, `Vehicle`), Inventory (`Inventory System`, `Item`,
  `Ranged Weapon (Hitscan)`, `Ranged Weapon (Projectile)`, `Ranged Weapon (Pellet)`, `Melee Weapon`),
  Utilities (`Object Spawner`, `Trigger Zone`, `Audio Player`, `Sequence Player`, `Barrier`). Every template
  expands to ordinary components + typed bindings; the chooser's preview lists the actual resolved
  components/bindings, not hardcoded text.
- Verification (`evidence/scene-graph-foundation-acceptance-20261224.txt`):
  - `scene-graph-foundation check`: registry 1 provider / 50 components / 19 features / 20 categories /
    20 templates; all 19 visible templates instantiate and validate with 0 issues; Fort Character hidden;
    `SCENE_GRAPH_CHECK=PASS failures=0`.
  - `scene-graph-foundation runtime`: 59 runtime checks across hitscan, projectile, pellet, melee,
    vehicle, player, NPC, spawner, audio, sequence, teleport, inventory/equipment/pickup, prefab and
    undo/redo; `RUNTIME_CHECK=PASS failures=0`, no diagnostics.
  - `python3 tools/games/canonical/scene_graph_acceptance.py`: creates a disposable project, applies all
    19 visible templates and rejects hidden Fort Character, creates/parses a prefab asset, creates all 7
    script languages and all asset tile resources (including imported/generated real PNG/WAV/OBJ/JSON),
    attaches built-in components, edits properties, rejects runtime-property writes/dependency-unsafe
    feature disable, adds a typed binding, toggles capabilities and verifies reopen:
    `SCENE_GRAPH_ACCEPTANCE=PASS scenes=1 entities=20 assets=19`.
  - Baseline `tools/games/canonical/acceptance.py`: `ACCEPTANCE=PASS`.

### 28.2 Canonical project store additions

- `GamesCanonicalComponent` now supports type `component` with `definition`, `definitionVersion` and
  `eventBindings`; validation resolves the shared registry, validates rich property types and validates
  bindings through the shared planner. Existing `csharp`/`cui` validation is unchanged.
- New store operations (and CLI commands): `AttachBuiltInComponentAsync` (`attach-builtin`),
  `ApplyEntityTemplateAsync` (`apply-template`), `CreateEntityPrefabAsync` (`create-prefab`),
  `AddEventBindingAsync` (`bind-event`), `GetCapabilitiesAsync` / `SetCapabilityAsync`
  (`capabilities`/`enable-capability`/`disable-capability` with required-dependency refusal),
  `CreateScriptAsync` (`create-script` for 9#, Verse, C++, Rust, Python, Visual and C#),
  `CreateAssetResourceAsync` (`create-asset` for every gallery asset tile: imports where a source is
  required; otherwise real generated material/animation/data JSON, a valid modelled OBJ cube, a valid
  32×32 PNG, and valid PCM WAV tones), `ReadResourceAsync` / `WriteResourceAsync` for source resources.
- Capability state is persisted in `project.9to1game` metadata `sceneGraphCapabilities`
  (`enabledFeatures`, `enabledComponents`), seeded from default-enabled features. Creating a component or
  template enables missing required capabilities and returns the list of what was enabled. Disabling a
  feature required by another feature (for example Core by User Interface/Vehicle) is refused with the
  dependents. Fort Character remains hidden/unavailable.
- `SetPropertyAsync` now supports shared component properties, validates against shared property metadata
  and refuses read-only runtime state.
- UI template creation creates real starter `ui/main.cui` and lists it in `project.Ui`; prefabs are stored
  as reusable `.prefab` assets under `assets/prefabs/`.

### 28.3 Product CUI: Content Browser creation gallery, template chooser and Component & Feature Directory

- `GamesWorkspace.cui`: new header destinations **Create** and **Components** (visible when a canonical
  UE6 project is open), canonical-panel actions **Content Browser** and **Components & Features**, and
  full-page overlay hosts for the gallery and directory. All existing views unchanged.
- `GamesWorkspacePage.CreationGallery.cs`, `GamesWorkspacePage.AuthoringStudio.cs`,
  `GamesTemplateIllustration.cs`, `GamesWorkspacePage.ComponentDirectory.cs`:
  - **Creation gallery** with exact primary headings `Scene Graph` and `Assets`; searchable responsive
    tile grid; Scene Graph tiles (Scene, Entity Prefab, Entity, Component, Script); Assets categories
    (Material → Base Material/Object of Material; Sound → Sound Effect/Looping Audio/PGC Audio (MetaSound);
    Visual Effect (Niagara); Mesh → Imported Mesh/Modelled Mesh; Animation & Sequences → Skeletal/Object
    Animation, Animation Graph, Sequence; Data; 2D Texture; Other Asset Types → Video, Font, Data Asset,
    Physical Material). Categories with children open secondary tile galleries with Back, not a cascading
    context menu. Every tile has iconography, title, description and a real creation action.
  - Project source resources section lists real scripts/CUI/text assets and opens them in the Games code
    editor (`GamesCodeEditor`, shared source editing path) with atomic Save through the store.
  - **Template chooser** for Entity and Entity Prefab: large bold `Create Entity` / `Create Entity Prefab`
    headings, search, visible Main/Systems/Inventory/Utilities headings, illustrated 3D isometric template
    cards, right preview with large illustration, name, description, actual constituent components resolved
    from the shared registry, actual typed bindings and required capabilities, name/destination inputs,
    Cancel/Create, Blank selected by default, double-click detection (500 ms) to advance directly to
    creation, Fort Character completely filtered out, selected/hover/focus/pressed visuals.
  - **Component & Feature Directory** with Components/Features tabs, category filters, search over
    definitions/properties/methods/events, tile grid, details panel with Available/Installed/Enabled states,
    provider/source kind, docs, properties (config vs runtime), public methods, typed events, language
    bindings with truthful capability flags, native mapping, dependencies, plugin requirements, examples
    and Enable/Disable for project persisted through the canonical store with dependency refusals.
  - All controls bind to shared CUI theme resources (`CuiPanelBrush`, `CuiLineBrush`, `CuiTextBrush`,
    `CuiTextSoftBrush`, `CuiAccentPrimaryBrush`, `CuiAccentPrimaryForegroundBrush`, `CuiAccentSoftBrush`,
    `CuiButtonHoverBrush`, `CuiButtonPressedBrush`, `CuiInputSurfaceBrush`, `CuiFocusBrush`, etc.) so
    Professional, Glow and custom themes apply.
  - Canonical panel Inspector: shared component properties now list editable configuration only, accept
    typed JSON values, and a new typed event-binding section lets authors select source event, target
    shared component and target method and add a validated binding (`AddEventBindingAsync`). (Backend and
    store path exercised by CLI; the new panel controls load in the rebuilt product, but interactive
    add/remove from the Inspector was not yet lead-observed.)
- Real graphical editor session on private Xvfb `:91` with fresh HOME/data and the built Release product
  (no other worker display or profile touched):
  1. First-run `Continue locally` → Apps → Games → **New game project** → named `Orbit Forge` →
     canonical UE6 project created with scaffold and staged.
  2. Header **Create** opens the gallery; search `Texture` filters to the 2D Texture tile; selecting it
     opens a real creation form; **Create** wrote `assets/textures/new-2d-texture.png` (valid 32×32 RGBA
     PNG), listed the asset in `project.9to1game`, closed the gallery and updated the canonical panel notice.
  3. **Create → Entity** opens `Create Entity`, shows Main/Systems/Inventory headings with distinct
     illustrations, Blank selected by default; search `Hitscan` filters to Ranged Weapon (Hitscan);
     selecting updates the preview, component breakdown and auto-fills the entity name `Rifle`; **Create**
     wrote 12 ordinary shared components and 17 typed event bindings to `scenes/main.scene`, refreshed the
     canonical preview to show `Rifle`, and reopened correctly after an app relaunch.
  4. **Create → Script** opens the Script secondary gallery with 9#, Verse, C++, Rust, Python, Visual and
     C#; selecting Verse and clicking **Create** wrote `scripts/newscript.verse` and reported runtime
     capability truthfully; the resource appeared in the gallery's Project source resources.
  5. **Components** opens the Component & Feature Directory with 50 components; selecting Transform showed
     details, state pills and **Disable for project**; switching to Features showed 19 features (18
     enabled); searching `PGC` and clicking **Enable for project** on PGC Audio (MetaSound) persisted
     `9to1.feature.metasound` and `9to1.sound.pgc-audio` in `project.9to1game`.
  6. Relaunched the product from the same profile and confirmed the canonical project, its created entity
     and staged resources were restored. A previous UI click sequence exposed a crash in
     `ColumnDefinitions` parsing (`1.65*`); fixed to integer star weights and verified on relaunch.
- Evidence: `evidence/sg-creation-gallery-20261224.png`, `sg-template-chooser-20261224.png`,
  `sg-template-hitscan-selected-20261224.png`, `sg-script-created-20261224.png`,
  `sg-asset-create-form-20261224.png`, `sg-component-directory-20261224.png`,
  `sg-component-directory-native-20261224.png`, `scene-graph-foundation-acceptance-20261224.txt`.

### 28.4 Honest remaining gaps in this pass

- **Shared foundation ownership**: `Haven.SceneGraph` is a candidate; `C-0025` awaits
  `platform-engineering` agreement/integration. Build has not yet been wired to it in this worktree.
- **UE6 native provider / factories in the Directory and gallery**: a native Epic provider is now
  registered from real UE6 reflection (`GamesUe6NativeCapabilities`, 36 native Entity Framework component
  classes with 0–38 reflected properties captured from the live sandbox editor; provider `unreal-ue6`,
  feature `unreal-ue6.entity-framework`, plugin `EntityFramework`), and the Directory also discovers
  user-authored C# scripts directly from `scripts/**/*.cs` with parsed public properties/methods and an
  **Open source** action. Directory was lead-observed at 87 components (50 built-in + 36 native +
  1 user script); `Mesh (UE6)` showed 30 reflected properties and native provider labels
  (`evidence/sg-component-directory-native-20261224.png`). Native components are marked installed and
  toggleable through the same capability metadata; the existing project profile predates the native
  feature default and shows them Available until enabled. Remaining: third-party provider entries are
  supported by the registry API but none are installed; the gallery's asset tiles still create/import
  canonical project resources rather than invoking live UE6 `AssetTools` factories through the bridge;
  native methods/events are documented as engine-owned rather than fabricated; and native components are
  not yet attachable through the canonical store Inspector (only through the UE6 editor bridge).
- **UE6 runtime execution of 9to1 built-in components**: the shared canonical runtime executes them with
  real state/events/bindings, including prefabs/templates and undo/redo; mapping those behaviours onto
  UE6 native Entity Framework/Verse runtime for PIE remains modular extension work. The PIE commands
  (`play/pause/resume/stop`) were previously verified on the sandbox editor, but the new templates were
  not yet played inside UE6.
- **Inspector interaction**: typed binding add/remove and built-in property edit UI were added/updated and
  compiled; their interactive paths were not yet lead-observed end to end (CLI covers the store paths).
- **Themes/accessibility**: controls use shared CUI theme resources, but the new gallery/directory were
  observed only in the default Professional preset; Glow/custom-theme visual verification and full
  keyboard traversal audit remain.
- **Glow/Pro themes and localisation**: strings are English-only as elsewhere in Games.
- **Known interaction rough edges**: hover tooltips can overlap the detail panel while the pointer rests
  on a tile; modal overlays sit inside the content area leaving the app header visible; production
  promoted fixed overlay/accessible naming can follow from QA feedback.

## 29. 25 December (twenty-third pass) — embedded UE6 editor interaction, native asset bridge, persistent session and scene materialisation

**Scope delivered and verified interactively on the private Xvfb `:91` product session** with the
real UE6 `6.0.0-0+UE6` editor launched and owned by the product for `Orbit Forge` (evidence in
`evidence/ue6-embedded-editor-acceptance-20261225.txt`,
`evidence/ue6-assets-and-materialisation-20261225.txt` and the `ue6-*.png` / `sg-*-20261225.png`
screenshots):

- **Embedded UE6 editor session (Games CUI)**: header **UE6 Editor** launches the real editor for
  the canonical project's `.uproject` (handshake file `Saved/9to1/editor-bridge.json`, protocol 1
  per-launch token), connects the C# bridge client and adopts the main editor X11 window by
  `_NET_WM_PID` (largest top-level window of that process) into `UnrealEmbeddedEditorHost` inside
  the three-pane workspace: Scene Tree · embedded UE6 editor · Inspector. **Back to project**
  suspends the embedded window while keeping the editor process, bridge and session alive;
  **Close session** sends `quit` and stops only the editor this product launched.
- **Real editor operations through the CUI** (not mocks): New level (`/OrbitForgeGame/Maps/Main`
  content-plugin map, created/saved), Add entity (`Crate`, auto-selected in Scene Tree and
  selected in UE6; creating the first entity initialises the engine `ALevelEntity` root), native
  component add (`capsule_mesh_component`), logged property edit (`radius` 34→60 resolved to the
  reflected Verse `__verse_0x017FA8F0__Radius`), transform apply (250/50/150 via real
  `SetEntityTransform` transaction), Undo/Redo (`TRANSACTION UNDO/REDO`), Delete entity + Undo
  restore, Remove component + Undo restore, Save (`save_all_dirty_levels`, real `.umap` write),
  PIE Play/Pause/Resume/Stop with authored state preserved after Stop, Close session, and
  persistence across editor close/reopen. Selecting an entity in the tree selects it in UE6 (the
  viewport shows the capsule selection outline) and the tree reports the real entity/component
  state.
- **Session/native-window defects fixed**: 600 s cold-DDC handshake wait with progress + explicit
  failure/retry (180 s previously failed while shaders compiled); window adoption retried on the
  1.5 s status poll with layout-size fallback and `-nohighdpi`; viewport assigned to grid column 1
  (Scene Tree no longer covered); reopening the session no longer throws "already has a visual
  parent Grid"; reopening after a connection loss shows **Start editor again** with a truthful
  closed state; hidden editor window survives Avalonia native-host destruction by moving to the
  X root unmapped and is reparented back on resume with the same PID; auxiliary UE6 top-level
  windows (separate Content Browser, notifications) are kept unmapped so they do not cover the
  9to1 CUI; stale Inspector fields are cleared when no entity is selected; created entities are
  auto-selected by new id (UE sanitises spaces in names).
- **Bridge native asset creation** (`asset.factories`, `asset.create`) using real UE6
  `AssetTools`/factories: verified creation of Material (`MaterialFactoryNew`), Material Instance
  (`MaterialInstanceConstantFactoryNew` with auto-created base parent), SoundWave imports
  (`SoundFactory`, generated/canonical WAV), MetaSoundSource (`MetaSoundSourceFactory`), Niagara
  System (`NiagaraSystemFactoryNew`), LevelSequence (`LevelSequenceFactoryNew`), Texture2D import
  (`TextureFactory`, real PNG), StaticMesh import (Interchange, OBJ with UVs), FontFace import
  (`FontFileImportFactory`, real TTF), FileMediaSource (`FileMediaSourceFactoryNew` + source
  path), PhysicalMaterial (`PhysicalMaterialFactoryNew`). `animation.skeletal` returns a truthful
  `source_required` refusal without a skeleton source and `animation.object`, `animation.graph`,
  `data.table`, `other.data-asset` return truthful `canonical_only` reasons (UE6 `UDataAsset` is
  abstract; DataTable needs a row struct; no generic object-animation asset). The import helper
  falls back to verifying the destination asset when UE6 leaves `imported_asset_paths` empty.
- **Gallery integration**: when a UE6 session is live (visible or hidden with Back to project),
  creating an asset tile first writes the canonical project resource and then creates the
  matching native UE6 asset under `/<ContentPlugin>/9to1/<Folder>/`; the notice reports both.
  Verified by creating canonical `scenes/arena.scene` and Material `SteelPlate` →
  canonical `assets/materials/steelplate.9material.json` + native
  `/OrbitForgeGame/9to1/Materials/SteelPlate.uasset` while the editor session was hidden, then
  resuming the same editor session.
- **Scene materialisation** (`scene.materialize` bridge + **Materialize scene** toolbar button):
  reads the selected canonical `.scene` through the canonical store, resolves each shared
  component definition through the shared registry and sends entities with authored transforms,
  hierarchy, declared native mapping (`NativeMapping` class path) and authored property values
  (`propertiesJson` string to stay within the bridge protocol's JSON nesting limit). Verified on
  Main: `Root` and `Rifle` created in the real level, `mesh_component` added with collidable /
  visible / castShadow values applied, second run reuses (0 created / 2 reused / 1 existing
  component), only unmapped authored properties (`Material`, `Tint` on `mesh_component`) reported;
  PIE Play/Stop preserves the materialised entities; Save persists them and reopening the editor
  reloads them. Ten built-in component instances on `Rifle` have no native UE6 class yet and are
  reported truthfully; they remain executed by the shared canonical runtime, not yet inside UE6
  PIE.
- **Requirements coverage register**: `docs/development/v10.1/games/REQUIREMENTS-COVERAGE.md`
  records every assignment requirement with status, evidence and remaining work.
- **Checks**: Release `Haven.Desktop` build 0 errors; `scene_graph_acceptance.py`
  `SCENE_GRAPH_ACCEPTANCE=PASS scenes=1 entities=20 assets=19`; `acceptance.py`
  `ACCEPTANCE=PASS`.

**Remaining after this pass**: interactive verification of the canonical Inspector typed binding
add/remove, built-in property editing, source resource editor and double-click template advance;
Entity Prefab creation flow; component tile attach flow in the product UI; Component Directory
attach/third-party entries; Glow/custom theme visual verification; built-in 9to1 component
runtime inside UE6 PIE (extension module/Verse component work); Foundations review/wiring of the
shared `Haven.SceneGraph` foundation (R-0035 / C-0025); upstream UE6 asset factory registry audit
document.

### 29.1 Authoring interaction pass (same day)

- Canonical Inspector properties are now scoped to the selected component (`Properties on
  selected component`, read-only value field until selection, JSON value hint); verified editing
  `Mesh.Visible` true→false on `Rifle` in `scenes/main.scene`.
- Typed event bindings can now be removed as well as added: `RemoveEventBindingAsync` on
  `IGamesCanonicalProjectStore` / store, CLI `remove-binding`, binding-list selection and
  **Remove selected binding**. Verified in the product: `OnFire → Reticle.ShowHitMarker(critical =
  literal:false)` added (12→13 bindings) and removed (13→12).
- Verified the Entity Prefab chooser (`Create Entity Prefab`), double-click advance (500 ms) on
  `Physics Object` → `assets/prefabs/physicsobject.prefab` created/listed; the **Create →
  Component** picker (86 components, states, search) → `Health` attach form → `9to1.combat.health`
  attached to `Rifle` with default configuration properties; source resource editor open and
  atomic save (`scripts/newscript.verse`); and the Glow theme across canonical panel, creation
  gallery and Component Directory. Evidence: `evidence/scene-graph-authoring-interaction-20261225.txt`
  and `evidence/sg-*-20261225.png`.

### 29.2 Shared Automations Graph projection and UE6 asset factory audit

- **Typed bindings → shared Automations Graph**: `GamesSceneGraphAutomationGraph` (in
  `Haven.Application/Games`) projects the declarative event bindings of a canonical Scene Graph
  entity into an `AutomationGraphDefinition` (same codec/nodes/ports/edges used by Visual script
  resources). Nodes carry shared Scene Graph metadata (`scene-graph.event` and
  `scene-graph.method` categories, definition id/version, component id, payload/argument metadata).
  Store method `CreateVisualGraphAsync` + CLI `create-visual-graph` + Inspector **Create visual
  graph** button. Verified: Rifle's 17 bindings → `scripts/visualrifle.9to1graph.json` with 29
  nodes and 17 edges (`sg-inspector-create-visual-graph-20261225.png`,
  `sg-automations-graph-visual-script-created-20261225.png`); acceptance check added to
  `scene_graph_acceptance.py`.
- **Upstream asset factory audit**: `docs/development/v10.1/games/UE6-ASSET-FACTORY-AUDIT.md`
  records the live `asset.factories` probe, gallery tile → engine factory table, additional
  upstream types and the missing functionality implemented for Games.
- Requirements coverage register updated (B4, D4, E1).

### 29.3 Authoritative specification read and traceability audit

- Read the revised platform specification notified in `N-00237`
  (`/home/jacob/.local/state/9to1-operations/2026-12-24-scene-graph-spec/9to1-V10.1-Platform-Specification(3).md`,
  SHA256 `21f5c3639bb5d9e9b3665c0a6eb389901d7139e13251e9257c997fe79d870c93`) and added **section I** to
  `REQUIREMENTS-COVERAGE.md`: clause-level traceability for F-IFACE.SG, G-ENG-01..05,
  G-ED-01..04, G-SG-01..16, G-ASSET-05, G-VIS-01 and GAMES-AT-04/09/16/17/18/19/20/21 with verified
  vs partial vs blocked/unverified status. Key honest gaps recorded there:
  - Build CUI has not been wired to the shared `Haven.SceneGraph` candidate by its owner; the
    F-IFACE.SG two-way Build↔Games acceptance is therefore unverified (R-0035 / C-0025 open).
  - The central editor region still hosts the stock UE6 editor window; the Games editor is only
    partly rebuilt in 9UI (G-ED-01/02).
  - 9UI transform tools/gizmos/snapping, viewport picking into the 9UI tree, full Inspector
    local/bound/read-only distinctions, and canonical edit undo are not implemented (G-SG-04..07).
  - Built-in 9to1 component APIs execute in the shared canonical runtime, not yet inside UE6 PIE
    (G-SG-13/14, G-VIS-01, GAMES-AT-09/19); no full no-code graph editor/lowering to Verse yet.
  - Third-party component providers and Guardian enforcement remain uninstalled/unintegrated; Freefall
    and source autocomplete metadata consumption is outside this worktree.
- Final checks: Release `Haven.Desktop` build 0 errors; `scene_graph_acceptance.py`
  `SCENE_GRAPH_ACCEPTANCE=PASS scenes=1 entities=20 assets=19`; `acceptance.py`
  `ACCEPTANCE=PASS`. Worktree clean apart from the pre-existing Avalonia vendor symlink type
  changes (`framework/CUI/vendor/Avalonia/external/Avalonia.DBus`, `XamlX`), which are preserved
  and untouched.

### 29.4 Customised entity → reusable prefab

- Canonical panel Entity hierarchy gained a `Prefab name` field (prefilled `<Entity>Prefab`) and
  **Save entity as prefab**. Store `CreatePrefabFromEntityAsync` copies the selected entity and
  its descendants into a validated `SceneGraphPrefab` with fresh entity/component/binding ids and
  remapped typed bindings; CLI `create-prefab-from-entity` and a `scene_graph_acceptance.py`
  check were added. Verified in the product: `Rifle` (13 components incl. attached `Health`,
  17 bindings) → `assets/prefabs/rifleprefab.prefab` listed as `RiflePrefab`
  (`sg-save-entity-as-prefab-20261225.png`). Acceptance: `SCENE_GRAPH_ACCEPTANCE=PASS scenes=1
  entities=20 assets=20`; `ACCEPTANCE=PASS`.

### 29.5 9to1 built-in component extension runtime executes inside real UE6 PIE

- **Modular project extension runtime**: each Games UE6 project content plugin
  (`Plugins/<ProjectGame>/`) now hosts `Content/NineToOneExtension.verse`. The scaffold copies the
  canonical source from `9to1 Workspace/Games/Source/Unreal/GamesProjectExtension/NineToOneExtension.verse`,
  adds `VersePath`/`VerseVersion`/`VerseScope`/`EnableSceneGraph` to the `.uplugin` and additively
  enables `VersePrint` + `UnrealEngineExperimental` in the `.uproject` (existing scaffolded projects
  upgrade missing entries only). `GamesUe6ExtensionRuntime` maps shared definition IDs to Verse
  component classes; `scene.materialize` prefers the extension class path over `NativeMapping` and
  mirrors scalar configuration/runtime properties while leaving complex authored value types in the
  shared canonical runtime.
- **Eight 9to1 components implemented as UE6 Scene Graph Verse components**: Health, Shield,
  Hitscan_Weapon, Timer, Reticle, Camera, Animation, Sound (`nine_to_one_*_component`, reflected at
  `/<ProjectGame>/_Verse.<class>`; 44 reflected classes = 36 native UE6 + 8 extension). Verse compile
  succeeded and the Materialize notice dropped the extension property mismatches (`propertyIssues`
  empty for all materialised extension components).
- **Real UE6 PIE execution verified**: materialised `Rifle` (Hitscan_Weapon, Animation, Sound,
  Reticle, Camera, Health) and `RuntimeProbe` (Health `MaxHealth=100 StartingHealth=40
  RegenerationPerSecond=10 RegenerationDelay=0`; Timer `Duration=1 AutoStart=true Repeat=3`), saved
  the level, closed the session, relaunched the app, reopened the project and ran PIE. Extension
  component state persisted in `Main.umap` (startingHealth=40, regenerationPerSecond=10, repeatCount=3)
  and during Play `LogVerse`/on-screen `Print` showed each component simulating, Health regenerating
  50→60→70→80 and Timer completing intervals 1/2/3; Stop returned cleanly. Evidence:
  `evidence/ue6-extension-runtime-20261225.txt`, `evidence/ue6-extension-materialized-20261225.png`,
  `evidence/ue6-extension-materialize-notice-20261225.png`, `evidence/ue6-extension-pie-20261225.png`.
- **Honest scope**: 8 of 50 built-in components have a Verse engine runtime; the remaining built-ins
  stay in the shared canonical runtime until further extension components are added. Typed event
  bindings and component methods are not yet dispatched to these Verse components in PIE; no
  no-code graph lowering to Verse yet.
- Requirement coverage rows F3, G-ENG-05, G-SG-09/11/13/14, GAMES-AT-09/19 updated.
