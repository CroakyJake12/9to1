# Settings → Contextual agents product verification (partial: empty state)

**Date:** 2026-12-20  
**Request:** R-0004 / C-0004 (V10-REQ-00505)

## Implemented

- Added `V10ContextualAgentService` over canonical `IContextualAgentService` (list/activate/stop/close-host).
- Added Settings → Local → **Contextual agents** destination and authored CUI panel:
  - contextual-agent rows with display name, labelled state, version/entry point and failure component/remedy;
  - selected-agent detail with state/version, entry point, workspace, declared/granted capabilities, active lease/allocated resources, durable work references and failure;
  - **Activate**, **Stop**, **Close host** and **Refresh** actions;
  - explicit empty state when no contextual agents are registered.
- Wired `V10ContextualAgentService` into Desktop DI and Home Settings.

## Real UI verification

- Opened Settings → Local → Contextual agents on private Xvfb `:98` with the disposable profile.
- The canonical empty state rendered without errors:
  > **No contextual agents**  
  > No contextual agents are installed yet. Agents registered by Haven or an app appear here.
- Evidence: `contextual-agents-empty.png`.

## Limitation

- Real row activation/stop/close-host and capability/lease failure interaction require a canonical registered contextual agent. No product surface yet registers a real contextual agent in this fresh profile; those interactions remain to be verified. Independent acceptance is pending.
