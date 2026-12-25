# Haven Desktop — Haven browser controls product-UI verification

**Verified:** 2026-12-25T01:56:20.320046+00:00

**Workflow ID:** `product.haven-browser-ui.address-row-tools-inspector-sidebar`

## Implemented integration

- Added `V10HavenBrowserService`, a product adapter consuming the canonical `V10Runtime` services through `V10FoundationService.GetRuntimeAsync()` and `runtime.OwnerContext`:
  - `HavenAddressRow` (`IHavenAddressRowService`)
  - `HavenBrowserContent` (`IHavenBrowserContentService`)
  - `HavenBrowserTools` (`IHavenBrowserToolsService`)
  - `HavenInspector` (`IHavenInspectorService`)
  - `HavenNewTabSidebar` (`IHavenNewTabSidebarService`)
- Registered the adapter as a singleton in `App.axaml.cs` and passed it from `App.UnifiedWorkspaceHost.cs` into `HomeSettingsDestinationPage`.
- Added `HomeSettingsDestinationPage.V10HavenBrowser.cs` and the `home-settings-v10-haven-browser` CUI card on **Settings → 9to1 Haven → General → Tabs & address** with real interactive mode chips, editable address draft, Submit/Back/Forward/Reload/Bookmark actions, Browser tools, Inspect page, and New Tab sidebar load/remove/restore actions.

## Real interactive/rendered workflow

Environment: private Xvfb `:97` (1440×920) + Openbox; disposable `HOME=/tmp/opencode/haven-ui-home`, `HAVEN_DATA_DIR=/tmp/opencode/haven-ui-profile`. Shared displays and other workers were untouched.

1. Launched source-built Haven Release, clicked **Continue locally**, opened **Settings**, searched `tabs address`, and clicked **Tabs & address** under **9to1 Haven → General**.
2. The real desktop UI rendered **Haven browser controls** with status: `Haven browser controls loaded from the shared V10 runtime: address row, browser content, tools, inspector and New Tab sidebar.` See `haven-browser-controls-loaded.png`.
3. Default Explore mode was selected; draft was `I want to build a game`; Location line showed `Explore · draft "I want to build a game" · committed app://Write/water-cycle?rev=4`; Document line showed `water-cycle.md · Saved · primary action Save · Labelled Tools disclosure`; browser content, tools, inspector and sidebar summaries were populated from the runtime.
4. Clicked **Web**. Selection moved to Web, the input remained `I want to build a game`, and status read `Web mode selected; typed text "I want to build a game" preserved without navigating or submitting.` See `haven-browser-mode-web.png`.
5. Edited the draft to `https://example.org/article`, clicked **Submit draft**. Status read `Web submitted "https://example.org/article".` See `haven-browser-web-submitted.png`.
6. Clicked the **Saved** bookmark button. Label changed to `☆ Bookmark`; status read `Bookmark removed for https://example.org/article; target content remains unchanged.` See `haven-browser-bookmark-removed.png`.
7. Edited the draft to `app://Write/missing`, clicked **Submit draft**. Status read `Address not submitted. Missing destination: app://Write/missing; attempted text remains editable`, and the input retained the attempted text. See `haven-browser-missing-destination.png`.
8. Clicked **Explore**, edited the draft to `YouTube`, clicked **Submit draft**. Status read `Explore resolved "YouTube" to https://youtube.com and submitted.` See `haven-browser-explore-youtube.png`.
9. Clicked **Reload**. Status read `Reload: Circular arrow; becomes loading spinner/stop affordance during active page load. Cancel: Stops load where supported; retains last usable content or attempted destination`. See `haven-browser-reload.png`.
10. Clicked **Remove Dashboard** then **Restore defaults**. Observed `Dashboard removed from sidebar placement only; underlying data preserved. Effective entries: Explore, Briefing, Apps, Models, Assistants, Your Devices, Settings, Account.` followed by `Default New Tab sidebar restored: Explore, Briefing, Dashboard, Apps, Models, Assistants, Your Devices, Settings, Account.` See `haven-browser-sidebar-removed.png` and `haven-browser-sidebar-restored.png`.
11. Clicked **Inspect current page**: status `Inspector loaded: https://example.org/article with 4 tree nodes and 2 read-only query results.` See `haven-browser-inspector-loaded.png`.
12. Clicked **Load Browser tools**: status `Browser tools loaded: Engine, Developer tools, New tab, History, Bookmarks, Reload page, Browser settings.` See `haven-browser-tools-loaded.png`.
13. Relaunched against the same disposable profile and reopened **Settings → Tabs & address**: the card loaded again from the runtime with default Explore text and summaries. See `haven-browser-relaunch-loaded.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning. Log: `desktop-release-build.log`.
- V10 Host runtime verification remains **321/321 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limitations (not claimed)

- This exercises a real Haven desktop **Settings → Tabs & address** surface backed by the canonical V10 services; it is **not** the full production browser chrome, History/Bookmarks manager, Inspector or New Tab page.
- No network page or web renderer was launched; browser-content, tools, inspector and sidebar values came from the canonical runtime services.
- Not exercised: Files/Ask mode buttons, Back/Forward, full browser tools submenu navigation, Clear history, bookmark manager, full inspector tree/query interaction, target-change reauthorisation, engine selection, split-view resizing, custom/pre-built sidebar tab add, narrow overflow, and persistence of sidebar removal across relaunch.
- Sidebar removal and bookmark/draft changes were in-memory request/UI state; relaunch restored runtime defaults. No persistence across restarts is claimed.
- Complete requirement acceptance and independent QA verification remain pending.
