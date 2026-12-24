# D-0065 / QA-D-0022 — Spaces model header after relaunch with saved route

- Date: 2026-12-24
- Product branch/worktree: `product/v10.1-production` in `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering`
- Base commit: `8b1b35f31`
- Release build: `Haven.Desktop.csproj` net10.0 Release, guarded low-memory build (`--floor-mib 1100`, `-m:2`); 0 errors (`build-release.txt`).
- Focused tests: Home `HomeModelSelectionSource` test 1 passed (`test-home.txt`); Desktop model-presentation/failed-recovery regression set 8 passed (`test-desktop.txt`).

## Cause

On relaunch with a saved personal Home route (`home.model-route:...[profile]:chat`), the selected model cannot load in this guest (`The selected physical GPU is offline or absent: rtx5080`), so normal route resolution/catalogue admission can return no admitted model. `NewChatPage` then fell back to an unrelated catalogue model (`Hf`) or to `No model selected`, while the shared picker still read the saved route and showed `qwen3.8-flash-next-unsloth-ud-iq4_xs` selected with the GPU load failure.

## Fix

1. `HomeModelSelectionSource.ResolveConfiguredAsync` reads the authorised saved personal route and its enabled ordered candidate without requiring the provider/model to be currently resolvable. It preserves the real actor, route identity/revision, provider/model identities and truthful locality, and never invents reasoning metadata or an available selection.
2. `NewChatPage` uses that configured route fallback when route resolution or catalogue discovery cannot admit the saved model: the configured model name is retained as display-only `_selectedModel` for the Spaces header and top-bar presentation, while `_modelAvailability` stays `Unavailable`, Send remains gated off, and the existing local-model recovery row/Manage local models remains available.
3. `ReadModelPresentation` accepts the configured-only selection only when it matches the actually applied/committed Home route snapshot; stale/unavailable arbitrary catalogue descriptors still return null as before.
4. The route commit application path also uses the configured fallback when the newly saved route cannot currently resolve, preserving its configured name in the original Chat.

## Verification

- Existing logical profile `/tmp/opencode/haven-d0062a-home` + `/tmp/opencode/haven-d0062a-profile` (saved route revision 1, provider `dulche-local`, model `qwen3.8-flash-next-unsloth-ud-iq4_xs`; native model failed with GPU offline in this guest). No fixture socket was used for this check and no successful inference/send was attempted.
- Relaunched the new build on display `:98`, 1440×920, Spaces New chat:
  - `relaunch-route-header.png`: Spaces header reads `Model: qwen3.8-flash-next-unsloth-ud-iq4_xs` and top-bar model control reads `qwen3.8-flash-ne...`, instead of `Hf` or `No model selected`.
  - Local-model availability remains truthful: `Local models are unavailable. Open the model manager...` with `Manage local models`; Send is disabled.
  - `relaunch-saved-picker.png`: opening the picker shows the saved `qwen3.8-flash-next-unsloth-ud-iq4_xs` route selected.
- Automated checks:
  - `HomeModelSelectionSourceTests.Configured_route_retains_saved_candidate_when_model_is_unavailable`: passes; verifies `ResolveAsync` is null while `ResolveConfiguredAsync` retains saved provider/model/scope/revision with unknown locality and no invented effort.
  - Desktop regression set: `Registered_model_presentation_*`, `Active_Chat_model_presentation_does_not_substitute_an_unrelated_saved_Home_route`, `A_canonical_model_choice_is_retained_when_the_next_chat_page_is_created`, `Failed_response_retry_reuses_existing_user_input_keeps_draft_and_writes_only_assistant`, `Response_failure_uses_canonical_recovery_cui_for_retry_and_change_model`: 8/8 pass.

## Honest limits

- Native Dulche inference remains blocked by the guest GPU/offline condition; no model reply or provider send was performed or faked.
- No main merge/deployment or GPU/host changes were made.
- QA retest of D-0065 and regression retest of D-0060/D-0062 on the compacted product commit remain requested.
