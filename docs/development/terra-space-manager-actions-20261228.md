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

## Actual generic Linux acceptance evidence (2026-12-28/29)

Exact tested source `80b2dd35a1374efcd0a98caaea1f3e378f643fc5`: guarded offline
Release net10.0 success exit 0, 169.8s, minimum available 17,446 MiB (8,192 MiB
floor), one existing WebRtcVadSharp native warning, zero errors. Direct bounded
production-registry diagnostic compiled within the same serial SDK custody;
serial lock released before UI. Exact earlier `ee991658` failure log retained.

Private evidence root `/tmp/dot-terra-manager-ui-20261228.DNHmwj`, exclusively
owner-only new application/profile directories (mode 700), private Xvfb
1440×900×24 displays :246 (negative), :247 then :248 (independent positive and
cold reopen); normal onboarding, no account/model configuration or inference,
no use of the live user profile/display. No test suite run. Existing opt-in
route receipts verify **actual mounted** `UnifiedWorkspaceHost` →
`SpacesBrowseAppContentFactory` / `SpacesBrowseAppContentSession` →
`SpacesHomePage` and `SpaceBuilderPage`: `Haven` MVID
`1700b833-24c6-4d13-8516-1b727a3a5354`; `SpacesHome.cui` embedded text SHA256
`1588b1a318daabe54d26a9675dcdcb00d8faca1eff6b73003ccefc754ce596df`,
`SpaceBuilder.cui` SHA256
`db3698ac718efc4173a8e88d0a628bff9cb2c34bb6fa0d1d5e89d57e4ee192fc`,
both exact tested source hashes. Actual original `NativeSpacesPage` not mounted:
Linux Haven selects Unified by maintained product admission; compiled original
products require Windows/real Home, and Android/legacy standalone route remains
compile/source-only. No platform guard overridden.

**Actual positive workflow, independent `positive-run/evidence/`:**
- Normal Manager Create Space produced `1c477e0a-dbd5-4e23-84c8-7261f480fc55`,
  active/draft rev1 (`04-created.json`). Builder fields edited and **Save** created
  draft rev2, `Terra Manager B`, active unchanged `New Space` rev1
  (`06-saved-draft.png/.json`). Explicit Activate published actual active rev2,
  draft rev3 cleared (`07-activated.json`). No provider call.
- Actual Copy created `f0ed5bf8-9111-4679-90a7-23cca6ded444`, independent ID,
  `Terra Manager B copy`, actual `ForkedFromSpaceId` original ID; active copy
  rev1, same description (`10-copied.json`, `12-copy-settings.png`). Archive
  and Restore exact copy kept identity/name/origin/active config rev1 while row
  registry rev1→2→3 (`13-archived.json`, `14-archived-row.png`,
  `15-restored.json`). No permanent Delete requested or exposed in generic
  settings. No actual conversations existed in this disposable custom fixture,
  so existing conversation retention not claimed.
- Reopened actual Builder via Edit details after ordinary route reload, typed
  synthetic unsaved description, tab close exposed Save/Discard/Cancel;
  Cancel preserved exact typed text and same active/draft store; second explicit
  Discard removed the tab without saving (`28-dirty-close-decision.png`,
  `29-dirty-close-cancel.png`, `31-explicit-discard-closed.png/.json`). Normal
  whole app close exit0. Cold same profile :248 showed both original and restored
  copy names/descriptions and exact same IDs/revisions (`33-cold-registry.json`,
  `34-cold-manager.png`, `route-owner-receipt-fd1de1f10fee42188724308c642447a2.json`),
  then normal app exit0 again. This proves **generic** Builder close behavior, not
  new original native manager close preflight.
- Active custom Add source shows honest **"File picker is not available"**
  (`17-picker.png`). It is not functional acceptance; actual construction of
  `SpacesHomePage` has no `pickFileAsync` callback in `SpacesBrowseAppContentSession`.
  Existing actual Research Sources path worked: synthetic file A supplied through
  visible path and Add reference, built-in Research row `b1000000-0000-0000-0000-000000000003`
  rev1→2, active2, read-only requested (`19-research-sources.png`,
  `20-research-reference-added.png/.json`), after ordinary reload actual Manager
  showed reference (`24-research-current-reference.png`). Built-in Manager Copy
  then refused “The supplied scope does not match the registered built-in Space”
  (`25-research-fork.png/.json`), no copied record. Source cause: `ForkSpaceAsync`
  dispatches `SpaceScope.ForCustom(spaceId)` even for a published built-in. Native
  alternate source action and custom reference add/remove/hosted ref remove remain
  unverified. No synthetic row substituted.

**Negative standalone fixture, root `evidence/`:**
- Original created `1cb8a0e0-9e76-4d87-9a65-200db4b98a04`; Save draft
  `Terra Manager A`, registry/active rev1, draft2, settings v5. Pending-draft
  Add source click resulted in no picker, unchanged settings/reference/draft
  (`14-pending-draft-reference-refusal.png/.json`) but visual button still looked
  interactive and generic “Action interrupted” toast. **P1 affordance**: authored
  `Interactive=selection.canEdit` does not represent new availability guard.
- More serious **P0 settlement**: actual `SpacesHomePage.DispatchAsync` rejected
  `spaces.add-context` via `InvalidOperationException` line588; CUI loader retained
  this expected availability refusal as a fault. Afterwards Edit details could
  not reopen (`15-reopen-saved-draft.png`), tab close failed (`16-close-tab.png`),
  ordinary whole-window close showed recovery decision (`17-window-close-attempt.png`).
  `haven-246.log` contains exact failure through `CuiControlLoader.DispatchActionAsync`,
  `ThrowRetainedFailures`, `SpacesBrowseAppContentSession.RunQueuedSpaceActionAsync`,
  `PrepareCohortAsync`; no legitimate actual fault waived and no force quit. This
  profile/display remains retained; independent clean profile used above.
- Precompiled direct production-registry diagnostic ran solely against **closed
  positive store COPY** (`closed-store-copy/settings.json`) and exact actual
  1c477e0a ID, but intentionally refused missing UI-created source A precondition
  before mutation; `closed-store-diagnostic.log`, exit134. Original and copied
  `settings.json` hashes byte-identical before/after, both synthetic source file
  SHA256 unchanged. This is genuine fixture refusal, **not** positive stale CAS
  proof; no raw JSON mutation, source fabrication or post-release SDK compile.

**Observed visual/functional audit, not accepted:** V8 `spaces-manage` and owner
Professional reference: deliberate manager vs chat and stable Space IDs evident,
neutral charcoal, saturated rail and open catalogue, bold headings/compact rows,
Builder fields readable and separately labeled. Actual disabled-source affordance
and generic fault/close state violate interaction completeness; picker and built-in
Copy not functional. At this 1440×900 generic fixture only, provisional observed
category scores: design fidelity 7/10, layout 8, typography 8, color/contrast 8,
surfaces 8, spacing 8, icons 8, shared consistency 7, usability 4, completeness 5
(total 71/100). No design/UX acceptance: P0 remains and source control states fail;
full interactive Atlas match/alternate-platform verification and correct source
workflow required. No fully verified claim.

## Follow-up source correction (not yet built or accepted)

The actual executable above remains exactly `80b2dd35a1374efcd0a98caaea1f3e378f643fc5`.
No subsequent SDK slot, launch, force close, fixture mutation or diagnostic compiler is
claimed for this increment. The negative display/profile remains retained.

- `SpacesHomeCuiBindings.CanEditActiveSources` now supplies the same availability
  condition to all three active source buttons (add, remove local reference,
  remove hosted reference) and command admission. `SpacesHome.cui` presents the
  explicit saved-draft reason alongside the disabled controls.
- `SpacesHomePage.IsSavedDraftSourceRefusal` recognizes only a saved-draft refusal
  of a known source action carrying the selected Space ID or a stable reference
  identity in that selected Space. It settles the obsolete action **without
  admitting a mutation**. The visible explanation already belongs to the
  authoritative pending-draft state. Other unavailable/malformed commands,
  actual original failures, close/drain obligations and authoritative registry
  checks are not waived. No change to the lifecycle/availability framework or
  registry CAS.
- `SpacesHomeController.ForkSpaceAsync` resolves the original published Space
  ID through the same existing `ResolveScope` used by other scoped operations.
  Thus a registered built-in scope is passed to
  `SpacesModel.ForkObservedSpaceAsync`, not incorrectly relabeled as a custom
  scope. The original observed catalogue revision, canonical registry fork
  policy and selection publication checks remain intact.
- `SpacesBrowseAppContentSession` now actually supplies the existing
  `SpacesHomePage` picker seam. The callback owns the actual visible Home
  page's TopLevel storage provider, single-file platform selection task,
  returned item cleanup, and exact original route, selection, actor and Home
  service revision observations before/after the picker. Known unavailable
  provider, user cancellation, stale route and nonlocal selection produce no
  reference. Genuine picker/disposal failures are retained by the same Home
  original (`WrapPicker` observes the full callback task), not laundered into a
  successful close. No file stream, bookmark, copied contents, broader access
  grant or arbitrary path replacement. The existing controller and registry
  still run their exact observed active/draft CAS and read-only reference policy.

Only source inspection, well-formed XML and `git diff --check` have been done
for this follow-up by design. Next serial guarded build must be followed by
actual private generic Linux UI: pending draft disables all applicable buttons,
attempted click leaves storage unchanged and ordinary Edit/details/close/cold
reopen remains available; actual native picker selects the existing private
synthetic file A, verifies exact persisted reference and unchanged file hash;
actual Remove preserves the file; cancel/route replacement never creates a
reference; actual Research built-in Copy produces a distinct custom fork under
existing registry policy (or records truthful refusal). Only after real UI
reference creation and normal close may the existing production-registry
diagnostic act on a private store copy to prove stale no-draft/expected revision
refusals and exact source retention. The original Windows/Android/alternate
`NativeSpacesPage` remains source/compile-only; permanent Delete remains
intentionally disabled pending real durable deletion composition.

## Corrected Manager actual acceptance evidence (3d04a76c)

Exact clean source `3d04a76c7faba75b725e84a05b9bafcf89e72aca` guarded offline
Release exited 0 in 168.8 s, minimum available RAM 17,191 MiB (8,192 MiB guard),
zero errors, one pre-existing WebRtcVad native warning. SDK custody explicitly
released before actual UI; no subsequent compile or acquisition. Evidence root
`/tmp/dot-terra-manager-ui-20261228.DNHmwj/correction-run/evidence`; fresh owner-only
synthetic profile and private Xvfb :249, then cold :250; no live display/profile,
inference, web, provider setup or production deletion. The prior failed :246
profile remains unforced and unchanged.

Actual route receipts `route-owner-receipt-36e6b8b866134386bb9723156d379bc2.json`,
`route-owner-receipt-6a0252fc9f834d0085f74215d8ad63b2.json`, and cold
`route-owner-receipt-8ecb06ecddb54ae5983c8b240cb1b9f9.json` observe
UnifiedWorkspaceHost → SpacesBrowseAppContentFactory →
SpacesBrowseAppContentSession → actual SpacesHomePage and SpaceBuilder
dispatcher. Haven MVID `1f059ab9-ce81-4917-8382-7c84e09e1dc6`, Spaces MVID
`f83969fb-519d-4fd6-90f4-bf9ec4dfdd0e`. Embedded authored layout hashes
`c26922bad79c0cfac054a80acd1525765f4a9c47bc0e943186f5a1d33a518411`
(SpacesHome) and
`db3698ac718efc4173a8e88d0a628bff9cb2c34bb6fa0d1d5e89d57e4ee192fc`
(Builder) equal exact `git show 3d04a76c` source hashes. The alternate native
MainView manager remains **not actually mounted** here, source/compile-only.

### Actual product UI and persisted synthetic source evidence

- Create ordinary exact `db07f71a-2ff3-4155-8111-e2a7c5e8f3bd`.
  Save draft `Terra Manager Corrective`: registry/active1, draft2; pending
  settings show explicit saved-draft reason and visibly disabled Add source
  (12–13). Actual click: no picker, no interrupted toast, exact settings.json
  SHA and projected rows unchanged. Actual Edit details reopened same saved
  Builder immediately (14), then explicit Activate→registry/active2 draft3
  (15). Reproduction of the original P0 unavailable-click→unclosable route
  is now negative under actual ordinary pointer interaction.
- Actual Add source now invokes genuine xdg-desktop-portal-gnome dialog (18).
  **Separate P1 defect preserved**: when entering location text through native
  autocomplete, the picker returned incomplete nonexistent synthetic
  `.../fixtures/manager-source-`, and the app accepted that metadata as a
  read-only reference (20, 23). No local file existed or was opened. Removed
  only that accidental synthetic row twice through actual UI (21, 24). Do
  not count this as valid-source success. Picker result existence/regular-file
  availability must be checked at the platform-selection adapter, not by
  weakening the registry CAS or changing explicit offline-reference policy.
- Real picker success with exact existing A: full path visibly pasted into
  actual native location field, read-only option checked, field committed;
  screenshots 25–27 show exact result and actual Manager reference. Exact
  persisted path equality, File.Exists=true and permission0 (ReadOnly);
  registry/active7. Cancel of a real later invocation (28) left full
  settings SHA unchanged. Same actual picker for B (29–30): both existing
  exact source paths, both requested read-only, registry/active8. No file
  streams or source use; fixture files SHA byte-identical throughout.
- **Separate retained Builder freshness UX issue**: Edit details after active
  reference updates initially reopened stale retained configuration revision.
  Real synthetic edit Save correctly refused with exact “This Space changed
  elsewhere. Your draft is unchanged. Discard changes and reload to use the
  saved version.” Close decision (33); Cancel and explicit Discard/Reload
  (34–36) preserved exact stored SHA and both files. Re-entered synthetic
  edit using the actual reloaded editor; Save succeeded draft4, active8
  unchanged (37). The stale CAS protected data correctly; automatically
  overwriting or waiving CAS is not an acceptable freshness fix.
- With saved draft and actual A+B rows, both Remove controls and Add visibly
  disabled under same explicit reason (38). Attempted all three visible
  disabled controls (39): full settings SHA and projection unchanged, no
  interrupted toast, actual Edit details reopened (40). Explicit Activate→
  registry/active9, draft5 cleared and both rows retained (41). Actual B
  Remove→registry/active10, exact A only, no draft, both physical files
  unchanged (42). Hosted-reference remove has no actual rendered fixture;
  shared binding/source and storage local-file proof only for that route.
- Actual Research Sources added exact A without inference/public web to built-in
  `b1000000-0000-0000-0000-000000000003`, revision/active2 (43–46).
  Existing Manager cached list stale until explicit normal app Reload
  (47–49; separate freshness issue, no stale mutation). Actual Copy from
  refreshed built-in settings succeeded: distinct custom `d487d733-a9cf-4e31-bbad-ce2bc6b6ea46`
  `Research copy`, origin built-in ID, active/registry1, exact source row
  equality, no copied shares, built-in revision2 unchanged (50,52; exact JSON
  assertion). Actual Archive→registry2/active1; Restore→registry3/active1,
  same ID and A retained, both original source files unchanged (53–55).
- Actual current original Builder dirty edit “TERRA DIRTY CLOSE ONLY - NEVER
  SAVE” → tab Close presents real Save/Discard/Cancel (57–59). Cancel kept
  exact unsaved text and byte-identical saved settings (60); second Close
  explicit Discard of only synthetic unsaved change closed Spaces tab,
  persisted rows identical (61–62). Ordinary whole-window close exit0
  (63-normal-exit.txt). Cold startup on fresh :250 same exact profile
  restored both IDs/names/revisions/references, original saved description
  and A visible (64–66, exact projected metadata equality at entry); normal
  window exit0 again (67-cold-normal-exit.txt). No Force quit. App logs contain
  no retained CUI/close failures. Actual ordinary disabled-click and close
  proof does not artificially force a queued stale CUI event or replace
  the application's platform-modal picker; those race fences remain source
  reviewed rather than simulated or claimed as direct UI race reproduction.

### Exact compiled registry storage diagnostic (not UI)

No new compiler/SDK invocation. The already compiled bounded
`ObserveClosedRegistry.dll` (SHA256
`ccb49f89ab27f35bc6300de2439651081eae62344fe00f21897f5f915660d177`)
was reused with copied, byte-compared exact current production
Haven.Application/Haven.Core/Haven.Infrastructure DLLs
(`application-sha256.txt`, `diagnostic-bin.sha256`). Prior failed disposable
diagnostic copy was renamed intact as explicitly approved to
`../closed-store-copy-80b2dd-refused`; relative complete file hashes and modes
before/after match. Its original failure receipt still stands. Only after both
ordinary private app exits, copied the actual closed synthetic settings envelope
to fresh diagnostic `../closed-store-copy`; no raw setting edits.

Actual production owner diagnostic `68-closed-store-cas.log` exited 0:
exact UI-created db07f71a registry/active10, draft5, A only. A second actual
registry instance saved draft6 while registry/active10 unchanged; stale
observed add B and remove A both refused exact typed draft revision conflict;
legacy no-draft active add compatibility refused with explicit saved-draft
reason; exact original active/ref/draft rows unchanged. Actual activation
→active11, admitted B add→2 references, admitted A remove→1; both physical
synthetic source files byte-identical. **Original closed app settings hash
unchanged** before/after
`9b779cfab7cee37c4b91d27ef7c92e1457aaaa00e6874483a283531b0e49c44c`;
only diagnostic copy changed. Separate earlier refusal copy SHA/modes unchanged.

### Corrected acceptance boundaries

Actual generic Linux Manager ordinary pending-draft click/close P0 fixed and
visible source controls/read-only picker, exact local add/remove, Copy,
archive/restore, dirty close/cold reopen and production local CAS proved.
The genuine picker-invalid metadata gap and stale retained Builder/Research
catalogue freshness remain: not overall fully verified, no alternate native
platform proof, no actual hosted source row or forced route-replacement
picker race, no permanent Delete composition. No broad authority or lifecycle
waiver. Observed 1440×900 Professional audit: design fidelity 8, layout 8,
typography 8, color/contrast 8, surfaces 8, spacing 8, icons 8, shared
consistency 8, usability 7, completeness 7 = **78/100, corrections required**;
not a full multi-display/accessibility audit or release approval.

## Separate source-only native picker result validation

Following the genuine partial-path result above (not assumed input validation),
the actual `SpacesBrowseAppContentSession.SourcePicker` callback now verifies
the exact returned local path is fully qualified and `File.Exists` reports an
existing file **after** the same originating route/selection and authenticated
actor/service revision rechecks, before returning it to the active-reference
CAS. A false/unavailable observation is explicitly reported as no add; no stream,
contents, arbitrary unrelated path or authority grant is acquired. This is a
selection-time metadata check, not a claim of durable existence/access or an
atomic filesystem/registry transaction. Explicit offline/path-reference
workflows (including Research Sources) and the canonical registry contract
remain unchanged. Genuine platform task/disposal failures remain retained.

Source-only checkpoint after evidence-only `5b5d5642b2aefc3181b0bc49e02639c7a38f2a57`;
the exact actual accepted behavior above remains tied to built source
`3d04a76c`. No SDK/runtime for this new validation. Future authorized build:
real native chooser incomplete/nonexistent synthetic path must leave full
settings SHA unchanged and show exact refusal; genuine existing A/B picker
and Cancel still work, ordinary close/cold remains normal. Retained Builder and
Research catalogue freshness issues are independent and still open.
