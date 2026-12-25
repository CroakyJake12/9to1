# Haven Desktop — Production host menus and preferences V10 integration verification

**Verified:** 2026-12-25T09:02:31.775408+00:00

**Workflow ID:** `product.haven-host-menus-ui.profile-menu-program-policy-notifications-settings`

## Integration (production surface, not a Settings card)

- `V10HostMenusService` consumes canonical `V10Runtime.HavenHostMenus`; registered in `App.axaml.cs`.
- `SharedHostContext` implements optional `IHavenHostMenusContext` (defined in Haven.Application) and projects canonical V10 host-menus state using the actual `ModelInfo`, `NotificationsUnreadCount` and profile identity; unavailable telemetry stays explicitly Unknown.
- `BrowseNativeWorkspace` refreshes host menus on profile-menu open and on the `9to1.Haven.RefreshHostMenus` retained shared-control operation.
- `Browse/NativeUI/UI/BrowseWorkspace.cui` now renders `BrowseV10HostMenusPanel` inside the real production `BrowseProfileMenu`, so the V10 host menus/preferences/notification/model/responsive contract is visible in the actual Haven host chrome.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Launched source-built Haven Release, clicked Continue locally; real Apps host chrome opened.
2. Clicked the real profile avatar in production chrome: the anchored `BrowseProfileMenu` opened with account, switch-users, notifications, back/forward/reload, automations, web tools, settings and close controls plus the new **Host menus and preferences (V10)** panel.
3. V10 panel rendered canonical anchored-panel policy, profile/resources account menu items and resource monitor with actual model state `Unknown` and generation speed/memory/freshness marked Unknown, model control actual route status `Unknown` with shared picker/no fixture claim, notifications actual unread `0`, settings groups General/Bookmarks/History/Keyboard Shortcuts/Performance with Local owner/Appearance Layout delegation, keyboard/focus no-double-dispatch/rebind/reserved-binding summary, responsive policy, customisation/recovery summary and Shared Home workflow/permission/failure cases. Screenshots `host-menus-profile.png`, `host-menus-profile-scrolled.png`.
4. Scrolled the real profile menu internally: long panel scrolled to the V10 outcome `Host menus refreshed for OpenProfileMenu for Account/User.` and **Refresh host menus** button.
5. Activated **Refresh host menus**: retained canonical refresh ran, menu dismissed per shared-control behaviour, reopening loaded refreshed canonical state.
6. Activated **Notifications**: shared notification list opened with actual unread state **You're all caught up** and Close — `host-menus-notifications.png`.
7. Closed notifications and clicked the real compact **Choose model** control: shared Model Picker opened with Inference/Vision/Voice, **Choose a model**, Reasoning **Unavailable**, no illustrative loaded-model/context claim — `host-menus-model.png`.
8. Resized the real window to **900×700**: address bar remained usable, trailing host controls stayed reachable, and the profile menu stayed inside viewport bounds with internal scrolling — `host-menus-narrow-profile.png`.
9. Closed the menu, relaunched against the same profile, reopened the profile menu: production host chrome and canonical V10 panel reloaded; final run log contained no exception/failure lines — `host-menus-relaunch-profile.png`.

### Defect found and fixed during this pass

The first integration run read Avalonia host state after `ConfigureAwait(false)` and surfaced a real cross-thread `InvalidOperationException` (`The calling thread cannot access this object because a different thread owns it.`) inside the V10 panel. Fixed by capturing model/unread/profile on the UI thread before awaiting canonical runtime and resuming on UI context; the final run log is clean.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **328/328 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Only the named UI subset was exercised (production profile menu, anchored V10 panel/internal scroll, truthful actual model/unknown telemetry, shared model picker opening, shared notifications actual unread/empty state, narrow 900×700 placement and relaunch).
- 9to1 Apps launcher direct-new-tab, real notification item selection/read/dismiss and missing/revoked destination outcome were not exercised because the fresh profile had no notifications and launcher was not activated; canonical runtime-contract verified only.
- Settings → 9to1 Haven actual grouped page navigation, Keyboard Shortcuts rebind/conflict/reserved-binding flows, mobile floating bottom navigation/switch/swipe, Dashboard/Briefing/Library shared workflow actions and customisation scoped undo/editor flows were not exercised in this UI run.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
