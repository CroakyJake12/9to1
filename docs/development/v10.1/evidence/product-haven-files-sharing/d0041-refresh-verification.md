# D-0041 — Files V10 access summary refresh on selection

**Verified:** 2026-12-20 on candidate `product/v10.1-production` (integrated build 0 errors, `desktop-release-build.log` in `product-haven-settings-permissions/`).
**Environment:** private Xvfb `:98` + Openbox; disposable `HOME=/tmp/opencode/haven-home`, `HAVEN_DATA_DIR=/tmp/opencode/haven-guardian-profile`.

## Fix

- `FilesNativeBrowserSurface.SharingSelectionChanged` now cancels stale selection reads via `_sharingSelectionVersion`, resets the previous item's V10 grant summary/latest grant, and asynchronously loads the selected item's current canonical grants through `ListCanonicalGrantsAsync`.
- `V10FoundationService.ListGrantsAsync` now returns only active direct grants, excluding the owner's own grant, so Files never reports the owner grant as a revocable direct grant.
- The Grant viewer/editor/revoke summary paths use the same direct-grant filter.

## Actual UI observation

Selected `Guardian Test Folder` in Boards after its grants had been revoked/blocked from Settings → Permissions & trust. Opened Details. The panel now shows **“V10 access grants: no active direct grants on this item.”**, Grant viewer/editor remain unavailable until a recipient is entered, and **Revoke latest** is no longer offered for the owner's own grant.

Evidence: `d0041-files-grants-refreshed.png`.
