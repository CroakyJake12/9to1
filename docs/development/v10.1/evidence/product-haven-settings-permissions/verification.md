# Haven Desktop — V10 Guardian Settings permissions product verification

**Verified:** 2026-12-20 (UTC)
**Candidate:** isolated product worktree `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering`, branch `product/v10.1-production`, rebased onto coherent platform main `9f53a2f82`
**Build:** `Haven.Desktop` Release, net10.0 — **0 errors**, 1 pre-existing `WebRtcVadSharp` warning (guarded build result `OK`, 113.2 s; log `desktop-release-build.log`)
**Environment:** private Xvfb `:98` at `1440×920×24` with Openbox; disposable `HOME=/tmp/opencode/haven-home` and `HAVEN_DATA_DIR=/tmp/opencode/haven-guardian-profile`; isolated Files workspace under `/tmp/opencode/haven-home/Documents/9to1`. Shared desktop `:0` untouched.

## Actual UI workflow and observed results

1. **Settings → Security & Privacy → Permissions**
   - The authored V10 Guardian panel rendered from the real canonical Guardian authority: **Permissions & trust**, **Access permissions**, **Review history**, **Refresh**, and tabs **Granted access / Blocked callers / Approval defaults**.
   - Initial owner detail: **This device owner**, `user:local-owner · Owner · this device`, Created 20 Dec 2026 12:05, Expires not set, Last used not recorded, Action `*` · Resource `*`, 14 granted scopes (Read…Admin), no exclusions, and **Audit chain verified for 58 recorded event(s).**
   - Evidence: `settings-permissions-grants.png`.

2. **Approval defaults tab**
   - Showed the shared composer levels: **Ask for approval** (✓, default for new conversations), **Approve for me**, **Run automatically**, each with a concise explanation and its scope. The panel states that a level cannot widen file, app, internet, device or sandbox authority and that protected actions remain separately reviewed.
   - Evidence: `settings-permissions-approval-defaults.png`.

3. **Files folder creation and real grant**
   - Files → Boards → **New folder** → `Guardian Test Folder` → **Create folder** → **Accept once**; UI showed **Files updated.** The folder persisted across relaunch.
   - Selected the folder → **Details** → scrolled the details pane → entered `user:second@example.com` → **Grant viewer**.
   - **Defect found (D-0039):** the first click threw `System.InvalidOperationException: The calling thread cannot access this object because a different thread owns it.` The UI state update after `EnsureCanonicalSharingItemAsync(...).ConfigureAwait(false)` ran off the UI thread in `FilesNativeBrowserSurface.InvokeCanonicalShareAsync`. Removed that `ConfigureAwait(false)` so the continuation stays on the UI thread.
   - Rebuilt and retried: UI showed **Granted Viewer V10 access to user:second@example.com on 'Guardian Test Folder'.** and the grants summary updated.
   - Evidence: `files-guardian-test-folder.png`, `files-v10-grant-viewer.png`.

4. **Guardian page refresh and grant detail**
   - Returned to Settings → Permissions → **Refresh**. The table showed two active `second@example.com` User grants alongside **This device owner**; selecting one opened the exact caller identity/scope, Created/Expires/Last used, action and resource patterns, granted scopes, exclusions and the audit chain verified for 69 events.
   - Evidence: `settings-permissions-grants.png`.

5. **Narrow access**
   - Selected an active grant → **Narrow access**. The editor showed caller, resource pattern, action pattern, allowed-scope pills and the preview *“Nothing changed. Remove a scope or narrow a pattern before saving.”*
   - Deselected **Search**: preview changed to *“After saving: resource.read on user:local-owner/folder/files:f51ebf08-d889-4059-894c-488d234a8a64 with Read, Use. The previous broader grant will be revoked after the narrower one is committed.”* **Save narrower access** became enabled.
   - Clicked **Save narrower access**. Canonical `guardian.authority.json` recorded the old grant `grant-4e13d1e14a9749daaa069c54abfabbe2` state `4` (revoked) with reason *“Narrowed from Settings and replaced by grant-ccc11193c7d84eb0a29f6bae35427fc0”*; the replacement grant `grant-ccc11193c7d84eb0a29f6bae35427fc0` was issued with scopes `["read","use"]` (search removed); audit chain grew to 71 events.
   - Evidence: `settings-permissions-narrow-preview.png`, `settings-permissions-narrow-result.png`.

6. **Revoke**
   - Selected the narrower active grant → **Revoke**. Canonical state recorded `grant-ccc11193c7d84eb0a29f6bae35427fc0` state `4` (revoked) with reason *“Revoked from Settings permissions and trust”*; audit chain grew to 72 events.
   - Evidence: `settings-permissions-revoked.png`.

7. **Block caller**
   - Selected the remaining active grant → **Block caller** (at the correct detail-panel position). Canonical state revoked all remaining grants for `user:second@example.com` with reason *“Caller blocked from Settings permissions and trust”* and persisted an access revocation for `principalPattern: user:second@example.com`, `capabilityPattern: *`, `resourcePattern: */*/*`. Audit chain grew to 74 events. Granted access then showed only **This device owner**; **Blocked callers** showed the three revoked grants.
   - Evidence: `settings-permissions-blocked-callers.png`, `guardian.authority.json`, `audit.jsonl`.

8. **Review history**
   - **Review history** listed Access blocked, Grant revoked entries and Grant issued entries. Clicking an entry expanded its recorded receipt (event id, recorded time, outcome, scope) without re-executing the action or reviving a consumed approval.
   - Evidence: `settings-permissions-review-history.png`.

## Canonical state

`guardian.authority.json` in this directory is the product profile's canonical Guardian authority after the workflow (policy revision 54): owner grant `grant-a9cd42d9af214551b70442959ef4625a` remains Effective; all three `user:second@example.com` grants are Revoked with the narrowing/revocation/block reasons; the access revocation record `rev-4bd0698fad4b4b0cae241e45608937d5` is present; `audit.jsonl` contains 74 recorded events.

## Limitations

- **Approval defaults** is a read-only projection of the canonical shared levels; new conversations start at **Ask for approval**, and per-conversation selection remains in the composer's Permissions menu. No global default write was claimed.
- Trust-duration expiry and unacknowledged offline revocation targets were not exercised in this UI slice.
- This is product UI workflow verification for the named subset; complete acceptance of the wider requirements and independent acceptance remain pending.
- Integration of Action Log / Assumptions Bank foundations (R-0002/R-0003/R-0004) is separate product work.
