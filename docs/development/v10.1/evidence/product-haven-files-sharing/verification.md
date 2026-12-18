# Haven Desktop — Files V10 sharing grants and multi-principal search verification

**Verified:** 2026-12-18T16:58:33.318366+00:00

Private isolated display: **Xvfb :99 + Openbox**; shared desktop `:0` untouched. Haven source-built Release, disposable `HAVEN_DATA_DIR=/tmp/opencode/haven-v10-profile`.

## Actual UI workflow

1. **Files → Boards → New folder** → `V10 Sharing Folder` → **Create folder** → **Accept once**.
2. Select the folder. Details pane shows the **V10 access grants** panel with recipient input and **Grant viewer / Grant editor / Revoke latest V10 grant**.
3. Enter `user:second@example.com` → **Grant viewer**.
   - UI status: **Granted Viewer V10 access to user:second@example.com on 'V10 Sharing Folder'.**
   - Guardian grant created: `resource.read`, resource `user:local-owner/folder/files:b530500c…`, scopes `read, search, use`, Effective.
4. Enter `user:second@example.com` → **Grant editor**.
   - Guardian grant created: `resource.*`, same resource, scopes `read, search, write, use`, Effective.
5. **Revoke latest V10 grant**.
   - UI status: **Revoked the latest V10 grant on 'V10 Sharing Folder'. Previously copied content cannot be recalled.**
   - Revoked grant state became `Revoked` with `revokedAt` recorded.
6. Additional reflow attempts created further Viewer/Editor grants; remaining active grants were revoked with `v10 revoke-grant` cleanup.

## Multi-principal canonical search evidence (CLI against the same product V10 data)

| Principal | Query | Total | Result |
| --- | --- | --- | --- |
| `user:local-owner` | Sharing | 1 | V10 Sharing Folder, anchor `anchor` |
| `user:second@example.com` (granted) | Sharing | 1 | V10 Sharing Folder, anchor `anchor` |
| `user:stranger@example.com` (no grant) | Sharing | 0 | no result / no name or count disclosure |
| `user:second@example.com` | Canonical | 0 | deleted folder excluded |
| `user:second@example.com` | Sharing | 0 | **after all grants revoked** |
| `user:local-owner` | Sharing | 1 | owner still sees the resource |

## Files

- `haven-files-v10-grant.png` — actual isolated-desktop UI with the V10 access panel.
- `guardian.authority.json` — Guardian grants, including revoked states.
- `info.search.json`, `info.resources.json`, `trust.operations.json`, `audit.jsonl`.

## Limitations

- UI attempts to revoke repeated while the panel reflowed also created additional Viewer/Editor grants; the UI Revoke latest action revoking a grant was observed, and the remaining active grants were cleaned up with the v10 revoke-grant CLI before verifying zero results.
- Only folder canonical resources are indexed; file content search and per-resource sharing of file documents remain to verify.
- V10 grants are typed and revocable in Guardian; the provider sharing panel and V10 grant panel are separate lists, and a unified provider/V10 grant projection remains to be consolidated.
