# 9to1 V10.1 — Implementation workstream

This directory is the persistent requirement-level implementation and verification register for V10.1 parity. It is generated from the V10.1 review-candidate deliverables and updated from real runtime and product-host verification evidence.

## Current checkpoint

- **Branch:** `v10.1-shared-foundations`
- **Foundation runtime:** `9to1 Workspace/shared/src/NineToOne.V10/` — `Contracts`, `Support`, `Trust`, `Platform`, `Information`, `Interface`, `Intelligence`, `Development`, `Product` (shared composition root) and `Host` (`v10` CLI).
- **Architecture:** CONTRACT-CORE has no project references; Support references only CONTRACT-CORE; each foundation references only CONTRACT-CORE and Support; Product is the sole composition root referencing every foundation; Host and Haven.Desktop consume Product. Check: `docs/development/v10.1/evidence/architecture-check.json`.
- **Foundation runtime verification:** 124/124 workflows passed against the built `v10` CLI, including canonical source-of-truth references/backlinks, read-only Replay capture/review/continuation, and evidence-backed conventional/AI search with permission and revision rechecks. Report: `docs/development/v10.1/evidence/runtime-verification.json` and `.txt`.
- **Integrated UI/UX waves as of 2026-12-18:** Waves 2–8 are integrated on `v10.1-shared-foundations` (CUI/Haven.UI canonical controls, tab overflow, Data toolbar, Settings polish, Browse error card, Mesh polish, multiline Input padding, Discover badges and Build/Games/Settings fixes). `Haven.Desktop` Release build succeeded with 0 errors (1 pre-existing WebRtcVadSharp warning); `Haven.UI.Tests` passed 207/207 after the Wave 6–8 integration.
- **Product host integration (actual UI):** the Haven desktop consumes the V10 runtime for committed Files operations. Verified through the real desktop UI: **Files → This device → Boards → New folder → Create folder → Accept once**, relaunch persistence, **Rename → Accept once**, relaunch, rename again → **V10 Canonical Folder Final**. The UI showed **Files updated.**; the V10 resource reached revision **3** with history Created + two Files Rename entries, four committed operation receipts and audit chain events. Evidence: `docs/development/v10.1/evidence/product-haven-files/` (screenshot, `verification.md`, `verification.json`, canonical resources and operation receipts).
- **Product host lifecycle verification (actual UI):** **Move to Trash → Trash → Restore → Move to Trash → Delete permanently → Accept once**, then relaunch. V10 lifecycle followed `trashed` (audit 65) → `active` (67) → `trashed` (69) → `deleted` (71); the deleted state persisted across relaunch and Trash remained empty. Evidence: `docs/development/v10.1/evidence/product-haven-files-lifecycle/` (screenshot, `verification.md`, `verification.json`, `v10-info-resources.json`, `v10-trust-operations.json`, `v10-audit.jsonl`).
- **Product host canonical search + legal hold (actual UI):** created `V10 Search Anchor Folder`; V10 index document with anchor `anchor`; **Ctrl+F → Search Anchor → Search** showed **V10 canonical search — 1 indexed result for 'Search Anchor'** with **V10 Search Anchor Folder** and **Folder · V10 Search Anchor Folder · exact anchor**; clicking the result showed **Opened canonical anchor 'anchor' on 'V10 Search Anchor Folder'.** Moving to Trash removed the canonical index document; `v10 hold --hold on` caused **Delete permanently** to show **blocked by legal hold** with no receipt and lifecycle staying `trashed`; after `v10 hold --hold off`, purge succeeded, canonical lifecycle became `deleted`, index stayed empty, committed receipt audit **84**. Evidence: `docs/development/v10.1/evidence/product-haven-files-search-hold/`.
- **Register:** `V10.1-IMPLEMENTATION-REGISTER.json` / `.md`; **remaining work:** `V10.1-REMAINING-WORK.md`.

No complete product parity is claimed. `PRODUCT_UI_WORKFLOW_VERIFIED_REMAINING_ACCEPTANCE` (11 requirements) means a named subset passed through the real Haven Files UI and canonical V10 state, not the requirement's complete acceptance contract. `FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING` (234 requirements) means only the foundation contract workflow passed. All other requirements remain `NOT_STARTED`; work packages blocked by recorded owner decisions remain `BLOCKED_OWNER_DECISION`.

## Product integration path

- `FilesNativeBrowserService` consumes `HavenOS.Files.NativeHost.IFilesCanonicalOperationRecorder`; the Desktop `App` attaches the single `V10FoundationService` from the composition root after DI construction.
- `V10FoundationService` owns the local V10 runtime under `<HAVEN_DATA_DIR>/V10` with an owner-only local key, registers the `files.commit` capability, and mirrors committed Create/Rename/Move/Delete/Restore/Purge operations through the canonical `OperationRuntime` → `ResourceRegistry` and `ProvenanceService`. File Delete maps to canonical lifecycle `trashed`, Restore maps to `active`, and Purge maps to `deleted`; every committed Files operation produces a canonical operation receipt and audit event.
- Committed Files operations are indexed into the canonical V10 `SearchService` with title/content/anchor; Trash and Purge remove the canonical index document, Restore reindexes it. Files search shows the canonical results/anchor panel and opens the exact anchor through the provider page. A pre-commit legal-hold gate (`IFilesCanonicalRetentionGate`) blocks permanent deletion in the UI before the provider commit when V10 retention/legal hold applies.
- `ResourceRegistry` commits now support a title change alongside metadata and content, so Files rename updates the canonical title, metadata and revision history.

## Commands

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build "9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj"
dotnet run --project "9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj" -- verify \
  --json docs/development/v10.1/evidence/runtime-verification.json | tee docs/development/v10.1/evidence/runtime-verification.txt
dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release
python3 tools/v10.1/architecture_check.py > docs/development/v10.1/evidence/architecture-check.json
python3 tools/v10.1/build_register.py
```

## Reproducing the UI workflow

1. Launch the source-built `Haven` desktop with a disposable `HAVEN_DATA_DIR` and write/admin display.
2. Onboarding: **Continue locally** → optional account **Not Now** → sidebar **Files** → **Set up Files** → **Choose an empty folder** (an empty disposable workspace folder) → **Boards**.
3. **New folder** → name → **Create folder** → **Accept once**; observe the folder row and **Files updated.**
4. Close and relaunch with the same profile to verify persistence.
5. Select the folder → **New folder** name panel → new name → **Rename** → **Accept once**; observe the canonical title, metadata and revision history in `<HAVEN_DATA_DIR>/V10/info.resources.json` and `trust.operations.json`.
6. Select the folder → **Actions → Move to Trash → Accept once**; open **Trash** → select → **Actions → Restore → Accept once**; repeat **Move to Trash**, then in **Trash** choose **Actions → Delete permanently → Accept once**; relaunch and confirm Trash remains empty and canonical lifecycle is `deleted`.

## Evidence mapping

`evidence.json` maps each passing runtime check and the product-host check to the requirement IDs it directly exercises. `tools/v10.1/build_register.py` combines that mapping, the passing reports and the architecture check with the V10.1 specification register (all 2,978 requirements and 280 work packages). Regenerating the register never upgrades a requirement to product-parity complete.

## Verified: Files sharing / V10 permission grants and multi-principal search
- **Verified in private Xvfb :99 + Openbox:** V10 Guardian direct grants (`IFilesCanonicalSharing`) are exposed in the Files details access panel. Entering `user:second@example.com` and clicking Grant viewer / Grant editor created Effective Guardian grants (`resource.read` / `resource.*`); Revoke latest V10 grant revoked the latest grant. `v10 search --principal … --query …` verified owner=1, granted second principal=1, ungranted stranger=0, deleted folder=0; after all grants revoked second principal=0, owner=1. Evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/`.
- `dotnet build Haven.Desktop -c Release` succeeded with 0 errors; `v10` Host built with 0 warnings.
- **Files Details access + legacy sharing separation (2026-12-19):** `files-v10-access` is a sibling of the legacy `files-sharing` block, so closing legacy access hides only its legacy rows while V10 grants remain independently available. The responsive Files shell switches to compact rail layout at `<=520px`; three previously stale Files UI tests were reconciled with the canonical sharing/detail fields, and the targeted three-test run passes. Full Files mutation/surface suites remain to be run as a separate regression gate.
- **Superseded intermediate attempts (historical, not current status):** an earlier shared-desktop attempt conflicted with another window, and an earlier no-window-manager Xvfb trial could not reliably select the Files row. Both were superseded by the private Xvfb `:99` + Openbox verification recorded in this file.

## Verified foundation slice: typed shared transfer/clipboard (V10-ADD-052)
- `TransferPayloadService` implements typed payload creation with content hash and permission-checked origin read, target write permission, target existence/revision validation, distinct result identity and provenance, unsupported-format preservation, Move source removal only after target acceptance, cancel-no-change, and already-final refusal.
- Verified through the real `v10` runtime CLI: **18/18 workflows passed** (`info.transfer-payload-copy-move-cancel`). Register: V10-ADD-052 moves to foundation-runtime verified; product UI remains 6 verified; no complete parity claim.

## Verified foundation slice: offline, partial failure and recovery (V10-ADD-054)
- `OfflinePartialService` implements offline work labels (`local_only` drafts without claiming remote success), reconnect reconciliation that surfaces remote revision conflicts before pushing, clean-reconnect commit to the canonical resource, revocation-driven closure of cached offline access, and partial multi-step outcomes reported per owner with recovery options that never repeat confirmed effects.
- Verified through the real `v10` runtime CLI: **currently 21/21 workflows passed** in the full suite, including `info.offline-partial-failure`. Register: V10-ADD-054 moves to foundation-runtime verified; product UI remains 6 verified; no complete parity claim.

## Verified foundation slice: Sub-Computer admission, suspension and recovery (V10-ADD-008, V10-ADD-047)
- `SubComputerService` implements bounded delegated compute computers over the shared `IComputeService`: owner-scoped profiles, workload-kind/unit/capability/concurrency limits, idempotent admission requests, foreground fencing, shared capacity leases, TTL/lifetime-capped heartbeats, suspend/resume that re-admits capacity without replaying effects, disable/revoke that preserve inspectable records, and durable recovery that expires or quiesces sessions idempotently.
- Verified through the real `v10` runtime CLI: **currently 21/21 workflows passed** in the full suite, including `platform.subcomputer-admission-suspend-recovery`. Register: V10-ADD-008 and V10-ADD-047 move to foundation-runtime verified; product integration remains pending.

## Verified foundation slice: source-of-truth references/backlinks and read-only Replay (V10-REQ-01323, V10-REQ-00279, V10-REQ-00293, V10-REQ-00295, V10-REQ-00297, V10-REQ-00301, V10-REQ-00308, V10-REQ-00310)
- `ReferenceService` registers one source-of-truth owner/propagation policy per resource type; creates idempotent shared placements with stable source/target identity; follows rename/move of the original; pins explicit target revisions and surfaces stale pins; filters backlink counts and target metadata permission-first (denied titles/locations never leak); preserves the original when a placement is removed; and retains an explicit neutral missing/denied target state with reconciliation.
- `ReplayService` reviews exact selected sources, destination and optional media before capture; enforces an exact source selection and explicit opt-in microphone/camera/screen tracks; starts only after access is established; records canonical resource create/commit/restore/lifecycle events through the registry observer; pauses new subscriptions; records mid-session source attach/detach boundaries; records external effects without executing or repeating them; redacts secret payloads; reconstructs earlier checkpoints read-only without future events; reports interrupted finalisation as Incomplete with checkpoints and gaps; stops future protected capture on permission change with an explicit limit; and deletes only Replay-owned assets while preserving original source artifacts.
- Verified through the real `v10` runtime CLI: `info.references-backlinks-replay` PASS in the 21/21 suite (`docs/development/v10.1/evidence/runtime-verification.json`). Register: 8 baseline requirements move to `FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING`; product/Atlas UI integration and full acceptance remain pending.

## Integrated Waves 6–8 UI/UX verification (2026-12-18)
- Cherry-picked `56199493c` onto `v10.1-shared-foundations` as `e6c77f6e3`: Browse native startup error card with recursive aggregate unwrapping, Mesh device/work-mode compact actions and multiline padding, Discover status badges, Build/Games/Settings polish, and canonical multiline `Haven.UI.Input` padding.
- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4` succeeded with 0 errors (1 pre-existing WebRtcVadSharp warning).
- `dotnet test "9to1 Workspace/shared/tests/Haven.UI.Tests/Haven.UI.Tests.csproj" -c Release` passed 207/207, 0 failed, 0 skipped.
- Live visual/ALORA re-acceptance of the Files sharing details panel remains tracked separately; the integrated main build must be the one exercised before `files.sharing` moves out of acceptance-in-progress.

## Verified foundation slice: Replay review, contextual Agent, sharing and continuation (V10-REQ-00304, V10-REQ-00306, V10-REQ-00307, V10-REQ-00309)
- `ReviewIncludedMaterialAsync` lists selected sources, events, annotations, media and checkpoints before sharing; `SetEventIncludedAsync` changes only the shared Replay scope, leaving original source content intact.
- `PreviewShareAsync` requires explicit `snapshot` or `live-reference` delivery, states required permissions, separates included/excluded events, identifies redacted events, and discloses that exclusion is not permanent removal from the source.
- `BuildAgentContextAsync` states the captured revision, citations, gaps and limitations; it never substitutes current original content or hidden current-file links.
- `PreviewContinuationAsync` / `ConfirmContinuationAsync` previews destination/dependencies, creates an independent owning-app document from complete captured state, keeps originals unchanged and retires the preview so it cannot commit twice.
- `FailCaptureAsync` establishes the distinct `Error` capture state while retaining events and checkpoints.
- Verified through the real `v10` runtime CLI: `info.replay-review-agent-continuation` PASS in the 90/90 suite.

## Verified foundation slice: conventional + AI search evidence service (V10-REQ-00280, 00281, 00286, 00287, 00288, 00289, 00290, 02830, 02898)
- `GroundedSearchService` implements explicit Search/Ask modes, scope filtering, read-only direct search, a persisted running Ask task with completed retrieval results, stop/cancel without losing query/results, and source-backed answers whose citations resolve to exact authorised passages.
- Permission checks run before titles/snippets and again when completing an answer; revoked sources leave the retrieved context, become neutral `denied` entries and produce a limitation rather than leaking metadata.
- Index revision versus current resource revision is compared at retrieval and on opening a source: stale sources show `updated`, fresh sources remain current, and answers disclose `Updated since search`.
- No-source queries produce a valid no-source answer without fabricating evidence; follow-up actions are separate labels and are not executed; search/Ask does not mutate canonical resources.
- Verified through the real `v10` runtime CLI: `info.ai-search-evidence` PASS in the 90/90 suite.

## Files canonical search freshness product integration
- `V10FoundationService.SearchAsync` resolves current canonical resources without dropping an updated indexed result; it exposes `UpdatedSinceSearch` and the current revision, labels the result as needing Refresh, and returns a stale anchor resolution when the source changed after indexing.
- `FilesCanonicalSearchResult` carries the freshness fact to the Files UI; the existing canonical search summary/anchor path shows the updated-source state and requires a fresh Search before opening the old anchor.
- Product host Release build succeeded with 0 errors (1 pre-existing WebRtcVadSharp warning).

## Verified foundation slice: open contract (V10-REQ-00262)
- `ResourceOpenService` (`rt.Open`) accepts an explicit open request identifying the canonical resource or provider-qualified reference, owning application, revision policy (`latest`/`pinned`), view/edit mode and identity intent (`open-original`, `follow-reference`, `independent-copy`).
- Opening the original resolves the current canonical resource; `follow-reference` resolves a placement and distinguishes a live follow from a pinned link; `independent-copy` creates a distinct identity with provenance and `RetainsSourceLink=false` through the canonical file-copy service.
- A missing or non-matching owning application (checked through `IPlatformHost.FindApplicationAsync` before resource lookup) returns `missing-owner` while preserving `OriginalTarget` and offering `install-owner`, `connect-provider` and `repair-registration`.
- Stale pinned opens and references report the current revision with `open-current`/`update-pin` or `pin-current` offers and never change the source. Denied opens return a neutral "The target is not available." without title/content or offers; edit mode requires `resource.write`.
- Verified through the real `v10` runtime CLI: `info.resource-open-contract` PASS in the 90/90 suite; register regenerated with 58 foundation-runtime-verified requirements.

## Verified foundation slice: export plan, retry and download contract (V10-REQ-00272)
- `ExportContractService` (`rt.Exports`) persists an export plan that pins each source revision, format, range, options and destination before any output starts; source snapshots never carry titles or contents when unavailable/denied.
- Starting the plan writes a real generated file with its own `saved` state and path. `DownloadAsync` returns `Available=true` only while that generated output actually exists on disk.
- If a planned source revision changes before start, the output is `failed` with `Exists=false` and `RequiresRefresh=true`, retaining the pinned source intent and chosen options. `RetryAsync(..., refreshSources:false)` refuses to silently export the newer revision; `RetryAsync(..., refreshSources:true)` explicitly exports the current revision.
- A revoked source grant produces a neutral failed output without title/content and no downloadable file. The native source remains unchanged by export.
- Verified through the real `v10` runtime CLI: `info.export-contract` PASS in the 90/90 suite; register regenerated with 59 foundation-runtime-verified requirements.
## Verified foundation slice: draft edit, owner save and reopen (V10-REQ-00268)
- `DraftSaveService` (`rt.Drafts`) first creates/updates a recoverable draft with `pending_changes`; the canonical resource is unchanged until an explicit owner save.
- `SaveAsync` marks `saving_local`, commits through the resource registry with the draft's base revision, and records `saved_local` plus separate `sync_pending`; a local save never claims `synced`.
- A stale base returns `conflict` with base revision, local content, incoming revision and incoming content while retaining the editable draft; reopening surfaces recoverable work and flags reconciliation without overwriting the newer committed version.
- If save permission is revoked, the draft becomes `read_only` and stays editable with a permitted `save-copy` destination offer; `SaveCopyAsync` creates an independent destination resource with provenance metadata (`copiedFrom`, `draftId`) and leaves the original resource untouched.
- Verified through the real `v10` runtime CLI: `info.draft-save-contract` PASS in the 90/90 suite; register regenerated with 60 foundation-runtime-verified requirements.
## Verified foundation slice: hosted and standalone host composition (V10-REQ-00263)
- `HostCompositionService` (`rt.Hosting`) resolves a composition per owning app/mode: hosted views expose `BrowserTabs=false`, `AddressBar=false`, `ProfileControls=false`, `ModelSelector=false` and list all four in `OmittedHavenChrome`; standalone views expose those four plus `window-controls` in `ProvidedControls` and omit none.
- `OpenViewAsync` shares one `DocumentId`, `RunId` and `ServiceStateId` per resource/run. Opening another view, opening by run, detaching and reattaching all return the same document/run/service state with `CopiedDocument=false` and `ResubmittedRun=false`; an explicit different run id is rejected.
- `DetachAsync` and `ReattachAsync` persist the view state and can move between hosted and standalone compositions without changing document or run identity; denied resource access is refused before view state is disclosed.
- Verified through the real `v10` runtime CLI: `info.host-composition` PASS in the 90/90 suite; register regenerated with 61 foundation-runtime-verified requirements.
## Verified foundation slice: sync operation identity, states and conflict evidence (V10-REQ-00276)
- `SyncOperationService` (`rt.SyncOps`) queues operations with their operation identity, participant, pinned source revision, local base revision, content hash and separate `queued` → `transferred` → `confirmed` states; local content is untouched until confirmation.
- Duplicate queue/transfer/confirm and reconnect of already-confirmed work never create duplicate content or revisions.
- A stale update whose base is behind local returns `conflict` with persisted `SyncConflictEvidence` (base, local revision/content, incoming revision/content) and never displaces the newer local revision.
- `ReconnectAsync` reconciles listed confirmed work first and returns only remaining queued/transferred operations in `RetryOperationIds`; denied operations are refused.
- Verified through the real `v10` runtime CLI: `info.sync-operations` PASS in the 90/90 suite; register regenerated with 62 foundation-runtime-verified requirements.
## Verified foundation slice: device pairing, trust record and separate account scopes (V10-REQ-00274)
- `DeviceScopeService` (`rt.DeviceScopes`) pairs a device into an authenticated trusted identity with its declared capabilities and zero automatic scope grants. Authorising files/memory/models/desktop before an explicit scope always returns `not_exposed`.
- Scope grants require an explicit domain (`files`/`memory`/`models`/`desktop`), scope kind (`personal`/`organisation`), resource owner and subset of the device's declared capabilities. Personal scope only targets the paired principal; organisation scope rejects the personal principal.
- Personal and organisation scopes remain separate: a personal files grant cannot be used for organisation scope, organisation resources or other domains, and an organisation files grant stays separate from personal scope. The trust record persists both active grants distinctly.
- Revoking device trust marks trust and all scopes revoked; every later authorisation returns `device_untrusted`. Foreign principal pairing and inspection are denied.
- Verified through the real `v10` runtime CLI: `info.device-scope` PASS in the 90/90 suite; register regenerated with 63 foundation-runtime-verified requirements.
## Verified foundation slice: app registration, routes/actions and resolution before open (V10-REQ-00261)
- `ApplicationRegistration` now declares optional `Routes` (per-resource-type `open`/`create` route ids and targets) and `Actions` (id, display name, resource type, required capabilities); `PlatformHost.RegisterApplicationAsync` validates unique ids, declared resource types and declared required capabilities.
- `IPlatformHost.ResolveResourceAsync` resolves an installed app before opening: returns `open`/`create` route ids, type-filtered actions and required capabilities, or neutral `not_registered`/`unsupported_type` states.
- Installing/registering an app creates no runtime instance or window and grants no resource access or capability to other principals (verified with `ListInstancesAsync`, `ListWindowsAsync`, `Resources.ResolveAsync` and a denied permission evaluation).
- Invalid route kind, route for an undeclared resource type, missing create/open routes, action for an undeclared type and action requiring an undeclared capability are refused.
- Verified through the real `v10` runtime CLI: `info.app-registration` PASS in the 90/90 suite; register regenerated with 64 foundation-runtime-verified requirements.
## Verified foundation slice: AI proposed mutations, review and Apply/Reject (V10-REQ-00212)
- `AiProposalService` (`rt.AiProposals`) creates proposals that identify the target, expected revision, per-change before/after content and originating run id. Proposing never changes the source; a stale expected revision is refused at proposal time.
- `ReviewAsync` returns before/proposed title and content, affected change diffs and the run before apply; review state/shown content persists. `ApplyAsync` refuses an unreviewed proposal even with `takeActionsPreference=true` for Data mutations, then commits the reviewed content once.
- `RejectAsync` marks a proposal rejected and preserves the source; applying a rejected proposal is refused. Rejecting an applied proposal is refused.
- Apply rechecks the expected revision: a target changed after review yields `proposal.stale_target` without overwriting the newer revision. Unpermitted proposals are denied.
- Verified through the real `v10` runtime CLI: `info.ai-proposal-review` PASS in the 90/90 suite; register regenerated with 65 foundation-runtime-verified requirements.
## Verified foundation slice: external effects, uncertain outcomes and reconciliation (V10-REQ-00060)
- `ExternalEffectService` (`rt.ExternalEffects`) records action identity (action id/version), target, arguments digest and effect kind for send, purchase, publish, execute, grant and delete effects; confirmation retains the owner's confirmed receipt.
- An uncertain acknowledgement becomes an explicit `uncertain` state with the uncertainty detail and reconciliation steps ("check the owner's confirmed receipt", "reconcile before retry", "do not repeat"). Reconcile as confirmed requires the owner receipt; reconcile as not applied returns to safe `pending`.
- Re-entering an effect as reconstructed interface, retry, reopened, branch or edited message never repeats a confirmed effect or increments its attempt; reopening an operation identity returns the existing pending/uncertain/confirmed record.
- Unpermitted external effects are denied. Verified through the real `v10` runtime CLI: `info.external-effects` PASS in the 90/90 suite; register regenerated with 66 foundation-runtime-verified requirements.
## Verified foundation slice: concurrent edits, comparison, preserve-both and merge recovery (V10-REQ-00269)
- `ConcurrentEditService` (`rt.ConcurrentEdits`) commits when the expected revision matches; a stale expected revision produces a persisted `conflict` comparison containing base/current/incoming revisions, titles and both contents, while the current independently edited resource remains unchanged.
- `PreserveBothAsync` keeps the current resource and saves the incoming change as an independent resource with distinct identity and conflict provenance (`conflictId`, `baseRevision`, `currentRevision`, `preservedFrom=incoming`).
- `MergeAsync` rechecks the current revision, refuses a stale merge, and records a `ConcurrentMergeRecord` retaining base/current/merged revisions and an undo recovery record. `UndoMergeAsync` restores the pre-merge current content as a new revision and retains all four source/merge/recovery revisions in history.
- Conflict inspection and editing are permission-checked. Verified through the real `v10` runtime CLI: `info.concurrent-edits` PASS in the 90/90 suite; register regenerated with 67 foundation-runtime-verified requirements.
## Verified foundation slice: grant narrowing and separate revocation cleanup (V10-REQ-00277)
- `RevocationScopeService` (`rt.Revocations`) narrows a grant by revoking the original and issuing a replacement with only the remaining subset of scopes; widening (adding a scope the original lacked) is refused and leaves the grant active.
- In-flight and offline peer cleanup is tracked as separate `pending` items. A peer stays pending until confirmed; confirming erased marks only that peer, while confirming not-erased reports `confirmed-not-erased`. `RemoteCopiesErased` becomes true only when every cleanup peer confirms erasure.
- A local-only narrowing (no peers) reports `unconfirmed-local-only` and never claims remote copies erased. Narrowing/peer confirmation are permission-checked.
- Verified through the real `v10` runtime CLI: `info.revocation-narrowing` PASS in the 90/90 suite; register regenerated with 68 foundation-runtime-verified requirements.
## Verified foundation slice: collaborative View/Edit/Suggest roles, presence, comments and suggestions (V10-REQ-00271)
- `CollaborationService` (`rt.Collaboration`) grants View/Edit/Suggest roles and runs presence, selection, comments, suggestions, local drafts and suggestion apply through those roles independently of global AI/resource permissions (verified with a View-role participant whose global `resource.read` evaluates Deny).
- Presence, selection and comments record the participant, workspace scope, role, anchor/selection and timestamp. View cannot suggest; Suggest cannot apply; only Edit role may apply a suggestion.
- Applying a suggestion rechecks the base revision (stale gives `conflict` without overwriting) and resource permission (revoked Edit grant gives permission denied). Successful apply commits the suggested content as a new revision and marks the suggestion applied.
- Leaving the view removes the collaboration role and marks presence left, but preserves that participant's local drafts, unrelated Guardian access and the shared resource.
- Verified through the real `v10` runtime CLI: `info.collaboration-roles` PASS in the 90/90 suite; register regenerated with 69 foundation-runtime-verified requirements.
## Verified foundation slice: canonical artifact identity, mutable properties and cross-app links (V10-REQ-00267)
- Verified via the existing canonical `ResourceRegistry`, `ReferenceService`, `ResourceOpenService` and `ExportContractService` (no duplicate store was added): a document artifact owned by `app.artifacts` keeps its identity, owning app, type and revision across a rename/commit that mutates title, path, thumbnail and project-membership metadata.
- A link created from another app (`app.other`) to that artifact preserves source/target identity, reports the original title at creation, and resolves to the current availability, current revision and renamed title; opening the link follows the canonical target.
- A permitted reader can change the artifact to the next revision and plan an export at that revision. After target permission revocation, link resolution, link open, export planning and change all re-resolve permission: link/open/plan return neutral denied/unavailable states without leaking title/content or changing the artifact, and commit is refused.
- Verified through the real `v10` runtime CLI: `info.canonical-artifact-links` PASS in the 90/90 suite; register regenerated with 70 foundation-runtime-verified requirements.
## Verified foundation slice: typed mutation boundary and observable long work (V10-REQ-00264)
- `TypedOperationService` (`rt.TypedOperations`) validates action/version, caller against the authenticated principal, acting account, distinct target references, expected revisions per target, arguments digest, permission requirement and operation identity before dispatching through the canonical `IOperationRuntime`.
- Completed typed mutations record transport acknowledgement and acceptance separately from the completed effect, confirmed-effect entries and resulting resources/revisions. Replaying the same operation identity returns the stored confirmed result without calling the handler again; reusing the identity with different action/caller/targets/revisions/arguments conflicts.
- Stale expected revisions, denied permissions, caller mismatch and unavailable targets reject with transport acknowledgement but no acceptance, no confirmed effect and no handler call. Target permission requirements are evaluated for every target.
- Long-running typed mutations are accepted through `IDurableJobService` with an observable job id and no confirmed effect or handler call; job inspection reports the real queued/admitted/running job state, not premature completion. Replay returns the same job; another caller's job inspection is denied.
- Verified through the real `v10` runtime CLI: `info.typed-operations` PASS in the 90/90 suite; register regenerated with 71 foundation-runtime-verified requirements.
## Verified foundation slice: separate storage and execution locations (V10-REQ-00275)
- `StorageExecutionService` (`rt.StorageExecution`) keeps storage and execution locations independently: defaults are local for both, and changing execution to a remote model provider leaves storage local (`StoredRemotely=false`, `StorageLabel=Stored locally`); changing storage to a remote drive leaves execution unchanged.
- Changing either location returns a receipt naming the kind, previous/new destination, affected record (the canonical conversation reference) and required permission (`resource.write` for storage, `model.execute` for execution).
- Recording processing of a locally stored conversation by an authorised remote model records the remote execution location, model and selected context scope while keeping storage local and its label free of any cloud-stored claim.
- Members without `resource.write` or `model.execute` are denied location changes and locations remain unchanged; a granted `model.execute` member can change execution only.
- Verified through the real `v10` runtime CLI: `info.storage-execution-boundary` PASS in the 90/90 suite; register regenerated with 72 foundation-runtime-verified requirements.
## Verified foundation slice: live links, snapshots and embedded copy choices (V10-REQ-00270)
- `LiveReferenceService` (`rt.LiveReferences`) creates embedded links retaining source identity, declared update rule and availability. `follow-latest` links resolve the target's current revision/title/content as it changes; `snapshot` links keep the captured revision/title/content while the live link advances.
- Missing target access denies both live and cached snapshot resolution with no revision/title/content and no cached preview leak to an unauthorised reader.
- `CopyAsync(keepSourceLink: true)` creates a new link id that keeps a source link to the same canonical target; `keepSourceLink: false` creates an independent resource with a distinct identity and `copiedFrom`/`fromLinkId`/`sourceRevision` provenance without changing the target.
- Undeclared update rules and snapshots without captured revision are refused. Verified through the real `v10` runtime CLI: `info.live-links-snapshots` PASS in the 90/90 suite; register regenerated with 73 foundation-runtime-verified requirements.
## Verified foundation slice: separate permission controls and compact permission state (V10-REQ-00218)
- `PermissionControlService` (`rt.PermissionControls`) keeps Document View/Edit/Suggest, AI Read-only/Take actions, conversation preference, sandbox level and service-account scope as distinct persisted controls. Each evaluation returns the effective permission, reason and direct sandbox choices (`isolated`, `local-write`, `network`).
- A reader granted only `resource.read` gets Allow for View and remains Deny (`no_matching_grant`) for Edit even with AI Take actions, conversation Allow, network sandbox and organisation service-account scope selected; the denied policy stays visible and is reported with all distinct controls intact.
- The compact state is persisted per principal/target and readable through `InspectAsync`; the owner gets Allow under the same controls. Unsupported control values are refused.
- Verified through the real `v10` runtime CLI: `trust.separate-permission-controls` PASS in the 90/90 suite; register regenerated with 74 foundation-runtime-verified requirements.
## Verified foundation slice: effective permission composition and advisory inputs (V10-REQ-00217)
- `EffectivePermissionService` (`rt.EffectivePermissions`) composes the Guardian decision with all nine authoritative layers: platform, device, account-policy, app-grant, source-access, conversation-scope, resource-scope, delegated-scope and provider-capability. Every layer intersects the granted scopes, so any narrower layer restricts the required scope.
- Model instructions, attachments, Skills, Controls and tool results are recorded separately as `AdvisoryOnlyInputs` and never widen the effective scopes: a narrowed conversation scope denies the required write despite all five advisory claims, and a denied Guardian base decision stays denied even with all layers allowing.
- Owner allow intersects scopes to only the layer-permitted set while keeping advisory admin claims out of effective scopes. Missing, duplicate or unknown constraint layers are refused.
- Verified through the real `v10` runtime CLI: `trust.effective-permission-composition` PASS in the 90/90 suite; register regenerated with 75 foundation-runtime-verified requirements.
## Verified foundation slice: separate capture choices, indicator and Voice Overlay behaviour (V10-REQ-00222)
- `CapturePermissionService` (`rt.CapturePermissions`) separately chooses and permission-checks microphone, camera, screen sharing and retention (`capture.*` capabilities). A member granted only microphone gets microphone active while camera/screen/retention remain `denied`, and the indicator lists only actual active sources.
- The indicator label/source list reflects only actually active capture sources; Stop detaches a named source at its owner and End detaches remaining capture sources, stops the Voice session and model feed, and hides the indicator.
- A deliberately started Voice session keeps running when the Voice Overlay is closed, with a persistent visible indicator (`overlay-closed-voice-active`) showing the active sources. Stopping the screen while the microphone remains active leaves the indicator visible and the model feed disclosed.
- Missing/duplicate capture choices, a Voice session without an active microphone and another principal's session access are refused.
- Verified through the real `v10` runtime CLI: `trust.capture-permissions` PASS in the 90/90 suite; register regenerated with 76 foundation-runtime-verified requirements.
## Verified foundation slice: saving status and confirmed sync state (V10-REQ-00058)
- `DraftSaveService` now exposes `MarkSyncedAsync` integrating with `SyncOperationService`. Status distinguishes `pending_changes`, `saved_local` with `sync_pending`, `failed`/`read_only`/`conflict` (from the draft-save workflow) and `synced` only after a confirmed sync operation for the same resource.
- A local save never claims synced/remote upload; marking synced before the sync operation is confirmed is refused (`draft.sync_not_confirmed`). Once confirmed, synced status persists across reopen and is idempotent on repeat.
- A later unsaved edit returns to `pending_changes` and cannot be marked synced (`draft.sync_not_saved`). The original local saved revision remains tracked.
- Verified through the real `v10` runtime CLI: `info.saving-synced-status` PASS in the 90/90 suite; register regenerated with 77 foundation-runtime-verified requirements.
## Verified foundation slice: user direction over agent work (V10-REQ-00066)
- `UserDirectionService` (`rt.UserDirection`) retains an inspectable objective and clear instructions; pause, resume and redirect interventions work, with redirect attaching a permanent instruction while preserving the objective and earlier instructions.
- Significant effects enter a pending review with the agent `waiting-approval` before the permission boundary; approval resumes the agent and denial pauses it, retaining instructions/objective and recording the decision.
- Changing Controls (Plan → Autonomous) keeps instructions and objective attached, reports `CreatedAccountGrant=false`, and leaves another principal's Guardian permission denied. Stop is a valid intervention.
- Invalid Controls/actions, redirects without a clear instruction and other principals' inspection/start are refused.
- Verified through the real `v10` runtime CLI: `intel.user-direction` PASS in the 90/90 suite; register regenerated with 78 foundation-runtime-verified requirements.
## Verified foundation slice: Dulche shared request/agent/tool/model boundary (V10-REQ-00076)
- `DulcheBoundaryService` (`rt.DulcheBoundary`) accepts scoped application work, enforces the owning application's declared action and required capabilities, checks source read permission through Guardian, and reports actual runtime state through the boundary.
- Tool work dispatches through the canonical `ToolRegistry`/`IOperationRuntime` with the registered tool handler and records its completed result; model-routed work reports running, then explicit `ReportRuntimeAsync` updates actual completed state/result summary, persisted for inspection.
- Unregistered apps, undeclared actions, missing required capabilities and unavailable tools are refused. A denied source permission returns a neutral refused state with no result/tool call; runtime reporting on refused work and another principal's inspection are refused.
- Verified through the real `v10` runtime CLI: `intel.dulche-boundary` PASS in the 90/90 suite; register regenerated with 79 foundation-runtime-verified requirements.
## Verified foundation slice: browser origin and native capability scopes (V10-REQ-00221)
- `BrowserNativeScopeService` (`rt.BrowserNativeScopes`) binds browser site permission grants to the normalized actual http/https origin and profile; page title, address-bar display, chrome kind and inspector view never change or duplicate the grant.
- Lookalike hosts, another profile and non-http URLs are denied in `browser-site` scope only; no grant converts to device or account authority.
- Native capability evaluation is bound to the authenticated caller (principal/kind), the resource reference and resource-scoped Guardian permission (`resource.write`), reported as `native-app-capability` with no conversion from browser site grants. A browser camera grant cannot authorise a native resource capability; a caller mismatch is denied.
- Verified through the real `v10` runtime CLI: `trust.browser-native-scope` PASS in the 90/90 suite; register regenerated with 80 foundation-runtime-verified requirements.
## Verified foundation slice: exact approval preservation and condition invalidation (V10-REQ-00219)
- Verified via the canonical `PermissionAuthority` (no duplicate authority store): approvals identify caller, action/version, targets, expected revisions, scope, consequence, risk and exact parameters.
- Dismissing/cancelling a pending approval marks it Withdrawn while preserving the prior Guardian grant (still Effective, read allowed) and source/target resources at revision 1.
- A changed caller, action, target, revision, scope or exact parameter cannot reuse the approval (`caller_mismatch`, `action_mismatch`, `target_or_revision_mismatch`, `scope_mismatch`, `parameters_mismatch`); the correct exact conditions still validate and validation does not consume the approval.
- Verified through the real `v10` runtime CLI: `trust.exact-approval-preservation` PASS in the 90/90 suite; register regenerated with 81 foundation-runtime-verified requirements.
## Verified foundation slice: shared people and agents across entry points (V10-REQ-00078)
- `SharedAgentIdentityService` (`rt.SharedAgents`) persists Assistants with identity, display name, configuration, conversations, scoped sources and issued Guardian read grants; opening from Home, Spaces, Editor or AI Studio returns the same entity, config, conversations, sources and grant IDs with `Cloned=false`.
- Configuring and attaching conversations keeps the same identity, sources and grants and is visible from every entry point. Assistant resource-scoped Guardian grants allow `resource.read` and deny `resource.write` for the assistant principal.
- Specialists persist reusable definitions, scoped sources and grants across Home/Editor/AI Studio with no clone. A temporary delegated agent is added as a `delegated_agent` participant in its parent Thread, retains its parent-task identity/scoped sources/grant across entry points, and is not duplicated by opening those entry points.
- Invalid entry points, missing sources and another principal configuring the entity are refused.
- Verified through the real `v10` runtime CLI: `intel.shared-agent-identities` PASS in the 90/90 suite; register regenerated with 82 foundation-runtime-verified requirements.
## Verified foundation slice: manual/local work when optional services are unavailable (V10-REQ-00065)
- `ManualLocalCapabilityService` (`rt.ManualLocal`) keeps manual authoring, local opening, saving and recovery available with model, account and network services all unavailable, plus unrelated controls (`settings`, `history`, etc.).
- Actions requiring a missing model/account/network dependency identify that dependency beside the action (`MissingDependency=model|account|network`) while local work and unrelated controls stay usable. Partial availability disables only the missing dependency.
- Local drafts save and update under the principal, inspect for local opening, recover with content intact, and remain isolated from other principals; save without a draft identity identifies the draft dependency; undeclared actions are refused.
- Verified through the real `v10` runtime CLI: `trust.useful-without-ai` PASS in the 90/90 suite; register regenerated with 83 foundation-runtime-verified requirements.
## Verified foundation slice: shared 9UI behaviour with distinct app workspaces (V10-REQ-00067)
- `SharedInterfaceService` (`rt.SharedInterface`) registers timeline, spreadsheet, conversation and document workspaces with distinct owned content zones, layout keys and content tokens, while all use the shared 9UI behaviours: navigation, controls, menus, permission reviews, saving states and recovery.
- Applying the shared `professional.light` appearance through the canonical `ThemeEngine` updates surrounding chrome tokens for every workspace while preserving each workspace's content tokens, owned content zones, layout key, content-preserved state and shared behaviours.
- Invalid workspace kinds, incomplete shared behaviour sets and duplicate app registrations are refused.
- Verified through the real `v10` runtime CLI: `interface.shared-cui-workspaces` PASS in the 90/90 suite; register regenerated with 84 foundation-runtime-verified requirements.
## Verified foundation slice: task continuation through compaction and resume (V10-REQ-00211)
- `TaskContinuationService` (`rt.TaskContinuations`) persists task objective, accepted decisions, outstanding questions, source references, approval refs, confirmed effects and action log across compaction and resume.
- Resume retrieves missing context only within the task principal's Guardian permission scope; a denied context source is not retrieved while the allowed source is.
- Resume reconciles the action log against canonical `IOperationRuntime` receipts: a committed operation is skipped (handler not repeated) and unknown operations are listed for retry after reconciliation. Foreign inspect/resume are refused.
- Verified through the real `v10` runtime CLI: `intel.task-continuation` PASS in the 90/90 suite; register regenerated with 85 foundation-runtime-verified requirements.
## Verified foundation slice: durable work state and background runs (V10-REQ-00210)
- `WorkStateService` (`rt.WorkStates`) keeps queued, starting, running, waiting-user-decision, waiting-approval, paused, completed, failed and stopped work distinguishable, with the current activity or wait reason and the relevant intervention actions shown beside the task (`WorkStateView.InterventionActions`).
- Invalid transitions and interventions are refused (e.g. queued skipping to running, restarting completed/stopped work, intervening on terminal work).
- Closing the presentation panel does not stop a running background task: `ClosePanelAsync` sets only `PanelOpen=false`, leaving state, activity, wait reason and interventions intact; `InspectAsync` and `OpenPanelAsync` still report the running task context.
- Foreign inspect, panel close and intervention are refused. Verified through the real `v10` runtime CLI: `intel.work-state` PASS in the 90/90 suite; register regenerated with 86 foundation-runtime-verified requirements.

## Verified foundation slice: remote operations admission and reconciliation (V10-REQ-02677)
- `RemoteOperationService` (`rt.RemoteOperations`) admits a remote operation only after identifying the selected device, the `device` execution location, the requested capability and the current explicit scope grant via the canonical `DeviceScopeService`; a trusted paired device appearing in the device list without an active grant is refused (`remote.not_admitted`).
- View-only, input control, clipboard and file transfer are separate capabilities/grants; holding a view-only grant does not admit input control or clipboard, and a desktop grant does not admit file transfer.
- Connection loss during execution leaves the operation `uncertain` with an unknown outcome; reconnect or retry is refused (`remote.reconcile_required`) until the owning service reconciles the outcome (`completed`, `not-applied` or `failed`).
- Reconnect and subsequent execute never replay a completed action (owning-service handler remains invoked once); reinstating an uncertain operation after `not-applied` is distinguished from a confirmed `completed` receipt. Foreign inspect/execute/reconnect/connection-loss/admission are refused.
- Verified through the real `v10` runtime CLI: `trust.remote-operations` PASS in the 90/90 suite; register regenerated with 87 foundation-runtime-verified requirements.

## Verified foundation slice: live trusted time awareness (V10-REQ-00215)
- The seeded native read-only `tools.get_current_time` capability in the shared production `ToolRegistry` now dispatches `LiveTimeService` and returns a structured `TimeSnapshot`: local ISO date/time with UTC offset, weekday, IANA timezone, UTC instant, Unix timestamp, clock/timezone provenance, read-only marker and separation from historical messages.
- Repeated tool calls retrieve the actual fresh instant; the snapshot is Pure/read-only with a `use` scope requirement, and unprivileged principals are denied dispatch.
- Timezone resolution prefers the authenticated session/device timezone, then the configured user timezone (DST-aware offsets, verified across a winter/summer New York transition), otherwise an explicit `fallback:UTC` with the reason stated instead of assuming the inference server timezone. Principal and session timezone isolation are preserved.
- Local, remote and embedded-app inference routes share the same scoped turn time-context contract; unsupported/missing routes remain visible errors. Resumed objectives receive a fresh injected snapshot separate from historical messages.
- Elapsed durations use monotonic `Stopwatch.GetTimestamp` timing (`WallClockUsed=false`); durable deadlines retain explicit wall-clock instants.
- Verified through the real `v10` runtime CLI: `intel.live-time` PASS in the 90/90 suite; register regenerated with 88 foundation-runtime-verified requirements.

## Verified foundation slice: service health and resource telemetry (V10-REQ-00213)
- `ServiceHealthMonitor` (`rt.ServiceHealth`) retains the actual reported service states `starting`, `ready`, `degraded`, `restarting` and `stopped`; unreported services are not assumed ready and invalid states are refused.
- The resource monitor keeps available resources, current use, live throughput and last-request measurements as distinct measured/unavailable fields per resource with their own observation timestamps. Missing telemetry displays as `unavailable` with its last-known timestamp/freshness or `none`, without presenting values as measurements.
- Sample values are refused (`health.sample_not_measurement`) and cannot overwrite or populate measured telemetry. Use exceeding availability and negative measurements are refused.
- Health/telemetry reads and reports require the registered `platform.monitor` capability; foreign access is denied.
- Verified through the real `v10` runtime CLI: `plat.service-health-telemetry` PASS in the 90/90 suite; register regenerated with 89 foundation-runtime-verified requirements.

## Verified foundation slice: training boundary outcomes (V10-REQ-00214)
- `TrainingBoundaryService` (`rt.TrainingBoundary`) records memory edits, preference feedback, reflection and trained parameters as separate outcomes; non-training outcomes carry no training-run binding, no artifact and `WeightChangeAuthority=none`.
- A `trained-parameters` outcome with changed model weights is only recorded after the canonical `TrainingService` run passed held-out independent evaluation, serving qualification and promotion, and the artifact matches a recorded checkpoint (`training.run_not_promoted` / `training.artifact_unverified` otherwise).
- Framework settings, saved preference feedback items, memory edits, reflections and UI actions are refused when claiming changed model weights (`training.weights_claim_refused`); binding a training run to a non-training outcome is refused.
- Outcomes are persisted and principal-scoped; foreign inspect is denied and foreign list does not disclose another principal's outcomes.
- Verified through the real `v10` runtime CLI: `intel.training-boundary` PASS in the 90/90 suite; register regenerated with 90 foundation-runtime-verified requirements.

## Verified foundation slice: shared failure contract (V10-REQ-00265)
- `FailureContractService` (`rt.FailureContracts`) distinguishes invalid input, unsupported capability, missing dependency, required/denied permission, revision conflict, unavailable resource, quota, cancellation and unknown outcome, each with failed stage, retained work, retryability and applicable next action.
- User-facing operation errors route through the canonical `NotificationService` presentation (`failure-contract` origin); ad hoc error panels/modes are refused. Field-level validation and durable resource-state conflicts stay at the affected resource without creating duplicate disruptive notifications.
- Safe diagnostic details are expandable and redacted: secret/token/session/trace/request/internal keys and values are excluded, an explicitly supplied internal detail is not stored or shown in the ordinary surface.
- Failure surfaces are persisted, inspected and principal-isolated; duplicate identities and invalid field/resource-state requests are refused.
- Verified through the real `v10` runtime CLI: `trust.failure-contract` PASS in the 90/90 suite; register regenerated with 91 foundation-runtime-verified requirements.

## Verified foundation slice: reference placements and failure/access states (V10-REQ-00409)
- `ReferencePlacementService` (`rt.ReferencePlacements`) separates host placements from the original source and labels missing source, deleted section, denied access, offline cached content and failed refresh distinctly with permitted placement metadata.
- Offline cached content shows its cached revision and last successful update only while retention permits caching and current source access is allowed; unretained placements hide cached content (`offline-unavailable`).
- Failed refresh is retried by re-resolving the same original/section; locating a source requires an explicit source choice and preview before changing the placement target.
- Revoking access removes original/cached content from rendered references, search visibility and agent context while the placement remains inspectable with permitted metadata explaining unavailability.
- Verified through the real `v10` runtime CLI: `info.reference-placements` PASS in the 90/90 suite; register regenerated with 92 foundation-runtime-verified requirements.

## Verified foundation slice: proportionate linking and original preservation (V10-REQ-00324)
- `ProportionateLinkingService` (`rt.ProportionateLinks`) offers live links only for host declarations that can display the source meaningfully for a useful relationship: Data linked chart, Flow Write section, Boards embedded Canvas page and declared compatible hosts.
- Incompatible or unknown destinations offer `independent-copy` and `export` alternatives instead of an inert live-link control.
- A live reference does not grant access to its source and resolution does not issue a source grant; an ungranted principal remains denied.
- Removing an appearance leaves the original resource available with unchanged content and revision.
- Verified through the real `v10` runtime CLI: `info.proportionate-linking` PASS in the 90/90 suite; register regenerated with 93 foundation-runtime-verified requirements.

## Verified foundation slice: owner and placement semantics (V10-REQ-00347)
- Owned objects (`CreateOwnedObjectAsync`/`UpdateOwnedObjectAsync`) remain part of their host document (`IsPartOfHostDocument=true`, `SeparateOwner=false`) while reference placements point at separately owned content.
- Selecting an appearance exposes its app, original name, selected section and `Live`/`Pinned` policy through Source details.
- Duplicate placement creates another appearance of the same original with its own placement/host-object identity and resolves the same original content.
- Make independent copy requires a chosen destination and creates a distinct editable original with copied content/provenance; editing the copy leaves the original content, revision and source grants unchanged.
- Host width/margin layout changes update only the placement and do not modify original content or source permissions; negative layout values and foreign placement/owned-object access are refused.
- Verified through the real `v10` runtime CLI: `info.placement-ownership` PASS in the 90/90 suite; register regenerated with 94 foundation-runtime-verified requirements.

## Verified foundation slice: optional media for semantic capture (V10-REQ-00296)
- `OptionalMediaService` (`rt.OptionalMedia`) treats microphone, camera and screen as separate opt-in capabilities with per-source and summary visible status; no opt-in records `No microphone or camera`.
- A semantic capture without media remains complete and valid with its semantic content; an ungranted opt-in stays denied while the semantic capture remains usable.
- Media failure or media unavailability at start leaves the complete semantic checkpoint valid and the semantic content intact, while reporting the failed source/reason and `No microphone or camera` when no microphone/camera remains active.
- Semantic capture never implies or grants permission to record a call or private screen: call/private-screen contexts keep screen `not-permitted`, set requested flags but keep `CallRecordingAllowed=false` and `PrivateScreenRecordingAllowed=false`.
- Duplicate capture identities, invalid/duplicate media sources and foreign inspect/failure access are refused.
- Verified through the real `v10` runtime CLI: `trust.optional-media` PASS in the 90/90 suite; register regenerated with 95 foundation-runtime-verified requirements.

## Verified foundation slice: recovery after interruption (V10-REQ-00437)
- `InterruptionRecoveryService` (`rt.InterruptionRecoveries`) records recoverable drafts with last saved revision, interruption time, unsynchronised media/source statuses and pending operation identities.
- Reopening an interrupted artifact and the recovery banner identify the recovered draft, last saved revision and interruption time (known flag), preserving unsynchronised media/source statuses instead of a generic document-saved message.
- Open recovered draft shows the recoverable version; Compare opens a difference view between the last saved revision/content and the recovered draft without creating a new document.
- Discard requires scope confirmation and removes only that recovery record, leaving the artifact and other recoveries intact. Only Save as copy creates a new document from the draft with provenance while keeping the original unchanged.
- Unknown earlier commits block retry until explicitly reconciled with the owning service; confirmed commits are never retried, while confirmed not-committed work becomes eligible for retry.
- Verified through the real `v10` runtime CLI: `info.interruption-recovery` PASS in the 90/90 suite; register regenerated with 96 foundation-runtime-verified requirements.

## Verified foundation slice: partial results and recovery (V10-REQ-00431)
- `PartialResultsService` (`rt.PartialResults`) records each task result item with its owner, saved revision and actual state (`completed`/`failed`/`uncommitted`/`stopped`).
- Completed edits remain available with their content when another item fails; retry runs only failed/uncommitted work after unknown receipts are reconciled with the owning service, and confirmed commits are not retried.
- Source changes after a proposal draft produce an explicit conflict (no silent overwrite); revising the proposal against the current source revision and applying requires a matching current revision.
- Generated content retains native objects, assets and source references; exported images/documents remain labelled exports with their assets/source references.
- Stopping a task preserves its draft, history, outputs and confirmed effects; stopped tasks refuse retry/new results. Foreign access and unknown task/item identities are refused.
- Verified through the real `v10` runtime CLI: `info.partial-results-recovery` PASS in the 90/90 suite; register regenerated with 97 foundation-runtime-verified requirements.

## Verified foundation slice: clipboard payload and fallbacks (V10-REQ-00399)
- `ClipboardPayloadService` (`rt.ClipboardPayloads`) stores structured content, styles, assets and reference metadata together with plain-text and image fallbacks.
- Native paste into a compatible Work editor uses the editable structured representation with styles/assets/reference metadata; paste into a text field uses the plain-text representation only.
- Copy strips embedded scripts without executing them, never fetches an unauthorised source and never grants source permission (member grant list unchanged); blocked sources are retained as blocked metadata.
- Retained clipboard assets remain available for subsequent paste after the original view closes; a view-scoped payload without permitted retention becomes unavailable after close (`clipboard.not_retained`).
- Duplicate identities, missing plain-text fallback, invalid target kinds, foreign access and unknown payloads are refused.
- Verified through the real `v10` runtime CLI: `info.clipboard-payload` PASS in the 90/90 suite; register regenerated with 98 foundation-runtime-verified requirements.

## Verified foundation slice: agent context and scope pills (V10-REQ-00428)
- `AgentContextScopeService` (`rt.AgentContextScopes`) exposes the document pill with the artifact, captured revision, selection and available access, plus a selection pill for text range, page, slide, objects, cards or fields.
- Removing the selection pill broadens only the visible request context to the permitted document; it does not grant source access and the member's grant list is unchanged.
- Changing pages retains the current conversation and draft and reports whether the target remains the earlier selection or was explicitly refreshed; explicit refresh requires a refreshed selection identifier.
- Linked sources keep separate permissions and are identified in the agent source list with independent available/denied states.
- Invalid selection kinds/identifiers, duplicate scopes, foreign access and unknown scopes are refused.
- Verified through the real `v10` runtime CLI: `trust.agent-context-scope` PASS in the 90/90 suite; register regenerated with 99 foundation-runtime-verified requirements.

## Verified foundation slice: typed operations across UI, agents and Automations (V10-REQ-00357)
- `CrossInterfaceOperationService` (`rt.CrossInterfaceOperations`) routes UI control, agent and Automation calls through the same canonical `TypedOperationService` operation for an owner, returning content-level effects/revisions without requiring visual interface manipulation.
- Outcomes map to UI states: completed→`saved`, accepted/long-running→`pending`, stale conflict→`conflicted`, denied/failed/unavailable→`unavailable`; review/publication prerequisites also map to `pending`.
- Failed validation (stale expected revision) has the same conflict/no-effect outcome whether invoked by a toolbar, agent or Automation.
- Alternative interfaces cannot bypass source permission, host-mode restrictions (non-Edit modes are refused), required Data review, or the publication contract.
- Verified through the real `v10` runtime CLI: `info.typed-operations-cross-interface` PASS in the 90/90 suite; register regenerated with 100 foundation-runtime-verified requirements.

## Verified foundation slice: editing transaction boundaries and owner history (V10-REQ-00353)
- `EditTransactionService` (`rt.EditTransactions`) records attributable document operations for typing-group, drag, paste, style-application, multi-object, placement-change and embedded-edit kinds.
- Preview frames (dragging/changing colour) do not create undo entries; only the committed operation is recorded once.
- Per-owner/per-context histories keep embedded-original edits in the original's history and placement changes in the host's history; Undo/Redo route by active context rather than a global stack.
- Undo reverses the operation in its context; Redo reapplies where still valid and is invalidated by newer work in that context. Results show the intended undo target.
- Undo tooltips name the operation and affected owner when they differ; Undo/Redo commands expose consistent IDs/scope across Documents, Sheets, Boards, Flow, Canvas, Slides, Forms and Decks with configurable keyboard bindings per surface.
- Irreversible external effects, completed sends and revoked permissions are reported as preserved and never claimed undoable; duplicate/invalid operation kinds, invalid surfaces, foreign access and empty history are handled.
- Verified through the real `v10` runtime CLI: `trust.edit-transaction-boundaries` PASS in the 90/90 suite; register regenerated with 101 foundation-runtime-verified requirements.

## Verified foundation slice: document modes and independent locks (V10-REQ-00367)
- `DocumentModeService` (`rt.DocumentModes`) exposes Edit, Suggest (where supported) and View interaction modes with a readable explanation on attempted editing in View; authoring commands and operations are blocked in View.
- A spatial lock blocks movement and resizing in its scene with a readable explanation while text editing remains governed separately and still works under the lock.
- Agent permission level and source/authoring access remain visible independent controls; selecting Edit or raising agent permission never grants account authoring access or issues/widens source grants.
- Agent proposals may be prepared while viewing or read-only, but applying requires current non-View authoring conditions, unlocked spatial scope, non-read-only agent permission and account authoring access.
- Unsupported Suggest, invalid modes/levels/operations/scopes, duplicate identities/proposals, unknown documents/proposals and foreign access are refused.
- Verified through the real `v10` runtime CLI: `trust.document-modes-locks` PASS in the 90/90 suite; register regenerated with 102 foundation-runtime-verified requirements.

## Verified foundation slice: questions, answers and action approvals (V10-REQ-00490)
- `QuestionApprovalService` (`rt.Questions`) presents pending questions as labelled conversation cards and task `Questions/...` rows with the question, pending badge, visible choices or written-answer field and affected work.
- Detail view shows the pending badge; closing it before answering leaves the question pending and counts as neither an answer nor a permission.
- Submitted choices/written answers show `Received` beside the saved answer; applying the answer shows `Applied` beside `Received` and counts as the answer.
- Changed or withdrawn questions retain the entered answer, mark it `needs-review`, explain why (including the change reason) and stop counting it as an answer.
- Action approval is a separate review of exact target/proposed effect; closing its view leaves the decision pending and counts as neither an answer nor a permission; deciding approves/denies without becoming an answer.
- Invalid choices, disallowed written answers, duplicate identities, foreign access and unknown records are refused.
- Verified through the real `v10` runtime CLI: `trust.questions-approvals` PASS in the 90/90 suite; register regenerated with 103 foundation-runtime-verified requirements.

## Verified foundation slice: sharing references and export preview (V10-REQ-00410)
- `SharingReferencesService` (`rt.SharingReferences`) lists the host audience and separately lists restricted linked originals whose source permissions may prevent viewing.
- Each linked original offers its owner's access flow (`share-original`), allowed snapshot inclusion (under source export restrictions) and a restricted-link option where appropriate.
- Host sharing never silently widens source access or issues source grants (audience/member grants remain unchanged).
- Export preview reports each reference as included, omitted or replaced with a permitted placeholder, with placeholder text; published snapshots are included with their captured content.
- Snapshot inclusion is explicit publication of captured content and is refused when the source export restriction disallows it or no captured content exists.
- Duplicate identities/references, missing audience/content, invalid actions, unknown records and foreign access are refused.
- Verified through the real `v10` runtime CLI: `info.sharing-references` PASS in the 90/90 suite; register regenerated with 104 foundation-runtime-verified requirements.

## Verified foundation slice: anchored comments, threads and mentions (V10-REQ-00424)
- `AnchoredCommentService` (`rt.Comments`) opens Add comment from the selection context menu and Document tools in the right panel with the selected content quoted above the input; Post saves the comment/anchor and Cancel leaves the document unchanged.
- Reply, Resolve and Reopen are explicit thread actions; Resolve/Reopen state transitions are validated (already resolved / not resolved) and persisted with replies and anchors.
- A removed anchor target shows `Original location unavailable` with the permitted captured excerpt only (no excerpt without capture permission).
- Deleting a comment requires that comment's own `comment.delete` permission (registered capability); a denied deletion leaves the comment and selected content intact, and an allowed deletion marks only the comment deleted without changing the document content/revision or selected content.
- Mentions resolve the explicitly selected person (`selected-person`) rather than an arbitrary matching name; a mention without a selected person is refused.
- Duplicate/missing composers, threads and entries and foreign thread/delete access are refused.
- Verified through the real `v10` runtime CLI: `trust.anchored-comments` PASS in the 90/90 suite; register regenerated with 105 foundation-runtime-verified requirements.

## Verified foundation slice: reference inspector (V10-REQ-00406)
- `ReferencePlacementService.GetInspectorAsync` exposes the right-inspector Source details view: placement header, labelled Original/Section/Revision policy/Access/Update state fields and separate `open-original`, `reveal-in-files`, `change-section`, `make-independent-copy`, `remove-appearance` action rows.
- Change section previews an eligible region of the same original or a deliberately reselected original and remains unapplied until `ApplySectionChangeAsync` (Apply reference); applying updates only the placement/source selection without modifying either original or other appearances' source permissions.
- Remove appearance is an undoable host edit integrated with canonical `IUndoService`: Undo restores the appearance, Redo removes it again, and neither deletes the source, revokes another appearance's access or changes source grants.
- Empty/ineligible previews, duplicate/missing/already-applied preview identities and foreign inspector/preview/apply/removal access are refused.
- Verified through the real `v10` runtime CLI: `info.reference-inspector` PASS in the 90/90 suite; register regenerated with 106 foundation-runtime-verified requirements.

## Verified foundation slice: uncertain effects and attributable retries (V10-REQ-00503)
- `UncertainEffectRetryService` (`rt.UncertainEffects`) raises uncertain events with a Reconcile before retry callout beneath evidence actions, highlighted edge, Reconcile result button/icon and no new attempt yet.
- The right-side Reconcile uncertain effect drawer shows Event/Submitted receipt/Expected target/Current effect rows above the Check result action (same search/check icon) and Close without retry; closing without retry leaves the operation unresolved with no new attempt.
- Unknown observations leave the operation unresolved; verified existing effects become confirmed results without duplicate submission; verified absence makes the failed operation eligible for a new attributable attempt while retaining the failed record.
- Retry as new attempt rechecks current scope, target revision and completed effects: matching scope/revision with no completed effect creates a new attributable attempt and fresh review; completed effects confirm without a new attempt; changed scope or target revision produces its own pending review without inheriting obsolete approval.
- Reconciliation and retry preserve all earlier attempt history; duplicate event/attempt identities and foreign/unknown access are refused.
- Verified through the real `v10` runtime CLI: `info.uncertain-effects-retries` PASS in the 90/90 suite; register regenerated with 107 foundation-runtime-verified requirements.

## Verified foundation slice: continuing available Plan work (V10-REQ-00491)
- `PlanContinuationService` (`rt.PlanContinuation`) presents each Plan step as its own row with order, title, state badge and dependencies.
- Waiting states remain labelled on affected rows with their specific reason (`question`, `approval`, `dependency`, `unavailable-resource`) while independent authorised steps keep their own action available rather than inheriting a task-wide waiting appearance.
- Answering a question updates the corresponding future work without replaying completed steps; completing an independent or released step updates dependent rows while preserving completed history.
- When all unfinished work is waiting, the task header shows the actual reason(s); completed plans show `completed` and no blocked end.
- Under Goal, ending an incomplete task as blocked requires the separate review-agent decision (decline leaves active; approval ends as blocked); invalid controls/steps/dependencies/waiting reasons, duplicate identities, unknown records and foreign access are refused.
- Verified through the real `v10` runtime CLI: `info.plan-continue-work` PASS in the 90/90 suite; register regenerated with 108 foundation-runtime-verified requirements.

## Verified foundation slice: inspecting and controlling task work (V10-REQ-00527)
- `TaskWorkControlService` (`rt.WorkControl`) opens blocked/failed/recovering tasks with their reason, last reliable checkpoint/revision/summary/time and unfinished work visible.
- A Goal task stopped for a genuine blocker includes a separate pending agent review; recording the review agent's decision confirms/declines the genuine blocker while retaining unfinished work.
- Pause, Stop and Resume act on the selected task, validate state transitions, and identify affected child work and recurring checks.
- Connection/model route/permission changes identify affected work, update effective configuration and propagate it to already-open workers; revoked access is removed from open-worker effective permissions and can no longer remain available.
- Invalid states, duplicate task identities, empty configuration changes, non-Goal blocker reviews, unknown records and foreign access are refused.
- Verified through the real `v10` runtime CLI: `trust.inspect-control-work` PASS in the 90/90 suite; register regenerated with 109 foundation-runtime-verified requirements.

## Verified foundation slice: assumption confirm, correct and dismiss actions (V10-REQ-00497)
- `AssumptionReviewService` (`rt.AssumptionReviews`) builds the card bottom action row: check-marked `Confirm displayed revision` beside pencil-marked `Correct`, followed by quieter X-marked `Dismiss review` and history-marked `History & provenance`.
- Confirm is disabled once the displayed proposition is confirmed and is bound to the exact displayed proposition, scope and revision (mismatched display is refused).
- Correct replaces the action row with an inset editor limited to authorised scopes; Save retains the old proposition in history, records the next revision and marks affected future work for review.
- Failed saves, stale-revision conflicts and unauthorised scopes leave the editor text/scope intact with a visible status explanation and unchanged saved proposition; Cancel leaves the saved proposition unchanged.
- Dismiss review changes only review state and never confirms the proposition; none of these actions grants source access or external-effect permission. Duplicate/unknown records and foreign access are refused.
- Verified through the real `v10` runtime CLI: `trust.assumption-review-actions` PASS in the 90/90 suite; register regenerated with 110 foundation-runtime-verified requirements.

## Verified foundation slice: received and applied corrections (V10-REQ-00498)
- Saved corrections add an in-card `Correction Received` callout between evidence and editing actions, explaining that the interpretation is recorded while pending work has not adopted it, alongside a comparison-arrows `Review affected work` action.
- `OpenApplyCorrectionDrawerAsync` opens the right-side `Apply correction to pending work` drawer with correction identity/revision/state/scope first, paired `Earlier interpretation`/`Current correction` cards, exact dependent steps/states, a proposed pending-draft explanation, filled `Apply to pending draft` and quieter `Leave received` actions.
- Applying within the authorised pending draft creates a new draft revision, updates dependent future plan references and records an attributable action; the card displays `Correction Applied` and stops offering pending application.
- Completed outputs and earlier receipts remain inspectable, unrelated work is not cancelled, and affected compaction candidates stay held for repair and audit rather than silently adopting stale context.
- Stale draft revisions, missing received corrections, unauthorised scopes and foreign access are refused.
- Verified through the real `v10` runtime CLI: `trust.correction-received-apply` PASS in the 90/90 suite; register regenerated with 111 foundation-runtime-verified requirements.

## Verified foundation slice: assumption cards and provenance (V10-REQ-00496)
- Assumptions render as stacked rounded cards with the proposition as card heading, the stable assumption identity and source revision in smaller text underneath, separate Support, Review and priority badges, and label/value rows for `Scope / revision`, `Recorded by` (actor and time) and `Project / conversation`.
- Lower content divides into two columns: `Consequence` and `Reversibility` on the left; `Evidence & affected work` on the right, with the explanation above open-book `Source & context` and branch-marked `Dependent work` actions.
- Available evidence opens `Source & context` with exact source/context revisions; a missing or revoked source changes the action to `Evidence unavailable` and opens a drawer explaining unavailability without reconstructing source text (revocation also drops stored source text).
- `Dependent work` opens its own drawer with task/plan identity, cards for affected steps, states, outputs and evidence, and `Open plan` / `Inspect retained output` actions; inspecting a retained output grants no source access or external-effect permission.
- History-icon `History & provenance` opens the current proposition and earlier revision blocks with their original support, priority, scope and review status. Saved corrections retain the earlier block before recording the next revision.
- Foreign principals are denied and unknown assumptions refused; none of these views grants source access or external-effect permission.
- Verified through the real `v10` runtime CLI: `trust.assumption-cards-provenance` PASS in the 90/90 suite; register regenerated with 112 foundation-runtime-verified requirements.

## Verified foundation slice: Assumptions Bank placement and filters (V10-REQ-00495)
- `AssumptionBankService` (`rt.AssumptionBank`, implemented over the canonical assumption records) opens the task-record workspace with the narrow Space rail at the far left and the adjacent shared Space navigation sidebar showing the Agent name with an outlined monitor/clicking pointer, selected task title with smaller TaskID, and `Goal & Plan`, `Action Log`, `Assumptions` (selected row), `Outputs` and `Compaction`.
- The main area places the current task scope above the `Assumptions Bank` heading, with a book-marked `Knowledge workspace` action at the upper right.
- The first filter row contains Search (placeholder `Search assumptions or evidence`), Scope, Support (`All`, `Tentative`, `Confirmed`, `Corrected`, `Stale`, `Retracted`) and Review (`All`, `Unreviewed`, `Reviewed`, `Dismissed`).
- An initially expanded `More filters` disclosure contains `Review priority`, `Project / conversation`, `Affected work` and `Time`, followed by X-marked `Clear filters`; a matching-record count sits above the card collection.
- Filtering changes only inspected records and never edits assumptions; counts and snippets stay within the querying principal's authorised scope, and foreign records are excluded from matches and search. Empty results show `No assumptions match` with adjust/clear guidance; narrow layouts retain the same labelled controls in a single column. Invalid filter values and bank support categories are refused.
- Verified through the real `v10` runtime CLI: `info.assumptions-bank-filters` PASS in the 90/90 suite; register regenerated with 113 foundation-runtime-verified requirements.

## Verified foundation slice: Action Log discovery and filters (V10-REQ-00499)
- `ActionLogService` (`rt.ActionLogs`) opens within the selected task-record workspace and is reachable from conversation activity, with the `Action Log` heading and task scope above the Search (`Action, actor, target or receipt` placeholder), Task, Run and Attempt filter row.
- An initially expanded `Event filters & grouping` disclosure holds `Actor / worker`, `Tool / app`, `Outcome` and `Time` selectors, a `Group related events` checkbox and X-marked `Clear filters`.
- The narrower event list sits left of the selected event detail pane; rows show bold action, smaller actor/time/attempt line, right-hand state badge and tinted selected row. Grouped operations show group name, event count and right/down chevron with indented visible children when expanded; Previous/Next chevrons flank the page count at the bottom.
- A pending approval adds a shield-question attention strip above the list with `Open pending approval` at its right even when filters exclude that event; opening it exposes the held record without executing it.
- Empty results state `No matching events`; inspection, filtering and pagination are read-only, principal-scoped and never execute an operation. Empty/foreign records and invalid filter, page and page-size values are refused or excluded.
- Verified through the real `v10` runtime CLI: `info.action-log-discovery-filters` PASS in the 90/90 suite; register regenerated with 114 foundation-runtime-verified requirements.

## Product integration slice: Files file-document sharing and canonical search (2026-12-20)
- Extended `V10FoundationService` (`IFilesCanonicalSharing`) with `EnsureItemAsync`, which registers or updates the canonical `files:{itemId}` document/folder resource, records provenance, preserves existing metadata when a file is renamed/moved, and upserts its canonical search entry.
- Canonical Files search now searches all canonical resource types while admitting only resources carrying Files metadata; labels distinguish `Folder`, `Document`, `File` and `Note`, and existing folder freshness/stale-anchor behaviour is unchanged.
- `FilesNativeBrowserSurface` now exposes the authored shared-CUI `files-v10-access` panel for selected file documents as well as folders, ensures the canonical item before a direct grant, and keeps `Grant viewer`/`Revoke latest` availability tied to the selected item.
- Functional verification: targeted `Haven.Desktop.Tests` **3/3 passed** (folder freshness, document sharing/search/revoke, and Avalonia headless shared-CUI surface workflow), `Haven.Desktop` Release build **0 errors** (1 pre-existing WebRtcVadSharp warning), and `v10 verify` **80/80**. A broader Files-filtered run had 310 passed and 6 unrelated fixture/ownership cleanup failures outside the changed paths.
- Evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/file-document-sharing-verification.md`, `dotnet-test-file-document-sharing.txt`, `desktop-release-build.txt`.
- Native visual acceptance and ALORA independent acceptance remain pending; no native UI acceptance is claimed without actual inspection.

## Verified foundation slice: Action details and operation evidence (V10-REQ-00500)
- `ActionLogService` now builds the selected event's wider rounded `Event details` card with action heading, smaller public-evidence explanation, state badge alongside timestamp and event identity, and event detail text.
- Three compact evidence markers expose `Submitted intent`, `Admission recorded`/`Not admitted`, and `Effect confirmed`/`Effect unknown`/`No confirmed effect`; recorded stages use checkmarks with accent treatment and pending stages use outlined-circle icons with muted treatment so they do not rely on colour alone.
- Aligned property rows identify `Task / run`, `Actor / tool`, `Target / range`, `Input`, `Output`, `Expected revision`, `Resulting revision`, `Request / plan step` and `Receipt`.
- Planned, admitted, running, held, completed, failed, cancelled and uncertain event states remain distinct (`EventState` + label). Evidence-inspection actions follow the property rows, and pending approval or reconciliation callouts appear beneath those actions without executing. With no selected record, `Event details` asks the user to select an event from the filtered list. The pane exposes public execution evidence separately from private model reasoning.
- `OpenEventDetailsAsync` is principal-scoped (foreign/unknown events return neutral `actionlog.event_not_found`); `ActionLogOpenRequest` selected events now include the detail card automatically. Invalid event states are refused.
- Verified through the real `v10` runtime CLI: `trust.action-log-details-evidence` PASS in the 90/90 suite; register regenerated with 115 foundation-runtime-verified requirements.

## Verified foundation slice: receipt, diff and source inspection (V10-REQ-00501)
- `ActionLogService` extends the evidence action row after property rows: file-marked `Inspect receipt`, comparison-arrows `Inspect revision diff`, open-book `Source & verification`, conditional `Open saved output` only when a saved artifact revision is attached, and list-checks `Open plan` beside the evidence actions.
- `OpenReceiptDrawerAsync` opens the `Operation receipt` drawer with an attributable, scrollable `monospace` operation record block.
- `OpenRevisionDiffAsync` opens `Revision comparison` with expected then resulting revision identifiers first, paired `Expected source revision` and `Resulting saved revision` panels only when a confirmed artifact exists, and a `No confirmed artifact diff` callout when no confirmed saved comparison is available.
- `OpenSourceVerificationAsync` opens request, plan-step, input-reference, target/range and verification rows with canonical plan/output navigation below.
- All drawers share a title bar and X-marked `Close` at the upper right; `CloseEvidenceDrawerAsync` closes the drawer while leaving the selected event and its state intact. Opening evidence never re-executes the action, and historical failed evidence remains failed rather than becoming successful because the current plan describes one. Foreign/unknown events return neutral `actionlog.event_not_found`.
- Verified through the real `v10` runtime CLI: `trust.action-receipt-diff-source` PASS in the 90/90 suite; register regenerated with 116 foundation-runtime-verified requirements.

## Verified foundation slice: exact pending approvals (V10-REQ-00502)
- `ActionLogService` adds a `Review this exact operation` callout below the detail pane's evidence actions for held operations, with a brief held-state explanation and filled shield-check `Review pending approval` button. The pending-approval strip above the event list remains a second route to the same record when filters hide it.
- `OpenPendingApprovalDrawerAsync` opens the right-side `Review pending operation` drawer with X-marked `Close` in the header, distinct property rows (`Exact event`, `Action`, `Target / audience`, `Input revision`, `Scope`, `Current state`), and an explanation that a changed target or revision needs a new review.
- Filled check-marked `Approve this operation` and secondary X-marked `Decline` appear together and are enabled only while held. `ApproveOperationAsync` requires exact target/audience, input revision and scope, records admission and historical evidence without marking the effect `Completed`; `DeclineOperationAsync` records cancellation before execution and moves the event to `Cancelled`.
- Historical approvals remain inspectable evidence and cannot be reused for another target or revision; changed conditions fail closed with a new-review-required conflict; duplicate/historical decisions return `actionlog.operation_not_held`; foreign/unknown events return neutral `actionlog.event_not_found`.
- Verified through the real `v10` runtime CLI: `trust.exact-pending-approvals` PASS in the 90/90 suite; register regenerated with 117 foundation-runtime-verified requirements.

## Verified foundation slice: context compaction controls and retained records (V10-REQ-00504)
- Added `ContextCompactionService` (`rt.ContextCompactions`, `NineToOne.V10.Trust`) with the Settings layout, current conversation/policy revision beneath the title, and `Strategy` section stacking `Cumulative` (`Default`), `Summary` and `Disabled` radio rows (radio left, bold name and explanation right; selected draft accent/tinted).
- `SelectStrategyAsync` updates only the draft; filled check-marked `Save for next response` is disabled without a pending change. `SaveForNextResponseAsync` changes future policy and policy revision while the current cycle retains its captured strategy. Changing conditions after a correction or saving without a pending change fails closed.
- Active context & candidate sits beside Records retained in every strategy with `Current cycle strategy`, `Active context revision`, `Candidate revision`, `Candidate state`, `Source cut` and `Audit receipt` rows plus stale/missing-audit explanation. Retained groups cover goals, versioned plans, Action Log receipts, assumptions/corrections, saved outputs/sources, checkpoints and pending approvals with check icons, `Open retained work` and `Review assumptions`.
- A shield-check note explains compaction changes model-facing context without removing independent records or permissions. Corrections invalidate affected future context; missing or stale audit receipts never appear as a completed boundary switch. Foreign/unknown conversations return neutral `compaction.not_found`.
- Verified through the real `v10` runtime CLI: `trust.context-compaction-controls-retained` PASS in the 90/90 suite; register regenerated with 118 foundation-runtime-verified requirements.

## Verified foundation slice: contextual-agent runtime lifecycle (V10-REQ-00505)
- Extended canonical `PlatformHost` (`IContextualAgentService` / `rt.ContextualAgents`) with contextual-agent registration, one runtime identity per agent, lifecycle receipts, capability-gated activation, resource lease allocation/release, failed-start component/remedy, previous version/workspace preservation, host close and durable work preservation.
- Registration rejects private runtimes, requires shared visibility/semantic version/declared entry points/capabilities and starts `installed` with one `registered` receipt; activation uses Guardian-granted capabilities (not app registration), denies missing capabilities, acquires an accounted `thread` lease and records `activated`.
- Stop marks `stopped`, releases the lease and records `stopped`; failed starts record `activation-failed` with component/remedy, leave no ready registration, release resources and preserve previous version/workspace references.
- `CloseHostAsync` stops running contextual agents, releases their resources, preserves durable work references and never cancels durable jobs. Foreign/unknown agents return neutral `contextual-agent.not_found`.
- Verified through the real `v10` runtime CLI: `platform.contextual-agent-lifecycle` PASS in the 90/90 suite; register regenerated with 119 foundation-runtime-verified requirements.

## Verified foundation slice: Haven and browser contextual-agent context (V10-REQ-00506)
- Added `HavenBrowserContextService` (`rt.HavenBrowserContexts`, `NineToOne.V10.Intelligence`) with the Havens contextual-agent entry opening the single shared canonical composer, retaining the same `plus`, `Aa`, `emoji`, `permission-level` and `action-stack` arrangement used in Spaces plus contextual option filtering.
- Explicit rounded context pills cover selected `tab`, `Group`, `workspace` and `artifact` targets with item-type icon before title, actual item identity, captured revision/source, and distinct `Remove` versus `Details` actions. Opening details reveals captured source and available scope.
- Reading the page, controlling the current tab and operating selected tabs are separate selectable choices. Navigation invalidation marks the target stale, requests a fresh target and preserves the user's draft instruction; fresh selection replaces the stale pill and keeps other targets/instruction intact.
- Contextual option filtering validates/excludes invalid kinds and duplicates and matches the query; unauthorized or revoked resource access is neutrally `denied` without exposing captured source payload, and foreign contexts return neutral `haven-context.not_found`.
- Verified through the real `v10` runtime CLI: `trust.haven-browser-context` PASS in the 90/90 suite; register regenerated with 120 foundation-runtime-verified requirements.

## Verified foundation slice: Haven active-work continuation (V10-REQ-00507)
- Added `HavenActiveWorkService` (`rt.HavenActiveWork`, `NineToOne.V10.Platform`) with active-work items showing task icon/title, labelled state badge and smaller latest-activity line.
- Opening an item presents the same task title/selected state in its restored workspace (selected page, draft, pending decisions) with a recognisable return destination independent of transient status.
- Returning to another app or closing the view leaves the recorded execution policy in effect and preserves saved workspace/decisions.
- Unavailable selected machine, model or provider shows an `Interrupted` state/badge with smaller interruption line, sets work-continuation false, preserves saved progress/workspace/decisions and restores the prior state only after all selected resources are available again. Partial recovery keeps the interruption active.
- Foreign/unknown active-work items return neutral `haven-active-work.not_found`; invalid states/resource kinds/non-selected resources and duplicate work/task identities are refused.
- Verified through the real `v10` runtime CLI: `platform.haven-active-work-continuation` PASS in the 90/90 suite; register regenerated with 121 foundation-runtime-verified requirements.

## Verified foundation slice: Build section ownership governance (V10-REQ-00508)
- Added `SectionOwnershipService` (`rt.SectionOwnership`, `NineToOne.V10.Platform`) to register existing owners for products, experiences, capabilities and authorities and audit specification sections such as `Build`.
- Capability owners resolve through the canonical runtime ownership registry; product/experience/authority owners resolve through the persistent registered owner map. Capability identifiers cannot be used as owners.
- Section audits require every named item to have an existing registered owner; conflicting/missing owners, mismatched declared owners and unregistered competing capabilities/authorities fail the audit. Competing capabilities must be distinct and already registered.
- Valid/invalid audit results persist and are inspectable; unknown sections and empty declarations are refused; ownership registration/audit requires platform authority permissions.
- Verified through the real `v10` runtime CLI: `platform.build-section-ownership` PASS in the 90/90 suite; register regenerated with 122 foundation-runtime-verified requirements.

## Verified foundation slice: development context and conversation (V10-REQ-00509)
- Added `DevelopmentContextService` (`rt.DevelopmentContexts`, `NineToOne.V10.Development`) for Code, Sites, Stacks and the Build start surface.
- Opens an agent conversation beside the active project with context pills for selected files, specification and current project revision, including stable identities and revisions.
- Task header exposes requested change and completion conditions; agent uses existing project instructions/configuration with their source identified as the project and proposals kept proposed until review.
- Proposed instruction/configuration changes share one review queue with their affected work; existing instructions/configuration stay in use while proposals remain unapplied. Duplicate contexts, invalid entries/change kinds, missing conditions/files/affected work and foreign/unknown projects/contexts are refused.
- Verified through the real `v10` runtime CLI: `info.development-context-conversation` PASS in the 90/90 suite; register regenerated with 123 foundation-runtime-verified requirements.

## Verified foundation slice: development review changes and verification (V10-REQ-00510)
- Extended `DevelopmentContextService` with `IDevelopmentReviewService` (`rt.DevelopmentReviews`) listing changed files and opening the selected diff beside the conversation; `OpenFileAsync` navigates to the affected location.
- Run and test controls expose actual output in the project terminal (`project-terminal`) and preview (`project-preview`); failed/unknown controls and wrong surfaces are refused.
- Proposed edits, saved changes, commits and deployed versions have separate states/identities; commit requires a saved change, deployment requires a committed change.
- Conflicting contributions open a conflict review before replacement; replacement/merge/keep-current resolution updates reviewed content only after explicit resolution, and resolved conflicts cannot be re-resolved.
- Result summary links relevant passed/failed checks and identifies checks that could not run with their reasons; persisted review state and neutral foreign/unknown boundaries.
- Verified through the real `v10` runtime CLI: `info.development-review-verification` PASS in the 90/90 suite; register regenerated with 124 foundation-runtime-verified requirements.
## Product integration slice: Settings → Permissions & trust V10 Guardian page (2026-12-20)
- Completed the authored shared-CUI `home-settings-v10-guardian` panel in `HomeSettings.cui` and wired `V10GuardianService` in the Desktop composition root (`App.axaml.cs` and `App.UnifiedWorkspaceHost.cs`), replacing the legacy permissions page only on the Permissions category while keeping General and Sandbox on the existing page.
- The page presents **Permissions & trust**, **Access permissions**, **Review history**, **Refresh**, **Granted access / Blocked callers / Approval defaults** tabs, a real Guardian grant table with caller/access/trust/state, the exact grant detail panel (caller identity/scope, Created/Expires/Last used, action/resource patterns, granted scopes and exclusions), the Narrow access editor with live preview and Save, and the Review history panel with recorded receipts. The Approval defaults tab projects the shared composer levels (`Ask for approval` default, `Approve for me`, `Run automatically`) with check mark, explanation and scope without widening authority.
- Real UI verification on private Xvfb `:98` with disposable `HOME`/`HAVEN_DATA_DIR`: constructed/selected `Guardian Test Folder` in Files, granted `user:second@example.com` Viewer access, refreshed Settings to see the real grants, narrowed a grant (removing Search; canonical replacement scopes `read,use`, old grant revoked with replacement reason), revoked the narrowed grant, and blocked the caller (all caller grants revoked; canonical access revocation recorded and audit chain verified). Also fixed a real thread-affinity defect in `FilesNativeBrowserSurface.InvokeCanonicalShareAsync` (D-0039) that broke Files V10 Grant viewer/editor/revoke click handling.
- Evidence: `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.md`, `verification.json`, `guardian.authority.json`, `audit.jsonl` and the UI screenshots. Register regenerated with 11 product-UI workflow-verified requirements (V10-REQ-00603/00604/00605/00607/00608 named subset; full acceptance pending).

## Verified foundation slice: design inputs (V10-REQ-00511)
- Extended `DevelopmentContextService` with `IDevelopmentDesignInputsService` (`rt.DevelopmentDesignInputs`) so a development task's design view keeps its design inputs across Visual Planning, In-Depth Plan and Ping Pong modes.
- Visual Planning stores the selected interface proposal with title/content/revision/source and keeps it available from the task's design view (`design-view-<contextId>`).
- In-Depth Plan stores the complete specification with identity/revision beside the implementation plan and its revision, and both remain available together.
- Ping Pong retains the user's supplied design or scaffold with user provenance, kind, revision and stable source identity (`ping-pong:<kind>:<sourceId>@<revision>`) as an identified source.
- Accepted designs record revision and accepted requirements. An implementation change that departs from an accepted design must identify the affected requirement (which must be part of that design) and the unresolved decision; dependent work remains blocked (`blocked-pending-decision`) until the decision is explicitly resolved.
- Design inputs persist; invalid/duplicate inputs, unknown/missing accepted designs, non-accepted affected requirements, resolving unnecessary/already-resolved decisions and neutral foreign/unknown boundaries are refused.
- Verified through the real `v10` runtime CLI: `platform.development-design-inputs` PASS in the 91/91 suite; register regenerated with 125 foundation-runtime-verified requirements.

## Verified foundation slice: Organise section ownership (V10-REQ-00512)
- Verified the canonical `SectionOwnershipService` (`rt.SectionOwnership`) governance for the `Organise` section (`s4.C.d`) over its named products (Files, Connect, Planner, Automations), experience (task activity), capability and authority.
- Every named item resolves to an existing registered owner: capability owners come from the canonical runtime ownership registry, product/experience/authority owners from the persistent registered owner map.
- Competing capabilities are checked against the canonical ownership registry; unregistered competing capabilities, unregistered authority or owner mismatches make the section invalid and introduce unregistered competing capability/authority.
- Valid/invalid Organise audits persist and are inspectable; unknown/empty sections and unauthorised audits are refused.
- Verified through the real `v10` runtime CLI: `platform.organise-section-ownership` PASS in the 92/92 suite; register regenerated with 126 foundation-runtime-verified requirements.

## Verified foundation slice: Organise embedded conversation items and proposed changes (V10-REQ-00513)
- Added `OrganiseContextService` (`rt.OrganiseContexts`, `NineToOne.V10.Information`) and `IOrganiseContextService` contracts for Files, Connect, Planner and Automations embedded conversations.
- Selected account and items attach to the embedded conversation with stable item/source identities; additional items attach/update with revision and identity retained.
- Proposed moves/renames show original and destination, remain `proposed` and do not apply the change; calendar changes show date, time and IANA timezone with validation and original/new values; message actions open an editable draft with recipients and update without sending.
- Selecting a search result opens the actual item through `IResourceOpenService` and retains its source identity (`search-result:...`) in the task; missing/denied results stay neutral without title/snippet/source-identity leakage.
- Invalid apps/accounts/items, duplicate identities, invalid/unchanged calendar values/timezones, missing recipients/drafts, mismatched search source apps and neutral foreign conversations are refused.
- Verified through the real `v10` runtime CLI: `info.organise-conversation-items` PASS in the 93/93 suite; register regenerated with 127 foundation-runtime-verified requirements.

## Verified foundation slice: task effect activity confirmation and inspection (V10-REQ-00514)
- Added `TaskEffectActivityService` (`rt.TaskEffects`, `NineToOne.V10.Platform`) and `ITaskEffectActivityService` contracts for task effect activity lists.
- Activity items appear as `awaiting-action`, `completed` or `failed`; move, event-update and authorised-send items complete only after confirmation by their owning service, with current item and receipt.
- Opening a completed entry reveals the current item and receipt and exposes an undo/reversal action only when the owning service supports it.
- Uncertain responses enter `reconciliation-in-progress` with retry unavailable until reconciliation resolves; `retry-required` makes retry available and returns the item to awaiting owning-service confirmation.
- Failed items remain available for correction; correction returns the item to awaiting action with corrected details while completed items and receipts remain untouched and are never repeated. Validation, persistence and neutral foreign boundaries verified.
- Verified through the real `v10` runtime CLI: `platform.task-effects-activity` PASS in the 94/94 suite; register regenerated with 128 foundation-runtime-verified requirements.

## Verified foundation slice: existing Freefall implementation integrated through canonical Blitz (V10-REQ-02800/02801/02802/02811)
- Located the existing Freefall donor implementation in the repository history/archive and materialised the pinned upstream tree at `9to1 OS/platform/Source/Freefall` with `DONOR-PROVENANCE.md` (MIT, upstream `walidboulanouar/freefall`, commit `a6bd2ef7f8ec3f9546e16b10a73d0e1864678286`, 485 files, archive SHA-256 and content digest verified by `eng/check-donor-sources.py --local-only` as a committed local fork).
- Added canonical `IFreefallBlitzAdapter`/`FreefallBlitzAdapter` (`rt.FreefallBlitz`) as a thin integration bridge over the existing Freefall donor and canonical `IBlitzSessionService`. It retains donor identity/provenance, maps Freefall typed command grammar (click/double/drag/scroll/type/press/open/focus/move/wait/say/done/point/hold/release/inspect) into canonical Blitz session actions, requires exact approvals for consequential commands, refuses partial/unsupported commands and records acknowledged commands as canonical Blitz receipts.
- Strengthened `BlitzSessionService.ActAsync` to enforce Guardian `blitz.action` permission at dispatch (deny-by-default), while preserving exact approval/review-required flow. Donor UI, model router, permission authority, memory, scheduler and storage remain unadopted.
- Verified through the real `v10` runtime CLI: `intel.freefall-blitz-integration` PASS in the 95/95 suite; register regenerated with 132 foundation-runtime-verified requirements.

## Verified foundation slice: scheduled work management (V10-REQ-00515)
- Added `ScheduledWorkService` (`rt.ScheduledWork`, `NineToOne.V10.Platform`) and `IScheduledWorkService` contracts for schedule/Repeat management records.
- Records show objective, trigger/interval, IANA timezone, execution location, next check and last outcome. Configured schedules remain visibly inactive and cannot run or pause until scheduler acknowledgement.
- Pause prevents new checks, Resume restores eligible scheduling, Stop cancels future checks while retaining previous results and last outcome; duplicate checks, invalid trigger/timezone/state and neutral foreign boundaries are refused.
- Verified through the real `v10` runtime CLI: `platform.scheduled-work-management` PASS in the 96/96 suite; register regenerated with 133 foundation-runtime-verified requirements.

## Verified foundation slice: Create and Work section ownership (V10-REQ-00516/00519)
- Verified canonical `SectionOwnershipService` governance for the Create section (`s4.C.e`: Frame, Wave, Motion and Sculpt products with candidate experience/capability/authority) and the Work section (`s4.C.f`: Write, Present, Boards, Canvas, Flow, Decks and Forms with selected-content experience/capability/authority).
- Every named product, experience, capability and authority resolves to an existing registered owner; competing capabilities are checked and unregistered competing capability/authority invalidates the section.
- Valid/invalid audits persist and are inspectable; unknown/empty sections and unauthorised audits are refused.
- Verified through the real `v10` runtime CLI: `platform.create-section-ownership` and `platform.work-section-ownership` PASS in the 98/98 suite; register regenerated with 135 foundation-runtime-verified requirements.

## Verified foundation slice: Create brief/candidates and save/export revisions (V10-REQ-00517/00518)
- Added `CreateCandidateService` (`rt.CreateWorkspace`, `NineToOne.V10.Platform`) and `ICreateCandidateService` contracts for Frame, Wave, Motion and Sculpt.
- Brief opens the agent conversation beside the selected asset or timeline and retains source assets, output type, constraints and owning-project revision.
- Candidates expose previews/playback controls, version labels, incomplete render labels and Compare/Select/Refine actions; alternatives keep existing candidates; selecting changes only the inspected revision; refine targets the selected version.
- Save/Apply makes a candidate current through exact project revision/review; native save retains editable result where supported; flattened output identifies its format; export chooses destination and output settings separately; generation/export failures keep the last valid candidate and revision request accessible; partial renders stay labelled incomplete.
- Verified through the real `v10` runtime CLI: `intel.create-brief-candidates` and `platform.create-save-export-revisions` PASS in the 100/100 suite; register regenerated with 137 foundation-runtime-verified requirements.

## Verified foundation slice: Work selected document content (V10-REQ-00520)
- Added `WorkDocumentContextService` (`rt.WorkDocumentContexts`, `NineToOne.V10.Platform`) and `IWorkDocumentContextService` contracts for Write, Present, Boards, Canvas, Flow, Decks and Forms.
- Opens the agent conversation beside the active item with document and selected text/slide/objects/range/cards context pills carrying stable identities and revisions.
- Proposed edits appear in both the relevant editor and difference view, preserve surrounding content and document formatting, and do not mutate the document before review.
- Inspects the proposed result at its original location and continues the same conversation in Spaces with pills/proposed edits retained.
- Validation, duplicate/original-not-found errors and neutral foreign boundaries are refused.
- Verified through the real `v10` runtime CLI: `platform.work-document-content` PASS in the 101/101 suite; register regenerated with 138 foundation-runtime-verified requirements.

## Verified foundation slice: Editable outputs and review (V10-REQ-00521)
- Added `EditableOutputService` (`rt.EditableOutputs`, `NineToOne.V10.Platform`) and `IEditableOutputService` contracts for requested editable results.
- Opening a requested editable result preserves the native app's sections, objects and relationships together, validates that every section object and relationship endpoint exists, and returns an output card with the native-open state.
- The output card distinguishes the saved native item from a preview, exported file and shared version, each with its own kind, reference, format, editability and explanation.
- Source-backed claims link to their source; calculation and layout checks link to evidence or, when no evidence is available, explicitly display the outstanding limitation.
- A task changing several related items lists every item separately with its own state and result reference. Completed changes remain available when another item fails, cannot be overwritten by a later result, and failed items can be corrected later.
- Validation, duplicate/completed-change conflicts and neutral foreign boundaries are refused.
- Verified through the real `v10` runtime CLI: `platform.editable-outputs-review` PASS in the 102/102 suite; register regenerated with 139 foundation-runtime-verified requirements.

## Verified foundation slice: Experiment trials, comparison and result selection (V10-REQ-00522/00523/00524)
- Added `ExperimentService` (`rt.Experiments`, `NineToOne.V10.Platform`) and `IExperimentService` contracts for AI Studio and other experimental surfaces.
- Trial records open with question, selected inputs, effective model and settings, baseline and labelled measurements; starting another trial creates a distinct record while the previous trial and its results remain available.
- Trial outcomes record completed/failed state, result measurements, evidence and limitations; estimated measurements are labelled, failed runs retain every available evidence reference or explicitly disclose that none was available, and all limitations are shown with the trial.
- Comparison shows configuration differences and result differences side by side, including measurement changes with measured/estimated labels.
- Selecting a candidate for further use shows its version and destination beside the evidence and limitations retained from the trial; applying it shows the destination's acknowledgement or failure state.
- Extended canonical `ITrainingService`/`TrainingService` with `RollbackAsync`. Model-training candidates require Train's passed evaluation, serving qualification and promotion before applying, roll back through Train's rollback workflow when a destination fails, and an experiment result alone cannot replace the serving model.
- Validation, duplicate/finalized-selection conflicts and neutral foreign boundaries are refused.
- Verified through the real `v10` runtime CLI: `intel.experiment-trial-results` PASS in the 103/103 suite; register regenerated with 142 foundation-runtime-verified requirements.

## Verified foundation slice: Manage task inventory (V10-REQ-00525/00526)
- Added `TaskInventoryService` (`rt.TaskInventory`, `NineToOne.V10.Information`) and `ITaskInventoryService` contracts for the Manage task list.
- Rows expose title, objective summary, responsible agent, current state, execution location and latest activity; scheduled work also exposes its next check.
- Read-only search and state filters narrow the owner-scoped list without changing tasks or leaking other principals' records.
- Opening a row restores the same Spaces workbench with its Goal, Plan (ordered steps with states, dependencies and actions), questions, history, checkpoints and outputs intact.
- Validation, duplicate conflicts, scheduled-work next-check requirements and neutral foreign boundaries are refused. The companion Inspect/control work requirement V10-REQ-00527 remains verified by the existing `trust.inspect-control-work` workflow.
- Verified through the real `v10` runtime CLI: `info.task-inventory` PASS in the 104/104 suite; register regenerated with 144 foundation-runtime-verified requirements.

## Verified foundation slice: Contextual Agent placement, review boundaries and shared design surfaces (V10-REQ-00528/00529/00530/00531)
- Extended canonical `DevelopmentContextService` (`rt.DevelopmentContexts`) and `IDevelopmentContextService`/`IDevelopmentReviewService` with shared contextual Agent placement and explicit write boundaries.
- Applicable Code, Sites, Stacks and Build start editors use the single shared `contextual-agent` entry at the default approved bottom position (not a separate mandatory bar), with sparkles icon left, prompt middle, the shared permission-level toggle and action controls, and conversation settings in Conversation Options.
- Opening the Agent presents the conversation beside active work with the actual project, selected source files and explicit page, component, range, scene-object, machine or model context targets. Requested change and completion conditions remain on the same task.
- Open in Spaces expands the existing conversation without creating an unrelated task and retains the source link, permission level and contextual targets.
- Data retains exact-action approval matching action, target, payload and revision even when the Agent has general write authority; Stacks retains its root and Freeze boundaries even with general write authority, refusing outside-root and frozen writes.
- Existing Visual Planning/In-Depth Plan/Ping Pong design inputs now also assert they use the same shared Agent surface/task; validation and neutral foreign boundaries are refused.
- Verified through the real `v10` runtime CLI: `trust.development-agent-placement`, `trust.development-agent-review-boundaries` and updated `platform.development-design-inputs`/`info.development-review-verification` PASS in the 106/106 suite; register regenerated with 148 foundation-runtime-verified requirements.

## Verified foundation slice: Organisation composer binding and ACT-01 action review (V10-REQ-00532/00533)
- Extended canonical `OrganiseContextService` (`rt.OrganiseContexts`) with `BindComposerAsync`, `OpenComposerBindingAsync`, `UpdateComposerDraftAsync` and `ExpandComposerBindingAsync` plus `OrganiseComposerBindingRequest`/`View` contracts. Files, Planner, Connect, Maps and Collection now place a compact contextual entry at the bottom naming the current folder, schedule, message, route or collection, purpose, access level and supported Voice.
- Expansion preserves the scoped references and unsent draft, retains the same contextual conversation/task and never launches another task merely to expand; draft updates retain references and scope, and app/scope/access validation plus neutral foreign boundaries are enforced. The existing Organise automations conversation remains supported while composer binding correctly refuses apps outside the five listed surfaces.
- Added canonical `OrganisationActionReviewService` (`rt.OrganisationActions`, `NineToOne.V10.Trust`) and `IOrganisationActionReviewService` contracts for ACT-01 over real file moves, event changes, message submission, automation activation and device actions.
- Read-only agents can draft but cannot acquire edit/send authority or execute. Already authorised instructions retain their shared permission/Control policy without redundant approval. External actions require exact Guardian approval, repeated review does not request duplicate approvals, and denied actions never execute.
- Authorised actions dispatch through `OperationRuntime` to the owning-service handler with a committed receipt, result reference and exact approval provenance; validation, already-executed and neutral foreign boundaries are enforced.
- Verified through the real `v10` runtime CLI: `info.organise-composer-binding` and `trust.organisation-action-review` PASS in the 108/108 suite; register regenerated with 150 foundation-runtime-verified requirements.

## Verified foundation slice: Integration package registry, discovery and Skills (V10-REQ-00536–00545)
- Added `IntegrationPackageService` (`rt.Integrations`, `NineToOne.V10.Information`) and `IIntegrationPackageService`/`IntegrationPackages.cs` contracts for the shared Actions, Skills and External App Connector registry.
- Package manifests bundle their items/authorities without collapsing them; discovery exposes Action, Skill and External App Connector categories with category/search/type/state filters, shared provenance and separate guided setup steps (install, authenticate, configure, enable, authorise-scopes).
- Registry cards and details show name, description, type, version, installed/enabled/authentication/authorisation/assignment/lifecycle/update state and quarantine badge; manifest inspection is read-only and never executes package content.
- Install installs the displayed version without enabling, connecting credentials, assigning or authorising scopes; authentication uses secure credential-storage references; reviewed scope authorisation and independent Agent/Assistant/Research/This conversation assignment remain separate; callability requires all required states, current context and existing action permission.
- Updates stage while the installed version remains active, review shows old/proposed versions and additional requested scopes, applying does not inherit newly requested scopes from prior authorisation, and rollback restores the retained version/scopes.
- Integrity/schema failure quarantines the package, disables execution, removes active authorisation and keeps manifest/failure inspectable; a validated replacement clears quarantine while remaining disabled until explicitly enabled again.
- Attach rows place Actions between Controls and Specialists (full-width, plug/chevron), Skills below Files and above Controls; the management sidebar places Actions & Skills with parcel-box below Delegated work and above External App Connectors. Attach search has no separate search field and replaces only the typed query with an inline Action reference/Skill pill while retaining the rest of the draft and existing references; Escape/X closes while retaining text/references.
- Skills keep instructions and supporting resources/scripts as instruction-only authority, use the same registry/lifecycle/quarantine/assignment surfaces, and show disabled/unassigned states truthfully.
- Verified through the real `v10` runtime CLI: `info.integration-package-registry` PASS in the 109/109 suite; register regenerated with 160 foundation-runtime-verified requirements.

## Verified foundation slice: Control catalogue, selection, presets, readiness and mobile persistence (V10-REQ-00546–00550)
- Added `IntegrationControlService` (`rt.IntegrationControls`, `NineToOne.V10.Information`) and `IIntegrationControlService`/`IntegrationControls.cs` contracts for the canonical Control catalogue.
- Controls are organised under Planning, Execution, Collaboration and Review, retaining existing approved Controls, their metadata and actual applicability. Attach and Advanced → Controls open the dedicated Controls view for the current task, with Back to task, a categorised list/right detail panel, row icon/name/short outcome/description/enabled indicator and a selection highlight separate from the enabled state. Selecting a row opens detail without changing enablement; Enable/Disable changes only that task's selection.
- Named reusable presets retain selected Control identities and supported configuration defaults; explicit apply targets the current task or staged conversation and never unrelated tasks. Missing prerequisites and incompatible combinations are detected with explanations and supported resolutions without silently removing a chosen Control or granting permission. Task-specific overrides and existing plan/procedure semantics are preserved.
- Detail displays behaviour, required settings and linked workspace; Settings has an explicit Save action. Timer/deadline, Repeat target/interval and Swarm mentor or at least two Team members gate starting work with truthful readiness messages. Controls never grant new access or publishing authority.
- Attach Controls sits below Skills and above Actions with three horizontal slider tracks and a disclosure chevron; expanded rows show icon/name/short description/add-plus and checkmarks for enabled linked-task or staged conversation Controls. Search uses only the newly entered query; selecting a Control replaces only that query with a named inline pill while retaining existing text/references/other Controls; repeating neither switches off nor duplicates. Pill details show the named task/conversation, scope and state, offering Open Control settings for tasks and Remove staged/Stage for this conversation for conversations; the pill's X removes only the draft reference.
- Mobile uses the Navigation drawer from the floating bottom App bar, two-column grid above detail, hidden smaller descriptions, retained selected full description below, vertically stacked heading/actions, equal-width cards, App/Haven and Spaces/Navigation/More bottom navigation, visible focus outlines and 40-pixel minimum touch height. Selections/settings persist per task; switching tasks loads that task's own Controls and no preset is silently applied to a new task.
- Verified through the real `v10` runtime CLI: `info.integration-controls` PASS in the 110/110 suite; register regenerated with 165 foundation-runtime-verified requirements.

## Verified foundation slice: External App Connector MCP registry, connections and capabilities (V10-REQ-00551–00555, with V10-REQ-00534/00535 complete)
- Added `McpConnectorService` (`rt.McpConnectors`, `NineToOne.V10.Intelligence`) and `IMcpConnectorService`/`McpConnectors.cs` contracts for the External App Connector MCP registry.
- Server cards are MIP transport configurations separate from model provider records: two equal desktop columns/stacked mobile, rounded bordered cards with server name first, wrapping connection/role/transport badges, endpoint-or-process, owner, authorised scope and discovery state; persistent `Add server` plus at upper right creates configuration only without starting a process or network; labelled plug `Configure and inspect` at lower left; External App Connectors sits directly below Actions & Skills, with lifecycle exposed only inside its connector detail.
- Configuration form shows Server name, Role, Transport, Endpoint URL or process command, Credential reference, Owner, Authorised scope and Trust with labels above rounded inputs, Role/Transport sharing a row (stacking on mobile), Save configuration below Trust and All servers with left arrow at upper right. Credentials are referenced from credential storage and never displayed as plaintext. Saving changed configuration leaves the connection Stopped until explicitly re-established.
- Connection panel presents Connect, Reconnect and revalidate, and Stop connection after configuration is saved (an unsaved configuration shows the save instruction instead). States Connecting, Ready, Degraded, Reconnecting, Failed and Stopped follow actual transport/discovery results; failed/stopped servers never present tools as ready. Connection event history records each transition/failure beside a vertical rule with smaller muted timestamps.
- Capability snapshots show revision and negotiated protocol above separate typed Tool, Resource and Prompt cards with server-qualified identities, descriptions, input schema or resource URI, enabled/ready state and bottom Enable/Disable actions visible without hover. Duplicate capability names from different servers remain distinguishable by stable MIP identities; enumeration and transport validation never register a second authority or grant access. Reconnect revalidates server identity and schemas before restoring availability and never replays completed side effects.
- Verified through the real `v10` runtime CLI: `intel.mcp-connectors` PASS in the 111/111 suite; register regenerated with 172 foundation-runtime-verified requirements. The V10-REQ-00534/00535 umbrellas are now fully represented across `info.integration-package-registry`, `info.integration-controls` and `intel.mcp-connectors`.

## Verified foundation extension: Haven/browser explicit targets and draft instruction update (R-0024)
- Extended `HavenBrowserContextService`/`IHavenBrowserContextService` with canonical `AddTargetAsync` and `UpdateDraftInstructionAsync` for `V10-REQ-00506`.
- `AddTargetAsync` appends an explicit tab/Group/workspace/artifact pill with the same validated kind, identity, captured revision/source and permission-checked access semantics as initial context; existing pills, draft instruction, operation choices and stale/fresh-target state remain intact. Duplicate identities conflict, invalid target data/kinds are refused, and foreign contexts return neutral not-found.
- `UpdateDraftInstructionAsync` updates the typed shared-composer draft as the preserved instruction without altering context pills, captured sources/scopes or operation choices; null draft text is refused and foreign contexts remain not-found.
- Verified through the real `v10` runtime CLI: `trust.haven-browser-context` PASS in the 111/111 suite; this unblocks Product Lead's withheld +/Attach and typed-draft sync for R-0024.

## Verified foundation extension: Existing product Dev project binding (R-0026)
- Extended `ProjectService`/`IProjectService` with idempotent `BindProductProjectAsync(ProductProjectBindingRequest, ctx)` and `ProductProjectBindingReceipt` contracts for `V10-REQ-00509`.
- Existing product Dev project references (workspace id/revision, project id/revision, root/destination, name/type and targets) bind to a canonical `ProjectDescriptor` using the product project identity as `ProjectId`; no duplicate `project-<guid>` record is created and no access is granted.
- Repeating the same binding is idempotent (`AlreadyBound=true`, same canonical descriptor); stale workspace/project revisions or changed root/destination conflict with `dev.product_project_stale` without overwriting the previous binding; foreign workspace/principal references are neutrally refused with `dev.product_project_reference_unavailable`; missing reference fields/targets fail validation.
- Development context `StartAsync` now works directly with the bound product project id and retains its context pills/project revision; runtime verification 111/111 and Haven.Desktop Release 0 errors.

## Verified foundation slice: Visual Planning interaction (V10-REQ-00575/00576)
- Extended `DevelopmentDesignInputsService`/`IDevelopmentDesignInputsService` with `OpenVisualPlanningDetailAsync`, `SaveVisualPlanningNotesAsync` and `OpenGenerativeUiStudyAsync`, plus proposal thumbnail fields and typed visual-planning detail/study views.
- Visual Planning detail exposes a rounded window outline (top bar/left column), a horizontal row of selectable rounded proposal cards with layout thumbnails above labels, accent outline for the selected composition, an editable decisions/revisions multiline field, Save planning notes and Open generative UI study with the same window-layout icon; proposal cards and controls stay visible.
- Selecting proposals retains the choice and thumbnail with the task; saving/editing planning notes preserves the selected composition and decisions/revisions; opening the generative UI study retains the selected proposal and decisions before implementation starts.
- Validation and neutral foreign/unknown boundaries are enforced; existing In-Depth Plan, Ping Pong and design-input workflows remain intact.
- Verified through the real `v10` runtime CLI: `platform.development-design-inputs` PASS in the 111/111 suite; register regenerated with 174 foundation-runtime-verified requirements.

## Verified foundation slice: Ping Pong detail and handover (V10-REQ-00577/00578)
- Extended `DevelopmentDesignInputsService`/`IDevelopmentDesignInputsService` with `OpenPingPongDetailAsync` and `HandOverToAgentAsync`, returning typed Ping Pong detail/handover views with an append-only exchange history.
- Detail exposes the two-arrow Control icon (upper arrow left, lower arrow right), description of user-supplied creative/ambiguous contributions, full-width multiline contribution field beneath the description/enablement, and the Hand over to agent button directly below; retained design/scaffold sources remain visible as vertical exchange history entries with author above text, timestamp below in smaller muted type and a short vertical rule.
- Handover requires a non-empty contribution, saves its author and time, moves the phase to `agent-development`, and appends later handovers to exchange history without overwriting earlier retained design input; duplicate contribution identities conflict and foreign/unknown contexts remain neutral.
- Verified through the real `v10` runtime CLI: `platform.development-design-inputs` PASS in the 111/111 suite; register regenerated with 176 foundation-runtime-verified requirements.

## Verified foundation slice: Swarm Control detail and resource limits (V10-REQ-00579/00580)
- Extended canonical `IntegrationControlService`/`IIntegrationControlService` with `OpenSwarmDetailAsync` and `SaveSwarmSettingsAsync`, persisting task/conversation Swarm settings (`Mentor`, `Parallelism`, actual GPU capacity, queued runs, verified throughput) separately from other Controls.
- Swarm detail shows the outline network icon (one upper square connected to two lower squares), stacks the Mentor field above the Parallelism selector and Save Swarm settings, then the information strip about one or more workers/resource limits followed by Delegated work and limits with the same icon; controls remain visible while Swarm is selected.
- Saved Swarm settings name the mentor, require positive actual GPU capacity and measured inference throughput, expose Auto or capacity-bounded worker options rather than a fixed worker count, and report zero concurrent workers when queued runs consume the available capacity.
- Mentor behaviour retains decomposition of the objective, allocation of specialists by actual GPU capacity, admitted project context sharing, branch/worktree isolation of conflicting work, conflict detection, result verification, reviewed-only integration and recoverable progress/root objective on worker failure; useful verified throughput, not worker count, measures parallelism.
- Verified through the real `v10` runtime CLI: `info.integration-controls` PASS in the 111/111 suite; register regenerated with 178 foundation-runtime-verified requirements.

## Verified foundation slice: Delegated work surface, policies and recovery (V10-REQ-00581/00582/00583)
- Added canonical `DelegatedWorkService`/`IDelegatedWorkService` (registered as `rt.DelegatedWork`) with child-run lifecycle (`OpenAsync`, `CreateChildRunAsync`, `StartChildAsync`, `CompleteChildAsync`, `InspectChildAsync`), policies (`SavePoliciesAsync`), scoped cancellation (`StopSubtreeAsync`, `StopRootAsync`, `ResumeChildAsync`), linked retry attempts (`RetryChildAsync`) and recovery checkpoints (`SaveCheckpointAsync`, `RestoreCheckpointAsync`).
- Child cards expose identity/name left with state badge right, objective, explicit model/route, attempt, result/error and Inspect first followed by lifecycle-applicable Retry as new attempt/Stop subtree actions; child detail shows causal parent, starting context, requested scope within parent authorisation, depth, continuation type and recorded events in a two-column layout with All workers/left arrow at upper-right and applicable Resume/Retry child/Stop subtree actions below state and usage badges.
- Running/queued counts, spent tokens, reservations and aggregate limits form a row above the two-column work area; the wider left column contains Child runs then New child run, and the narrower right column Join and execution policy then Recovery checkpoints.
- New child run captures name/objective stacked, explicit model and provider route paired, then parent run, starting context (None/Parent snapshot/Selected content), requested scope and token reservation above Create child run. Policies support Collect/Join all/Join any/Require all/Best effort/Fail fast, a separate Join any continue/stop declaration, parent-pause policy, maximum active children/depth and aggregate token budget with Save policies below, Apply join policy/Pause children sharing the next action row and paired fields stacking on mobile; limits do not replace actual resource availability.
- Stop subtree stops the chosen child and descendants while retaining sibling results; root Stop propagates to unfinished descendants, retains completed results and never starts automatic continuation. Retry creates a linked new attempt with the same explicit model/route and reservation while retaining prior evidence.
- Checkpoints list retained entries above Save checkpoint with an outlined flag icon; Restore returns unfinished work as paused reconstructed work under current permission, not an exact continuation, without replaying completed effects or silently substituting explicit models; explicit Retry/Restore is never automatic after root Stop. Validation and neutral foreign boundaries verified.
- Verified through the real `v10` runtime CLI: new `info.delegated-work` check PASS in the 112/112 suite; register regenerated with 181 foundation-runtime-verified requirements.

## Verified foundation slice: Team detail, participants and promotion review (V10-REQ-00584/00585/00586/00587)
- Added canonical `DevelopmentTeamService`/`IDevelopmentTeamService` (registered as `rt.DevelopmentTeam`) covering Team Control detail, permanent Multi-Agent conversation participation and Normal/Temporary promotion review.
- Team detail shows the two-person outline icon, full-width multiline Team members field below description/enablement, Save team underneath, a rounded member-count badge next to a Participants button with the same icon, all visible while selected. Fewer than two members cannot be saved as a ready Team; saved members retain responsibilities, contributions and permitted coordination roles.
- Participants is a separate page from Team Control and delegated child runs, with its sidebar entry between Controls and Delegated work: the wider left column contains conversation/participant cards above Add participant and the narrower right column contains Conversation type, Delegated workers and Promotion history; Back to task is at the page header upper-right. Participant cards show name left/state badge right, role/model/configuration and shared scope below with visible Pause/Resume and Remove from future turns actions; pausing or removing affects future turns and retains earlier authorship.
- Normal/Temporary Add participant prepares a promotion review in the Conversation type card (identity, role, shared context); Temporary conversations must first be saved locally with Save locally first and an outlined floppy-disk icon. Promote to Multi-Agent is an emphasised two-person-icon button that preserves the existing conversation, historical authorship and permission boundaries, exposes only the selected shared context and never private agent memory; Multi-Agent conversations add participants directly with Add participant.
- Verified through the real `v10` runtime CLI: new `info.development-team` check PASS in the 113/113 suite; register regenerated with 185 foundation-runtime-verified requirements.

## Verified foundation slice: Repeat control detail and check lifecycle (V10-REQ-00588/00589/00590)
- Extended canonical `ScheduledWorkService`/`IScheduledWorkService` with `OpenRepeatDetailAsync`, `SaveRepeatSettingsAsync`, `StartRepeatScheduleAsync`, `CheckRepeatNowAsync` and `StopRepeatScheduleAsync`, retaining Repeat target/interval/conditional-work settings with the task in the existing schedule record.
- Repeat detail uses the two-bent-arrows rectangular-loop icon, stacks the monitoring target, positive interval in minutes and conditional work above Save Repeat settings, then a separate action row with Start schedule (play triangle) before Check now and Stop schedule; all inputs/actions stay visible while selected, and Stop schedule stays beside Check now without a hidden menu.
- Save Repeat settings retains target/interval/conditional work; Start schedule records the next check through the registered scheduler and shared recovery authority; Check now records time, observed result and applicable action (or no action required) and sleeps until the next scheduled check; a check receipt is never Goal completion.
- Detail shows Sleeping and next-check time with schedule state below the action row and prior checks beneath in latest-first vertical history beside a short rule with smaller muted time below. Stop schedule prevents later checks while retaining history.
- Verified through the real `v10` runtime CLI: extended `platform.scheduled-work-management` PASS in the 113/113 suite; register regenerated with 188 foundation-runtime-verified requirements.

## Verified foundation slice: Autonomous control and question batch (V10-REQ-00591/00592/00593)
- Added canonical `DevelopmentAutonomousControlService`/`IDevelopmentAutonomousControlService` (registered as `rt.DevelopmentAutonomous`) for ordinary owner-authorised task lifecycle only: start/open, optional combined No Assumptions selection, scoped checkpoints and stopping. No offensive workflow capability is exposed.
- Autonomous detail uses a large four-point sparkle with a smaller cross and dot; independent execution reduces unnecessary questions, follows clear instructions already given, asks when a question or approval is necessary while continuing other independent authorised work, and waits only on dependent work. The effective decision rule appears in a tinted circled-info strip below enablement; when No Assumptions is not selected, the routine-assumption warning appears as a separate paragraph beneath that strip, and Question batch/Assumptions remain visible below in a two-button row (Question batch left with outlined speech bubble; Assumptions immediately right with outlined light bulb). Autonomous alone uses its own rule and does not adopt the Autonomous + No Assumptions combined rule.
- Questions opens with the current rule in a tinted information strip, followed by the Pending and answered card and Add to question batch. Each question shows decision text, Waiting work line and Pending/Answered status badge above the answer field and Save answer button; Back to task is at the page header upper-right.
- Saved answers remain associated with the task and retained through reopening/checkpoints/stopping so settled instructions and authorisations are not repeatedly requested. Owner-authorised scope, checkpoints and stopping are retained; stopped tasks reject further questions/answers/checkpoints while retaining history. Validation and neutral foreign ownership boundaries are enforced.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `info.development-autonomous` check PASS in the 114/114 suite; register regenerated with 191 foundation-runtime-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: No Assumptions and Received/Applied clarification (V10-REQ-00594/00595)
- Added canonical `DevelopmentNoAssumptionsControlService`/`IDevelopmentNoAssumptionsControlService` (registered as `rt.DevelopmentNoAssumptions`) for ordinary owner-authorised tasks only, with scoped plan steps, checkpoints and stopping; no offensive workflow capability is exposed.
- No Assumptions detail uses a single rounded speech-bubble outline; without Autonomous selected, the effective clarification rule appears in a tinted circled-info strip below Enable/Disable Control, followed by Question batch left (outlined speech bubble) and Assumptions right (outlined light bulb). Autonomous + No Assumptions uses the distinct combined clarification rule.
- Question batch shows each uncertain decision, dependent work and status badge above the multiline Your answer field and Save answer button, with Back to task at the upper-right; fields, badges and applicable buttons stay visible without hover.
- Saving an answer records it as Received and shows retained text beneath Saved answer; Received remains distinct from Applied because starting or resuming work alone does not apply an answer. A Received answer exposes Affected work (Task decision plus eligible unfinished steps only), Resulting instruction or decision and Apply answer.
- Applying to a future unfinished step records the resulting instruction, retains the previous plan revision and increments the step revision; applying to Task decision creates a linked task decision before changing the question to Applied. Completed evidence, deferred work and stale answer revisions are rejected. Applied entries replace the application form with the affected work and resulting instruction while preserving the original answer.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `info.development-no-assumptions` check PASS in the 115/115 suite; register regenerated with 193 foundation-runtime-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Self-Reflection mistake and lesson record (V10-REQ-00596/00597)
- Added canonical `DevelopmentSelfReflectionService`/`IDevelopmentSelfReflectionService` (registered as `rt.DevelopmentSelfReflection`) for ordinary owner-authorised task work, with task-scoped and Agent-memory lesson records and neutral foreign ownership boundaries.
- Detail begins with Agent identity and Save destination dropdowns, then a status row naming the selected memory destination or explaining unavailability, followed by stacked labelled multiline Mistake, Correction and Lesson for future work fields and a destination-matching submit button (`Save lesson to agent memory` or `Save task-only lesson`); saving requires both mistake and reusable lesson. The notebook icon has left-edge binding marks and right-edge tabs.
- Agent memory retains the lesson with time, agent identity and originating task in that agent's permitted persistent memory for later applicable work; `This task only` records do not claim future retention and are not retroactively presented as Agent memory. Each saved card shows the mistake as heading, correction beneath, lesson in heavier text, then scope, time and originating task; available Agent memory and This task's records remain separate sections below the form.
- Temporary conversations, unavailable memory and read-only memory cannot produce a successful persistent save; the draft remains available and a task-only record is labelled accordingly. Later work with the same agent identity receives retained Agent memory lessons with source task provenance; lessons are retrieved through authorised GMP/Guardian admission and the same identity alone does not widen access. Self-Reflection memory remains separate from Dreaming and model-parameter training.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `info.development-self-reflection` check PASS in the 116/116 suite; register regenerated with 195 foundation-runtime-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Confirmed Control combinations (V10-REQ-00598/00599/00600)
- Added canonical `DevelopmentCombinedControlsService`/`IDevelopmentCombinedControlsService` (registered as `rt.DevelopmentCombinedControls`) as a read-only combination behaviour view for ordinary owner-authorised task Controls.
- Only Autonomous + No Assumptions applies the combined rule: independently follow clear prior instructions, clarify unresolved user-facing or significant decisions, batch related questions, retain settled answers, continue routine authorised work within the existing specification, and wait only on dependent work. The Combined behaviour panel is a separate rounded bordered card directly below the selected Control's settings, shows the combined rule followed by the accent-tinted Autonomous + No Assumptions badge, and remains visible without another menu. Each Control row keeps a separate enabled indicator; selecting either row changes the inspected detail without switching the other off. Autonomous alone or No Assumptions alone does not adopt the combined rule or badge.
- Goal's independent incomplete-stop review remains applicable when other Controls are selected; Timed Objective requires its explicit deadline action. Plan + In-Depth Plan supply the full-product-specification planning phase before implementation; Team + Swarm keep coordination roles visible and apply Swarm's mentor/subagent requirements to delegated work.
- Additional applicable combination explanations appear below the general clarification rule as tinted strips with a circled info icon on the left and explanatory text on the right; only strips for enabled combinations appear, driven by selection rather than hover. None of the combinations grants additional authority.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `info.development-combined-controls` check PASS in the 117/117 suite; register regenerated with 198 foundation-runtime-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Permissions & trust page, grant detail, narrow/revoke/block (V10-REQ-00601–00605)
- Extended canonical `PermissionAuthority`/`IPermissionsTrustService` (exposed as `rt.PermissionsTrust`) over the existing Guardian grant store: Permissions & trust page with Access permissions, Review history action and Granted access/Blocked callers/Approval defaults tabs; grant table columns ordered caller icon/name/kind, permitted targets/actions, then trust duration or approval condition; row selection opens detail without renewing or expanding access.
- Grant detail begins with exact caller identity/scope and Created/Expires/Last used when known, lists granted resource/action scopes with important exclusions, and places Narrow access, Revoke and Block caller at the bottom with separate meanings; destructive emphasis is reserved for Revoke and Block caller.
- Narrow access opens the current grant as an editable resource/action selection and previews the restriction before Save; expansion of resources or actions is rejected. Revoke names the grant/caller, blocks new applicable actions after authority applies revocation and revalidates pending operations, leaves unacknowledged offline targets visibly pending, and retains historical completed effects without pretending to undo them. Block caller prevents fresh requests according to the selected scope separately from revoking the existing grant.
- Canonical Guardian evaluation now honours blocked callers by selected scope while enforcement and existing permission workflows remain intact. Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.permissions-trust` check PASS in the 118/118 suite; register regenerated with 200 foundation-runtime-verified requirements plus 11 product-UI-verified requirements; V10-REQ-00603–00605 were already product-UI workflow verified and now also carry the foundation `trust.permissions-trust` check. No new native UI acceptance is claimed.

## Verified foundation slice: Trust duration, Approval defaults and Approval history (V10-REQ-00606–00608)
- Extended the existing canonical `PermissionAuthority`/`IPermissionsTrustService` with trust-duration display, current-review renewal, shared Approval defaults and approval Review history; no duplicate grant store was introduced.
- Trust duration is displayed separately from target access: expiring or continuing trust may reduce repeated prompts only within the authorised boundary; expired grants show `Expired` with the relevant date computed from current time rather than a cached active row; renewal requires current caller/resource/action/duration review and rejects past expiry or revoked grants.
- Approval defaults expose Ask for approval, Approve for me and Run automatically with a check mark on the chosen level, concise explanation and scope; selecting a level cannot widen file, app, internet, device or sandbox authority, and conversation-level narrowing plus protected-action review remain governed by the existing permission rules.
- Review history lists request, caller, target, decision, decision-maker and outcome with time and scope filters; opening an entry shows the concrete request and receipt as recorded at the time, never turns a consumed or changed-target approval into a reusable grant, and keeps notification dismissal distinct from approve/reject.
- Runtime-only foundation verification through the real `v10` runtime CLI: extended `trust.permissions-trust` PASS in the 118/118 suite; register regenerated with 201 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. V10-REQ-00607/00608 were already product-UI workflow verified and now also carry the foundation check; no new native UI acceptance is claimed.

## Verified foundation slice: Privacy and personal data (V10-REQ-00609–00615)
- Extended the existing canonical `PrivacyService` with `IPrivacyPersonalDataService` (exposed as `rt.PrivacyPersonalData`) over the existing `trust.privacy` state; no duplicate privacy store was introduced.
- Privacy and data page groups AI processing, Optional diagnostics, Memory and learning and Your information with short explanations beside each control and quiet Account/This device badges. The flow explanation names selected context and chosen processor but refers only to the current authorised route and does not imply all personal information is sent.
- Cloud processing offers Ask before cloud and Local only with visible selected state, constrains future affected requests and does not alter storage location of existing records. Processor inspection shows purpose, permitted categories, processing location and known retention; missing provider information remains unknown rather than assumed.
- Product analytics is an explicit switch for declared minimised measurements with message/document content excluded from routine analytics and no retrospective upload of unrelated retained records. Crash reports offer Ask each time/Never send; a prepared report can be inspected with its content and exclusions before sending.
- Manage memory opens scoped inspection/correction/deletion through canonical GMP/Guardian with the actual inspected scope and personal vs organisation-owned distinction; Background Learning stays separate from Memory frequency and memory display preferences do not enable training or widen access.
- Prepare export selects account records/authorised attachments/destination/format with an inclusion preview identifying unavailable sources, redactions, dependent attachments and expected format before Create export. Preparation and actual completion are reported separately, export opens only after its file exists, and partial packages name selected items not included.
- Review deletion shows exact records, associated replicas and retention/pending-cleanup consequences; confirmation names the chosen scope and does not affect unrelated accounts/organisations. Offline replicas remain Pending removal until acknowledged; failed deletion preserves attributable outcome and retry path without claiming every copy was removed.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.privacy-personal-data` check PASS in the 119/119 suite; register regenerated with 208 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Sandbox and execution settings (V10-REQ-00616–00619)
- Extended the existing canonical `SandboxService` with `ISandboxExecutionSettingsService` (exposed as `rt.SandboxSettings`) over the existing sandbox lease/state store; no duplicate sandbox store was introduced.
- Sandbox page identifies supported testing/execution boundaries and provides direct links to Agent test permissions, command review, Virtual Device and the shared permission registry, each describing what its destination controls. Opening a destination is a view of the same runtime/machine settings used in s4/s5 and does not create a sandbox or activate a test; machine settings apply only to the exact selected machine; neither human-facing settings nor model-side availability grants a Blitz capture/input lease or accepts command execution.
- Composer permissions pop-up retains direct adjustment: the Sandbox row expands controls in the same compact pop-up rather than sending the user to Settings; Manage may expose fuller explanations/defaults without removing that immediate route, and a permission selector never silently alters a running job.
- Sandbox boundary changes report target runtime, requested boundary and whether they apply to future work or require a supported restart. Unsupported boundaries are disabled with a reason; less restrictive selection still requires owning authority and applicable review; the sandbox label is never presented as evidence that the operating system applied isolation.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.sandbox-execution-settings` check PASS in the 120/120 suite; register regenerated with 212 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Organisation Admin frame and People (V10-REQ-00620–00628)
- Added canonical `OrganisationAdminService`/`IOrganisationAdminService` (registered as `rt.OrganisationAdmin`) for owner-authorised organisations with admin frame/navigation, People table/search/selection, invitation review/send/outcomes, membership actions and authoritative seat-capacity acceptance.
- Admin layout shows selected organisation name and Organisation workspace header with Audit log and filled Invite people at the right; left navigation begins with organisation avatar/name/effective role/switcher chevron, central work area holds the selected page and the right inspector becomes a labelled drawer on narrow screens. Navigation contains Overview, People, Roles & permissions, Policies, Models, apps & features, Actions & connectors, Usage & credits, Billing, Team Space & Drive, Connect, Devices & Mesh, Team Agents and Audit & activity in order with consistent icon forms; selecting an entry retains organisation identity and never opens another organisation's similarly named resource.
- People shows title/explanation and occupied/available seats, Members/Invitations/Suspended selectors left of Search people, rows with avatar/name/address/role/written state badge/always-available ellipsis, actual displayed count and preserved filter. Search filters authorised member identities; selecting a person opens membership state, roles, assignments and available actions; checkboxes support bulk selection without replacing the details action, selected count/Clear selection remain visible, and changing filters cannot silently include unselected people.
- Invite people reviews exact recipients/role/target organisation/capacity impact and identifies duplicate, already-active and invalid recipients plus required seats before Send invitations. Sending does not create an active membership, and Invited, Accepted, Expired, Revoked and Failed outcomes remain distinct and are reported per recipient.
- Ellipsis menus expose only allowed membership actions; consequential reviews name person, organisation and affected access/responsibilities. Last-active-owner removal is blocked with an explanation; organisation removal never deletes the person's personal account or unrelated memberships.
- Seat capacity is checked against authoritative organisation state when invitations are accepted; stale available-seat counts cannot admit excess membership, conflicts preserve draft selection/updated capacity and per-recipient success/failure is reported instead of a blanket success.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.organisation-admin-frame-people` check PASS in the 121/121 suite; register regenerated with 221 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Roles & permissions, effective permission and policy drafts (V10-REQ-00629–00632)
- Extended the existing canonical `OrganisationAdminService` with `IOrganisationRolesPoliciesService` (exposed as `rt.OrganisationRolesPolicies`) over the existing organisation store; no duplicate organisation store was introduced.
- Roles & permissions lists roles and effective member counts with a detail editor showing capabilities, target scopes and delegation limits. Selecting a capability displays its meaning and dependencies. Save stages a role change against the displayed revision, previews affected memberships and does not publish; the current actor cannot grant capabilities or delegation beyond their own permitted boundary.
- Effective permission shows the combined role, mandatory policy, object access, trust and device restrictions for a selected person or target. A broad role grant cannot override a required denial; locked values name their supplying policy, editable defaults remain distinct and product entitlement is shown separately from administrative privilege.
- Policies lists policy name, revision, Draft/Validated/Published state and target scope. Opening a policy shows editable values in the main pane and a preview inspector naming selected people, devices, AI definitions and relevant conflicts. Saving a draft does not publish it or replace the last enforced revision; validation reports actionable errors next to their controls and keeps drafts distinct from the last enforced revision.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.organisation-roles-policies` check PASS in the 122/122 suite; register regenerated with 225 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Policy preview, Publish/delivery, Rollback and Features/packages (V10-REQ-00633–00636)
- Extended the existing canonical `OrganisationAdminService` with `IOrganisationPolicyDeliveryService` (exposed as `rt.OrganisationPolicyDelivery`) over the existing organisation/policy store; no duplicate policy store was introduced.
- Policy preview places title, revision and state at the top, followed by Applies to, effective model/app choices, required Actions, connector readiness, package dependencies, approval constraints and device-enforcement summary. Check, lock and integration icons supplement the written descriptions; Review affected people opens the exact target list and exceptions; illustrative organisation names, counts and package versions never become fixed requirements.
- Publish policy reviews the exact validated revision and target set before confirmation. Publication creates a distinct organisation policy state; each target reports delivered and enforced acknowledgements; offline targets remain Pending with their last acknowledged revision and are never called compliant merely because server publication succeeded.
- Rollback selects a prior revision, previews changed effective values and creates a draft that passes through the same validation and publication flow. Editing a published policy creates a new draft; rejected targets retain attributable error detail and a retry/repair route; retrying delivery targets only that endpoint and never replays unrelated administrative effects.
- Models, apps & features and Actions & connectors expose allowed choices and required package configuration within the organisation. Required packages show origin, version, integrity, dependencies and requested scopes; a required label cannot bypass package validation or target permission. Model selection references the existing runtime and future catalogue authority without adding model requirements; connector configuration, registered Action availability, package integrity and exact effect permission remain independently reviewable MIP/Guardian states.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.organisation-policy-delivery` check PASS in the 123/123 suite; register regenerated with 229 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.

## Verified foundation slice: Usage pools, allocation/ceilings, rollover and organisation billing (V10-REQ-00637–00641)
- Added canonical `OrganisationBillingService`/`IOrganisationBillingService` (registered as `rt.OrganisationBilling`) for owner-authorised organisation commercial state.
- Usage & credits displays Allocated, Available, Reserved, Consumed, Rolled-over and Expired as distinct labelled values with observation time; filters identify resource type, period and eligible member/team; selecting a value opens attributable ledger entries. Seat counts or role labels do not create resources; missing commercial data never becomes a guessed allowance.
- Allocation editor shows source pool, recipient scope, current ceiling, proposed amount, unspent/reserved state and resulting available balance. Apply revalidates unspent/reservation state before transfer, preserves existing admitted work's recorded allocation, and reports rejected/partial reallocation reasons without double-counting credits.
- Rollover detail shows source period/lot, eligible amount, policy and expiry where the current commercial contract permits rollover; calculated amount is inspectable separately from a completed credit operation. Carryover duration is never hard-coded and expired credits are not silently converted into available resources.
- Organisation billing identifies billed organisation, authorised payer scope, current subscription/allocations, invoices and payment state. Subscription changes require a current itemised quote with currency, recurrence, effective date and charge consequences; estimated usage, quoted charge, settled payment and failed payment remain separate; organisation actions never modify personal billing.
- Runtime-only foundation verification through the real `v10` runtime CLI: new `trust.organisation-resources-billing` check PASS in the 124/124 suite; register regenerated with 234 foundation-runtime-verified requirements plus 11 product-UI-verified requirements. No native UI acceptance is claimed.
