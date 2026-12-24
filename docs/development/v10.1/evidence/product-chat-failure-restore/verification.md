# D-0069: restore failed-response recovery after relaunch

Date: 2026-12-24. Product branch `product/v10.1-production`.

## Implementation

- Added `IConversationRepository.UpdateMessageMetadataAsync` (default no-op for
  unsupported stores; implemented in the canonical SQLite `ConversationRepository`
  and delegated through `UsageTrackingConversationRepository`) updating only the
  message metadata and its current branch version.
- `NewChatPage.ShowResponseFailureOriginalBodyAsync` persists a bounded,
  user-facing failure marker (`responseFailure`, title, model label, reason) on
  the committed user message when a response fails. A metadata write failure is
  traced without suppressing the live failure presentation.
- `NewChatPage.LoadConversationOriginalBodyAsync` restores the failed-response
  card from that marker when the last user turn has no following assistant
  response. A later successful assistant response supersedes the marker. The
  restored card preserves the route gate's model-unavailable status and
  Manage local models row without duplicating the failure sentence.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 profile:
  1. Selected Qwen4 35B A3B via the shared Home model route picker and approved
     `models.routes.update` inline.
  2. Opened Spaces > New chat, sent `Greetings`. Provider failed with the real
     message `Automatic startup paused after resource contention; explicitly
     retry Load: Insufficient host RAM for this GGUF, selected LoRA adapters and
     serving buffers`. The live UI showed the canonical failure card with Retry
     and Change model (`live-failure-card.png`).
  3. Verified the failed user message persisted its response-failure metadata in
     the profile's canonical SQLite database, then relaunched Haven.
  4. The reopened conversation restored the same failure card with the exact
     reason, disabled Retry while the selected model is unavailable, enabled
     Change model, and the separate model-unavailable status with Manage local
     models (`relaunch-restored-failure-card.png`).
  5. Clicked Change model: the shared picker opened over the same conversation
     and displayed the real model-load failure (`relaunch-change-model-picker.png`).

## Related retest

- D-0070 ordinary Spaces chat on a fresh profile with default Hf route was
  retested on the latest product build: `Hello` returned an assistant reply in
  23 seconds and `Greetings` returned an assistant reply in 20 seconds. The QA
  hang did not reproduce in this environment. A separate task-routed failure
  hang was observed and recorded in the shared register for follow-up.
