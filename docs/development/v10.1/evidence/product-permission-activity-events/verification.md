# D-0077: Permission activity in Home Events

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- Extended `HomePermissionActivitySource` with an optional
  `HomePermissionAuditReader` delegate and `HomePermissionAuditRecord` contract. The
  Home project still owns no V10 store or reference: the desktop composition supplies
  the reader bound to the same original local profile's V10 runtime.
- Added `V10PermissionActivityProjection` in Haven.Desktop. It reads the owner-visible
  V10 audit pages through `runtime.Audit.QueryAsync` and projects permission-related
  recorded receipts (`grant.*`, `access.*`, `approval.*`, `permission.*`, `capture.*`,
  `browser.*`, `sandbox.*`) with truthful label, target, outcome, severity and receipt
  id. It never invents callers, targets or outcomes.
- Wired the reader in `App.UnifiedWorkspaceHost` for the Home Events destination.
  `HomePermissionActivitySource.ReadAsync` keeps the existing Home permission journal
  projection and merges these V10 audit receipts; profile/actor re-checks remain.
  `CanReadAsync` accepts platform receipts only when they carry the permission
  category and the canonical permissions deep link, and still revalidates the original
  profile actor.
- Added `HomeEventsPermissionLinkRouter`: selecting a recorded permission activity and
  choosing `Open selected activity item` now queues the owning Home Permissions
  destination (`browse://home/settings/settings-permissions`). Navigation requires the
  current original profile; the router grants or edits nothing.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile76 (89
  recorded V10 audit events including one `grant.issued` receipt):
  1. Settings > Security & Privacy > Permissions shows the `Permission activity` card
     (`settings-permission-activity-card.png`).
  2. Clicking `Open` navigated to Home Events showing `1 activities` with the recorded
     receipt: `Grant issued · grant-d1fd02a2a2aa4214b9fe0347e8a7cdf1 · outcome allowed ·
     receipt aud-ea7238fb1f81472f85d3023687e198e5`, timestamp, source
     `home.permissions`, event type `grant.issued`, actor `This device owner`, severity
     `info`, category `permission` (`permission-activity-events.png`).
  3. Selecting the row updated navigation status with the receipt and enabled `Open
     selected activity item`; choosing it navigated the tab to Home Permissions
     (`open-selected-permissions.png`) with no CUI action failure logged.
  4. `Refresh activity` re-read the source and kept the receipt selected and visible
     (`refresh-preserved.png`); reopening Permission activity from Settings created a
     second Events tab and again listed the same receipt.
