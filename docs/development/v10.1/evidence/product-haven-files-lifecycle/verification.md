# Haven Desktop — Files lifecycle / V10 product-host verification

**Verified:** 2026-12-18T13:45:57.403316+00:00

## Actual UI workflow (display :0, disposable profile)

Profile: `/tmp/opencode/haven-v10-profile`; source-built Haven desktop.

1. **Files → This device → Boards**, selected `V10 Canonical Folder Final` → **Actions → Move to Trash** → review `9to1.Files.Delete` → **Accept once**.
   - Observed: Boards folder empty, status **Files updated.**; V10 resource lifecycle **trashed**; receipt audit sequence **65**.
2. **Trash** → selected `V10 Canonical Folder Final` → **Actions → Restore** → review `9to1.Files.Restore` → **Accept once**.
   - Observed: Trash empty, folder restored in Boards; V10 lifecycle **active**; receipt audit sequence **67**.
3. **Boards** → selected folder → **Actions → Move to Trash** → **Accept once**.
   - Observed: Boards empty, Trash holds folder; V10 lifecycle **trashed**; receipt audit sequence **69**.
4. **Trash** → selected folder → **Actions → Delete permanently** → review `9to1.Files.Purge` (cannot be undone) → **Accept once**.
   - Observed: Trash empty, status **Files updated.**; V10 lifecycle **deleted**; receipt audit sequence **71**.
5. Closed and relaunched with the same profile → **Files → Trash** remains empty; V10 lifecycle still **deleted**.

## Persisted canonical V10 state

Resource `user:local-owner/folder/files:28c9176f-9b1e-42fc-871c-29eb5d2a02d4` — revision **3**, title **V10 Canonical Folder Final**, lifecycle **deleted**.

History: 1 — Created, 2 — Files Rename, 3 — Files Rename.

Operation receipts: 8 committed (`state=1`) with audit sequences 55, 56, 59, 62, 65, 67, 69, 71.

Lifecycle transition audit: 55 operation.committed committed, 56 operation.committed committed, 59 operation.committed committed, 62 operation.committed committed, 64 resource.lifecycle_changed trashed, 65 operation.committed committed, 66 resource.lifecycle_changed active, 67 operation.committed committed, 68 resource.lifecycle_changed trashed, 69 operation.committed committed, 70 resource.lifecycle_changed deleted, 71 operation.committed committed.

Files: `haven-files-trash-final.png` (Trash empty after relaunch), `v10-info-resources.json`, `v10-trust-operations.json`, `v10-audit.jsonl`.

## Limitations

- This verifies the Files Delete-to-Trash, Restore and Delete-permanently lifecycle consumer path through the actual desktop UI. It does not complete the full Files acceptance suite.
- Retention/legal-hold blocking of purge, sync/online revocation, sharing and V10 search-result integration remain to be exercised in product UX.
- The V10 record is a canonical mirror of the authoritative Files provider; it does not replace the provider store.
