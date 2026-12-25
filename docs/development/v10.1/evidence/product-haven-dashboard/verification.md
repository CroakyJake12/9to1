# Haven Desktop — Dashboard product-UI verification

**Verified:** 2026-12-25T04:29:06.361317+00:00

**Workflow ID:** `product.haven-dashboard-ui.layout-attention-continue-progress`

## Integration

- `V10HavenBrowserService.ApplyDashboardAsync` consumes canonical `V10Runtime.HavenDashboard`.
- Dashboard customisation (supplementary statistics visibility) persists in `HAVEN_DATA_DIR/V10HavenBrowserPreferences.json` alongside Explore preferences.
- `V10HavenBrowserService` + `HomeSettingsDestinationPage.V10HavenBrowser.cs` + `HomeSettings.cui` (`home-settings-v10-dashboard`) render the real **Dashboard** card under **Settings → 9to1 Haven → General → Tabs & address**.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Opened **Settings → Tabs & address → Dashboard** and observed heading/introduction/Customise, default order `Attention items → Continue working → Sourced information tiles`, pending-before-statistics=True, statistics visible=True, compact title/source/action tiles=True — `dashboard-default.png`.
2. Attention item named `Approve guardian request for Files write`, explained needed review, offered `Review task` resolving to `approval:guardian/approval-42`, and stated `Dismiss notification` does not answer, grant permission or complete work.
3. Continue working listed Water cycle notes, Project board, Missing deck (`Present · app://Present/missing` — Repair or Remove) and Restricted document (`Write · app://Write/restricted` — Request access), each with owning app/location, last-opened information and save/availability state; no empty replacement artifact=True.
4. Planner showed `Europe/London · Planner owner records, same timezone Europe/London` with today's `09:30 — Review project brief` and `14:00 — Team check-in` records; progress tiles identified Study Space/Spaces Tasks source and period, measured completion versus plan/goal, and statistic open destinations.
5. Clicked **Hide statistics**: button became **Show statistics**, statistics visible=False, status `Dashboard customised: supplementary statistics hidden; preference persisted across restarts. Default pending-before-statistics layout remains True.`; preferences file recorded `DashboardSupplementaryStatisticsVisible:false` — `dashboard-customised.png`.
6. Killed and relaunched against the same profile; reopened Dashboard and observed Show statistics button, statistics visible=False and `Dashboard loaded from the shared V10 runtime; supplementary statistics visible=False.` — `dashboard-persisted-hidden.png`.
7. Clicked **Dismiss notification** → `Notification dismissed. The task question remains unanswered, no permission was granted and the work was not marked complete.` — `dashboard-dismissed.png`.
8. Clicked **Repair missing source** → `Missing source Present · app://Present/missing: Repair or Remove. No empty replacement artifact was created.` — `dashboard-repair-missing.png`.
9. Clicked **Request access** → `Denied source Write · app://Write/restricted: Request access through its owning app. No empty replacement artifact was created.` — `dashboard-request-access.png`.
10. Clicked **Review task** → `Review task resolved to the actual owning approval approval:guardian/approval-42.` — `dashboard-review-attention.png`.
11. Clicked **Open Planner** → `Planner owner view opened using the same records and Europe/London timezone: 09:30 — Review project brief (Planner) | 14:00 — Team check-in (Planner).` — `dashboard-planner-source.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **323/323 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Settings/Tabs & address Dashboard card only; not production `browse://home/dashboard`.
- Actual opening of Continue working artifacts in owning editors, actual task/approval UI, actual Planner/Study/Task source pages, tile resizing/placement and full widget configuration were not exercised.
- Persistence verified only for supplementary-statistics visibility across relaunch.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
