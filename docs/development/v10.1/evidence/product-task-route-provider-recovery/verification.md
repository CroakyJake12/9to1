# D-0075: canonical Task route provider failure and recovery

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Root cause

- The device-local Dulche provider (`dulche-local`) is registered by the Desktop
  composition as a local provider, but it had no entry in the canonical
  `ProviderConfigurationStore` built-in defaults. The canonical Task route
  authority resolves every selected route through that store, so a Spaces
  prompt auto-routed to a Task failed immediately with
  `Actual provider configuration is unavailable.` before Task/Run creation.
- Built-in provider defaults were synthesized with a fresh `UpdatedAt` on every
  read. The Task route capture and revalidation fingerprints include
  `UpdatedAt`, so even after provider admission they could never compare equal
  (`Actual provider/model/configuration changed after route capture.`).
- The Tasks send path's `finally` awaited observation cleanup before resetting
  the page's sending state. When the observation cleanup faulted, the page
  stayed in Working/sending state with active controls and no recovery card.
  Aggregate Task failures were also excluded from the Chat failure-card catch.
- A Tasks conversation's existing committed user turn could not be reused for
  Retry, and persisted Chat failure markers were ignored when restoring Tasks
  conversations.

## Implementation

- Added the canonical local `dulche-local` provider admission to
  `ProviderConfigurationStore` built-in defaults (device-local, enabled, cloud
  fallback disabled) and made built-in default timestamps stable so route
  capture/revalidation fingerprints remain equal across reads.
- `NewChatPage` now catches Aggregate Task failures, resolves the persisted
  unanswered user turn for initial Task failures, surfaces the canonical
  failure/recovery card, and always runs `FinishOriginalSendAsync` even when
  initial Task observation cleanup faults.
- `ChatSessionService` initial Task observation accepts an already committed
  user input for a failed initial Task turn, validates it against the stored
  history, and passes it through the canonical send so Retry does not duplicate
  the user message. Tasks conversations restore persisted failure cards.
- User-requested Task Stop cancellation no longer turns into a bogus response
  failure card; an unclean Stop acknowledgement is shown as a concise
  inspection status without exposing internal aggregate/stack noise.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile69
  with its approved local Qwen3.8-27B route, product binary from
  `9to1 Workspace/shared/src/Haven.Desktop/bin/x64/Release/net10.0`:
  1. Opened Spaces > New chat and sent `Test task route` (an imperative prompt
     auto-routed to a canonical Task).
  2. The Task was created and entered real Working state with provider
     `dulche-local:local-2c31f26c4d698422017d6c14` (`task-routed-working.png`);
     the previous immediate `Actual provider configuration is unavailable.`
     failure and stuck pre-task Working state did not occur. SQLite
     `task_execution_state` contained one canonical Task with one attempt.
  3. Clicked header Stop. The Task suspended with recovery observation
     `ORIGINAL_INVOCATION_REQUIRES_INSPECTION`, and the UI displayed the concise
     status `Task stop was not cleanly acknowledged; inspect its original work
     before continuing.` without a bogus response-failure card or raw internal
     exception text (`task-stop-inspection-status.png`).
- Intermediate verification while fixing the fingerprint issue showed the Tasks
  failure path rendering the canonical failure card with Retry and Change model
  and a real provider/config reason instead of hanging on Working.

## Remaining defect recorded separately

- Stopping a genuinely running Task currently suspends it with
  `ORIGINAL_INVOCATION_REQUIRES_INSPECTION`; the Chat page keeps its sending
  observation/controls until the original task producer/observer settles. This
  is a pre-existing deeper task producer cleanup/stop-acknowledgement issue
  distinct from the D-0075 provider-configuration failure and is recorded in the
  shared register for follow-up. Normal Task generation can be slow on the
  local Qwen3.8-27B CPU route (QA separately measured 403 s for ordinary chat);
  it is no longer blocked at provider admission.
