# Legacy UI framework retirement pass — 28 December 2026 (Helium)

- Branch: `helium/cui-retirement-20261228`
- Base commit: `684610874c22406d88974fdb35a4db91ef15216a` (`dot/terra-third-consolidation-review-20261228`)
- Worktree: `/home/jacob/Documents/GitHub/9to1-worktrees/helium-cui-retirement-20261228`
- Status: Isolated local candidate — no merge to `main`, no push, no install/promotion, no changes to existing checkouts or Terra branches.

## Summary

- Migrated `Controls/DashboardCard.axaml` (+ `.cs`) into the canonical authored CUI fragment `dashboard-shortcut-card` inside `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Home/Dashboard.cui` (SHA-256 `0215eace1f8c779577e79ee54bb495b9b7d31844c8eb8d4c6fd65457f5894529`), using shared Professional tokens (`CuiPanelBrush`, `CuiTextBrush`, `CuiTextSoftBrush`), shared Montserrat theme typography (upgrading detail text from `10px` to readable `12`), accessible name/tooltip bindings, icon resolution via `HomeAppsCuiDocument.CreateControlRegistry()`, and lifetime-safe `CuiControlLoader` disposal/drain in `NewDashboardPage.Cui.cs` and `NewDashboardPage.Lifetime.cs`. Because `Haven.Android.csproj` already embeds `Dashboard.cui`, Android shares this same canonical fragment.
- Retired 11 foreign `.axaml` files (10 in `foreign_shell_files`), 11 matching `.axaml.cs` code-behind files, and 3 unreferenced `Haven.UI` scene files (25 deleted files total) after whole-repository caller verification confirmed zero production/test/Android/Web/project references outside each file pair.
- Updated `eng/spec-coverage/retired_surface_owners.json` with all 25 retired paths and 13 unambiguous retired symbols (`DashboardCard`, `LessonSettingsOverlay`, `PlayHavenScene`, `ArchivePage`, `ChatGroupPage`, `ExperiencesPage`, `ExperiencesHavenScene`, `ModeLibraryPage`, `StudioHubPage`, `StudioHubHavenScene`, `TextToSpeechPage`, `TrainingPage`, `WorkspaceHomePage`). `surface_baselines.json` was not modified.
- `python3 -B eng/spec-coverage/surface_conformance.py check` exited `0`: `own .cui 128 (was 73) | mirror .cui 1784 (was 1784) | foreign 79 (was 93, shell 42)` — down from `foreign 90, shell 52` at base `684610874`.

## Migrated and retired files

### Migrated to canonical CUI (`Dashboard.cui`)
- `9to1 Workspace/shared/src/Haven.Desktop/Controls/DashboardCard.axaml` (deleted)
- `9to1 Workspace/shared/src/Haven.Desktop/Controls/DashboardCard.axaml.cs` (deleted)
- Callers updated: `Views/Pages/Home/NewDashboardPage.axaml.cs` (`BuildModeCard`, `BuildConversationCard`, `DrainShortcutLoaders`), `Views/Pages/Home/NewDashboardPage/NewDashboardPage.Cui.cs` (`CreateShortcutCard`, `DrainShortcutLoaders`, retained `_dashboardTheme`), `Views/Pages/Home/NewDashboardPage/NewDashboardPage.Lifetime.cs` (drain/await shortcut loader actions on close).

### Retired unreferenced legacy AXAML / Haven.UI files
- `Interface/Shell/Pop-Ups/LessonSettingsOverlay.axaml` (+ `.cs`)
- `Views/Pages/Play/PlayHavenScene.cs` (`PlayPage` uses `PlayPage.axaml`; zero callers for `PlayHavenScene`)
- `Views/Pages/Archive/ArchivePage.axaml` (+ `.cs`) — superseded by `ArchiveView` / `ArchivePageViewModel`
- `Views/Pages/ChatGroup/ChatGroupPage.axaml` (+ `.cs`) — superseded by `ChatGroupView` / `ChatGroupPageViewModel`
- `Views/Pages/Experiences/ExperiencesPage.axaml` (+ `.cs`) + `ExperiencesHavenScene.cs`
- `Views/Pages/ModeLibrary/ModeLibraryPage.axaml` (+ `.cs`) — superseded by `ModeLibraryView` / `ModeLibraryPageViewModel`
- `Views/Pages/Studio/StudioHubPage.axaml` (+ `.cs`) + `StudioHubHavenScene.cs`
- `Views/Pages/Studio/TextToSpeechPage.axaml` (+ `.cs`) — note `TextToSpeechHavenScene.cs` retained because `Haven.Desktop.Tests/TextToSpeechHavenSceneTests.cs` constructs it
- `Views/Pages/Training/TrainingPage.axaml` (+ `.cs`) — superseded by `TrainingView` / `TrainingPageViewModel`
- `Views/Pages/WorkspaceHome/WorkspaceHomePage.axaml` (+ `.cs`) — superseded by `WorkspaceHomeView` / `WorkspaceHomePageViewModel`
- `Views/Pages/Tasks/TasksPage.axaml` (+ `.cs`) — inert migration tombstone

All paths above are relative to `9to1 Workspace/shared/src/Haven.Desktop/`.

## Build evidence (separate from native interaction)

- Submodules `framework/CUI/vendor/Avalonia/external/Avalonia.DBus` (`864a05282841bf04006890f04d11d60d1a046aa9`) and `XamlX` (`009d4815470cf4bf71d1adbb633a5d81dcb2bb52`) were cloned locally via `--shared` from `/home/jacob/Documents/GitHub/9to1/.git/modules/`.
- Guarded serial offline Release build under `flock --close ~/.local/state/9to1-sdk.lock` and `eng/development/guarded_lowmem_build.py --floor-mib 8192`:
  - Target: `9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj`, `-c Release -m:1 -p:UseSharedCompilation=false -f net10.0 -p:EnableWindowsTargeting=true -p:RestoreSources=/home/jacob/.nuget/packages -p:NuGetAudit=false`
  - Result: `OK`, exit `0`, `166.9s` (`2m 43.29s` MSBuild), `0` errors, `1` pre-existing `WebRtcVadSharp` native-architecture warning, min available RAM `33,191 MiB`, peak RSS `830 MiB` (`helium-cui-retirement-evidence-20261228/build.guard.json`).
- Generated `obj/**/*.cs` grep found zero references to any of the 13 retired symbols.
- No new unit/component/integration code-test suites added or run.

## Actual native interaction evidence (disposable Linux Xvfb profile)

Launched candidate `Haven` (`moduleVersionId: 332c2d33-5b7f-4966-9818-c9745edc6bed`) with `env -i`, private `dbus-run-session`, owner-only disposable `HOME`/`XDG_*`/`HAVEN_DATA_DIR`, bogus proxy (`127.0.0.1:9`), no model socket/provider/inference, and `HAVEN_ROUTE_OWNER_RECEIPT=1` on private displays `:191`, `:192`, and `:193` (`1440x900`).

- Onboarding (`Continue locally` → `Continue without downloading`) reached Home cleanly (`03-home.png`).
- Opened **Dashboard** (`04-dashboard.png`): `Dashboard.cui` parsed and rendered all 8 widgets cleanly with Montserrat hierarchy and Professional dark tokens (`receipt-dashboard.json`; Home destinations report `routeCategory: Browse`, `status: unknown` as expected).
- Clicked **Customise** (`05-customise.png`): edit toolbar (`Add widget`, `Hide overview`, `Pinned apps`, `Edit page`, `Add page`, `Ask AI`, `Undo`, `Redo`) and per-card `Hide`/resize controls appeared.
- Pressed `Tab` twice (`06-keyboard-focus.png`): visible focus outline retained on `Done` / `Add widget`.
- Resized window to `840x760` (`07-dashboard-narrow.png`): toolbar wrapped into two clean rows and widgets stacked into a single scrollable column without clipping or horizontal overflow.
- Clicked **Hide overview** and **Done** (`08-dashboard-overview-hidden.png`): overview section hidden, greeting switched to `Good evening`.
- Clicked **New chat** widget (`09-spaces-chat.png`): `receipt-spaces.json` confirmed `UnifiedWorkspaceHost` → `SpacesBrowseAppContentFactory` → `SpacesBrowseAppContentSession` → `SpacesHomePage`; `HavenOS.Apps.Spaces.UI.Home.SpacesHome.cui` SHA-256 `1588b1a318daabe54d26a9675dcdcb00d8faca1eff6b73003ccefc754ce596df` and compiled `UI/Chat/ChatConversationTools.cui` SHA-256 `12220d803f16f41d4c50e96b962eab36f2de4bbac1443f15affb2bf720560945` both matched checkout files byte-for-byte.
- Clicked **Team chat** (`10-team-chat.png`, `receipt-spaces-team.json`): mounted cleanly with `Chat Space ready` (pre-existing cramped Team form and unlabelled dropdowns unchanged).
- Opened **Apps → Planner** (`13-planner.png`): `receipt-planner.json` confirmed `ModelWorkspaceAppContentFactory` → `OriginalWorkspaceTab` → `LocalWorkspaceContent` → `PlannerWorkspace`; `Haven.Desktop.Planner.cui` SHA-256 `c9e1f1df4921620de9539a25888cdd4d130ca047d3d9787dad37ca5c110cf56f` matched checkout byte-for-byte.
- Normal close on `:191`: exit `0`, zero exceptions/errors in app log.
- Cold reopen #1 (`:192`, `14-cold-reopen.png`, `receipt-cold-reopen.json`): restored all 4 tabs (`Explore`, `Spaces`, `New task`, `Planner`); normal close exit `0`, zero errors.
- Cold reopen #2 (`:193`, `15-cold-dashboard.png`): opened **Dashboard** and confirmed `Hide overview` persisted (`Good evening`, `Updated 21:39`, no overview section); normal close exit `0`, zero errors.

### Unverified / runtime boundary
- Generic desktop `UnifiedWorkspaceHost` constructs `NewDashboardPage` with the 10-arg widget constructor (`_widgetDashboard != null`). The new `dashboard-shortcut-card` fragment in `Dashboard.cui` is parsed together with the full document and compile-verified, but the 6-arg non-widget constructor branch that instantiates it was **not** separately runtime-exercised on this generic Linux launch.
- Android, Windows, standalone product launches, and external extension constructors remain unverified at runtime.

## Remaining dependency blockers (not deleted)

- **`ChatHavenScene`** (`Views/Pages/Chat/ChatHavenScene*.cs`, 12 partials + `ChatUserMessage.hui`, `ChatAssistantMessage.hui`, `ChatToolActivity.hui`, `Chatbox.hui`, `ChatAddMenu.hui`): still mounted by `NewChatPage.cs:198` and `NativeAssistantsDesktopPage.Composer.cs:41`. Requires shared Chat coordination with Terra (active draft/attachment CAS & organisation work) and parity for tool loops, permission cards, model picker, roster, attachments, and branch/draft persistence before retirement.
- **`NativeChatSidebar` / `ChatSidebarHavenScene`** (`Interface/Shell/NativePresentation/ChatSidebarHavenScene.cs` + 3 `ChatSidebar*.hui`): actively owned by Terra (`dot/terra-native-sidebar-organisation-20261228` `a0a08b68f`); still initialized by `MainView.axaml.cs:390`.
- **`NativeSpacesPage` / `SpacesHavenScene`** (`Views/Pages/Spaces/SpacesHavenScene.cs`): still called by `MainView.Spaces.cs:22` (Android/Windows/standalone) and exposes editor events/features (`SurfaceTemplate`, `SurfaceInputs`, `GeneratedPreview`, `ManageLayout`, `EditWithHaven`, `Examples`, `Fork`, `Archive`, `Delete`, `Conversations`) not yet fully converged onto `Spaces/UI/Builder/SpaceBuilder.cui`.
- **`Classic` shell & `Sidebar.axaml` / `PlanView.axaml`**: `MainView.axaml.cs:1165–1189` still routes `OpenPlan` / `OpenLegacyPlan` / `OpenPlanTaskAsync` to `PlanView.axaml` (`PlanPageViewModel` owns provider connect/sync/disconnect and task deep-links not yet in `Planner.cui`).
- **`OverlayShellHavenScene`** (`Overlay/OverlayShellHavenScene.cs` + `OverlayActionChip.hui` + `OverlaySessionTab.hui`): still called by `OverlayWorkspaceWindow.cs:43` and directly constructed by 4 existing test files (`OverlayShellHavenSceneTests`, `OverlayCaptureShellTests`, `OverlayCompactArchitectureTests`, `HavenSceneControlMeasureTests`).
- **`TextToSpeechHavenScene.cs`**, **`TasksHavenScene*.cs`**, **`PlanHavenScene.cs`**, **`HavenAppearanceSettingsView.axaml`**: have no production route callers on generic Haven, but are directly constructed by preserved test files (`TextToSpeechHavenSceneTests`, `TasksHavenSceneTests`, `NativePlanPageTests`, `NativePlanWeekTests`, `HavenUiAppearanceTests`).
- Remaining static counts: 24 `.hui` files and 46 `x:Class=` views under `Views/` remain; `foreign 79, shell 42`.

## Terra non-overlap check

Three-dot merge-base path comparison against `684610874` across `main` (`5dbf00da1`), all `refs/heads/dot/terra-*` branches, and specifically `dot/terra-native-sidebar-organisation-20261228` (`a0a08b68f`), `dot/terra-chat-draft-write-20261228` (`c2ccf577a`), and `dot/terra-rich-board-history-owner-20261228` (`e0a972954`) returned **zero overlapping paths**.
