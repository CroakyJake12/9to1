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
