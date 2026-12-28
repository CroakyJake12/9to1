# Terra shared persisted Chat input admission (2026-12-28)

Base: `b90ede3a30fb654b95ed8e218bffb1b74aa5eabf`, the verified shared draft-CAS candidate.
Private branch `dot/terra-chat-input-admission-20261228`; source-only at this checkpoint.
No build, app launch, model/provider, external tool execution or live profile access
has been performed for this slice. It is NOT native end-to-end send acceptance.

## Actual migrated ownership

- `ConversationBranchInvocation.cs` adds a frozen persisted normal Chat scope,
  branch and pending attachment identity; typed receipt names the actual user message,
  original branch and turn; typed refusal is a no-write outcome, not a success.
- `ConversationRepository.BranchInvocation.cs` binds the original typed invocation.
  One immediate SQLite writer transaction checks exact scope/current branch/pending
  attachments, including a legacy unbound source referenced by another branch draft.
  It delegates to the existing canonical create-only message/version/branch-map/turn
  and attachment claim function. Only actual conversation updated_at is touched;
  existing title, pin, archive, scope, lineage and compaction fields are not replayed.
  Unknown storage faults propagate. Exact handle is attempted once and retains its
  accepted branch/turn; it cannot use legacy first-message or regeneration admission.
- `TrackedConversationRepository.cs` forwards the same production capability and
  records the actual normal user turn's start only after its real transaction succeeds.
  Existing response usage tracking and other branches remain unchanged.
- `ChatSessionService.cs` and `ChatSessionService.BranchInvocation.cs` add overloads
  while retaining existing public method signatures. Both exact normal paths enter
  the same real send pipeline after all existing source/policy/safety checks.
  A typed input acknowledgement is delivered from the transaction, not inferred from a
  user bubble or a fabricated completed task. The existing attachment-source proof
  retains that same actual transaction task for both conversation and message writes.
  Exact user presentation follows commit. Refusal does not dispatch a model/provider
  or misreport a capability failure. Other send/response work remains as-is.
- Actual ordinary `NewChatPage` uses the original captured draft owner's resolved
  branch and immutable pending identities; it never looks up the latest branch to fix
  a missing saved owner. Exact attachment context and existing private-source guard
  are captured at the admitted UI clear; later local draft writes wait only for the
  input disposition (not the response), then cannot write already-claimed own IDs.
  Accepted IDs are removed from the owning composer when still publishable and
  filtered from its final durable draft even if the UI retires. New input/other
  owner rows continue using the existing exact CAS contract. Normal refused input
  retains its unchanged original draft mirror through retirement.
- Actual Team `HavenChatSpaceBackend.SendAsync` retains existing scope, membership,
  safety/model/permission admission and freezes the pending IDs; its original
  `HavenChatSpaceTurnExecutor` uses the same exact transaction/typed disposition.
  Existing Team callback receives the actual committed user message, never a refusal.
  Its current queue, partial-write and collaboration ownership are not replaced.

## Explicit boundaries / outstanding

Fresh/unpublished locally minted ordinary inputs, temporary Chat, Tasks, other modes,
dual comparison, regeneration, collaborative/roster runs, and injected repositories
without the exact capability retain their existing paths/public ABI. Fresh creation's
existing auto-title remains; a persisted already-named Chat's title is not silently
retitled at send, even if empty. A newly saved empty thread's automatic naming policy
requires a separate explicit compare-and-set title action if wanted.

Team currently has a distinct controller queue/draft-clear/stop-partial source; the
typed storage receipt is the prerequisite for a later common operation/cancellation
owner, not completion of that migration. Cross-tab same-branch response scheduling,
provider and actual model-driven tool/approval/egress behavior, queued-turn recovery,
actual native close while a transaction/send is active, and Android packaging remain
unverified. Existing derived attachment cleanup and same-conversation usage timing
ownership are not changed. No simulation or artificial provider response substitutes
for real end-to-end verification.

## Intended bounded local storage verification (not executed yet)

After parent clears serial SDK custody, compile exact desktop source using the existing
guarded offline SDK path. In an owner-only disposable closed profile use ONLY real
canonical repository/branch/attachment APIs with authored synthetic historical user
text/attachments (no fake response, provider invocation, permission or usage claim).
Before/after verify exact DB row/message version, sequence, turn user ID and null
assistant ID, branch and pending attachment. Verify successful current-branch input,
preserved concurrent title/pin and canonical scope; frozen attachment list; stale
branch, moved/archived/deleted row, foreign/already claimed attachment, and legacy
shared-other-branch pending refusal without any side effects. Verify single-attempt
handle, actual stored receipt and retained branch context after current branch changes.
A canceled/rejected input must not supply a receipt or accidentally create a row.
Report compile, actual storage proof and live UI proof separately. Any native normal
send with a real provider requires separately authorized real provider testing; do not
fabricate acceptance to fill that gap.

### First guarded compilation (not admitted)

Source `ad5b23a83904e75a6a6be5d2eb0b17371d59f4cc`, desktop Release, offline
pinned XamlX/DBus, guard 8192 MiB, 197.3 seconds, min available 16045 MiB,
exit 1. Exact compiler error CS7036: existing native Task follow-up caller
`NewChatPage.TaskComposer.cs:322` did not specify the new private helper's
`fencePersistedInput` argument. The correction explicitly passes false to
preserve the Task follow-up path; no Task send permission, behavior or source
ledger is changed. Both helper call sites audited. Guard released; no fixture
compile, local app or provider execution yet. Corrected source requires a new
serial guarded build.

### Corrected exact build and local actual verification (2026-12-28 23:02 UTC)

Corrected source 609738e2cf07a9e185fb3ad8da2ce66316d2d718: serial guarded generic
desktop Release exit0 172.7s min available16520MiB floor8192; fixture compile exit0.
Actual repository-only fixture pass exit0: 13 exact before/after canonical storage
hash-equal refusals/cancellation; genuine user/turn/version/pending attachment
claim, canonical rename/pin/compaction retained, frozen IDs, no row recreation,
original branch context pinned and competing fork claim one actual receipt/one
typed refusal. No assistant ID/model/provider/tool/grant. First fixture's result
serialization issue (success tried to read refusal message getter) preserved
and a new independently hash-matched synthetic profile re-run with evidence-only
fix. Both fixture compiles guarded, no app code changed after successful build.

Actual native no-send representative regression passed: separate synthetic profile
55 SHA checked, ordinary root unsent draft edit/autosave/normal close/cold restore;
exact Team URI same root, branch selector fork, independent local edit/normal
departure and cold fork restore, Team Main returns ordinary root draft, final
normal close. Three exit0; all original 3 user messages, 4 unanswered turns,
4 attachments and original/derived file hashes maintained. Team fork edit was
local until departure; instant autosave not claimed. All private virtual displays
stopped. Evidence:
`~/.local/state/9to1-operations/terra-chat-input-admission-20261228-evidence/609738e2c/`
contains AUDIT.md, SHA256SUMS, artifact hashes, exact build guards, actual
storage receipt, fixture source and screenshots/checkpoints.

This admits the exact compiled storage prerequisite and native no-send regression
only. Live model-powered send/accepted callback, response/stop/queue/approval/
usage, close during an actual send, Android and whole product visual acceptance
remain unverified. No user profile or provider was touched.
