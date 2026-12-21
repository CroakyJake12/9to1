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
