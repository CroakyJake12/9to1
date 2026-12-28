# Space manager shared operation ownership (source checkpoint, 2026-12-28)

Base: `72d2319eb93bd04a8a7408c7b6b5638a6348a334` (native permanent-delete refusal).
This is independent of the separate unbuilt Home deletion-claim/retained-cohort
branch. No app/configuration data, current checkout, production process, builds,
provider operations or displays were touched.

## Converged owner and retained presentations

| User operation | Generic current CUI route | Reachable legacy native manager route | Canonical persisted owner |
|---|---|---|---|
| Create default | `SpacesHomeController.CreateCustomSpaceAsync` → `SpacesModel.CreateDefaultCustomSpaceAsync` | `NativeSpacesPage.OnCreateRequested` | `SpaceRegistry.CreateDefaultAsync` / `CreateDefaultWithDescriptionAsync` → one atomic name allocation and create mutation |
| Fork | `SpacesHomeController.ForkSpaceAsync` → `SpacesModel.ForkObservedSpaceAsync` using the exact published catalogue revision | `NativeSpacesPage.OnForkRequested` with exact selected record and epoch | `SpaceRegistry.ForkObservedAsync` → `ForkCoreAsync`; original public `ForkAsync` delegates to same implementation |
| Archive / restore | Existing revision-aware controller operation | `NativeSpacesPage.OnArchiveRequested` captures exact original revision/epoch | `SpaceRegistry.SetArchivedAsync` / `RestoreAsync` with same observed revision; existing hierarchy and built-in checks |
| Add local reference | `SpacesHomeController.AddContextAsync` with exact published catalogue, original picker selection and read-only permission | `NativeSpacesPage.AddFilesAsync` with original selected Space, epoch and explicitly chosen permission | `SpaceRegistry.AddFileAsync` → `AddFilesAsync` (one revision-aware atomic metadata mutation for either single or multiple local paths) |
| Remove local reference | Existing `SpacesHomeController.RemoveFileSourceAsync` exact rendered reference and revision | `SpacesHavenScene.RenderFiles` emits typed `SpaceFileRemovalRequest` (id, revision, selection epoch, path) → `NativeSpacesPage.OnRemoveFileRequested` | Existing revision-aware `SpaceRegistry.RemoveFileAsync`; removes the reference only, never the actual file |

### Concrete retirement / safety

- Removed the legacy read-all-names separate-create loop; one existing default-name
  allocator also accounts for saved draft names. Native initial description retained;
  canonical empty description unchanged.
- Both manager fork paths now copy the actual presented revision, not a later
  configuration; pending durable deletion refused. Fork preserves existing active
  configuration-copy semantics (independent ID; shares and draft reset), reserves
  unique names against saved drafts and rejects invalid parent hierarchy before
  mutation. Valid built-in and archived source copies remain available. A restored
  active fork cannot be a child of an archived parent.
- Removed the native per-path independently committed file loop. Normalized,
  deduplicated explicitly chosen local file paths (1–1000) are validated before one
  atomic update. Any invalid/nonlocal path or outdated registry revision leaves the
  original set intact. Single-item CUI updates use this same code. Existing selected
  read/write versus read-only semantics preserved; these are reference metadata, not
  a filesystem access or Home permission grant. No file bodies read.
- Native Create/Fork/Archive only redirect or clear when the original selection epoch
  is still current; stale file-picker selection and old rendered remove-row target
  are refused before the registry operation. Generic fork and file picker use exact
  published view identity and original registry revision. A later view is not the
  admitted target. The pre-existing page original-work owner remains; this is not a
  global new exclusive admission protocol.

## Remaining scope and acceptance

`NativeSpacesPage` is **not retired**. Legacy active `Save` / edit suggestion and
layout/graph routes still require canonical explicit draft save and revisioned
activation, preservation of dirty state on close, and native/alternate-platform host
composition. Do not claim the manager fully migrated or replace its operational
features with placeholders. Native permanent Delete remains visibly unavailable
with Archive alternative; no deletion/authority/recovery composition changed in this
slice, and the independent Home guarded workflow remains unmounted.

Acceptance pending an explicitly authorized serial SDK build, then actual disposable
app interactions: generic CUI create/fork and file reference add/remove; native legacy
manager create with collisions, built-in/valid archived fork, exact revision conflict,
archive/restore with conversations preserved, multi-file real picker with chosen
permission, one atomic edit, invalid/nonlocal/obsolete picker refusal and exact
file-row removal. Check no partial metadata update, no actual file changes, no
selection redirection after a newer selection, and no unrelated layout/preview
regression. Verify alternate native route on a supported isolated host if available.
Source inspection and `git diff --check` only at this checkpoint; no compilation,
functional or UI verification claimed and no code-test suite added/run.

## Exact native manager navigation (second source increment)

The preceding legacy conversation row opened an unscoped `GetAsync(Guid)` result,
and split selection only by ID on async refresh. The actual manager route remains
`MainView.OpenSpacesAsync` → `NativeSpacesPage`/`SpacesHavenScene` → retained
`MainView.LaunchSpaceAsync`, `OpenSpaceConversationAsync`, `OpenSpaceLayoutAsync`.
Those destination callbacks, their existing host activation and ownership, and the
public `NativeSpacesPage` constructor ABI remain intact.

- New typed, internal scene navigation identities carry registered Space ID,
  published registry revision and selection epoch. A rendered conversation action
  additionally carries the exact original immutable conversation metadata record
  and conversation-list render epoch. Source selection refresh immediately clears
  old rows, and older/superseded read publications and row callbacks are refused.
- The native page checks the original epoch and re-reads the exact real registry record;
  no built-in/other-Space substitution. Existing conversation open queries the same
  scoped bounded repository catalogue as the rendered list, not a global GUID lookup:
  exact original full metadata and persisted membership, non-temporary/non-archived
  conversation. A moved/changed/absent row refuses without opening another target.
- New/launch require an active registered Space. Archive and Restore remain; archived
  manager history can be viewed/restored under its existing scope, and the former
  unavailable launch is disabled rather than advertised as an action. The retained
  layout callback stays available exactly as its host configured it.
- Dispatch occurs within the same live original's accepted UI callback after final
  selection/row identity validation, and its exact async task is owned/awaited. The
  original destination continues to own its real tab/route and policy effects. This
  is admission, not a cross-process atomic lock over the registry and conversation
  database or a new authorization grant. Work on the destructive deletion cohort
  remains separate and uncomposed.

Actual acceptance required later: disposable legacy manager with two distinct real
Space memberships and saved chats, rapidly select A→B→A while list loads, inspect
that no old row is exposed in B, open exact rendered A/B rows, stale row refusal
when synthetic membership changes, archive/restore and launch/new/layout actual
route receipts. No model/provider calls or live data. This is source-only, not
runtime/compile verified. An old standalone synthetic scene test assumes rows can
render before a selected Space and therefore is not an acceptance model for the
new exact-scoped behavior; no code-test suite was edited or run.

## Ordinary native details use the canonical Builder draft (third source increment)

The old `NativeSpacesPage.OnSaveRequested` copied an entire cached record into
unconditional `UpdateAsync`. It now submits only the exact captured local editor
projection and original registered Space/draft/active revisions to the same
`SpaceRegistry.SaveDraftAsync` / `ActivateDraftAsync` used by
`SpaceBuilderController` and its CUI host. Existing saved Builder drafts are loaded
into the native editor explicitly; unrepresented configuration fields are
preserved. A deliberate local model edit updates the historical model identifier
and canonical model policy while preserving provider/capability constraints; an
unrelated edit does not overwrite those identifiers. Saving an ordinary draft
never activates it. The explicit Activate action uses the same exact actor's
registered `OriginalSpaceDraftActivationValidator` when actually composed via
`MainView.OpenSpacesAsync`; otherwise only the registry's existing restrictive
dependency-free activation pathway is offered. No new grant or validation override.

The remaining legacy native generated-surface and built-in details are retained
as an explicitly labeled **Save active legacy configuration**, not falsely
presented as canonical activation. Their new narrow existing-store write method
accepts only seven original editor fields, exact Space, draft and active revision,
no saved Builder draft, no archived/shared record, original built-in protections,
and an actual selected legacy route. The generated surface owner must be present
for a non-null legacy surface. Registry, canonical activation, and actual template
owner checks are not relaxed. Canonical activation of shares/generated surfaces is
still refused truthfully; a saved draft with those features is retained, not
published by a direct active fallback. The old raw Save observer is retained only
for internal source compatibility; the production page subscribes exclusively to
the exact typed `SaveObservedRequested`. Legacy layout/graph and generated-surface
validator parity remain required before retirement. Legacy active file or layout
operations refuse an already observed pending canonical draft; no cross-process
exclusive ownership fence has been invented (concurrent other hosts remain the
scope of the broader membership/retirement work).

Local details now track the actual editor baseline, uncommitted example/suggestion
inputs and exact edit revision. Refresh, Space selection, catalogue/create/fork,
archive and active file/layout mutation do not silently replace dirty local fields.
Deactivation retains the local draft; reactivation doesn't reload over it. Save or
Activate publishes only the receipt for the exact selected editor; later local
keystrokes are preserved and remain dirty. The explicit local Discard action reloads
the saved version only if the original editor revision is still current; it does
not erase a persisted canonical draft. Only an isolated, exact scoped typed revision
conflict is classified as a reversible stale-draft refusal; mixed/unexpected original
failures remain retained. Native manager joins the same retained document pre-close
cohort including inactive/retained page identities. A dirty or unsettled manager
refuses close and guides the user back to explicit Save/Discard; no early implicit
save/discard, automatic close, or duplicate close modal. This is the no-loss
preflight prerequisite, not a claim of full CUI Builder Save/Discard/Cancel decision
host parity. The native manager's prior public constructor remains compatible.

Future actual disposable acceptance: normal native custom edit → Save draft (active
unchanged) → cold reopen/real Builder shows exact same draft → explicit Activate
with exact active/draft revisions and no provider dispatch; old/stale edit refusal;
new keystrokes during actual save retained; A→B selection/archive/refresh/close
refuses dirty replacement, then explicit local Discard reloads only original saved
version; failed/unsupported activation keeps both saved draft/active version;
legacy already-supported generated-surface/built-in edit preserves protections and
functional preview; actual shell tab/window preflight refuses dirty inactive page
and permits a clean closed original. Unavailable alternate host should show honest
refusal. No code-test suite added or run; no SDK/runtime/UI verification in this
source-only checkpoint.

## Active-reference no-draft CAS (fourth bounded source increment)

A saved Builder draft increments `DraftConfigurationRevision`, not
`SpaceDefinition.Revision`. A read-before-write or active-revision-only CAS is
therefore insufficient: another host can save a draft after the native picker
or CUI source row was presented. The active and draft revisions plus actual
no-saved-draft predicate now share the **same** `SpaceRegistry.MutateSpaceAsync`
transaction for local reference addition/removal and exact hosted context-reference
removal. Existing `AddFileAsync`, `AddFilesAsync`, `RemoveFileAsync` public signatures
stay compatible and share the same no-draft invariant; the historical Research
built-in no-draft source operation continues to work through that owner. No
source file contents, Home access, shares or other fields are changed by this
admission. A CUI hosted-reference removal no longer sends the full cached Space
back through `UpdateAsync`.

Actual native multi-file picker and rendered file removal carry the observed
`DraftConfigurationRevision` as well as the active registry revision; the exact
typed stale revision is a reversible refusal through the existing original
terminal observer. The generic CUI controller publishes the actual draft revision
and saved-draft existence on its real registry catalogue snapshot and dispatches
both exact original source row operations through the same mutation owner. Both
presentations disable known unavailable active-source actions and show the draft
owner/activation alternative. Ordinary no-draft file references, specific native
read/write and CUI read-only permissions, original file preservation and public
ABI remain unchanged. Other external `UpdateAsync` operations and legacy layout
mutation are not claimed to have this new reference-specific no-draft fence.

Future bounded real acceptance: clean ordinary create → local file reference
add/remove in each manager; hosted context-reference remove without resource
body modification; second real Builder saves between first manager's original
picker or row admission and attempted active edit (including unchanged active
registry revision) → exact draft conflict/no partial metadata mutation, no active
revision increment, saved draft still openable. Existing pending-draft controls
must show disabled and honest guidance; independent Research built-in local-source
path unchanged. No separate build or UI run at this checkpoint.

Guarded exact source `ee991658addb29de8f8bb4cc2cff96168bec9a17` build reached
Desktop and failed only CS0414 (`SpacesHavenScene.DeleteRequested` retired bare-ID
compatibility event, no production subscriber/invocation; disposal assignment
made its backing field unused). 159.4 seconds, minimum available RAM 17,908 MiB,
exit 1; no app or diagnostic run. The narrow subsequent correction preserves the
historical internal source subscription syntax via deliberately empty accessors,
removes the unused backing slot/disposal assignment, and keeps Delete visibly
unavailable with zero actual dispatch. No warning suppression or restored delete
path. Incremental guarded rebuild and actual generic UI/storage acceptance pending.
