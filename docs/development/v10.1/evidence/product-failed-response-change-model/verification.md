# D-0083: Restored failed-response Change model action

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- Enlarged the canonical recovery card button targets in `ChatRecovery.cui`
  (`Retry` and `Change model` now use MinHeight 36 and wider MinWidth with
  14×8 padding) so the restored-failure recovery actions are easier to hit and
  identify, while keeping the same single authored recovery surface and the
  same canonical `chat.recovery.change-model` command.
- No route, conversation or draft state is changed by the button itself: the
  existing Spaces host handler opens the shared Home model picker
  (`OpenModelPickerFromChatAsync`) and reports a workspace refusal if the picker
  or published Chat page is unavailable.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile80
  whose genuine failed-response conversation `QA failed response 52ad` restores
  after relaunch with the failure card:
  1. After relaunch the card showed the recorded provider failure, Retry and
     Change model (`restored-failure-card.png`).
  2. Clicking the Change model button opened the shared model picker with the
     current `qa-failure-model:latest` model, Reasoning, and the conversation
     left intact (`change-model-picker.png`).
  3. Closing the picker, clicking Retry, and then clicking Change model again
     also opened the shared model picker with the conversation preserved
     (`change-model-after-retry.png`). No CUI action failure was logged.
- Note for retest: the Change model button is the second button in the failure
  card action row (at 1440x920 its hit area spans approximately x 549–681,
  y 745–781). A click on the failure title/detail line above it is not a button
  activation.
