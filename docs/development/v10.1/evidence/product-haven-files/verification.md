# Haven Desktop — Files / V10 product-host verification

**Verified:** 2026-12-18T13:15:43.370855+00:00

## User workflow (actual desktop UI, display :0)

1. Launched the source-built `Haven` desktop with disposable `HAVEN_DATA_DIR=/tmp/opencode/haven-v10-profile`.
2. Onboarding: **Continue locally** → account step **Not Now** → **Files** in the sidebar.
3. **Set up Files** → **Choose an empty folder** → selected `/tmp/opencode/files-workspace` → app folder list appeared.
4. Opened **Boards** → **New folder** → typed `V10 Canonical Folder` → **Create folder** → review **Allow Files to create this folder?** → **Accept once**.
   - Observed: folder row appeared; status bar **Files updated.**
5. Closed and relaunched against the same profile: folder persisted; the V10 runtime state persisted.
6. Selected folder → **New folder** name panel → `V10 Canonical Folder Renamed Twice` → **Rename** → **Accept once**. Observed renamed row; canonical revision advanced.
7. Relaunched updated integration build, renamed to `V10 Canonical Folder Final`, **Accept once**. Observed final row and **Files updated.**
8. Declined an incidental Create matrix review: status **Change was not applied. Home did not grant this request.**; no change applied.

## V10 canonical evidence (same profile `/V10`)

Resource: `user:local-owner/folder/files:28c9176f-9b1e-42fc-871c-29eb5d2a02d4` — revision **3**, title **V10 Canonical Folder Final**, lifecycle **active**.

History: 1 — Created, 2 — Files Rename, 3 — Files Rename.

Metadata: `{"files.storeId": "127fa117-eca7-41f4-a47b-74063f21774e", "files.itemId": "28c9176f-9b1e-42fc-871c-29eb5d2a02d4", "files.parentId": "29c2f25f-2262-412d-973e-7daeac19db88", "files.actorId": "local-profile:83898ed5-7d4c-4dde-92b3-a556aedafa21", "files.operation": "Rename", "files.name": "V10 Canonical Folder Final"}`.

Operation receipts: 4 committed (`state=1`) with audit sequences 55, 56, 59, 62.

Audit events: 62 total; chain includes guardian capability registration, provenance record, resource created, operation committed.

## Screenshot

`haven-files-final.png` — actual 9to1 window after the final rename, showing Boards → V10 Canonical Folder Final and status **Files updated.**

## Limitations

- This verifies the Files create/rename/persistence consumer path through the actual desktop UI. It does not complete the full Files acceptance suite or the remaining product experiences.
- V10 records for the full Files surface (copy/fork, trash/purge restore relationships, indexing/search visible results, sharing, sync) are not yet integrated.
- UI/file provider remains the authoritative Files owner; the V10 resource is a canonical mirror. V10 failure after commit is surfaced as an operation failure rather than silently ignored.
- The incidental Create matrix review was declined; no source mutation was applied.
