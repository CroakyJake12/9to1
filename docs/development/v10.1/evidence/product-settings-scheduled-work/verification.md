# Scheduled work and Repeat detail — product verification

**Date:** 2026-12-21
**Request:** R-0015 / C-0014 (V10-REQ-00515; Repeat detail V10-REQ-00588..00590)
**Surface:** `composer.scheduled-work`
**Product branch:** `product/v10.1-production`

## Implemented in production Settings

- Added `V10ScheduledWorkService`, the product projection of canonical
  `IScheduledWorkService` (`rt.ScheduledWork`). Register, open, acknowledge,
  pause, resume, stop, open Repeat detail, save Repeat settings, start schedule,
  check now and stop schedule are all forwarded with the runtime owner context;
  no schedule state, results, scheduler acknowledgement or recovery authority is
  owned by product.
- Added **Settings → Local → Scheduled work** (`HomeSettingsCatalog` destination
  `scheduled-work`, canonical route `settings-scheduled-work`) in the authored
  CUI production Settings shell:
  - a register/open form with work identity, objective, trigger kind
    (`schedule`/`repeat`), trigger or interval, IANA timezone, execution
    location and next check, with **Open schedule** and **Register schedule**;
  - a management record showing objective, state badge (Configured inactive,
    Active, Paused, Stopped), identity, trigger/interval, timezone, execution
    location, next check, last outcome, scheduler acknowledgement, scheduling
    flags, recorded checks and server message;
  - separate management actions **Acknowledge schedule**, **Pause schedule**,
    **Resume schedule** and **Stop schedule**, enabled only for the real state;
  - a Repeat detail with the authored two-bent-arrow rectangular-loop icon
    (`Assets/repeat-loop.svg`), monitoring target, interval minutes, conditional
    work, **Save Repeat settings**, separate action row **▶ Start schedule**
    before **Check now** and **Stop schedule**, schedule state, Sleeping/next
    check, last observed result, latest-first check history and server message.
- Added the CUI image resolver path for `repeat-loop.svg` in the Home settings
  registry and registered `V10ScheduledWorkService` in the desktop service
  collection and Settings host.
- Validation and neutral foreign/unknown boundaries remain canonical: duplicate
  identity, invalid trigger kind, invalid timezone, zero interval, invalid
  Repeat settings, configured-inactive checks and stopped checks surface the
  canonical message; product creates no local schedule record.

## Real product UI verification

Private Xvfb `:98`; source-built Haven Release binary; fresh disposable profile
`/tmp/opencode/haven-r0015-home` + `/tmp/opencode/haven-r0015-profile`.
Final candidate build: **Build succeeded, 0 errors** with the guarded build
helper. Product commit `70efd665d` was rebased onto current platform main
`efd057ba7` as `bff4fef65`; Release rebuilt with 0 errors and a fresh profile
smoke check confirmed **Settings → Local → Scheduled work** renders on that final
candidate (`scheduled-work-final-settings.png`). The full interaction sequence
below was captured on the identical product diff in `70efd665d` before that base
rebase.

1. Opened **Settings → Local → Scheduled work**. The real page rendered the
   register/open form and the Automations app link.
   Evidence: `scheduled-work-form.png`.
2. Filled the real fields and clicked **Register schedule**:
   - work ID `repeat-r0015`, objective `Watch build health`, trigger kind
     `repeat`, trigger `every 5 minutes`, timezone `Europe/London`, execution
     location `local-device`, next check `2026-12-21T11:30:00+00:00`.
   - The management record opened **Configured inactive** with
     `Configured inactive — waiting for scheduler acknowledgement`, identity,
     objective, trigger, timezone, execution location, next check
     `2026-12-21T11:30:00+00:00`, `Last outcome: No check recorded yet`,
     **Prevents new checks**, **Acknowledge schedule** enabled,
     **Pause/Resume/Stop** disabled, and the Repeat detail showing the
     rectangular-loop icon, `Monitoring target not configured`,
     `Interval: Not configured`, `Conditional work not configured`, and the
     Repeat fields/Save/actions.
   Evidence: `scheduled-work-configured-inactive.png`.
3. Clicked **Acknowledge schedule**. Canonical state changed to **Active** with
   `Scheduler acknowledged · active scheduling is registered`; the message
   confirmed eligible checks may now run; **Pause schedule** and **Stop
   schedule** became enabled, **Resume** stayed disabled. Audit recorded
   `scheduled_work.acknowledged`.
   Evidence: `scheduled-work-active.png`.
4. Entered Repeat settings `Build status`, interval `5`, conditional work
   `Retry failed build` and clicked **Save Repeat settings**. The panel showed
   `Monitoring target: Build status`, `Interval: 5 minute(s)`,
   `Conditional work: Retry failed build`; canonical recorded
   `repeatSaved=true` and audit `scheduled_work.repeat_settings_saved`.
   Evidence: `scheduled-work-repeat-saved.png`.
5. Clicked management **Pause schedule**. State became **Paused**, the message
   was `Paused; no new check will start until Resume restores eligible
   scheduling.`, **Resume** became enabled, and audit recorded
   `scheduled_work.paused`. Reduced-state evidence:
   `scheduled-work-paused.png`.
6. Clicked **Resume schedule**. State returned to **Active**, scheduler
   acknowledged remained true, and audit recorded `scheduled_work.resumed`.
7. Clicked **▶ Start schedule**. Canonical recorded a future next check
   (now + 5 minutes), `repeatSleeping=true`, state **Active**; the panel showed
   `Sleeping until the next scheduled check` and the Start schedule message
   naming the registered scheduler and shared recovery authority. Audit recorded
   `scheduled_work.repeat_started`.
   Evidence: `scheduled-work-repeat-started.png`.
8. Entered observed result `Build green` with no applicable action and clicked
   **Check now**. Canonical appended a check with
   `ApplicableAction = "No action required"`, last outcome `Build green`,
   updated next check/last check, kept Sleeping true, and the message
   **“A check receipt is not Goal completion.”** Audit recorded
   `scheduled_work.repeat_checked`.
   Evidence: `scheduled-work-repeat-checked.png`.
9. Entered observed result `Build failed` and applicable action
   `Retry failed build`, then clicked **Check now**. Canonical recorded a
   second check; the management record showed `Last outcome: Build failed`; the
   Repeat detail showed `Schedule state: Active · 2 recorded checks`,
   `Last observed result: Build failed`, and vertical history latest first:
   first `Build failed` / `Retry failed build` / `12/21/2026 11:57 AM`, then
   `Build green` / `No action required` / `12/21/2026 11:44 AM`, beside the
   short left rule glyph.
   Evidence: `scheduled-work-repeat-history.png`.
10. Clicked **Stop schedule**. Canonical state became **Stopped**,
   `repeatSleeping=false`, `NextCheck=null`, retained both checks and
   `lastOutcome=Build failed`; the UI showed `Schedule state: Stopped · 2
   recorded checks`, `Not sleeping`, `Next check: None`, retained last check
   and history, disabled Start/Check now/Stop schedule and
   Acknowledge/Pause/Resume/Stop, and the canonical stop message: **“Stop
   schedule prevents later checks while retaining previous check history and
   observed results; completed checks are not Goal completion.”** Audit
   recorded `scheduled_work.repeat_stopped`.
   Evidence: `scheduled-work-stopped.png` and persisted
   `platform.scheduled-work.json`.
11. Reopened the same disposable profile later in the pass: Settings opened on
    Account, then **Settings → Local → Scheduled work**; the form starts empty
    (no canonical list operation), so entering the existing work ID and clicking
    **Open schedule** reopened the same record and Repeat detail with its
    scheduled state, saved settings and retained history. No duplicate schedule
    was created.

## Limits / defects

- The Settings page has no canonical list operation; on reopen the user must
  enter the existing work ID and choose **Open schedule**. That reopened the
  same canonical record without creating a duplicate.
- CUI **Repeat** row rendering for individual check rows rendered no row text in
  this Settings host; the verified history is a canonical latest-first text
  block with the short left rule glyph. It shows the required newest-first
  observed result/action/time order, but timestamp text currently shares the
  muted 12px style instead of the distinct smaller timestamp token.
- The canonical management record check list is not exercised through product
  UI; Repeat **Check now** exercised the canonical check records and retained
  history. Configured-inactive checks and stopped checks are foundation-verified
  and enforced by canonical refusal; product displays the canonical state and
  disables unavailable actions.
- No invalid timezone/trigger/zero interval was entered in the real UI; the
  fields are forwarded to canonical validation and product displays the
  canonical error message without creating a local record.
