# Haven Desktop — Dashboard customisation, freshness and generative independence verification

**Verified:** 2026-12-25T05:23:22.133725+00:00

**Workflow ID:** `product.haven-dashboard-ui.customisation-freshness-generative`

## Integration

- `V10HavenBrowserService.ApplyDashboardCustomisationAsync` consumes canonical `V10Runtime.HavenDashboardCustomisation`.
- Generated content and generated layout choices persist in `HAVEN_DATA_DIR/V10HavenBrowserPreferences.json` independently of dashboard statistics visibility and Explore background/shortcut preferences.
- `home-settings-v10-dashboard-customisation` in `HomeSettings.cui` and `HomeSettingsDestinationPage.V10HavenBrowser.cs` render the real Dashboard customisation subsection under **Settings → Tabs & address → Dashboard**.

## Real workflow (private Xvfb :97 + Openbox, fresh disposable profile)

1. Rendered Dashboard card and customisation subsection: sole Home widget surface=True; Customise controls `[Widget picker, Visibility, Order, Size, Pin, Lock]`; eight widgets including `Up next (former New Tab widget)` and `Calendar (former New Tab widget)`; locked `Pinned note` selectable while resists movement=True; layout saves independently of Explore background/shortcut preferences; generated content=True/layout=False — `dashcustom-default.png`.
2. Live tiles showed Planner today Fresh Updated 09:20/Open Planner, Continue working Stale Last known 09:15/Retry, Briefing unread Error messages unavailable/Retry with last known visibly stale, and Progress Fresh Updated 09:20/Open source; scoped error/retry=True; refresh no repeat/false update=True.
3. Generated tile showed `AI briefing tile | Sources: Planner today; Continue working | Updated 09:20`; proposal preview/revert strings and previewable/reversible=True.
4. Clicked **Disable generated content**: button became **Enable generated content**, status `Generated content disabled independently; generated layout remains disabled. Enabling an AI briefing does not authorise dashboard rearrangement.`; preferences recorded `DashboardGeneratedContentEnabled=false` — `dashcustom-content-disabled.png`.
5. Clicked **Enable generated layout**: button became **Disable generated layout**, status `Generated layout enabled independently; generated content remains disabled. Layout suggestions grant no new source access; proposed arrangement remains previewable and reversible.`; preferences recorded content=false/layout=true — `dashcustom-layout-enabled.png`.
6. Killed and relaunched against the same profile; reopened Dashboard and observed persisted **Enable generated content** / **Disable generated layout** buttons and generative content=False, layout=True — `dashcustom-persisted.png`.
7. Clicked **Customise widgets** → `Customise exposes widget picker (8 widgets including Up next and Calendar former New Tab types), visibility, order, size, pin and lock. Locked Pinned note remains selectable while resisting movement. Dashboard layout saves independently of Explore background and shortcut preferences.` — `dashcustom-widgets.png`.
8. Clicked **Try move locked widget** → `Locked widget Pinned note remains selectable but resists movement.` — `dashcustom-locked-widget.png`.
9. Clicked **Refresh live tiles** → `Read-only refresh requested; no consequential actions repeated; absent source not marked updated. Last known values remain visibly stale with scoped Retry.` — `dashcustom-refresh.png`.
10. Clicked **Retry stale tile** → `Scoped Retry requested read-only for Continue working/Briefing sources; last known values remain visibly stale; no consequential action repeated and absent source not marked updated.` — `dashcustom-retry.png`.
11. Clicked **Preview generated layout** → `Preview: proposed arrangement moved Up next before Planner today; no layout applied yet. Revert proposal restores previous arrangement.`; preview active=True — `dashcustom-preview.png`.
12. Clicked **Revert layout proposal** → `Revert proposal restores previous arrangement; preview acknowledged and no proposal applied.`; preview active=False — `dashcustom-revert.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **324/324 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Settings/Tabs & address Dashboard customisation subsection only, not production `browse://home/dashboard`.
- Actual pointer drag/drop, tile resizing/placement, lock enforcement in a real widget canvas, actual AI generation, actual source refresh network calls and applying a proposed layout arrangement were not exercised.
- Persistence verified only for generated content/layout choices across relaunch.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
