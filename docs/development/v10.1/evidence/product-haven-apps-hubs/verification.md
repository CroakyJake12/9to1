# Haven Desktop — Apps and hubs product-UI verification

**Verified:** 2026-12-25T06:59:51.720446+00:00

**Workflow ID:** `product.haven-apps-hubs-ui.catalogue-pinned-launcher-hubs-packages`

## Integration

- `V10HavenBrowserService.ApplyAppsHubsAsync` consumes canonical `V10Runtime.HavenAppsHubs`.
- `AppsFilterMode` and `AppsCustomHubsEnabled` persist in `HAVEN_DATA_DIR/V10HavenBrowserPreferences.json`.
- `home-settings-v10-apps-hubs` in `HomeSettings.cui` and `HomeSettingsDestinationPage.V10HavenBrowser.cs` render the real **Apps and hubs** card under **Settings → Tabs & address**.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Rendered Apps heading/controls (`Search apps`, `Filters`, `Manage apps`, compact header, no legacy hubs band, Pinned then All apps), canonical catalogue rows including Frame, Collection, Flow, Decks, Virtual Device, Story Sequences and Legacy Missing App (unavailable), current names/aliases, no lower arrow strip/no category pills; search `flow` returned Flow; Pinned `Frame/Flow/Decks`; launcher/seven hubs/custom hubs/packages summaries — `apps-hubs-default.png`.
2. Entered search `zzz` and clicked **Search apps**: `No matches for "zzz": Clear search or Reset filters. Filtering did not change installation, pinning or hub membership.` — `apps-hubs-no-match.png`.
3. Restored `flow` and clicked **Pinned**: selected explicitly; status `Filter Pinned selected explicitly; filtered catalogue shown without changing installation, pinning or hub membership. Preference persisted across restarts.`; preferences `AppsFilterMode=Pinned` — `apps-hubs-filter-pinned.png`.
4. Clicked **Disable custom hubs**: button became **Enable custom hubs**, custom hubs enabled=False, status `Custom hub arrangement disabled; turning off shows standard hubs while preserving saved custom arrangement. Preference persisted across restarts.`; preferences `AppsCustomHubsEnabled=false` — `apps-hubs-custom-hubs-off.png`.
5. Killed and relaunched against the same profile; reopened Apps and hubs and observed persisted Pinned filter selected, custom hubs False, **Enable custom hubs** button, status `Apps and hubs loaded: filter Pinned, custom hubs False, search flow.` — `apps-hubs-persisted.png`.
6. Clicked **Open 9to1 Apps launcher** → `Shared compact floating 9to1 Apps launcher opened from profile menu 9to1 Apps: selecting Flow opens a new Haven tab directly at app://Flow without replacing the current tab or creating Explore first.` — `apps-hubs-launcher-open.png`.
7. Clicked **Dismiss launcher** → `Launcher dismissed: no tab created and focus restored to the trigger; ordinary plus still opens Explore.` — `apps-hubs-launcher-dismiss.png`.
8. Clicked **Move later** → `Pinned tile Move later reordered within the separate pinned group; unavailable boundary moves disabled and visible arrow-button groups do not return.` — `apps-hubs-move-later.png`.
9. Clicked **Switch to Develop hub** → `Develop hub selected: hub app count and member apps are shown; current search and selected arrangement are preserved.` — `apps-hubs-hub-develop.png`.
10. Clicked **Install app** → `Install failed: package signature invalid — Retry install or Choose verified package.` — `apps-hubs-install-failure.png`.
11. Clicked **Uninstall app** → `Uninstall removes package files for this profile only; saved user documents are retained. Package removed for this profile; no user document deletion implied.` — `apps-hubs-uninstall.png`.

## Defect found and fixed during real verification

An earlier run after adding the card logged `CUI027 ID 'home-settings-v10-apps-hubs' is duplicated` (container and bound hubs summary text shared the same id), blocking Home Settings loading. Renamed the summary text id to `home-settings-v10-apps-hubs-summary`, rebuilt, verified duplicate-id scan empty, and reran all UI actions cleanly.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **326/326 passed**.

## Limits (not claimed)

- Settings/Tabs & address Apps and hubs card only, not production Apps page/pinned canvas/launcher overlay.
- Actual pointer drag/drop/reorder canvas, real package install/update/repair/uninstall processes, real installed-app management UI, real profile-menu/Ctrl+Click launcher overlay and actual hub membership editing were not exercised.
- Persistence verified only for filter selection and custom-hubs enable state across relaunch.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
