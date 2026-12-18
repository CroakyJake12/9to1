# Haven Desktop — Files canonical search/anchor + legal-hold purge verification

**Verified:** 2026-12-18T15:19:09.289550+00:00

## Actual UI workflow

1. **Files → This device → Boards → New folder** → `V10 Search Anchor Folder` → **Create folder** → **Accept once**.
   - V10 `info.search.json` gained a canonical document with anchor `anchor` / label `Folder · V10 Search Anchor Folder`.
2. **Ctrl+F** in search → typed `Search Anchor` → **Search**.
   - UI showed **V10 canonical search — 1 indexed result for 'Search Anchor'**, result **V10 Search Anchor Folder**, anchor **Folder · V10 Search Anchor Folder · exact anchor**.
3. Clicked the canonical result.
   - UI status: **Opened canonical anchor 'anchor' on 'V10 Search Anchor Folder'.**; row selected; Details pane opened.
4. **Actions → Move to Trash → Accept once**.
   - Canonical lifecycle **trashed**; index documents became **empty**; receipt audit **78**.
5. Closed app; ran `v10 hold --data .../V10 --resource files:78d8… --hold on`; relaunched; **Trash → select → Actions → Delete permanently**.
   - UI status: **Delete permanently is blocked by legal hold. The item remains in Trash; release the hold or retention policy before permanent deletion.**
   - No operation receipt committed; canonical lifecycle stayed **trashed**.
6. Closed app; ran `v10 hold ... --hold off`; relaunched; **Trash → Actions → Delete permanently → Accept once**.
   - Canonical lifecycle **deleted**; index empty; committed receipt audit **84**.

## Files

- `haven-files-purge-after-hold-release.png` — final UI state after purge (Trash empty).
- `v10-info-search.json` — canonical index state after trash/purge (empty).
- `v10-info-resources.json` — canonical resource state (`lifecycle=deleted`).
- `v10-trust-operations.json` — 11 committed receipts, last audit 84.
- `v10-trust-privacy.json` — legal hold policy released (`legalHold=false`).
- `v10-audit.jsonl` — audit chain including index/trash/purge events.

## Limitations

- This verifies the canonical search/index result + exact anchor-open path for a Files folder and the legal-hold purge gate through the actual desktop UI. Search for file contents, multi-result ranking UI, permissions across principals and other indexing filters remain to be exercised.
- The V10 search index is a canonical mirror of the authoritative Files provider; deleting/trashing removes the canonical index document.
- Legal-hold state was changed through the `v10 hold` CLI between app sessions; live external retention-policy change notification to an already running Haven instance is not yet implemented.
