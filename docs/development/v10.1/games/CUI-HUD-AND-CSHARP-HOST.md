# Canonical CUI HUD button, event wiring and 9to1 C# host

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Status:** implemented and lead-verified in the real Games UI and CLI. C# executes in an
**ordinary non-transactional 9to1 in-process host**. The authored CUI HUD is **not rendered** by
the shared CUI runtime in this pass; no UE6 editor, Verse runtime, TIB-qualified bridge, engine
render or Play/Stop is claimed.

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
6. Reads public scalar properties into `GamesCsharpRunResult.Values` and unloads the context.

The result has `Transactional = false`. This host is **not** the UE6 editor/Verse runtime and does not
touch engine-owned state. TIB-01..06 remain the separate fail-closed contract; an ordinary C# call is not
treated as Verse transaction-aware.

## 4. UI wiring in the canonical panel

The panel has **HUD button and event wiring** with **Add HUD button** and **Click HUD button**, plus a
line describing the resolved wiring. On open/relaunch the HUD is discovered from the canonical scene and
CUI asset; `Click HUD button` is enabled only when the wiring resolves.

`Click HUD button` sends the canonical `spin.Clicked` event through the host wiring contract to the 9to1
C# host on a fresh component instance. It does **not** press a rendered CUI control: the authored HUD is
not rendered in this pass. The panel action is a test event for the explicit wiring and host.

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

## 6. Limits / next work

- **No rendered CUI HUD:** the shared CUI runtime has not displayed `ui/main.cui` and no pointer click
  on a rendered `Button` was exercised. The panel's Click HUD button is a canonical event test action.
- **No persistent host instance:** each click compiles and runs one fresh `ButtonHandler`; `ClickCount`
  therefore reads 1 each time. Long-lived host instances, multiple components and lifecycle callbacks are
  not implemented.
- **No engine state:** no UE6 editor/Scene Graph entity, transform, render or input; no Play/Stop.
- **No Verse transaction:** C# host calls are ordinary and `transactional=false`; TIB-01..06 remain
  fail-closed. No AutoRTFM or Verse commit/abort/retry exists.
- **No engine asset import:** asset import is canonical only.
- **No dedicated UE6 build host yet:** the UE6 editor build remains blocked on ≥300 GB free disk and
  enough RAM; this step did not alter that.
