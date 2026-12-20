# Settings → Active work product verification (partial: empty state)

**Date:** 2026-12-20  
**Request:** R-0006 / C-0006 (V10-REQ-00507)

## Implemented

- Added `V10HavenActiveWorkService` over canonical `IHavenActiveWorkService` (list/open/return/close).
- Added Settings → Local → **Active work** destination and authored CUI panel:
  - active-work rows with title, labelled state badge, latest-activity line and interruption marker;
  - selected item detail with restored workspace/selected page/draft/pending decisions/execution policy;
  - **Open workspace**, **Return to app**, **Close view** actions;
  - explicit empty state when no active work is recorded.
- Added canonical `V10HavenActiveWorkService` to Desktop DI and passed it into Home Settings.

## Real UI verification

- Launched the integrated `Haven.Desktop` Release build on private Xvfb `:98` with the disposable profile; opened Settings → Local → Active work.
- The page rendered the canonical empty state without errors:
  > **No active work**  
  > No active work is recorded yet. Start a task from Spaces and it will appear here.
- Evidence: `active-work-empty.png`.

## Limitation / next verification

- Real row, open/return/close and interruption-state interactions require a canonical active-work item. A fresh-profile Spaces task could not be created because of open **D-0043** (Spaces native app startup fails with “Its owner is retained”); this is the same blocker as R-0002. The active-item interaction remains to be verified once D-0043 is fixed or an existing task workspace is available.
- No UI acceptance is claimed for the item rows/interruption workflow yet.
