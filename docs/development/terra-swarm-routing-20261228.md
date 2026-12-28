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

Source only at this checkpoint. No SDK build, executable fixture, actual provider,
model, fake tool/delegation, user profile, main/push/deploy. When parent grants,
compile guarded and use bounded actual canonical coordinator-only observation
(no provider or artificial reply) to prove recipient identity, rejection before
post, cancel and actual eligible roster behavior, while clearly separating
routing proof from genuine model execution.
