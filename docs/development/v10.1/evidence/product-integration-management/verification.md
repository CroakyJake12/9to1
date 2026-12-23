# Integration management — partial product verification

**Date:** 2026-12-22
**Request:** R-0025 / `intel.integration-management`
**Surface:** `intel.integration-management`

## Implemented / mounted

- `V10IntegrationService` projects canonical `IIntegrationPackageService`
  (`rt.Integrations`), `IIntegrationControlService`
  (`rt.IntegrationControls`) and `IMcpConnectorService` (`rt.McpConnectors`).
- Authored `Views/Pages/Integrations/Integrations.cui` and
  `IntegrationsCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Integrations** top-bar button + `intel.integrations` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` /
  `BrowseWorkspace.cui` / `BrowseNativeSurface`).
- Release builds succeeded with **0 Error(s)** (`build-product-r0025e.log`,
  `build-product-r0025d.log`).
- Compacted the product panel top-bar controls so the full toolbar fits without
  overlap at 1438×893; all panel controls remain visible.

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
records only. No real package, credential, Control or MCP server was installed or
connected.

1. Clicked **Integrations** in the real Automations top bar. The authored CUI
   panel rendered with package manifest, discovery/lifecycle, Controls and MCP
   sections. Evidence: `01-integrations-panel.png`.
2. Clicked **Register package** with synthetic defaults: package `pkg-1`,
   “Synthetic Action Pack”, Action package (`action`), version `1.0.0`, author
   “Synthetic author”, origin `synthetic`, requested scopes
   `records.read,records.write`, item
   `act-item-1|action|Run synthetic action`, validation `valid`.
   Canonical `info.integration-packages.json` recorded the available package
   `pkg-1` as not installed, not enabled, not authenticated, no authorised or
   assigned scopes, one bundled item and no quarantine. Audit
   `integration_package.registered`.
   Evidence: `01-integrations-panel.png`, `info.integration-packages.json`,
   `audit-actions.txt`.
3. Verified the top bar after compacting: Files, Context agent, Organise, Task
   effects, Blitz, Create, Work, Outputs, Experiments, Manage, Dev Agent, Actions
   and Integrations all fit without overlapping the omnibox or model picker.
   Evidence: `02-top-bar-fits.png`.

## Remaining / not verified

- Package lifecycle (install/enable/credential/scope authorisation/assignment),
  callable checks, action attachment, update staging/review/apply/rollback,
  quarantine and replacement, Attach search/select/close and navigation rows.
- Controls catalogue/presets/prerequisites/incompatibilities/readiness/mobile
  persistence, pilling, selection and settings; MCP server config/connection,
  capability snapshots, reconnect and event history.
- The full R-0025 22-requirement scope remains unverified in the real UI;
  R-0025 stays **ACKNOWLEDGED** pending those flows.

## Package lifecycle verified (2026-12-23)

After registration, all package lifecycle states were exercised in the open
Integrations panel with synthetic records only:

- **Install** `pkg-1` `1.0.0`: installed and active `1.0.0`, not enabled, not
  authenticated, no authorised or assigned scopes; message confirmed installation
  without silently enabling, connecting credentials, assigning or authorising.
  Audit `integration_package.installed`.
- **Enable**: `enabled = true`; authentication/assignment/scopes remained separate.
  Audit `integration_package.enabled`.
- **Authorise scopes** `records.read,records.write`: both stored in
  `authorisedScopes`; audit `integration_package.scopes_authorised`.
- **Save assignment** `Agent,Assistant`: both stored in `assignedScopes`; audit
  `integration_package.assignment_saved`.
- **Connect credential** changed to valid `credential:synthetic-1` (prefix
  `credential:`, not plaintext); `authenticated = true` and
  `credentialRef = credential:synthetic-1`, with message confirming no plaintext
  secret display. Audit `integration_package.authenticated`.
- **Check callable** in context `Agent` for `resource.write`: initial check was
  blocked (`current-context-not-assigned`); after selecting assigned context
  `Agent`, canonical check returned **callable** with no blocking reasons,
  installed/enabled/authenticated/authorised/assigned all `true`, executed `false`
  and grants permission `false`. Audit
  `integration_package.callable_checked`.
  Evidence: `03-package-callable-and-attached.png`.
- **Attach action** `act-item-1` to context `ctx-integration-1`: audit
  `integration_package.action_attached`.
- **Stage update** `1.1.0` with additional requested scope `records.export`:
  `stagedVersion = 1.1.0`, `stagedUpdateState = staged`, `updateAvailable =
  true`, installed/active remained `1.0.0`. Audit
  `integration_package.update_staged`.
- **Open update review**: review reflected staged `1.1.0`; audit
  `integration_package.update_reviewed` (as recorded in canonical audit).
- **Apply update**: version and installed version became `1.1.0`;
  `retainedRollbackVersion = 1.0.0`; previously authorised scopes remained
  visible. Audit `integration_package.update_applied`.
- **Rollback**: rolled back from `1.1.0` to retained `1.0.0`; installed/version
  `1.0.0`, staged cleared, `updateAvailable = false`, scopes retained. Audit
  `integration_package.update_rolled_back`.
- **Quarantine** `pkg-1` with `integrity` failure “Synthetic manifest checksum
  mismatch”: `quarantined = true`, `enabled = false`, authorised scopes cleared,
  failure kind/reason retained. Audit `integration_package.quarantined`.
- **Replace quarantined** with validated `1.1.0` items: quarantine cleared,
  version/installed `1.1.0`, `enabled = false`, authorisation cleared and manifest
  items retained; message confirmed replacement must pass validation before enable.
  Audit `integration_package.replaced_and_validated`.

### UI layout fix

The action rows with three buttons were changed from horizontal to vertical stacks
because long labels were clipped at the right edge of the 380px panel; the package
button rows are now fully visible. Controls and MCP button rows received the same
fix.

## Remaining

- Attach navigation/search/select/close, Controls catalogue/presets/pilling/
  readiness, and MCP registry/config/connect/capability snapshots/reconnect
  remain unverified in the real UI.
- R-0025 stays **ACKNOWLEDGED** pending those flows.
