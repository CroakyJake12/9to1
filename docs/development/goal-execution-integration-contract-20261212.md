# Goal execution integration contract (lane GOAL, 2026-12-12)

## Scope

Haven.Application execution seams only: `ChatSessionService` and `TaskExecutionCoordinator` custody.
No Haven.Desktop/NewChatPage/Spaces route UI or floating AI changes are included.

## Marker recognition

- Explicit leading `@goal` or `/goal` on canonical Tasks input is recognized by
  `GoalExecutionSemantics.IsGoalPrompt`.
- `GoalExecutionSemantics.StripGoalMarker` returns the objective text without the marker.
- Routing/UI lanes must preserve the marker in persisted input; this backend recognizes it and
  does not treat ordinary canonical tasks as Goal tasks unless the marker is present.

## Goal semantics implemented

- A Goal turn is canonical agentic-task progress, not automatic completion.
- `TaskRunInvocationCustody.PreventCanonicalCompletion` is set for Goal turns.
- `ChatSessionService` no longer calls `CompleteOriginalInvocationAsync` for a Goal turn merely
  because the model emits final text or the bounded tool-call slice is reached.
- The bounded `ActionLimit` (default 24, maximum 100) remains a resumable scheduler boundary.
  Reaching it yields the normal safety-limit message but leaves the task active for continuation.
- Task summaries use the marker-stripped objective.

## Continuation and safety

- The same canonical task/custody identity is retained across continuations.
- Explicit Stop remains immediate and is not delayed by Goal review.
- Checkpoints/receipts and permission waits are unchanged.
- No unlimited busy loop is introduced: one model turn still ends at the configured slice boundary.
- Independent reviewer confirmation is still required before an incomplete Goal stop can be accepted
  as a genuine blocker; this lane did not alter that gate.

## Resource-aware delegation

- Goal execution uses the existing canonical delegation owners and resource admission.
- No fixed worker count was added; delegation remains constrained by actual admission/throughput.

## Known limits

- Full Goal UI (objective fields, blocker review, checkpoints, milestones) remains owned by other lanes.
- This lane implements the backend continuation/completion gate subset and marker recognition.
- V100/Chromium/Gecko and broader native acceptance are deferred.
EOF
echo done