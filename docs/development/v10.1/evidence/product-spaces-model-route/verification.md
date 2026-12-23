# D-0060 / QA-D-0018 — Spaces composer model route and header verification

- Date: 2026-12-23
- Product branch/worktree: `product/v10.1-production` in `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering`
- Base commit: `c83652809`
- Build: `Haven.Desktop.csproj` Release, net10.0, guarded low-memory build (`--floor-mib 1100`, `-m:2`); log `/tmp/opencode/build-d0060-fix6.log` — Build succeeded, 0 errors.
- Environment: disposable mode-700 HOME/profile `/tmp/opencode/haven-d0060e-home` + `/tmp/opencode/haven-d0060e-profile`; display `:98`; 1440×920. Offline draft only; Send was never clicked, no message/conversation was created and no live inference or external effect was attempted.

## Product changes verified

1. **Inline Home approval for an exact route save**
   - `HomeModelPickerCuiScene.SaveRouteAsync` presents any retained pending approval request before saving, and presents a newly created `ApprovalRequired` review once then retries the SAME route edit with its retained approval identity (bounded to two attempts).
   - `App.UnifiedWorkspaceHost.SharedControls.cs` wires `presentApproval` from the canonical `HavenOS.Home.NativeUI.HomeNativeApprovalWindowOwner` attached to the real `_home` and `_actualWindow`.

2. **Committed Home route reaches the original Chat**
   - `RouteNotifyingModelPickerProvider` notifies the shared `HomeModelSelectionSource` and applies the committed route to the captured original Chat page.
   - Root cause of the stale header: the route contract's `Category` is enum text `"Chat"` (persisted state category 2 / route key suffix `chat`), while the propagation guard compared it case-sensitively to `"chat"`. The guard never matched, so `ApplyCommittedRouteToOriginalChatAsync` / `ApplyCommittedHomeModelRoute` never ran after the save; the Home route was persisted but the Chat page stayed on its old `Hf` selection. The guard now uses `StringComparison.OrdinalIgnoreCase`.

3. **Header refresh when the Chat route/model changes**
   - `NewChatPage.SelectModel` and `ApplyCommittedHomeModelRoute` refresh the conversation header through `_scene.SetConversationHeader(..., SelectedModelLabel)`.

## Observed fresh-profile flow

| Step | Evidence | Observed |
| --- | --- | --- |
| 1. Spaces → New chat | `route-pending-selection.png`, `route-approval-inline.png` | Page renders; initial header `Model: Hf`. Selected `Qwen3.8-Flash-Next UD-IQ4_XS` (provider `dulche-local`). Popup showed `Route preference pending`; Save route submitted a route edit. |
| 2. First Save route | `route-approval-inline.png` | Inline Home dialog titled `Allow 9to1.home.models access?` with `models.routes.update`; Before: `No saved route.`; After: `Revision 1`, `Priority 0: enabled provider "dulche-local", model "qwen3.8-flash-next-unsloth-ud-iq4_xs"`; policy allows local/remote/fallback, disallows cloud/private-context-to-cloud, no provider or capability restrictions; buttons `Decline` / `Accept once`. |
| 3. Accept once | `route-saved-header-updated.png` | Route saved; popup shows `Current route choice` with `Qwen3.8-Flash-Next UD-IQ4_XS` checked; chat header updates to `Model: Qwen3.8-Flash-Next UD-IQ4_XS`; top-bar model control updates from `Hf` to `Qwen3.8-Flash-N...`; draft remains visible. |
| 4. Close picker | `route-saved-picker-closed.png` | Draft `offline draft for route check` remains in the composer; Send control is enabled (white circular arrow). |
| 5. Composer text entry | `composer-typed-after-route-save.png` | At the real text-entry row the draft has focus/selection; typing ` + more` inserted at the caret mid-draft (`offline draf + moret for route check`), confirming typed input and focus. The earlier y≈803 click was on the composer's button row, not the text row (~y≈758); it did not focus the field. |
| 6. Relaunch same profile | `relaunch-persisted-route.png`, `relaunch-picker-saved-model.png` | After killing and relaunching the same HOME/profile, Spaces → New chat still shows header `Model: Qwen3.8-Flash-Next UD-IQ4_XS` and top-bar Qwen; reopening the picker shows the saved model selected with `524,288 context`. |

## Persisted route state

`home-route-state.json` extracts the route record from `/tmp/opencode/haven-d0060e-profile/Home/state.json` after acceptance:

```json
{
  "RouteId": "home.model-route:home.profile:1316a689-d687-44cd-a730-bd05a601af8a:chat",
  "Revision": 1,
  "Scope": 0,
  "ScopeId": "1316a689-d687-44cd-a730-bd05a601af8a",
  "Category": 2,
  "Candidates": [
    {
      "Model": {
        "ProviderId": "dulche-local",
        "ModelId": "qwen3.8-flash-next-unsloth-ud-iq4_xs",
        "ArtifactRevision": null,
        "StableKey": "dulche-local:qwen3.8-flash-next-unsloth-ud-iq4_xs:current"
      },
      "Enabled": true,
      "Order": 0,
      "ReasoningLevelId": null
    }
  ]
}
```

`home-route-state.json` contains the complete raw route record (including policy fields).

## Honest limits

- The composer "ignores typed text / Send never enabled" claim from the original QA report was already withdrawn in the prior QA increment and was not reproduced here at the correct text-entry row. Typed draft text is visible and Send is enabled; no composer-code fix was needed for that claim.
- Send was not clicked because this investigation forbids a live send / external effect. Message creation, assistant response (QA-D-0019 / D-0062), conversation persistence beyond route state, and offline inference were not verified.
- The `Hf` → Qwen header after route save was previously wrong; this verification shows the exact fix and reopening state.
- Graceful close remains a separate known defect (D-0061); relaunch here used termination of the process and re-open, not clean window close.
- No Platform/Developer foundation change was needed for this defect; the root cause and fix are product-owned.
