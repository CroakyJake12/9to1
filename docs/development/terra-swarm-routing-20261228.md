# Canonical designated-leader routing and supervisor dependency

Private backend branch dot/terra-swarm-routing-20261228 based on verified
shared persisted input candidate 34a7a7a2afdcf3f67e5da035f2df3d3c5ea24198.
CollaborativeConversation.cs, ChatSessionService.Collaborative.cs,
AssistantTeam.cs and ChatSpaceCollaborativeRoster.cs unchanged between this
base and Helium's ed818c677ebc5026b3927378d6d28d40fad6b03c mode UI (checked exact
file diff). P0 generated-content fix is independently reviewable and does not
affect this backend. No Helium UI, CUI, progress/ChatExecutionTracker,
ChatHavenScene, route or permission changes.

## Genuine canonical executable turn admission

CollaborativeConversation.RunTurnAsync now captures explicit participant IDs
once, validates them and the actual current canonical coordination mode under
the same roster lock as append of the original User message. Nonempty explicit
IDs are exact recipients (even if an older caller left its default broadcast
flag true), immutable in the committed message. Automatic with the ordinary
undirected default continues the all-eligible Team broadcast/relevance behavior.
DesignatedLeader with undirected default names exactly the actual valid saved
lead and does not broadcast. Invalid/missing lead (including malformed restored
snapshot), unsupported mode, unknown/blank explicit IDs, or an explicitly
no-recipient executable turn fails before append or model dispatch; no fallback
to a different worker/Automatic. Pre-cancel refuses before append; a stop at
the actual persisted callback boundary cannot acquire a new participant source.
Actual post-only public PostUserMessage signature and explicit historical
delivery semantics remain available; actual executable path no longer blindly
uses that primitive. No other existing model selection, per-participant private
context, permission intersections, relevance and bounded response rounds,
assignment/procedure/safety/tool loop behavior is replaced or widened.

Production non-rendering ChatSpaceCollaborativeRoster adapter used by Team's
actual store-backed roster factory now refuses a saved designated leader that
is no longer an enabled eligible roster member, not Automatic fan-out. Bound
foreign conversation and unsupported modes refuse; Automatic without eligible
participants remains null (no widening). The old AssistantTeamStoreTests
assertion expecting an absent leader to degrade to Automatic is now superseded
by the owner-approved fail-closed behavior. Repository AGENTS interaction-first
directive preserves that historical test source byte-for-byte; no test suite
written, expanded, repaired or run. Evidence is to come from actual isolated
canonical routing/storage observation, not green test counts.

Helium dependency: UI ed818 ApplyConversationMode updates local _mode only,
while actual roster factory resolves persisted AssistantTeam.CoordinationMode.
Canonical Swarm remains lead-only even if display temporarily selects Team
without an explicitly admitted saved coordination mode change. UI owner must
persist/admit exact mode/revision (or present truthful refusal until configured);
do not reinterpret display hints as a broader worker grant. Team UI explicitly
resolves roster mentions as participant IDs; backend honors those exact IDs.

## Why automatic leader delegation remains OPEN (no simulated task creation)

Actual ChatSessionService.RunCollaborativeParticipantAsync sends actual text or
tool loop and returns only (text, relevant); SendCollaborativeAsync emits a
normal CollaborativeReply from that result. Neither exposes a typed
authority-bound AssignTask operation to the real lead provider invocation.
The ordinary offered tool plan restricts to participant permissions intersected
with the actual conversation grant; no canonical assignment capability or
approval invocation is registered. Do not parse model prose for commands,
auto-fabricate task IDs, route arbitrary A2A text as assignment, or add an
implicit tool outside these actual permission constraints.

Actual CollaborativeConversation.AssignTask verifies assignee membership and
role of a supplied author ID, not a real issued model-origin operation token.
Its existing Begin/AssignmentRequest/AppendAssignmentReply/Complete supervisor
lifecycle is consumed by ChatSessionService.ExecuteAssignmentAsync, plus
ExecuteProcedureAsync for existing validated assignment graph. These owners must
be reused, not duplicated. The real roster adapter currently constructs a new
CollaborativeConversation per send from durable AssistantTeam (roster only);
no production consumer persists/restores CollaborativeConversationSnapshot and
its AssignmentRecords. Assignment messages and model replies currently use
ambient ConversationRepository.AddMessageAsync via PersistCollaborativeMessageAsync,
so not yet pinned to the exact accepted branch/user receipt. Cross-owner or stale
task assignment identities and running/blocked/resume need durable admitted
custody before autonomous execution, not a new scheduler or silent retry.

Next prerequisite: extend the actual collaborative request owner to retain exact
conversation, actor/roster revision/current branch, accepted input/turn, queued
cancel/operation and participant identity through the existing branch receipt
transaction; persist canonical assignment record/its source message and
durable scope before dispatch. Expose typed leader AssignTask intent only through
actual model/tool invocation, explicit allowed coordinator capability and
permission gates. Supervisor consumes the exact assignment and actual completed
assignee reply; no replay after settled evidence. Keep participant-specific model,
tools and policy validation, bounded depth and round/cancel semantics. Then
verify actual authorized model-run lead proposes a genuine assignment and
worker executes it with evidence. No attempt at this live provider work
in this routing slice.

## Verification boundary

Exact source db6db83550d48e765117534455efd2c4ffda230e successfully
compiled in guarded offline generic desktop Release on 2026-12-29 UTC
(171.1 seconds, minimum 15,798 MiB available, 8192 MiB floor; 0 errors,
existing WebRtcVadSharp warning). Bounded direct observation helper compile
exit 0 (0.5 seconds). SDK released before execution.

Actual production routing/roster observation on an owner-only fresh private
profile exited 0 and recorded 14 outcomes. The callback only records actual
issued coordinator requests and returns null, not a fake provider or reply.

- Designated undirected: exact lead only; explicit worker(s) exact even with
  legacy broadcast flag. Automatic default all, explicit worker exact.
- Already-committed exact lead survives mode change at the commit callback;
  immutable recipient identity and private-note/tool intersection preserved.
- Unknown/blank/no recipients, malformed restored saved lead, and pre-cancel
  refuse before any original message or recipient callback. Cancel after
  actual original user event issues zero new recipient requests.
- Actual existing user-authorized assignment admission records exact task,
  assignee, original message and effective tool intersection; nonlead
  assignment refused; no worker execution or fabricated completion evidence.
- Actual AssistantTeam store save/reopen and Desktop roster adapter verify
  exact persisted mode, role/member scope and revision. Disabled lead and
  foreign binding refuse; no automatic downgrade/mutation. Explicit saved
  Automatic change admits the one still-eligible member only.

Durable evidence: ~/.local/state/9to1-operations/terra-swarm-routing-20261228-evidence/db6db8355/
contains guarded build and compile receipts, actual observer source and binary,
execution exit/stdout, synthetic roster and structured routing receipt, exact
built assembly hashes, and checked SHA256SUMS. This is a bounded actual
canonical contract observation, not a code-test suite; existing repository
test sources remain byte-for-byte unchanged.

No provider, model, tool run, simulated response or assignment execution,
native UI, live profile, main edit, push or deploy. Full actual Swarm/Team UI
mode and mention behavior, provider-run response/cancellation, leader-issued
assignment durability and worker effect evidence remain OPEN. Later Helium
1fce4354 changes the roster adapter lazy bridge; retain both at separate
integration reconciliation rather than overwriting either lane.
