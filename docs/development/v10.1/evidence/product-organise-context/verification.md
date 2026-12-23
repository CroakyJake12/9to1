# Organise embedded conversation — partial product verification

**Date:** 2026-12-21
**Request:** R-0012 / C-0011 (V10-REQ-00513)
**Surface:** `composer.organise-context`

## Implemented / mounted

- `V10OrganiseContextService` projects canonical `IOrganiseContextService`.
- `OrganiseConversationHost` renders a synthetic-safe Organise panel (start/open,
  attach items, move/rename proposal, calendar change proposal, message draft
  open/update, search-result selection).
- Mounted through the real production shell `App.UnifiedWorkspaceHost` →
  `BrowseNativeWorkspace` + `BrowseWorkspace.cui`: the **Organise** top-bar
  button and `organise.conversation` native host now render in the real
  `Apps / New Tab / Files` shell.
- Guarded Release build: **Build succeeded, 0 Error(s)**.

## Real UI verification (Files)

Private Xvfb `:98`; disposable profile `/tmp/opencode/haven-r0010-home` +
`/tmp/opencode/haven-r0010-profile`; source-built Release binary.
Only synthetic records were used; no message was sent, no calendar change or
file move was applied.

1. Opened **Files** from the real shell. The **Organise** button rendered beside
   Context agent / Choose model. Clicking **Organise** opened the panel.
   Evidence: `organise-files-button.png`.
2. Clicked **Start conversation** (`organise-conv-1`, `files`, synthetic account
   `acct-synthetic-1`). Canonical `info.organise-context.json` recorded the
   embedded conversation and message; audit `conversation_started`.
   Evidence: `organise-started.png`.
3. Attached `item-1` (already in start request) and `item-2` via **Attach
   item**; audit has two `items_attached`; canonical items list has both.
   Evidence: `organise-attach-move.png`.
4. Clicked **Propose move or rename** (`move-1`): canonical state `proposed`,
   original `Inbox/Synthetic item`, destination `Archive/Synthetic item`.
   Nothing moved. Audit `move_rename_proposed`.
5. Clicked **Propose calendar change** (`calendar-1`, `event-1`): canonical
   state `proposed`, original `2026-12-22 09:00 Europe/London` → new
   `2026-12-23 10:00 Europe/London`. Nothing applied. Audit
   `calendar_change_proposed`.
   Evidence: `organise-attach-move.png`, `organise-calendar-message.png`.
6. Clicked **Open message draft** (`draft-1`, action `action-1`, recipient
   `synthetic@example.invalid`, subject `Synthetic draft`, body `Synthetic body;
   draft only.`), then **Update message draft**. Canonical draft state `draft`,
   `editable=true`, `sent=false`, one recipient; audit
   `message_draft_opened`, `message_draft_updated`.
   Evidence: `organise-calendar-message.png`, `organise-message-updated.png`.
7. Clicked **Open actual item** on synthetic search result `result-1` (source
   `files`). Canonical returned the neutral error **“The owning application for
   this target is not available.”** and did not create a selection
   (`searchSelections: []`); audit `search_result_unavailable`.
   Evidence: `organise-search-result-unavailable.png`.

## Outstanding gaps

- **Search-result selection did not succeed** for the synthetic fixture: the
  owning application for that target is unavailable. Successful actual-item
  selection (and retained source identity) is not yet verified.
- Only the **Files** app was exercised in real UI. Connect, Planner and
  Automations entry surfaces were not opened/tested in this pass.
- The panel renders a code-built Avalonia host mounted through the CUI object
  host; the authored `OrganiseConversation.cui` file is not yet the rendered
  source.
- R-0012 remains **ACKNOWLEDGED**, not `READY_FOR_INTEGRATION`.

## Additional entry-surface and foundation checks (2026-12-22)

- Home → Apps shows the Organise group with only **Files** and **Automations**
  installed; **Connect** and **Planner** are not present as installed apps in
  this disposable profile. Evidence: `home-organise-installed.png`.
- Selecting **Automations** opens the Automations tab and keeps the global
  **Organise** button/panel visible, but the Automations app itself reports
  `Couldn't open Automations — The original native app could not finish
  starting. Its owner is retained.` Evidence: `organise-automations-entry.png`.
- Search-result selection limitation is a foundation gap for this product setup:
  canonical `ResourceOpenService` resolves an owning `ApplicationRegistration`
  via `FindApplicationAsync(request.Owner)` and returns `missing-owner` when no
  application is registered for that owner/resource type. No product application
  registration is present for the synthetic `files` target, so the observed
  message `The owning application for this target is not available.` is the
  canonical foundation response; no selection was recorded.
- Still not `READY_FOR_INTEGRATION`: Connect/Planner entry surfaces could not
  be opened here, Automations failed its own native start, search-result
  selection needs a registered owning app target, and the rendered panel remains
  the code-built Avalonia host rather than the authored CUI file.

## Authored CUI rendering check (2026-12-22)

- The production host now renders the authored `OrganiseConversation.cui` through
  `CuiRichParser` + `CuiSceneHost` (`OrganiseConversationCuiView`), replacing the
  code-built panel on the real Unified Workspace shell path.
- Release build: `Build succeeded, 0 Error(s)`.
- Real Files UI on disposable profile shows the authored CUI panel:
  `Organise embedded conversation`, canonical/synthetic safety note, and the
  `Start embedded conversation` form with CUI-rendered fields. Evidence:
  `organise-cui-rendered.png`.
- Gap: reopening the CUI on the persisted conversation does not yet auto-load
  `organise-conv-1`; clicking Start again returns canonical
  `An Organise conversation with this identity already exists.` (conflict, no
  change). The panel should open the persisted conversation on toggle instead of
  showing the start form. Evidence: `organise-cui-start-conflict.png`.

## Auto-load on panel show — verified (2026-12-22)

- `OrganiseConversationCuiView.InitializeAsync` now opens the persisted
  `organise-conv-1` conversation via canonical `OpenConversationAsync` after the
  CUI scene shows.
- Release build: `Build succeeded, 0 Error(s)`.
- Real Files UI on the disposable profile: opening **Organise** auto-loaded the
  persisted conversation. The authored CUI panel showed:
  - `Synthetic account · acct-synthetic-1`, Files app
  - editable message draft updated for 1 recipient, not sent
  - selected account and items: `Synthetic item` (`file · files:file:item-1@rev-1`,
    `files:file:item-2@rev-1`)
  - proposed move `move-1`: `Inbox/Synthetic item → Archive/Synthetic item`,
    state `proposed`, original remains in place until reviewed.
- Evidence: `organise-cui-auto-loaded.png`.
- Still outstanding: Connect/Planner entry surfaces unavailable in this profile;
  Automations native app failed startup; search-result selection needs a registered
  owning application (foundation missing-owner); no canonical app registration.
  R-0012 remains not `READY_FOR_INTEGRATION`.

## Automations entry surface verified after private-profile setup (2026-12-22)

- The earlier `Cold recovery requires a private current-principal directory…`
  startup error was the disposable fixture's permissions (home/profile were mode
  775 and database/key files not owner-private/single-link), not an app defect.
  Setting the disposable home/profile tree to owner-only `700`/`600` let
  Automations start normally and open its Saved automation library.
- With the Automations tab active, the global **Organise** button and authored
  `Organise embedded conversation` panel were verified: it kept the loaded
  `organise-conv-1` synthetic account/items and proposed move while Automations
  UI rendered independently. Nothing was sent or applied.
- Evidence: `organise-automations-verified.png`.

## Files search-result owning application and selection verified (2026-12-23)

- Created product `ApplicationRegistration` `app.files` (“Files”, version 10.1.0,
  entry point `files`, resource type `app.files`, supported platforms
  linux-x64/windows-x64/macos-arm64, open/create routes). Canonical
  `platform.host.json` records `apps["app.files"]`; audit
  `app.registration_changed allowed`.
- Registered canonical resource type `app.files/app.files` and synthetic actual
  resource `search-file-1@1` “Synthetic search result” owned by `app.files`.
  Audit `resource.type_registered`, `resource.created`.
- Also fixed a real usability defect: the Organise embedded conversation panel
  was clipped with no vertical scrolling, making the search-result section
  unreachable at 1438×893. Added `VerticalScrolling="True"` /
  `HorizontalScrolling="False"`; Release build succeeded with 0 errors.
- In the real Organise panel selected search result:
  - result `search-file-1`, source app `app.files`, revision `1`
  - canonical `info.organise-context.json` retained `selection-search-file-1`
    with `opened = true`, `outcome = "opened"`, target resource
    `app.files/app.files/search-file-1@1`, `retainedInTask = true` and source
    identity `search-result:search-file-1:app.files:app.files:search-file-1@1`.
  - UI message: “Selected search result search-file-1 opened the actual item
    app.files/app.files/search-file-1@1 and retains its source identity
    search-result:search-file-1:app.files:app.files:search-file-1@1 in the task.”
  - Audit `resource.opened allowed` and
    `organise_context.search_result_opened search-file-1`.
  - Evidence: `organise-search-result-selected.png`,
    `platform.host.json`, `info.organise-context.json`,
    `info.resources.json`, `audit-actions.txt`.

## Remaining platform/profile limitations

- Connect and Planner are not installed as Organise apps in this disposable
  profile; their app contexts exist only as synthetic canonical records, so
  installed-app launches for them cannot be exercised here.
- R-0012’s actionable Files search-result owner gap is resolved and the
  Files/Organise composer, attach, move proposal, calendar, message draft and
  search-result selection flows are verified in the real UI.
