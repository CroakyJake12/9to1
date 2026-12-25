# Haven Desktop — Briefing destination verification

**Verified:** 2026-12-25T06:00:15.885442+00:00

**Workflow ID:** `product.haven-briefing-ui.destination-ownership-unread-availability-scope`

## Integration

- `V10HavenBrowserService.ApplyBriefingAsync` consumes canonical `V10Runtime.HavenBriefing`.
- `home-settings-v10-briefing` in `HomeSettings.cui` and `HomeSettingsDestinationPage.V10HavenBrowser.cs` render the real **Briefing** card under **Settings → Tabs & address**.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Rendered Briefing as a dedicated New Tab destination separate from Dashboard configurable widgets and Explore suggestions, sections `Unread emails | AI messages | Connect updates | Calendar events` — `briefing-default.png`.
2. Rendered canonical owner references: Connect Mail `mail:inbox/msg-1042`; Spaces/Assistants `conversation:space-7/msg-88`; Connect `connect:update/upd-31`; Planner `planner:event/evt-2026-12-29-0930`; actual permitted/open canonical/no duplicate inbox-calendar=True.
3. Rendered actual unread state (2 emails, 1 AI message, 1 Connect update, calendar unread not supported), explicit unsupported state and visit-does-not-mark-all-read=True.
4. Rendered availability with Connect updates **Disconnected** and Calendar events **Missing**, both explicitly not represented as no updates, with repair routes `Connect updates -> Reconnect Connect` and `Calendar events -> Connect Planner`.
5. Rendered scope: `Detailed Briefing layout, ordering and read/dismiss interactions remain to be specified.`
6. Clicked **Visit Briefing**: status `Briefing visited: Visiting Briefing left unread state unchanged; calendar records have no read state. Actual unread state shown where supported; unsupported calendar read state explicit.` — `briefing-visited.png`.
7. Clicked **Open unread email**: `Opened canonical message mail:inbox/msg-1042 in owning app Connect Mail; no duplicate inbox record created.` — `briefing-open-email.png`.
8. Clicked **Open AI message**: `Opened canonical conversation conversation:space-7/msg-88 in owning app Spaces/Assistants; no duplicate record created.` — `briefing-open-ai.png`.
9. Clicked **Reconnect Connect**: `Connect updates source is Disconnected: Reconnect Connect. It is not represented as having no updates; canonical update connect:update/upd-31 stays owner-owned.` — `briefing-reconnect-connect.png`.
10. Clicked **Connect Planner**: `Calendar events source is Missing: Connect Planner calendar source. It is not represented as having no updates; canonical event planner:event/evt-2026-12-29-0930 stays owner-owned.` — `briefing-connect-planner.png`.
11. Killed and relaunched against the same profile; reopened Tabs & address and observed canonical Briefing unread/availability state reloaded unchanged — `briefing-relaunch.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **325/325 passed**.

## Limits (not claimed)

- Settings/Tabs & address Briefing card only, not production New Tab Briefing or real owner apps.
- Actual mailbox/AI/Connect/Planner navigation and real external reconnect/connect flows were not performed.
- No Briefing-specific mutable preference exists because detailed layout/ordering/read-dismiss remain unspecified; relaunch verified canonical state reloaded unchanged.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
