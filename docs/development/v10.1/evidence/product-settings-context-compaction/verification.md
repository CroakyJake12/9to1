# Settings → Context compaction product verification

**Verified:** 2026-12-20  
**Request:** R-0003 / C-0003 (V10-REQ-00504)  
**Environment:** private Xvfb `:98` + Openbox; disposable `HOME=/tmp/opencode/haven-home`, `HAVEN_DATA_DIR=/tmp/opencode/haven-guardian-profile`; source-built integrated `Haven.Desktop` Release (0 errors).

## Implemented

- Added Settings → AI → **Context compaction** destination (`HomeSettingsCatalog`, canonical route `settings-compaction`).
- Added `V10ContextCompactionService` as a product adapter over canonical `IContextCompactionService`, resolving the most recent real conversation from `IConversationRepository`; no conversation means an explicit empty state, not fabricated data.
- Added `HomeSettingsDestinationPage.V10Compaction.cs` and authored CUI panel:
  - Conversation scope and policy revision header.
  - **Strategy** rows: Cumulative (Default), Summary, Disabled with selected accent outline/tint and explanations.
  - **Save for next response** only enabled while the draft differs from future policy.
  - **Active context & candidate** rows (current cycle strategy, active/candidate revisions, state, source cut, audit receipt) and candidate explanation.
  - **Records retained in every strategy** groups with check marks.
  - Shield-check boundary note explaining compaction changes model-facing context without removing independent records or permissions.

## Actual UI workflow and result

1. Opened Settings → AI → **Context compaction** in the real desktop. The page opened canonical compaction settings for the current conversation `78b5c341-140d-42a2-843c-e869c5fe4ce8`, policy revision `policy-r1`, with Cumulative selected as default and the retained-record list/note rendered.
2. Clicked **Summary**. The strategy draft switched to Summary with accent outline; **Save for next response** became enabled. Evidence: `context-compaction-summary-draft.png`.
3. Clicked **Save for next response**. UI showed policy revision `policy-r2`: *“Saved for next response: future policy changes from Cumulative to Summary; the current cycle retains Cumulative.”* Save became disabled; current cycle row remained Cumulative while future policy became Summary. Evidence: `context-compaction-saved.png`.

Canonical state in `trust.context-compaction.json` records the same conversation with `futurePolicyStrategy=Summary`, `currentCycleStrategy=Cumulative`, `policyRevision=policy-r2`.

## Limitations

- Only the recent-conversation projection is presented in Settings; full multi-conversation selection and correction/audit-receipt workflows are covered by the canonical service but not yet exposed as separate Settings controls.
- Independent acceptance remains pending.
