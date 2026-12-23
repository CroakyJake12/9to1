# D-0062 / QA-D-0019 — Spaces response failure and recovery verification

- Date: 2026-12-23
- Product branch/worktree: `product/v10.1-production` in `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering`
- Base commit: `6b805c10b`
- Release build: `Haven.Desktop.csproj` net10.0, guarded low-memory build (`--floor-mib 1100`, `-m:2`); 0 errors (`build-release.txt`).
- Focused tests: 2 passed, 0 failed (`test-run.txt`) — canonical recovery CUI and failed-retry reuse of the existing user turn.

## Exact underlying failure (native blocker)

QA's retest of `6b805c10b` (profile16, Qwen route) and the real disposable profile used here both show the native Dulche model cannot load in this guest:

`Model loading failed. The selected physical GPU is offline or absent: rtx5080`

`native-inference-gpu-offline-blocker.png` records that real Home picker state (saved Qwen route selected, GPU error shown). No GPU/host change was made. The failure when sending is not a model reply: Dulche accepts the request, emits an SSE error with the GPU/device message, and its incomplete-run stop settlement also fails. The resulting `AggregateException` joined the provider failure and cleanup failure; the old product catch replaced it with the generic `9to1 could not complete that response.` and offered only `Recover conversation`.

## Product changes

1. **Useful canonical failed-response state**
   - `ChatRecovery.cui` extends the authored canonical CUI recovery surface with a response-failure card: title, exact failure detail, `Retry` and `Change model` actions.
   - `ChatRecoveryBindings` maps `Recovery.ResponseVisible/Title/Detail/CanRetryResponse/CanChangeModel` and dispatches `chat.recovery.retry` / `chat.recovery.change-model` through the CUI action pipeline.
   - `NewChatPage.ResponseFailure.cs` extracts the actionable reason from joined/aggregate failures (skipping cleanup wrappers; keeping `The selected physical GPU is offline or absent: rtx5080`), removes the empty streamed `Working…` assistant placeholder, and shows the failure card instead of a generic message or fake assistant response.
   - The legacy status node is suppressed while the failure card is visible, and the shared composer's generic action-failure banner is not triggered for a handled provider failure. The actual exception causes remain retained for close/observation.

2. **Retry without duplicating the user turn**
   - `RetryFailedResponseAsync` routes through the existing regeneration/original-send path for the already committed user message.
   - `NewChatPage.Regeneration.cs` handles a failed latest user turn by reusing the existing persisted user input and current branch (`existingUserInput`), so no new user message is appended.
   - It revalidates `chat.send` and safety/model gates, preserves the composer draft and pending attachments, and does not bypass permission waiting or safety locks.
   - On a repeated failure the same single user turn remains and the failure card returns; no assistant message is stored.

3. **Change model through the shared picker**
   - `ChangeModelRequested` routes from the CUI action through `SpacesBrowseAppContentSession` to the host's `IHavenSharedControlGateway.OpenModelPickerAsync` (the same shared Home picker used by the top bar). `MainView` uses its existing model selector; floating Overlay states the same preserved-state guidance.
   - Opening/closing the picker does not change the conversation, saved route, draft or failure card.

## Verification run (disposable local fixture; no model reply)

Because the native model is blocked by the real GPU/offline condition, the UI flow was exercised with the local Unix-socket fixture `/tmp/opencode/d0062-fixture-server.py` (labelled local-only test; one loaded model; `/v1/chat/completions` returns the real guest SSE error `The selected physical GPU is offline or absent: rtx5080`; stop endpoint reports the incomplete run unconfirmed; it never emits model tokens or a successful completion). Fresh mode-700 HOME/profile `haven-d0062f-*`, 1440×920, display `:98`; fixture listed in `fixture-requests.txt`.

| Step | Evidence | Observed |
| --- | --- | --- |
| 1. Send on selected route | `failure-cui.png` | User message `offline fixture diagnostic prompt` stored; no assistant message stored. Failure card: `Haven could not complete this response.` / `qwen3.8-flash-next-unsloth-ud-iq4_xs: The selected physical GPU is offline or absent: rtx5080` with enabled `Retry` and `Change model`; no `Working…` row and no generic legacy line. |
| 2. Preserve draft | `failure-preserves-draft.png` | Typed `draft after failure` into composer while failure card visible; draft appears and stays while failure state remains. |
| 3. Retry | `retry-no-duplicate-user-message.png`, `fixture-requests.txt`, `db-check.json` | Clicking `Retry` made a second `/v1/chat/completions` attempt; `db-check.json` shows conversations=1, messages=1 (the same user message), turns=1, saved draft=`draft after failure`. Failure card reappeared with the same detail; draft remained visible. |
| 4. Change model | `change-model-opens-shared-picker.png`, `change-model-picker-models.png`, `after-change-model-close.png` | Clicking `Change model` opened the shared Home model picker; dropdown lists `qwen3.8-flash-next-unsloth-ud-iq4_xs`; conversation header, single user message, failure card and draft remained. Closing the picker preserved all state. |

## Honest limits

- No successful model reply, provider token or paid/cloud inference was faked or performed. The real native failure is a guest GPU/device blocker (`rtx5080` offline/absent); no hardware/GPU change was attempted.
- Change model verified routing to the shared picker and state preservation; selecting a different real provider model and a successful retry were not possible with the single-model local failure fixture and were not claimed.
- The earlier composer-ignores-typing claim was not reproduced at the actual clickable input row; D-0062 is the response failure/recovery path.
- D-0065 (post-relaunch header/top-bar `Hf` while the saved route picker still shows Qwen when the route resolver cannot resolve the unavailable model) remains a separate low-severity open product defect and is not claimed fixed here.
- Graceful close remains D-0061.
