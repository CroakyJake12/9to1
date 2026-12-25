# D-0082: Running canonical Task Stop acknowledgement

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Root cause

- When the user stopped a still-running canonical Task, the
  `ResilientProviderRoutingModelClient` finite provider frame observed
  cancellation of its raw stream and recorded that `OperationCanceledException`
  as a provider frame body failure. The outer stream observation also turned the
  dual reader/producer cancellation into
  `AggregateException: Stream observation and original frame both failed.`
- `ChatSessionService` treated the cooperative withdrawal cancellation as a
  provider failure, retained it on the original invocation custody, and
  rethrew it. The Task coordinator therefore received a failed iterator cause,
  the runtime settlement reported `Failed`, and the Task suspended with
  `ORIGINAL_INVOCATION_REQUIRES_INSPECTION` instead of acknowledging the user's
  Stop (`ORIGINAL_RUN_STOPPED_BY_USER`). The sending observation stayed active
  waiting for settlement.

## Implementation

- `ResilientProviderRoutingModelClient` now treats a canceled canonical
  provider frame (state has an issued Task attempt admission, caller token was
  canceled, and the provider body plus its original iterator cleanup both
  settled) as a normal finite frame end rather than a provider body failure.
  Ordinary non-canonical streams keep their existing `OperationCanceledException`
  semantics; cleanup failures still propagate as failures.
- `ChatSessionService` now recognises cooperative withdrawal cancellation
  (caller token canceled while the original Task run withdrawal is requested,
  with an OCE or an aggregate of OCEs) in the canonical stream setup/iteration
  and tool-response wait paths. It observes the response terminal as cancelled
  and returns cleanly to the outer iterator instead of retaining a provider
  failure cause. Non-withdrawal cancellations and failures keep their existing
  failure/retention semantics.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile69
  with its approved local `Qwen3.8-27B` route:
  1. Spaces > New chat, sent `Test task route`; the canonical Task entered
     Working with header Pause/Stop and `Working for 3 seconds`
     (`task-running.png`).
  2. Clicked Stop. The UI showed `Task stop was recorded by its original owner.`
     with no inspection warning and no bogus response-failure card; the send
     control returned from active Cancel to normal compose
     (`task-stop-acknowledged.png`).
  3. After several further seconds the state stayed settled
     (`task-stop-settled.png`). SQLite `task_execution_state` recorded
     `state=6` (Cancelled), `recoveryObservation.reasonCode =
     ORIGINAL_RUN_STOPPED_BY_USER`, `iteratorOutcome = 0` (ReachedEnd),
     `settlementOutcome = 2` (Joined), and `causes = []`.
