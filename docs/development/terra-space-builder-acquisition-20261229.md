# Space Builder acquisition convergence: MC5 source prerequisite
Baseline: `42b6f50f6fbc14c2e8f503bd3bce9f0dc8ad021c`.
Status: source-only. No new SDK invocation, runtime acceptance, source fixture,
data mutation, main integration, or test-suite claim.

## Real route owners and retirement boundary

- `App.InitialProductRoute.UsesOriginalUnifiedWorkspace` selects the registered
  unified host for the generic executable, Canvas, Boards, and Linux Present.
  `App.axaml.cs` then publishes the actual unified host at desktop startup.
  Its Spaces content factory is registered by `App.UnifiedWorkspaceHost`;
  the per-tab `SpacesBrowseAppContentSession` owns actual route admission,
  mounting, editor return and retirement.
- Other standalone products and Windows Present instead resolve `MainView`
  in the desktop application. Android creates `MainView` through the real
  `AndroidHavenBootstrap` service provider after its startup admission.
  `MainView.NativeChatSidebar` initializes and mounts the retained
  `NativeChatSidebar`, which still uses `ChatSidebarHavenScene` and calls
  `OpenSpacesAsync` for Manage Spaces. The Go and application route dispatchers
  also call `OpenSpacesAsync`. These classes are not dead generic-Home shims.
- `MainView.Spaces.OpenSpacesAsync` still instantiates `NativeSpacesPage`.
  Its graph command in `NativeSpacesPage.OnManageLayoutRequested` captures
  the original manager selection/revision, refuses a saved draft at the entry
  seam, and dispatches `MainView.OpenSpaceLayoutAsync`. The latter still
  mounts the standalone `SpaceLayoutEditorPage(registry, space)`.
  Its Save handler continues calling public `SpaceRegistry.SetLayoutAsync`
  with just the ID/current layout. This legacy direct-active mutation has no
  observed revision, archive or no-draft check inside its mutation, nor the
  canonical activation validator's candidate policy/dependency validation.
  `MutateSpaceAsync` advances active configuration history on changed layout.
  This is a source-confirmed remaining alternate-route risk; no real user
  data was inspected or changed, and no current runtime incident is claimed.
- The registered Builder instead mounts that same graph presentation in
  callback-only mode, routes graph edits into
  `SpaceBuilderController.SetLayoutDocument`, and saves/activates through
  its revisioned draft owner. This is the eventual single-owner destination.
- The direct graph constructor's only production call is
  `MainView.OpenSpaceLayoutAsync`; existing graph presentation test source
  uses its callback constructor. Public `SetLayoutAsync` has four existing
  direct test calls (one in `SpaceGraphContextActivationTests`, three in
  `SpaceRegistryTests`). It is public ABI and is retained. No existing test
  source was changed, created or run. Public `SpacesAppSurface` has no found
  in-repository production instantiation; tests and a documentation reference
  do not prove external ABI retirement. Preserve it and alternate hosts.

## Exact narrow change

`SpaceBuilderPageFactory.AcquireConfigured` is now the sole production
composition of the registered Builder's existing page, optional installed
extension catalogue, exact DI registry, original source resolver for Boards
and Files, and real activation validator. It accepts the host's already
admitted record and readiness/callbacks; it does not grant or substitute
profile admission, source access, activation, lifecycle, or navigation.
It demands the same registry reference and an active user-created record.

The original session's acquisition callback captures the exact physical page
in its existing owned-Builder cohort immediately after construction and
before the resolver/validator bindings. It also stores the same page in
the existing local failure/close path even when a later binding throws.
Page activation, readiness/result checks, second registry/Home admission,
route publication, return-to-home, preparation/cancellation and original
retirement settlement remain in `SpacesBrowseAppContentSession.BuilderRoutes`.

The existing public constructors are preserved. A new internal constructor
accepts an optional typed initial expert section; it selects the existing
controller's presentation state before installing page subscriptions and
before mounting. The existing Load projection retains EditorView and
ExpertSection. The registered generic route passes no initial section:
its initial Basic/Details presentation is unchanged. The User Message
Logic entry is available for a *future* admitted alternate host, not wired
as an unsupported new route.

## Remaining prerequisites before retiring standalone persistence

1. Real alternate host authority. The generic route's
   `DemandDetailsHomeAdmissionAsync` verifies Standard privacy, the
   authenticated Home profile and ready home.core/state/permissions.trust
   services before and after page acquisition. Original desktop hosts compose
   that Home; Android does not compose `HomeNativeWindowsComposition` under
   the current conditional registration, and retains its actual local actor.
   Do not fabricate Home readiness or pass an unconditional factory grant.
   Require exact original registry/settings/actor/observed target and real
   resolver/activation ownership per host. No scope inferred from tab text.
2. Real reversible close parity. `SpaceBuilderPage.PrepareCloseAsync`
   returns an exact page-owned lease after actual decision/command settlement;
   `AbortCloseAsync` releases its own freeze and
   `BeginClosePrepared` admits the final close. MainView's current
   `OriginalDocumentClosePreflight` has boolean preparation for Write,
   Present, NativeSpacesPage and certain Assistant pages; it does not retain
   Builder leases. `MainView.TabSessions.TryCloseTabAsync` and desktop App
   multi-window shutdown must release every exact acquired Builder lease on
   refusal/stale cohort, and join the original close once on acceptance.
   The Builder decision appears **inside the page**: a background tab,
   back/forward/abandoned or retained owner must not be asked invisibly.
   Present the exact page or refuse with truthful guidance before preparing;
   never silently discard. Preserve existing Android Activity lifecycle and
   route restoration. This requires separate native-platform acceptance.
3. Then switch only the actual Manage Layout route to the same Builder,
   initialized in Expert/UserMessageLogic. Preserve graph editing, sample-only
   preview, cancellation, explicit Save draft/Activate, the current complete
   original-owner validator and persisted graph IDs/revisions. Migrate the
   internal standalone registry constructor/field/direct mutation branch out
   of the shared graph page only after all supported callers have moved.
   Do not remove public ABI solely because the in-repository caller migrated.
4. Preserve the current generated-surface and built-in compatibility gap:
   canonical activation refuses shares/generated surfaces without their
   actual owner validation. Do not bypass that policy to claim parity.

## Rendered validation required

On a guarded exact build, use a distinct synthetic disposable profile and
actual generic Home > Spaces > Manager > Edit details > Builder. Confirm
readiness and exact route owner receipt, Basic default, Expert User Message
Logic switching, registered nodes/typed connections and sample-only preview
without provider calls, Save draft (active unchanged), activation only with
real canonical dependencies, Cancel/Discard close decisions and normal cold
reopen. Compare exact observed draft/active/graph identities and original
source state; do not overwrite another retained draft. Exercise only genuine
available operations; report unsupported dependencies. No alternate
MainView/Android runtime proof until those routes are explicitly migrated
and actually exercised. This source checkpoint is not a release acceptance.
