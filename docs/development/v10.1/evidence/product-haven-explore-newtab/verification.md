# Haven Desktop — Explore and New Tab product-UI verification

**Verified:** 2026-12-25T03:35:38.055064+00:00

**Workflow ID:** `product.haven-explore-ui.explore-newtab-modes-background-persistence`

## Integration

- `V10HavenBrowserService` now consumes canonical `V10Runtime.HavenExploreNewTab` through `ApplyExploreNewTabAsync`, and persists guarded background/search-mode preferences in `HAVEN_DATA_DIR/V10HavenBrowserPreferences.json`.
- `HomeSettingsDestinationPage.V10HavenBrowser.cs` and `home-settings-v10-explore` in `HomeSettings.cui` render the real **Explore and New Tab** card under **Settings → 9to1 Haven → General → Tabs & address**.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Opened Settings and searched `tabs address`; rendered the Explore card with local clock/date, matching greeting/welcome, Web Search/Ask AI/Search Your Content chips, `water cycle` draft, suggestions, shortcut cards, background/customisation/migration summaries.
2. Changed background and selected Ask AI; preferences file recorded `{"Background":"Solid: Midnight","SearchMode":"Ask AI"}`. Relaunched against the same profile and reopened Tabs & address: UI showed Ask AI selected, background `Solid: Midnight`, and `Explore loaded with persisted background Solid: Midnight and search mode Ask AI.` — `explore-newtab-loaded-persisted.png`.
3. Clicked **Web Search**: `Web Search selected; typed text "water cycle" preserved without auto-submit. Suggestions: Pinned site: Example Site, Suggested site: Documentation.` — `explore-newtab-mode-web.png`.
4. Submitted with **Ask AI**: `Ask AI submitted "water cycle" to the appropriate AI entry point.` — `explore-newtab-ask-submitted.png`.
5. Clicked **Use suggested prompt**: draft changed to `Summarise this project` and status read `Suggested prompt "Summarise this project" placed in the editable Ask AI draft; not executed.` — `explore-newtab-suggested-prompt.png`.
6. Clicked **Try unavailable image**: `Image unavailable; kept Gradient: Ocean dawn. Recoverable fallback: Change background or Retry.` — `explore-newtab-unavailable-image.png`. Then clicked **Change background**: `Background changed to Solid: Midnight and persisted across New Tabs and restarts.` — `explore-newtab-background-changed.png`.
7. Clicked **Edit shortcuts**: `Shortcut edit mode enabled: trailing menu and movement controls shown without covering labels; Remove shortcut removes placement only.` and button became `Done editing shortcuts` — `explore-newtab-edit-shortcuts.png`.
8. Resized the real window to 860×720 and 620×720: card text wrapped, content remained horizontally unclipped, settings search/category remained reachable, and vertical scrolling remained available — `explore-newtab-narrow-860.png`, `explore-newtab-narrow-620.png`.

## Defect found and fixed during real verification

An earlier run exposed Avalonia thread-affinity errors (`The calling thread cannot access this object because a different thread owns it.`) after async preference save switched continuations off the dispatcher before CUI binding refresh. Fixed by awaiting preference save through `original.AwaitAsync`, snapshotting Avalonia draft values on the UI thread before awaits, and updating the draft control on the UI thread before background work. Rebuilt and reran; the final desktop log contained no exception/failure lines.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.log`).
- V10 Host runtime verification: **322/322 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Settings/Tabs & address Explore/New Tab card only; not production `browse://newtab` or Dashboard pages.
- Not exercised: actual shortcut card navigation/remove/reorder/drag+keyboard, full upload picker, complete legacy route migration navigation, Dashboard widgets, personalisation/dismiss controls, full narrow sidebar temporary-panel behaviour.
- Persistence verified for background and search mode only; shortcut placement persistence and complete acceptance are not claimed.
- Independent QA remains **0/2,978 VERIFIED**.
