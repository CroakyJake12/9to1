# V10.1 Files Details / V10 access UI — independent verification (2026-12-19)

## Environment

- Source-built `Haven` Release binary from `v10.1-shared-foundations` (`e6c77f6e3` + this fix).
- Private `Xvfb :98` at `1440×920×24` with a working Openbox window manager; shared desktop `:0` and ALORA's `:99` were untouched.
- Disposable profile `/tmp/opencode/platform-ui-profile`; data root `HAVEN_DATA_DIR=/tmp/opencode/platform-ui-profile`.
- Input sent through real XTest events (`xdotool windowfocus --sync`, pointer/keyboard) rather than `XSendEvent`.

## Reproduced defect and root cause

- At `1440×920`, selecting `V10 Sharing Folder` and opening **Details → Manage access** rendered the V10 access card, but the recipient field was larger than the 250px Details pane: its `Width=240` pre-bound TextBox was larger than the card's inner width. The placeholder and buttons overflowed/clipped.
- Root cause: `FilesNativeBrowserSurface` pre-created `_v10ShareRecipient` with `Width = 240`, and `CuiControlRegistry.BindAuthoredControl` uses that instance directly for the authored `files-v10-share-recipient` control, so the CUI `HorizontalAlignment="Stretch" MinWidth="0"` intent was overridden.
- `Manage access` updated status text but did not bring the V10 card into view; the CUI `BringIntoView` capability existed but was not bound on the card.

## Fix

- Removed the fixed `Width = 240` from `_v10ShareRecipient`; the authored Input now stretches within the Details width; shortened the placeholder to `Recipient email`; kept `MaxLength = 256`.
- Added `BringIntoView="{Binding AccessPanelVisible}"` on `files-v10-access` so opening access reveals the V10 grant panel with the existing one-shot CUI reveal primitive.
- Changed the button copy to `Revoke latest` with the full accessible name `Revoke the latest V10 direct access grant`, removing right-edge clipping while preserving the accessible action name.

## Real UI workflow observed

1. Open `Boards → V10 Sharing Folder`; select row; Details opened at `1440×920`.
2. `Manage access`; V10 access card is visible and scrolls into view; placeholder `Recipient email` is fully readable; all three actions fit inside the card.
3. Click the recipient input at its real hit area; type `user:platform@example.com`; the text appears in the field and grants become enabled.
4. **Grant viewer** via keyboard (`Tab`, `Return`): status bar showed **Granted Viewer V10 access to user:platform@example.com on 'V10 Sharing Folder'.** The card summary updated to **V10 access grants (2): user:platform@example.com · Viewer; user:local-owner · Editor**.
5. **Revoke latest** via keyboard: status bar showed **Revoked the latest V10 grant on 'V10 Sharing Folder'. Previously copied content cannot be recalled.** The card summary updated to **V10 access grants (1): user:local-owner · Editor**; the revoke action disabled because no revocable latest grant remained.

## Evidence

- `platform-details-before-width-fix.png` — recipient placeholder clipped on the left before the fixed-TextBox width was removed.
- `platform-details-after-width-fix.png` — stretched input, readable placeholder and fitted actions.
- `platform-recipient-typed.png` — real typed recipient before granting.
- `platform-grant-viewer-granted.png` — grant viewer accepted and canonical grant summary/status updated.
- `platform-revoke-latest.png` — latest grant revoked and summary/status updated.

## Automated checks after the fix

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4` — **0 errors**, 1 pre-existing WebRtcVadSharp warning.
- `CakeOS.Cui.Runtime.Tests` targeted theme/template/overflow/authority suite — **98 passed, 0 failed** after fixing the two stale overflow contracts (default 6px scrollbar face; reserve overflow gutters before a one-shot reveal).
- `Haven.UI.Tests` — **207 passed, 0 failed, 0 skipped**.
- `v10 verify` — **21/21 passed** including the new references/backlinks/replay runtime workflow.

## Scope note

This closes the platform Details/access clipping blocker D-0017 and records real UI grant/revoke verification. Independent ALORA acceptance on the integrated build and canonical multi-principal search filtering remain tracked in the shared surface register; no complete product parity claim is made.
