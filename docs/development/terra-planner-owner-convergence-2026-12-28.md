# Planner owner convergence — 28 December 2026

Isolated native desktop candidate, branch `dot/terra-planner-owner-convergence-20261228`. Base `cb5d336507239ca521719c284431de61bc7c0962` (mounted route receipt / unused PlanPage retired); source actually compiled `c02425ebf45711903ffc517f872967eef5847e70`. This branch does not include the separate earlier Planner visual correction lane. Merge its overlapping authored CUI / Planner partials deliberately; do not replace either owner.

## Actual migration

- New application owner `PlannerCalendarConnections` uses the existing DI-registered `IPlannerRepository` and `ICalendarSyncProviderRegistry`, not a new account store, transport or credential manager. Registered singleton in `Haven.Infrastructure/Calendar/CalendarSyncProviders.cs`; provider view projections now data-only. It shares account status/reconnect projection, connect/initial sync, manual sync, exact or legacy provider-level disconnect, five-minute due background sync, and unresolved-conflict read/resolve. Operations serialize per provider; exact rows bind ID and revision. Conflict presentation is shared in `CalendarConflictItemViewModel.cs`.
- Existing reachable consumers migrated: MainView's `OpenLegacyPlan` passes the same owner to `PlanPageViewModel` instead of privately selecting providers. Its previous transport operation bodies and conflict projection are removed/moved. Settings' `ProviderConnectionsViewModel.Services` uses the same owner, status projection and commands instead of separate status/connection logic. The permission-admitted `CalendarConnectionToolRuntime` also calls the shared owner after the existing attachment, account, FullAccess and bounded-window admission; it refuses to queue a one-action-granted request behind a busy provider and rechecks account revision. Existing provider OAuth, token deletion, repository, sync adapters and permission checks remain owners of those functions.
- The canonical route `App.UnifiedWorkspaceHost → ModelWorkspaceAppContentFactory → OriginalWorkspaceTab → LocalWorkspaceContent → PlannerWorkspace` now exposes Accounts in its existing CUI navigation in both widths. `PlannerWorkspace.Connections.cs` presents configured and persisted-account state from the shared owner, explicit Connect, exact-account Sync/Disconnect with second confirmation, and three shared conflict-resolution choices; no background network sync added to that route. The pre-existing legacy due-sync behavior is retained.
- No hidden alternate calendar data store and no simulation. The remaining legacy MainView / PlanView presentation is still reachable via other products/platforms and must not be deleted yet.

## Interaction-first proof

Guarded serial Release Desktop build on Linux succeeded (exit 0, 167.6 s, minimum available 31,569 MiB, floor 8,192 MiB; compiler: 1 existing WebRtcVadSharp platform warning, 0 errors). Built using pinned local Avalonia gitlink source, no live install. No code-test suites added or run. Exact built executable app opened in an owner-only disposable profile on its own virtual display; actual desktop interaction, no test fixture invoking provider APIs.

The runtime receipt and authored resource independently agree on:

- entry product `haven`, Linux, Unified, actual `Plan` route;
- factory `ModelWorkspaceAppContentFactory`, session `OriginalWorkspaceTab`, page `LocalWorkspaceContent`, direct child `PlannerWorkspace`;
- build module MVID `9ecc946d-2387-444a-96c5-bc1a38a873a6`;
- embedded `Haven.Desktop.Planner.cui`, 36,289 bytes, SHA-256 `3f2b750bd0d9fedd6bafaa5fb136d38e3ce14c4e10f4d155ef63211edb2f287d` (independently matched source file).

Evidence directory: [terra-planner-convergence-20261228](evidence/terra-planner-convergence-20261228/).

| Real application interaction | Result / evidence |
| --- | --- |
| Fresh local-only onboarding, Apps → Planner | Actual canonical route opens; `planner-open.png/.json`. |
| Click Accounts in 1440×920 app window | Google Calendar and Microsoft Calendar/Outlook each show Not configured, useful public-client-ID explanation, disabled Connect; no unresolved conflicts. `accounts-open.png/.json`. |
| Click Planner refresh while Accounts shown | Configuration/status refresh succeeds without sign-in or provider sync, same two unconfigured providers; `accounts-refresh.png`. |
| Return Calendar → New event → save synthetic local event named Local convergence fixture (28 December, 09:00–10:00) | Actual saved event/notice in Haven local calendar; `event-saved.png`. |
| Switch Accounts, return Calendar | Same event still rendered from local data; `event-after-accounts.png`. |
| Resize actual app to 900×700 and select Accounts from narrow nav | Event remained visible in month view; Accounts navigation active, descriptions/buttons readable without clipping; `narrowed.png`, `accounts-narrow.png`. |
| Restore window, normal close (exit 0), restart same disposable profile, Apps → Planner | Same synthetic event and exact mounted route/resource/build after genuine cold reopen; `event-cold-reopen.png/.json`. Second normal close also exit 0. |

## Visual audit and verification bounds

Scope is the new Accounts presentation against canonical Professional dark conventions and existing Planner controls, not approval of the whole app or its earlier Atlas corrections. Both widths use the same shared CUI and strongly selected blue navigation, dark grouped provider rows, differentiated bold heading/supporting text, clear disabled controls, stable spacing and semantic link/refresh icons. Narrower window retains all observed fields and buttons. Empty unconfigured state reads cleanly; configured accounts, error/loading rows and conflict choices have not been exercised visually. Provisional scoped visual/functional scores (0–10, not a release pass): approved-design fidelity 8, layout 8, typography 8, colour/contrast 8, surfaces 8, spacing 8, icons 8, shared consistency 8, interaction 7, functional completeness 5; 76/100 because connected and conflict-action paths lack actual runtime proof. Status: local functionality verified; full UI audit pending, no claim of 90/100 acceptance.

No provider accounts existed in the disposable profile and neither OAuth client was configured; no sign-in, network request, sync, remote disconnect, conflict resolution or tool permission invocation was exercised. Those operations are source-wired to the already existing providers but not interaction-verified. No real user profile/store was opened, no main changes/push/deploy.

## Remaining retirement blockers / next migration

1. Preserve `MainView.OpenPlanTaskAsync → PlanPageViewModel.OpenTaskByIdAsync` exact-task open. `ModelWorkspaceAppContentFactory` currently rejects Planner resource segments; add typed admitted task routes with exact scoped resolution and actual open/read/edit tests, then migrate the caller.
2. Canonical `PlannerWorkspace.CanEdit` intentionally permits only local writable calendars; the legacy editor also supports authorized remote writer calendars. Do not delete this path until canonical edit and sync conflict semantics have matching authorization and actual test-account evidence.
3. Migrate and verify remaining legacy task collection/AI/drag behavior, legacy automatic due-sync entry point, Android and standalone/secondary-window hosts, then remove old PlanView and its presentation VM only after build and real route parity. This candidate deletes duplicated workflow bodies, not the still-reachable host. The unreferenced PlanPage source retirement from the separate receipt base is already real and preserved.
