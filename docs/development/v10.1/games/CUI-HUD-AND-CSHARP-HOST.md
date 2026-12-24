# Canonical CUI HUD button, event wiring and 9to1 C# host

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Status:** implemented and lead-verified in the real Games UI and CLI. The authored `ui/main.cui`
is **rendered through the shared CUI runtime** inside the canonical panel, and real pointer clicks
on the rendered Spin button reach `ButtonHandler.OnSpinClicked` through the explicit wiring contract
in **ordinary non-transactional persistent 9to1 in-process host sessions** — one session per target
component. Two pointer clicks reused one `ButtonHandler` instance and reported `ClickCount = 2` (session
invocation 2). Multiple CUI buttons dispatch to different C# components, with one session each; declared
`OnReady` runs once at session start and `OnExit` runs once at release. Every listed CUI HUD asset is
now loaded with its own `CuiControlLoader` and rendered as one root in a vertical preview stack; a two-UI
project rendered both roots and clicking a button from each dispatched to its bound component with
independent sessions. Public scalar component state can now be saved to a **profile-owned runtime state
directory separate from the canonical project/staging files** and restored across relaunch; stale state is
ignored when the script or canonical exposed properties changed (reported as `stateStale=true`), and a
visible **Reset runtime state** action clears the open project's saved runtime state for recovery.
Malformed CUI (now naming the offending UI asset path), a missing `ui/main.cui` file, an unlisted UI
asset, duplicate UI paths, duplicate button events and corrupt saved state are refused with visible
errors. No UE6 editor, Verse runtime, TIB-qualified bridge, engine render or Play/Stop is claimed.

## 1. Canonical CUI HUD asset and scene wiring

`AddHudButtonAsync` on the canonical store creates:

- `ui/main.cui` — a real CUI document with a Page, Container, Text and Button `spin`:

  ```xml
  <Cui version="1">
    <Page id="hud-page" accessible-name="Game HUD">
      <Container id="hud-content" Type="Vertical Stack" margin="16" CellGap="12">
        <Text id="hud-title" text="Hud Slice" font-size="20" font-weight="Bold" />
        <Button id="spin" Content="Spin" AccessibleName="Spin the player" MinHeight="34" Padding="14 6" FontWeight="650" />
      </Container>
    </Page>
  </Cui>
  ```

- a C# handler component `ButtonHandler` (`scripts/ButtonHandler.cs`) on Root when no existing C#
  component declares `OnSpinClicked`; the starter now declares `Methods = ["OnSpinClicked"]` and a real
  no-argument method:

  ```csharp
  public void OnSpinClicked()
  {
      ClickCount++;
      LastAction = "Spin clicked";
  }
  ```

- a `cui` component `Hud` on the same entity, `Resource = "ui/main.cui"`, with the explicit binding:

  ```json
  { "sourceId": "spin", "event": "Clicked", "targetComponentId": "<ButtonHandler id>", "targetMethod": "OnSpinClicked" }
  ```

- the `Ui` entry in `project.9to1game` and restages the derived map. A failed write restores the
  previous canonical scene/project and removes newly written files.

`GamesCanonicalComponent` now has `Methods` (C# public method names) and `Bindings` (CUI button event
connections). `ValidateScene` validates method identifiers/uniqueness, requires a C# target with a declared
method for every CUI binding, and refuses bindings on C# components or methods on CUI components.

## 2. Explicit host event-wiring contract

`GamesHudHostContract.cs` (`Haven.Application.Games`):

- `ReadButtons(cuiText)` parses the CUI document as XML, requires a `Cui` root, unique Button ids and
  a bounded button count (128); invalid CUI throws `GamesHudWiringException("invalid_cui", …)`.
- `Resolve(scene, hud, ui, buttons)` requires:
  - the HUD component is `cui`, references the listed UI asset and has at least one binding;
  - every source button id exists in the CUI document (`unknown_button`);
  - the event is exactly `Clicked` (`unsupported_event`) — no other event is advertised;
  - the target component exists and is a C# component (`unknown_target`, `non_csharp_target`);
  - the target method is declared by that C# component (`unknown_target_method`);
  - no unknown/duplicate binding is silently ignored.
- This is a wiring/validation contract; it does not render CUI or claim engine rendering.

## 3. Ordinary 9to1 C# host

`GamesCsharpComponentHost.cs` (`Haven.Application.Games`) is a real in-process host for **ordinary
non-transactional C# component methods**:

1. Reads the bounded project-relative script (2 MiB limit, no link, strict UTF-8, no NUL).
2. Compiles it in memory with Roslyn (`CSharpCompilation`, platform metadata references, Debug).
   Compile errors throw `GamesCsharpHostException("compile_failed", …)` with the compiler message.
3. Loads the assembly in a collectible `AssemblyLoadContext`, finds the public class in
   `NineToOne.Games.Gameplay` with the requested public no-argument method.
4. Applies the canonical exposed scalar properties to the instance, type-checking each
   (`property_missing`, `property_readonly`, `property_mismatch`).
5. Invokes the requested method (`method_missing`, `method_failed` with the thrown exception).
6. Reads public scalar properties into `GamesCsharpRunResult.Values`.

`Invoke(component, method, token)` is the one-shot helper: it starts a session, invokes once and
disposes the session. `StartSession(component, method, token)` returns a live
`GamesCsharpComponentSession` that keeps the compiled assembly, one component instance and its applied
canonical properties alive. Each `session.Invoke(method, token)` calls the same instance and reports
`SessionInvocations` (1, 2, …) and `ReusedInstance` (true from the second call). `Dispose()` unloads the
collectible `AssemblyLoadContext`. A method that throws or a failed load disposes the session and reports
`method_failed`/`load_failed`; the panel then releases the session so the next click starts cleanly.

Lifecycle methods are ordinary 9to1 host calls declared in the component's canonical `Methods` list:
`OnReady` is invoked once by `StartSession` after instantiation and exposed property application, and
`OnExit` is invoked once by `Dispose` before the collectible assembly is unloaded. A missing `OnReady`
refuses session creation with `method_missing`; a missing/throwing `OnExit` is recorded on the session
(`ExitInvoked = false`, `ExitError`, and `ExitValues` only when it succeeded) and never prevents unload.
These are not UE6 lifecycle callbacks and carry no engine state.

### Runtime state across relaunch, separate from canonical files

`GamesCsharpStateStore` (`Haven.Application.Games`) stores runtime-only public scalar state under a
caller-owned state directory as `<stateDir>/<projectId>/<componentId>.json`:

- schema `9to1.game-runtime-state`, version 1, plus `projectId`, `componentId`, `script`,
  `scriptSha256` (SHA-256 of the script bytes) and `canonicalHash` (SHA-256 of sorted canonical exposed
  property key/raw-value pairs) and `values`.
- Scalar values only (string, finite number, boolean), at most 128 properties, 16K string chars, 256 KiB
  file; atomic temp+rename; strict UTF-8; links refused.
- When `Load` finds a script or canonical-property hash mismatch it returns null with `stale=true`
  (state is ignored and overwritten on the next save), so canonical edits never apply stale runtime
  values; the result and panel notice expose `stateStale=true/false`. A missing file returns null with
  `stale=false`; malformed, wrong-project/component or over-limit state fails closed with
  `state_invalid`/`state_unreadable`; save failures report `state_save_failed`.
- `ResetProjectState(projectId)` removes only `<stateDir>/<projectId>/*.json` and `*.tmp` (refusing linked
  state folder/files; IO errors become `state_delete_failed`) and returns the count of removed component
  state files. It never touches canonical project or staging files.
- `StartSession` order becomes: instantiate → apply canonical exposed properties → restore saved state
  (public scalar properties with any setter, including non-public auto-property setters; computed
  read-only properties skipped) → `OnReady` → save state. Each `Invoke` saves public scalar values;
  `Dispose` runs `OnExit` then saves; state-save errors throw from Initialize/Invoke and are recorded in
  `StateSaveError` during Dispose without preventing unload.
- `GamesCsharpRunResult.StateRestored` reports whether saved state was restored.

The Games panel uses `<HAVEN_DATA_DIR>/Games/RuntimeState` (profile-owned, outside the project folder)
and has a visible **Reset runtime state** button in the HUD row. `ResetCanonicalRuntimeState` first
releases live sessions (running `OnExit`), then deletes this project's saved runtime state files and shows
the removal count, so a user can recover from corrupt/stale state without deleting files manually; the
next click starts fresh component instances and canonical/staging files are unchanged.
`hud-state <projectRoot> <stateDir> <buttonId> [...]` exercises save/restore in the CLI and
`hud-state-reset <projectRoot> <stateDir>` exercises the reset action; `hud`, `hud-session` and
`hud-dispatch` remain state-free process-local checks.

The result has `Transactional = false`. This host is **not** the UE6 editor/Verse runtime and does not
touch engine-owned state. TIB-01..06 remain the separate fail-closed contract; an ordinary C# call is not
treated as Verse transaction-aware. Profile runtime state is not UE6 SaveGame/Play state.

## 4. UI wiring, rendered CUI HUD and pointer click

The panel has **HUD button and event wiring** with **Add HUD button** and **Click HUD button**, plus a
line describing the resolved wiring. On open/relaunch the HUD is discovered from the canonical scene and
CUI asset; `Click HUD button` is enabled only when the wiring resolves.

### Rendered shared-CUI HUD

`RenderCanonicalHudAsync` (`GamesWorkspacePage.Canonical.cs`) reads the bounded `ui/main.cui` markup
through `ReadHudMarkupAsync`, then loads it with the shared runtime:

```csharp
loader = new CuiControlLoader(CreateGamesAtlasRegistry());
var loaded = loader.LoadMarkup(markup, hud.UiPath);
```

`GetHudAssetsAsync` reads and validates every UI entry listed in `project.9to1game` (path order), and
resolves all bindings across the scene's CUI components. A CUI component may reference only a listed UI
asset (`ui_not_listed`); duplicate UI paths are refused by project validation; duplicate button events on
one UI asset and more than 256 bindings are refused (`duplicate_binding` / `invalid_binding`). A listed UI
asset may have no wired buttons and still renders.

`RenderCanonicalHudAsync` creates one `CuiControlLoader` per listed UI asset, calls
`LoadMarkup(asset.Markup, asset.UiPath)` for each, and adds each rendered root as a child of one vertical
`StackPanel` placed in the panel's `ContentControl` (`games-canonical-hud-preview`). Any invalid asset
root/button disposes all loaders, hides the preview and reports the offending asset path; no partial or
false success is shown. The renderer finds each rendered `Button` in its own asset by the binding's
authored id (matching `Name` or `AutomationId`). Every bound button's own Avalonia `Click` event is hooked
to `ClickCanonicalHudAsync(binding, pressedRenderedButton: true)`; the panel's **Click HUD button** calls
the same method for the first binding with `pressedRenderedButton: false` as a canonical test event. The
two paths are distinguishable in the visible notice.

CUI owns `IsVisible` at built-in precedence and reverts raw native writes through
`CuiPropertyPresentation`, so preview visibility is set through
`CuiPropertyPresentation.Set(_canonicalHudPreview, "IsVisible", visible, CuiPropertyLevel.Instance, ...)`.

`Click HUD button` sends the canonical `spin.Clicked` event through the host wiring contract to the 9to1
C# host. It is a test event, not a rendered control press, and shares the panel's persistent session
for the open project.

### Persistent session lifetime in the panel

The panel now holds a dictionary of `GamesCsharpComponentSession` keyed by target C# component id.
Clicking a rendered CUI button resolves its explicit binding, finds that binding's target component and
reuses that component's session (starting one with `StartSession` on first use). Clicking another button
wired to another component uses that component's separate session; clicking another method on the same
component reuses the same instance. `ReleaseCanonicalHudSessions` disposes every session (running each
component's declared `OnExit`) when `ClearCanonicalHudRender` runs — on open, Add HUD, Stage again, any
canonical property/asset/entity/C# edit, render failure, Close — and on page disposal. Thus each target
`ButtonHandler` instance survives consecutive HUD clicks, and public scalar values are saved under the
profile runtime state directory; a relaunch restores them when the script/canonical fingerprints still
match, while a canonical file edit or host error releases the session and starts fresh state.

### Error paths

- Invalid CUI XML: the preview is not shown, `Click HUD button` is disabled, and the HUD line displays
  `HUD wiring/rendering error: The HUD CUI document is not valid XML: …` with the CUI/XML diagnostic.
- `ui/main.cui` removed while listed: project staging refuses `The file does not exist: …/ui/main.cui.`
  and the saved project is not opened; the list and process stay usable.
- UI entry removed from `project.9to1game`: the project opens, no preview is shown, `Click HUD button`
  is disabled, and the HUD line displays
  `HUD wiring/rendering error: The HUD resource ui/main.cui is not listed in project.9to1game.`
- No success is rendered for any refused path.

## 5. Verification

### CLI (disposable project)

$ dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll add-hud "/tmp/opencode/games-hud-cli/Hud Demo"

```text
hud ui=ui/main.cui button=spin (Spin) -> ButtonHandler.OnSpinClicked script=scripts/ButtonHandler.cs
```

$ dotnet … hud "/tmp/opencode/games-hud-cli/Hud Demo"

```text
HUD_EVENT spin.Clicked -> ButtonHandler.OnSpinClicked
HUD_HOST type=NineToOne.Games.Gameplay.ButtonHandler transactional=false
{
  "ClickCount": 1,
  "LastAction": "Spin clicked"
}
```

Refusal checks (scene temporarily mutated, then restored):

```text
ERROR[unsupported_event]: HUD event 'Hovered' is not supported. This host wires the Clicked event only.
ERROR[unknown_button]: The HUD binding refers to button 'spin9', which is not in the UI asset ui/main.cui.
```

### Real product UI

Fresh profile on Xvfb `:89` (`/tmp/opencode/games-profile12`), rebuilt Release product:

1. Created `Hud Slice`. HUD section showed “No HUD button yet…” and `Click HUD button` was disabled.
2. Clicked **Add HUD button**. Panel showed `HUD button spin (Spin) in ui/main.cui: spin.Clicked →
   ButtonHandler.OnSpinClicked. Wiring resolved; Click HUD button runs the 9to1 C# host.` Files appeared:
   `ui/main.cui`, `scripts/ButtonHandler.cs`; scene had C# `ButtonHandler` + CUI `Hud`; project had
   the Main HUD UI asset; staging map had 5 rows including `ui` (`component, component, entity, scene, ui`).
3. Killed/relaunched the same profile. HUD wiring reopened automatically with `C# components 1`,
   `assets 0`, `Staging 5 items · digest 757c8d6eb50`.
4. Clicked **Click HUD button**. Status and panel notice showed:

   ```text
   HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the 9to1 C# host (transactional=false): ClickCount = 1, LastAction = Spin clicked. No UE6 engine state was touched.
   ```

Evidence: `evidence/canonical-hud-wired.png`, `evidence/canonical-hud-host-click.png`,
`evidence/canonical-ui-hud-and-csharp-host.txt`.

### CLI persistent session

$ dotnet … hud-session "/tmp/opencode/games-hud-session-cli/Hud Session" 2

```text
HUD_EVENT spin.Clicked -> ButtonHandler.OnSpinClicked
HUD_HOST type=NineToOne.Games.Gameplay.ButtonHandler transactional=false persistent=true
HUD_INVOCATION 1 reused=false {
  "ClickCount": 1,
  "LastAction": "Spin clicked"
}
HUD_INVOCATION 2 reused=true {
  "ClickCount": 2,
  "LastAction": "Spin clicked"
}
```

`hud <projectRoot>` remains the one-shot check and still prints `ClickCount = 1`.

### Real product UI — rendered shared-CUI HUD and pointer click

Rebuilt Release product on Xvfb `:88` (`/tmp/opencode/games-profile13`, project `Hud Render`):

1. Relaunched the same profile. The canonical panel reopened with the HUD label
   `HUD button spin (Spin) in ui/main.cui: spin.Clicked → ButtonHandler.OnSpinClicked. Wiring resolved; …`
   and the shared CUI runtime rendered the authored HUD in the panel: the `Hud Render` title and the
   full-width `Spin` button. Staging was 5 items, digest `c1f7035e8667`.
2. Located the rendered `Spin` button's centre with a cropped gridded screenshot (x≈710, y≈771 in
   1440×920) and sent a real `xdotool mousemove 710 771 click 1`. The rendered Button's own `Click`
   event fired and the panel showed:

   ```text
   Rendered HUD button clicked. HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the 9to1 C# host (transactional=false): ClickCount = 1, LastAction = Spin clicked. No UE6 engine state was touched.
   ```

3. Error paths, each on the same rebuilt product and profile:
   - **Malformed CUI:** replaced `ui/main.cui` with invalid XML, relaunched. Process stayed alive;
     preview was absent; `Click HUD button` was disabled; the HUD line showed
     `HUD wiring/rendering error: The HUD CUI document is not valid XML: Name cannot begin with the '<' character, hexadecimal value 0x3C. Line 5, position 5.` Restored the file.
   - **Missing `ui/main.cui` file:** removed the file, relaunched. Process stayed alive; auto-restore
     refused the project with `Canonical project discovery failed: The file does not exist: …/Hud Render/ui/main.cui.` No panel opened and no C# ran. Restored the file.
   - **UI asset not listed:** removed the `ui` entry from `project.9to1game` while keeping the file,
     relaunched. Panel opened with 4 staging items, no preview, `Click HUD button` disabled, and
     `HUD wiring/rendering error: The HUD resource ui/main.cui is not listed in project.9to1game.` Restored the manifest.

Evidence: `evidence/canonical-hud-rendered.png`, `evidence/canonical-hud-rendered-click.png`,
`evidence/canonical-hud-malformed-cui.png`, `evidence/canonical-hud-missing-file.png`,
`evidence/canonical-hud-ui-not-listed.png`, `evidence/canonical-cui-hud-render-and-errors.txt`.

### Real product UI — persistent host session, two real pointer clicks

Rebuilt Release product again on Xvfb `:88` with the same profile `/tmp/opencode/games-profile13`
(project `Hud Render`, digest `c1f7035e8667`):

1. Relaunched and clicked the restored project row; the shared CUI runtime rendered `Hud Render` and the
   `Spin` button. First real pointer click at the rendered Spin button's centre (710, 771) showed:

   ```text
   Rendered HUD button clicked. HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the persistent 9to1 C# host (transactional=false, session invocation 1): ClickCount = 1, LastAction = Spin clicked. No UE6 engine state was touched.
   ```

2. The longer notice moved the layout; the rendered Spin button background was then at y=814..847
   (x=295..1128). A second real pointer click at its centre (710, 830) showed:

   ```text
   Rendered HUD button clicked. HUD event spin.Clicked ran ButtonHandler.OnSpinClicked in the persistent 9to1 C# host (transactional=false, session invocation 2): ClickCount = 2, LastAction = Spin clicked. No UE6 engine state was touched.
   ```

   `ClickCount = 2` (a public `ButtonHandler` property) and `session invocation 2` prove the two pointer
   clicks reused one component instance in one host session. Process stayed alive; no UE6 state touched.

Evidence: `evidence/canonical-hud-rendered-before-click.png`,
`evidence/canonical-hud-persistent-click-1.png`, `evidence/canonical-hud-persistent-click-2.png`,
`evidence/canonical-cui-hud-persistent-host.txt`.

### Multi-component event dispatch and lifecycle — CLI

Fixture `/tmp/opencode/games-multi-ui/Multi Hud` (project `Multi Hud`, id
`d32a4e4ff7ba4a90a7fce34284d719f6`, 7 staged rows, digest `15ac6e7d…`):

- Root: `ButtonHandler` (`OnReady`, `OnSpinClicked`, `OnExit`); child entity `Counter`: `ResetHandler`
  (`OnReady`, `OnResetClicked`, `OnExit`). One CUI `Hud` has `spin.Clicked → ButtonHandler.OnSpinClicked`
  and `reset.Clicked → ResetHandler.OnResetClicked`; `ui/main.cui` has both Buttons.

$ dotnet … hud-dispatch "/tmp/opencode/games-multi-ui/Multi Hud" spin reset spin reset

```text
HUD_INVOCATION button=spin event=spin.Clicked component=ButtonHandler method=OnSpinClicked session=1 reused=false ready=true { ClickCount: 1, ExitCount: 0, LastAction: "Spin clicked", ReadyCount: 1 }
HUD_INVOCATION button=reset event=reset.Clicked component=ResetHandler method=OnResetClicked session=1 reused=false ready=true { ExitCount: 0, LastAction: "Reset clicked", ReadyCount: 1, ResetCount: 1 }
HUD_INVOCATION button=spin event=spin.Clicked component=ButtonHandler method=OnSpinClicked session=2 reused=true ready=true { ClickCount: 2, ExitCount: 0, LastAction: "Spin clicked", ReadyCount: 1 }
HUD_INVOCATION button=reset event=reset.Clicked component=ResetHandler method=OnResetClicked session=2 reused=true ready=true { ExitCount: 0, LastAction: "Reset clicked", ReadyCount: 1, ResetCount: 2 }
HUD_EXIT component=ButtonHandler invoked=true error=none { ClickCount: 2, ExitCount: 1, LastAction: "Exited", ReadyCount: 1 }
HUD_EXIT component=ResetHandler invoked=true error=none { ExitCount: 1, LastAction: "Exited", ReadyCount: 1, ResetCount: 2 }
```

Lifecycle refusals (files restored after each check):

- Remove `OnReady` from `ResetHandler.cs` while the component declares it:
  `ERROR[method_missing]: The C# method 'OnReady' disappeared from ResetHandler.` Session creation fails
  closed; no click or `OnExit` ran.
- Duplicate the `spin.Clicked` binding:
  `ERROR[duplicate_binding]: HUD button 'spin' has more than one Clicked binding.`
- Remove `OnExit` from `ResetHandler.cs` while declared: the click succeeds and disposal reports
  `HUD_EXIT component=ResetHandler invoked=false error=The C# method 'OnExit' disappeared from ResetHandler.`

### Multi-component event dispatch and lifecycle — real product UI

Fresh profile on Xvfb `:88` (`/tmp/opencode/games-home19`, data `games-profile19`), project
`Multi Hud` (digest `12047086b060`). The shared CUI runtime rendered both authored buttons under the
`Multi Hud` title; the panel label showed `(+1 more wired button)`.

1. Pointer click on rendered **Spin** at (710, 744): `ButtonHandler` session invocation 1, `ready=true`,
   `ClickCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
2. Pointer click on rendered **Reset** at (710, 790): `ResetHandler` session invocation 1, `ready=true`,
   `ResetCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
3. Pointer click on rendered **Spin** again at (710, 771): `ButtonHandler` session invocation 2,
   `ClickCount = 2`, `ReadyCount = 1` (OnReady ran only once).
4. Pointer click on rendered **Reset** again at (710, 817): `ResetHandler` session invocation 2,
   `ResetCount = 2`, `ReadyCount = 1` (an extra Reset click later showed session invocation 3 /
   `ResetCount = 3`).

Each notice began `Rendered HUD button clicked. HUD event <button>.Clicked ran <component>.<method> in the
persistent 9to1 C# host (transactional=false, session invocation N, ready=true): … No UE6 engine state
was touched.` The process stayed alive throughout. This proves per-component session isolation, persistent
component state and one-time `OnReady` in the real UI.

Evidence: `evidence/canonical-multi-hud-rendered.png`, `canonical-multi-hud-spin-1.png`,
`canonical-multi-hud-reset-1.png`, `canonical-multi-hud-spin-2.png`, `canonical-multi-hud-reset-2.png`,
`canonical-cui-multi-component-lifecycle.txt`.

### Every listed CUI HUD asset rendered — two-UI fixture, CLI and UI

Fixture `/tmp/opencode/games-two-ui/Two Ui` (project `Two Ui`, id `4d89091fabde4f2eaa17e70587e8f8f4`,
9 staging rows, digest `be2a3356f815…`):

- `project.9to1game` lists `Main HUD -> ui/main.cui` and `Secondary HUD -> ui/secondary.cui`.
- `ui/main.cui` has Text `Main Hud` and Button `spin` (`Spin`) bound to `ButtonHandler.OnSpinClicked`;
  `ui/secondary.cui` has Text `Second Hud` and Button `reset` (`Reset`) bound to
  `ResetHandler.OnResetClicked`. Two CUI components (`Hud`, `Hud2`) reference the two listed assets.

CLI `hud-assets`:

```text
HUD_ASSETS count=2
HUD_ASSET path=ui/main.cui id=9a5a5428d70c43fbba6896ea2a625c6e name=Main HUD chars=399 buttons=spin->ButtonHandler.OnSpinClicked
HUD_ASSET path=ui/secondary.cui id=a4c2f7d4650b47d7bd027766fc9f716f name=Secondary HUD chars=424 buttons=reset->ResetHandler.OnResetClicked
```

CLI `hud-dispatch … spin reset spin reset`: ButtonHandler session 1/`ClickCount 1`, ResetHandler
session 1/`ResetCount 1`, ButtonHandler session 2/`ClickCount 2`, ResetHandler session 2/`ResetCount 2`,
both `ready=true`, `ReadyCount 1`; both exits `invoked=true` with `ExitCount 1`/`LastAction "Exited"`.
Corrupting `ui/secondary.cui` fails with
`ERROR[invalid_cui]: HUD asset ui/secondary.cui: The HUD CUI document is not valid XML: … Line 4, position 3.`
(files restored; `verify` digest `be2a3356f815…`).

Real rebuilt product UI on Xvfb `:88`, fresh profile `games-profile21`:

- The panel label read `HUD button spin (Spin) in ui/main.cui: spin.Clicked → ButtonHandler.OnSpinClicked
  (+1 more wired button) across 2 UI assets. …`.
- The preview stacked both rendered roots: `Main Hud` with `Spin` and `Second Hud` with `Reset`.
- Real pointer click on the rendered `Spin` from the first root: `ButtonHandler` session invocation 1,
  `ready=true`, `ClickCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
- Real pointer click on the rendered `Reset` from the second root: `ResetHandler` session invocation 1,
  `ready=true`, `ResetCount = 1`, `ReadyCount = 1`, `ExitCount = 0`.
- On the final rebuilt binary after relaunch: Spin click → `ButtonHandler` session invocation 2,
  `ClickCount = 2`; Reset click → `ResetHandler` session invocation 2, `ResetCount = 2`; both remained
  `ReadyCount = 1`, `ExitCount = 0`. Process stayed alive; no UE6 state was touched.

Evidence: `evidence/canonical-two-ui-rendered.png`, `canonical-two-ui-spin-1.png`,
`canonical-two-ui-reset-1.png`, `canonical-two-ui-spin-2.png`, `canonical-two-ui-reset-2.png`,
`evidence/canonical-cui-two-ui-assets.txt`.

### Saved runtime state across relaunch — CLI and real UI

CLI on `State Hud` (project id `af685406ecb04522ad82f65e5874fcc2`, state dir
`/tmp/opencode/games-runtime-state-cli`):

- Run 1: `restored=false`, `ClickCount = 1`; run 2 in a new process: `restored=true`,
  `ClickCount = 2`. The state JSON lives under the separate state dir; canonical project files and verify
  digest (`ac49d0f7c780…`) were unchanged.

CLI lifecycle + multi-component on `Multi Hud` (state dir `/tmp/opencode/games-runtime-state-cli-multi`):

- Run 1: Spin `ClickCount 1/ReadyCount 1/ExitCount 0`; Reset `ResetCount 1/ReadyCount 1/ExitCount 0`;
  exits saved `ExitCount 1/LastAction "Exited"` for both components.
- Run 2: both `restored=true`; Spin `ClickCount 2/ReadyCount 2/ExitCount 1`; Reset
  `ResetCount 2/ReadyCount 2/ExitCount 1`; exits `ExitCount 2`. This shows restored runtime values plus
  one-time `OnReady` increments and `OnExit` persistence across processes.

CLI invalidation/corruption (fixtures restored afterward):

- `{not json` state → `ERROR[state_invalid]: The saved C# component state is not valid JSON: …`.
- Appending a comment to `scripts/ButtonHandler.cs` → stale state ignored (`restored=false`, fresh
  `ClickCount 1`), then restored script → edited-hash state stale (`restored=false`, `ClickCount 1`), next
  run restores `ClickCount 2` (`restored=true`).

Real rebuilt product UI on Xvfb `:88` with profile `games-profile13` (`Hud Render`, digest
`c1f7035e8667`):

1. Clicked rendered Spin → `session invocation 1, ready=false, stateRestored=false`: `ClickCount = 1`.
   Profile state file created at `Games/RuntimeState/74400761…/192b03fe….json` with `scriptSha256`,
   `canonicalHash` and `values`.
2. Stopped and relaunched the app; `Hud Render` reopened with the same digest. Clicked rendered Spin
   again → `stateRestored=true`: `ClickCount = 2`, `LastAction = Spin clicked`. State file then read
   `ClickCount 2`. The state JSON is under the profile, not inside the project folder.

Evidence: `evidence/canonical-state-before.png`, `canonical-state-click-1.png`,
`canonical-state-relaunch-click-2.png`, `canonical-runtime-state-record.json`,
`evidence/canonical-cui-runtime-state-persistence.txt`.

### Real UI recovery — corrupt state, Reset runtime state, stale script

On rebuilt Release product, Xvfb `:88`, profile `games-profile13` (`Hud Render`, digest `c1f7035e8667`):

1. **Corrupt saved state:** overwrote the profile state file with `{not json`, relaunched and clicked the
   rendered Spin button. Process stayed alive; the panel/status showed:
   `The saved C# component state is not valid JSON: 'n' is an invalid start of a property name. Expected a
   '"'. LineNumber: 0 | BytePositionInLine: 1.` The preview/wiring stayed visible and the corrupt file
   was not silently ignored.
2. **Visible Reset runtime state:** clicked the new **Reset runtime state** button. Notice:
   `Reset runtime C# state for Hud Render: removed 1 saved component state file from the profile
   RuntimeState folder. Canonical files and staging were not changed; the next click starts fresh
   component instances.` RuntimeState held 0 files; digest stayed `c1f7035e8667`.
3. **Next valid click:** rendered Spin click showed `stateRestored=false, stateStale=false` and
   `ClickCount = 1`, `LastAction = Spin clicked`; a new valid state file was written.
4. **Stale script in UI:** appended a comment to the project's `scripts/ButtonHandler.cs`, relaunched and
   clicked rendered Spin. Process stayed alive; notice showed `stateRestored=false, stateStale=true` and
   `ClickCount = 1` fresh; state file was overwritten with the new script SHA-256. Script restored and
   state cleared afterward (`verify` digest `c1f7035e8667`).

CLI: `hud-state-reset` returned `removed=1` and left 0 files; `hud-state` reports `stale=true` after a
script edit and `stale=false` after reset (`ClickCount 1`, `restored=false`).

Evidence: `evidence/canonical-state-corrupt-ui-error.png`, `canonical-state-reset-action.png`,
`canonical-state-reset-fresh-click.png`, `canonical-state-stale-script-ui.png`,
`evidence/canonical-cui-state-recovery-ui.txt`.

## 6. Limits / next work

- **Rendered HUD is 9to1-side only:** `ui/main.cui` renders in the 9to1 shared CUI runtime inside the
  Games panel; it is not in a UE6 viewport or Play session.
- **Sessions are per open-project target component:** consecutive clicks on one component reuse its
  instance; another component gets its own session. A relaunch or Close releases the session and the next
  start restores profile-local runtime state for the same canonical script/properties; canonical file
  edits or a failed host call make saved state stale and start fresh. The preview renders every listed UI
  asset as a vertical stack of roots; unlisted UI assets are refused. No shared component dependencies,
  engine lifecycle, UE6 SaveGame or UE6-hosted state exists; runtime state is ordinary 9to1 profile JSON,
  not engine/Verse state. **Reset runtime state** clears only this project's profile state files.
- **No engine state:** no UE6 editor/Scene Graph entity, transform, render or input; no Play/Stop.
- **No Verse transaction:** C# host calls are ordinary and `transactional=false`; TIB-01..06 remain
  fail-closed. No AutoRTFM or Verse commit/abort/retry exists.
- **No engine asset import:** asset import is canonical only.
- **UE6 editor build still blocked (rechecked 23 Dec):** disk is now **316 GB free**, which exceeds the
  nominal ≥300 GB figure, but the pinned checkout still has no `Engine/Binaries/Linux/UnrealEditor` and
  the host has only **31 GiB RAM / ~20 GiB available with swap ~3.9 GiB of 4 GiB full** while other
  workers are active. This is not a dedicated UE6 build host; no UE6 Setup/UBT was started. A dedicated
  host with enough RAM/headroom is still required.
