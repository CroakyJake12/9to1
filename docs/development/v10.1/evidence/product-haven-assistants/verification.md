# Haven Desktop — Assistant catalogue/configuration/proactivity/lifecycle V10 integration verification

**Verified:** 2026-12-25T10:58:30.702232+00:00

**Workflow ID:** `product.haven-assistants-ui.catalogue-config-proactivity-lifecycle`

## Integration

- `V10AssistantService` consumes canonical `V10Runtime.SpacesAssistant`; registered in `App.axaml.cs`.
- **Real Assistants NativeUI**: `IAssistantsV10ContractSource` added to `HavenOS.Assistants.NativeUI`; `V10AssistantContractSource` is supplied from `NativeAssistantsDesktopPage` into `AssistantsNativeCuiSurface`/`AssistantsCuiBindings`; `AssistantsHome.cui` renders the Assistant contract panel with a refresh action.
- **Reachable production surface**: `HomeSettings.cui` renders `home-settings-v10-assistant` under **Settings → Tabs & address**, backed by `V10AssistantService`; Refresh assistant contract refreshes canonical state.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Launched source-built Haven Release, clicked Continue locally.
2. Clicked the real **Assistants** entry: the real Spaces/Assistants route opened and displayed the genuine dependency message `Assistants is not ready in this Home profile. Complete setup and retry.` (`assistants-route-setup-required.png`). The fresh profile lacks the installed Spaces package/root required by the native Assistants dependency owner; no fixture/state injection was used.
3. Opened `browse://home/settings/settings-haven-tabs-address` in the production address bar. The real Settings → Tabs & address page loaded canonical V10 runtime state.
4. Scrolled to **Assistant contract integrity (V10)**: rendered canonical Assistant contract state across catalogue, conversation layout, configuration boundaries, proactivity, lifecycle, secondary conversations and outcome:
   - catalogue cards three across wide / portrait-marker-name-role-state-context / separated Main row Open up-right arrow / Configure sliders + Conversations speech bubbles / Create Assistant plus / Manage dropdown beside Lifecycle & proactivity / archived own group / distinct from task-delegated run;
   - conversation compact identity row / visible Workspace right-pane button then icon ellipsis options menu / right-aligned Configure-permissions rows / hover-open background / Workspace pane starts closed, remembers per Assistant, highlights while open, narrow dismissible overlay, closing preserves draft-active work, Escape focus restore;
   - configuration header identity+revision, unfilled Discard then filled Save definition tick, rounded accent tabs Identity/Resources/Memory & model/Proactivity, Identity/Resources/Memory panel field orders, labels above soft-filled inputs/focus outline, save validation/new revision/same identity/previous attributable, Discard only patch, shared owners Assistants/Specialists/Model Profiles/Spaces with reuse/distinct owner/revision/activation/scope, inherited-vs-overridden/effective restrictions and Basic/Advanced/Expert/specialist/model-role preservation;
   - proactivity Automatic starts panel first-row rule/scheduler help left + checkbox right, Trigger full-width, Scheduled time+Timezone row, Scope+Destination row, Quiet hours full-width, narrow stacking, missing-scheduler warning/inactive automatic execution, header Save, no unrelated access/no missed-event replay, eligible pending continuation;
   - lifecycle header identity/Current state panel, rounded badge then Pause/Disable/Archive/Delete dropdown, explanation box changes, filled Review + Make available when paused/disabled, centred confirmation identity/scope with X and Cancel-before-Confirm footer, Pause retains work/Disable prevents new automatic initiations/Archive discovery/Delete identity-private preserving shared, available-again no replay;
   - secondary conversations One identity separate conversations panel, Main permanent badge/no ordinary Archive, secondary Rename/Archive visible after Open, New conversation title + filled Create conversation plus under same Assistant, separate Archived conversations Restore at right edge, opening restores own messages/unsent draft;
   - outcome Aster logical State Ready, THR-04 persistent identities/ongoing goals, logical readiness not physical model residency, all contract sections satisfied=True — `assistant-settings-card.png`, `assistant-settings-bottom.png`.
5. Activated **Refresh assistant contract**: status updated to `Assistant contract refreshed for Aster (def-rev-3) from the canonical V10 runtime.` — `assistant-settings-refreshed.png`.
6. Killed and relaunched against the same profile, reopened Tabs & address and scrolled to the card: production Settings and canonical Assistant contract state reloaded; final desktop log contained no exception/failure lines — `assistant-settings-relaunch.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **333/333 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- The full Assistants Home page was not reachable in the fresh disposable profile because the real native dependency requires the installed Spaces package/root and reported `Assistants is not ready in this Home profile. Complete setup and retry.`
- The `AssistantsHome.cui` V10 panel integration is compiled and wired but was not rendered in this profile; rendered/exercised evidence is the real production Settings → Tabs & address Assistant contract card.
- Actual Assistant creation, card Configure/Conversations clicks, real configuration save/discard, proactivity scheduler save, lifecycle confirmations and secondary conversation create/archive/restore flows were not exercised in this UI run; they remain canonical runtime-contract verified only.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
