# Files product acceptance — 2026-12-20 (V10 Guardian settings slice)

**Candidate:** `product/v10.1-production` `37abf08b0` (rebased onto platform main `9f53a2f82`); integrated `Haven.Desktop` Release build 0 errors.
**Environment:** private Xvfb `:98` 1440×920×24 + Openbox; disposable `HOME=/tmp/opencode/haven-home` and `HAVEN_DATA_DIR=/tmp/opencode/haven-guardian-profile`.

## Verified through the actual Files UI

1. **Folder creation/persistence:** Files → Boards → New folder → `Guardian Test Folder` → Create folder → Accept once → **Files updated.** — relaunch showed the folder persisted.
2. **Real V10 grant creation:** Selected `Guardian Test Folder` → Details → scrolled details pane → entered `user:second@example.com` → **Grant viewer** → UI showed **Granted Viewer V10 access to user:second@example.com on 'Guardian Test Folder'.** and the grants summary updated. This first exposed D-0039 (UI-thread continuation exception after `EnsureCanonicalSharingItemAsync(...).ConfigureAwait(false)`); the fix keeps the continuation on the Avalonia UI thread in `FilesNativeBrowserSurface.InvokeCanonicalShareAsync`.
3. **Canonical search and exact anchor:** entered `Guardian` in Files search → **Search**. UI showed **V10 canonical search — 1 indexed result for 'Guardian'.** with **Guardian Test Folder · Folder · Guardian Test Folder · exact anchor**; clicking the result showed **Opened canonical anchor 'anchor' on 'Guardian Test Folder'.** Evidence: `product-files-canonical-search-guardian.png`, `product-files-canonical-search-open-anchor.png`.

## Observations / remaining

- The Files V10 access summary in the Details pane is retained from the last grant/revoke action and is not automatically refreshed when the same item is re-selected after another surface (Settings) revokes or blocks its grants; recorded as D-0041 (medium) for follow-up.
- Revoke/block of grants and review history are verified through the Settings → Permissions & trust V10 Guardian page; see `../product-haven-settings-permissions/verification.md`.
- Independent acceptance remains pending; no complete product parity claim.
