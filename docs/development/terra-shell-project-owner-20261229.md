# Original Haven shell Projects owner retirement (29 December 2026)

Private source candidate at exact previously integrated
a1831f793064f1984638123ce58327ea1d774528. Scope is original MainView
Projects, not the canonical UnifiedWorkspaceHost Developer/Spaces/Browser
routes. No ChatSpace*, NewChatPage, ChatSessionService, AssistantTeams,
Manager or Browser source changes. No SDK slot used.

## Actual source/route census

- App.axaml.cs registers MainView and chooses UnifiedWorkspaceHost for
  generic desktop Haven, maintaining original MainView for supported
  initial products (App.InitialProductRoute.cs); AndroidHavenBootstrap
  actually creates MainView via ActivatorUtilities, Android projections
  link desktop shell C# and XAML. WorkspaceWindowService can construct
  additional original MainView windows. The original shell and its
  public mobile/Windows/extension contracts are not globally obsolete.
- Exact base had **one actual WorkspaceHomePageViewModel producer**,
  MainView.OpenModeHomeAsync's Studio branch. It directly called
  CreateNativeProjectsPage, then AddOrSelectTab("studio-home", ...).
  An earlier second private call was in the object-name overlay
  ReplaceLegacyProjectsPage, not a separate legitimate domain producer.
  No first-party construction of WorkspaceHomeView apart from its
  MainView DataTemplate, no other source producer for that DataTemplate,
  no actual caller of reflection methods outside the old Projects host
  and overlay. Exact actual controller cards have ContainerDefinition.Id.
- The original object fallback accepted arbitrary source aliases, guessed
  properties/commands, and invented a SHA-derived Guid from source type,
  path and name if no actual project identifier. It could therefore
  publish a phantom row or dispatch a different command without an
  acknowledged actual route. These branches were not used by the sole
  admitted Studio producer.
- MainView overlay disposed its pointer to NativeProjectsPage on an
  unrelated PageContent change, while WorkspaceTabViewModel retained the
  original page in actual back/forward history. The former page had
  IDisposable only; actual tab retirement requires both
  IDesktopOriginalRetirementParticipant and JoinGuard. The old
  unjoined async constructor refresh was not owned by the actual page.

## Source changes and measurable retirement

MainView.OpenModeHomeAsync now creates the one typed
WorkspaceHomePageViewModel in Studio mode, and mounts one NativeProjectsPage
directly as the existing actual tab. The existing shell Project
ContainerDefinition and WorkspaceHomeCardViewModel identities, repository,
actual folder chooser, real create/open/archive commands, pin/read state
store and ProjectsHavenScene are retained. The original WorkspaceHomeView
DataTemplate is removed from the actual shell, together with the runtime
Projects object-name overlay replacement and hidden/disposal pointer.
NativeProjectsPage no longer accepts dynamic legacy surfaces or fallback
callbacks. All fallback strings/alias command dispatch, SHA-derived
identity and the now-unreferenced internal NativePresentationReflection
helper are removed. No new project store, registry, fake project or other
navigation UI is introduced. Exact typed rows are published together;
unknown, missing, duplicate or unrelated Studio identities refuse.

The single existing MainView project-open implementation is shared by
existing callers and the native Projects owner. The latter supplies an
exact mounted page+selected-tab+mount epoch+published card guard, which is
rechecked after the actual asynchronous Classic project prerequisite and
prior to route publication. Only a real acknowledgement of the same
mounted StudioProjectPage marks that project read. A stale tab/row or
folder picker return cannot acquire another route. Other existing
callers retain their previous API and route. Existing project archive
semantics are deliberately unchanged (this is not a new repository CAS
or global authorization design).

Native Projects is retained on actual hide/back/forward, with a fresh
canonical refresh on mount. Detachment only withdraws projection/events;
tab retirement seals actual new work, joins already admitted async
refresh/action/folder chooser/storage operations and the actual
controller's commands, then releases the scene. Uses existing
DesktopOriginalWorkLifetime and WorkspaceTabViewModel retirement, not a
new lifecycle implementation. No native callback may dispose a retained
page merely because a different tab was selected. Public
WorkspaceHomePageViewModel constructor/signatures, public
WorkspaceHomeView's compatibility type/markup (unmounted), and the public
NativePresentationRoutePolicy string classification ABI remain, including
old tests' historical expectations. The actual route no longer relies
on those aliases for Projects. Android links common shell sources and
does not depend on deleted internal reflection symbol; no ABI-breaking
class removal. A secondary/unselected pane may render but must select
its exact Projects tab before issuing a project mutation/navigation.

## Remaining Classic dependencies (not claimed retired)

The original MainView constructor still creates retained Classic Chat
before edition selection. Its InitializeAsync/InitializeSecondaryWindowAsync,
real project/Studio and scoped non-New navigation, CurrentMode and
project context, file actions, other alternate product affordances,
mobile partials and genuine original shutdown still reference the
retained ChatPage. Do not remove Classic wholesale or redirect its
browser/Planner/Chat actions to a guessed owner. The existing public
compatibility WorkspaceHomeView also exposes automation/reusable-task
presentation if used by external legacy consumers; removing that public
type and resource requires migration/ABI proof, not a source census.
Generic UnifiedWorkspaceHost canonical Developer/Spaces is separately
owned and not exercised by this original MainView source slice.

## Evidence boundary / next acceptance

Static source conformance only: exact repo-wide source census before and
after; no remaining NativePresentationReflection or legacy Projects
overlay helper/pointer references in production; one typed actual
WorkspaceHomePageViewModel and NativeProjectsPage constructor;
actual MainView DataTemplate removed; existing pre-change test sources
byte-for-byte untouched; git diff --check clean. Existing
eng/spec-coverage/surface_conformance.py check exit 0: own CUI 130,
donor mirror 1784, foreign 75 (baseline 93), shell 42, no new foreign
rendering/no lost CUI. This is static file measurement, not a build or
native acceptance. No SDK, actual app launch, provider/model, external
communications, user data, GPU, main merge/push/deploy.

On a separately granted actual build slot, compile generic and actual
supported original Windows product/Android link target. Verify the real
original MainView route in a disposable owner-only profile, not the
generic Linux UnifiedWorkspaceHost route as a substitute. Open Studio
Projects; use a self-authored folder fixture; exercise local Create,
Connect, Open, pin/read/archive (disposable only), exact current original
route receipt and actual mounted page identity. Hide and return via tab
and back/forward, confirm real same page state and fresh list; dismiss or
navigate away during actual folder prompt, prove no new project effect
without continued issued owner; switch during actual async project
preparation, prove no unrelated tab is opened or read marker emitted.
Normal close of actual page/tab and cold reopen must settle and restore
real persisted project identity and local projection state. Audit
screenshots at supported display configurations using real UI interaction
and requirements. Original runtime is not verified in this source-only
slice; do not claim legacy-wide retirement, provider behavior or full
visual score.
