# V10.1 Files sharing + canonical search — file document product integration (2026-12-20)

## Evidence basis

- Earlier platform verification (`platform-details-access-verification.md`, commit `3e4f8d8ba`) closed D-0017 and verified the V10 Details access panel, real XTest recipient input, Grant viewer and Revoke latest on a folder.
- Its recorded limitation was: "Only folder canonical resources are indexed; file content search and per-resource sharing of file documents remain to verify."
- Owner-approved Atlas r2 (`revisions/r2-experience/9to1-Atlas-V10.1-r2.html`) remains the layout/interface authority; existing Glow/Professional theme implementations were not touched.
- Coordination register checked before editing: D-0017 fixed, D-0018 `not_reproduced`, Files sharing `acceptance_in_progress` by ALORA, no new acceptance evidence at step 172.

## Product integration slice

- `FilesNativeBrowserSurface` now exposes the authored shared-CUI `files-v10-access` panel for selected owned Files file documents as well as folders (`SelectedShareableId`), and before a direct V10 grant calls `EnsureCanonicalSharingItemAsync` so the selected item has a canonical V10 resource.
- `V10FoundationService.EnsureItemAsync` creates or updates the canonical `files:{itemId}` document/folder resource, records provenance, preserves existing metadata on rename/move, and upserts its canonical search entry.
- Canonical Files search now searches all canonical resource types while continuing to admit only resources with Files metadata; result labels distinguish `Folder`, `Document`, `File` and `Note`. Existing folder search/freshness/stale-anchor behaviour remains intact.
- `IFilesCanonicalSharing` gained `EnsureItemAsync`; no shared 9UI/CUI theme or authored CUI file was edited for this slice.

## Functional verification

- `dotnet test Haven.Desktop.Tests -c Release --filter "FullyQualifiedName~FilesCanonicalSearchFreshnessTests|FullyQualifiedName~Native_file_selection_uses_canonical_v10_sharing"`:
  - **3 passed / 0 failed**.
  - Existing folder canonical search freshness + stale-anchor test passes.
  - New `Canonical_document_items_are_indexed_and_support_direct_grants_and_revocation`: file document resource is created through `EnsureItemAsync`, searchable by title as `Document`, resolves its exact anchor, grants Viewer scopes (`read/search/use`, no `write`), lists/revokes the direct grant while preserving the owner grant, and renames/reindexes without duplicate results.
  - New Avalonia headless shared-CUI surface test `Native_file_selection_uses_canonical_v10_sharing_through_shared_cui_panel`: selects an uploaded file in the real `FilesNativeBrowserSurface`, confirms `CanonicalSharingVisible`, types a recipient into the authored CUI input, dispatches `V10ShareGrantViewer`/`V10ShareRevokeLatest`, and observes ensure/grant/list/revoke through `IFilesCanonicalSharing` plus the CUI grant summary/latest status.
- `dotnet build Haven.Desktop.csproj -c Release -m:4`: **0 errors**, 1 pre-existing WebRtcVadSharp warning.
- `v10 verify`: **80/80 passed** (unchanged foundation suite).
- Broader `--filter FullyQualifiedName~Files` run in the shared test project: 310 passed, 6 failed, all in unrelated ownership/fixture-cleanup tests (`FilesNativeBrowserRegisteredDownloadTests` ×4, `FilesWorkspaceSetupTests` ×1, `FilesDeveloperOriginalSourcePublicationTests` ×1) with Home ownership/fixture-retirement errors; none assert the changed file-sharing/search paths.

## Status and boundary

- This is product-integration code plus automated functional (including headless shared-CUI) verification. It is **not** independent ALORA acceptance and no new native visual acceptance is claimed without a fresh actual desktop inspection.
- ALORA was not restarted, no merge/deployment occurred, the compute lane and RTX were untouched, and no coursework was involved.
