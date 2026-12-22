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
