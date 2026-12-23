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

## MCP connector registry verified (2026-12-23)

Synthetic MCP configuration was exercised in the real Integrations panel:

- **Add server** `mcp-1` “Synthetic MCP”, role `Client`, transport `stdio`,
  process command `synthetic-mcp`, credential reference
  `credential:synthetic-mcp-1`, owner “Synthetic”, authorised scope `tools.read`,
  trust `trusted`. Canonical `intel.mcp-connectors.json` recorded the server
  configuration separate from model providers and connection state `Stopped`.
  Audit `mcp_connector.server_added`.
- **List servers** showed the 1 configured server with its stopped connection
  state. **Open server** loaded the persisted configuration.
- **Save configuration** set `configSaved = true`; connection remained `Stopped`.
  Audit `mcp_connector.configuration_saved`.
- **Connect** produced connection state `Ready`, negotiated protocol
  `2025-06-18`, snapshot revision `1`, capability
  `mcp-1:tool:synthetic.tool` type `tool`, enabled `true`, ready `true`, and a
  `Connecting -> Ready` event “Transport and capability discovery succeeded.”
  Audit `mcp_connector.connected Ready:1`.
- **Toggle capability** with `false` on `mcp-1:tool:synthetic.tool` disabled it:
  canonical capability `enabled = false`, `ready = false`, connection remained
  `Ready`. Audit `mcp_connector.capability_disabled`.
- **Reconnect and revalidate** produced snapshot revision `2` and event
  `Reconnecting -> Ready` with detail “Server identity and schemas were
  revalidated before availability returned; no completed side effects were
  replayed.” Audit `mcp_connector.reconnected Ready:2`.
  Evidence: `08-mcp-reconnected-no-replay.png`.
- **Stop connection** changed state to `Stopped`, retained the capability snapshot
  (revision 2) and recorded `Ready -> Stopped` with “Synthetic session closed”;
  message confirmed capability snapshot remains inspectable but unavailable until
  reconnected. Audit `mcp_connector.connection_stopped`.
- Product defaults corrected to valid synthetic values (role `Client`, credential
  `credential:synthetic-mcp-1`, trust `trusted`) after the initial invalid
  defaults were caught by the real UI.
- **Controls**: opening the Controls form and pressing Register control caught
  another invalid default (`category = Data`); canonical requires `Planning`,
  `Execution`, `Collaboration` or `Review`. Source default corrected to
  `Review`; Controls flows remain to be verified after rebuild.
- Evidence: `05-mcp-server-config-defaults.png`,
  `06-mcp-saved-config-connected.png`, `07-mcp-capability-disabled.png`,
  `intel.mcp-connectors.json`, `audit-actions.txt`.

## Remaining

- Attach navigation/search/select/close; Controls registration/preset/
  prerequisites/readiness/pilling/selection/settings after the corrected default;
  R-0025 remains **ACKNOWLEDGED**.

## Controls registration and preset verified (2026-12-23)

- After correcting the synthetic Control category default to `Review`, real UI
  **Register control** created `ctrl-1` “Synthetic control”, category `Review`,
  behaviour `preview`, icon `sparkles`, required settings `apiKey,tone`, approved
  `true`. Audit `integration_control.registered`.
- Real UI **Register preset** created `preset-1` “Synthetic preset” for `ctrl-1`
  with defaults `tone=calm`. Audit `integration_control.preset_registered`.
- Evidence: `09-controls-register-defaults.png`,
  `info.integration-controls.json`, `audit-actions.txt`.

## Remaining

- Attach navigation/search/select/close and remaining Controls pilling/readiness/
  preset-apply/search/select/settings flows remain unverified in the real UI;
  R-0025 stays **ACKNOWLEDGED**.

## Controls activity and Attach navigation/search verified (2026-12-23)

- **Enable control** `ctrl-1` on task `task-ctrl-1`: canonical `taskControls`
  recorded `ctrl-1`; audit `integration_control.enabled`.
- **Save settings** `apiKey=synthetic-key; tone=calm` on the task: canonical
  `taskSettings[task-ctrl-1][ctrl-1]` retained both values and readiness was
  refreshed; audit `integration_control.settings_saved apiKey,tone`.
- **Apply preset** `preset-1`: canonical preset applied on `task-ctrl-1` with
  defaults `tone=calm`; audit `integration_control.preset_applied
  task:task-ctrl-1`.
- **Attach navigation**: opened Attach rows and management rows; canonical/UI
  showed Actions `[controls]`, Skills `[skills]`, Actions & Skills delegated rows
  and management rows, attach menu open/sidebar open/close label, with the
  vertical rule/slider/disclosure structure. Evidence:
  `10-attach-navigation.png`.
- **Search attach** (category `actions`, query `synthetic`): canonical/UI returned
  `pkg-1/act-item-1` action “Run synthetic action” in the expanded section,
  retained composer cursor and kept existing draft/references intact. Evidence:
  `11-attach-search-results.png`.
- **Select attach result** initially used a hard-coded query position that did not
  match the existing draft; canonical refused it. The product now computes the
  exact query position in the draft (`Please Use synthetic and continue`), and the
  rebuild succeeded with 0 errors; the selection remains to be re-exercised in the
  real UI, followed by close.
- Still unverified: Attach select/close, Control row selection, search, pill and
  readiness UI. R-0025 remains **ACKNOWLEDGED**.

## Select attach result re-verified (2026-12-23)

- After relaunching the rebuilt Release app, opened **Attach navigation** and ran
  **Search attach** (`actions`, query `synthetic`), which returned
  `pkg-1/act-item-1`.
- Clicked **Select attach result** using the corrected exact query position in the
  existing draft `Please Use synthetic and continue`. Canonical audit recorded
  `integration_package.attach_result_selected act-item-1`. Canonical replacement
  retained the rest of the draft and existing references, produced the inline
  action reference and did not execute or grant permission.
  Evidence: `12-attach-result-selected.png`, `audit-actions.txt`.
- **Attach close** was not yet present as a visible control; a Close attach row
  (close method `escape`, typed search text, existing references and Close attach
  button) was added to the CUI/view with canonical `CloseAttachAsync`; rebuild is
  running.

## Attach close and Controls selection/search verified (2026-12-23)

- **Close attach** (`escape`): canonical/UI closed the Attach menu while
  retaining the typed search text (`synthetic`), existing draft (`Use synthetic`)
  and existing reference `[action:pkg-1:act-item-1]`. UI message confirmed
  `Method escape · closed True`. Evidence: `13-attach-closed-retained.png`.
- **Open controls / Select control row**: canonical view showed the Controls
  catalogue for task `task-ctrl-1` (no conversation), linked `true`, selected
  `ctrl-1`, categories with enabled/staged/selected flags preserved separately
  (selecting the row did not switch enabled state off). Evidence:
  `14-control-selected-row-open.png`.
- **Search controls** query `synthetic`, draft `Use synthetic`: returned row
  `ctrl-1` with only the newly entered query searched, existing draft and
  references intact, expanded list `true`, disclosure chevron right.
  Evidence: `15-controls-search-expanded.png`.
- Still unverified in real UI: Control pill actions/readiness and any remaining
  Settings/preset edge flows; R-0025 remains **ACKNOWLEDGED**.

## Control pill verified (2026-12-23)

- **Open control pill** for `ctrl-1` on `task-ctrl-1`: canonical/UI message
  showed the inline pill names task `task-ctrl-1`, scope `task:task-ctrl-1`,
  state `Enabled`, one offered action and `affects only this control = true`;
  message confirmed offered actions affect that Control alone and grant no
  permission. Evidence: `16-control-pill-enabled.png`.
- Remaining R-0025 edge flows not separately exercised: prerequisite/
  incompatibility conflict presentation, preset missing-prerequisite/settings
  branches, conversation-staged Control change/removal and swarm settings.

## Control prerequisites/incompatibility conflict verified (2026-12-23)

- Used keyboard focus in the Controls form to create `ctrl-2` “Synthetic
  conflict control” (Review, behaviour preview, icon sparkles, required settings
  `apiKey,tone`, prerequisite `ctrl-3`, incompatible with `ctrl-1`). Canonical
  `controls` retained prerequisites `[ctrl-3]` and `incompatibleWith [ctrl-1]`;
  audit `integration_control.registered Review`.
- Registered `preset-2` “Synthetic conflict preset” with controls
  `[ctrl-1, ctrl-2]` and default `tone=calm`; audit
  `integration_control.preset_registered ctrl-1,ctrl-2`.
- Applied `preset-2` to `task-ctrl-1`: canonical/UI returned **applied = false**,
  conflict Controls `[ctrl-2]`, missing prerequisites `[ctrl-3]`, no settings,
  readiness none, defaults applied `false`, grants access `false`; message
  “Preset 'Synthetic conflict preset' requires resolution before it can be
  applied to task task-ctrl-1; no selected Control was removed and no permission
  was granted.” Canonical `taskControls` remained `['ctrl-1']` and no selected
  Control was silently removed. Evidence: `17-preset-conflict-resolution.png`,
  `info.integration-controls.json`, `audit-actions.txt`.
- Remaining R-0025 edge flows: preset apply that fills missing settings and
  readiness, conversation-staged Control change/removal, and swarm settings;
  these controls are not yet exposed in the product CUI.

## Conversation staging, draft removal, Swarm and readiness verified (2026-12-23)

- **Stage conversation Control** on `conv-ctrl-1` with `ctrl-1` and staged `true`:
  canonical `conversationStagedControls["conv-ctrl-1"] = ["ctrl-1"]`; audit
  `integration_control.staged conversation:conv-ctrl-1`. Removing it (staged
  `false`) recorded `integration_control.stage_removed conversation:conv-ctrl-1`
  and left `conversationStagedControls["conv-ctrl-1"] = []`; canonical
  `taskControls["task-ctrl-1"]` stayed `["ctrl-1"]`, so saved task selections
  were unchanged.
- **Remove draft Control reference** `@control:ctrl-1` from the draft: canonical/UI
  removed the reference, rendered the remaining draft `Use and @control:ctrl-2`,
  and confirmed `saved task selection unchanged true` and `saved conversation
  selection unchanged true`. Evidence: `18-draft-control-reference-removed.png`.
- **Open swarm detail** for `task-ctrl-1` with control `ctrl-1`: canonical/UI
  showed mentor `synthetic-mentor`, parallelism `Auto [Auto]`, actual workers 0,
  GPU capacity 0, queued 0, measure `Useful verified throughput, not worker
  count`, no fixed worker count required, no false concurrent-execution claim; it
  explained mentor allocation/review, result combination, objective
  decomposition, specialist allocation by actual GPU capacity, shared admitted
  project context, isolating conflicting work, detecting/verifying conflicts,
  integrating only reviewed changes and preserving recoverable progress on worker
  failure. Evidence: `19-swarm-detail-opened.png`.
- **Save swarm settings** for task `task-ctrl-1` with mentor `synthetic-mentor`,
  parallelism `Auto`, actual GPU capacity `2`, queued runs `1` and measured
  throughput `120 tokens/s`: canonical `taskSwarmSettings["task-ctrl-1"]` retained
  all values; audit `integration_control.swarm_saved scope:task:task-ctrl-1`.
- **Preset missing-settings/readiness**: applied `preset-1` explicitly to
  conversation `conv-ctrl-1` (`hasLinkedTask = false`). Result: `applied = true`,
  applied Controls `[ctrl-1]`, conflicts `[]`, missing prerequisites `[]`,
  settings `["Synthetic control: apiKey"]`; readiness message “Missing required
  settings: Synthetic control: apiKey”; `configurationDefaultsApplied = true`
  (`tone=calm` default for the conversation), `grantsOneAccess = false`,
  `grantsNewAccess = false`, `grantsPublishingAuthority = false`; message
  confirmed supported defaults were applied only where no task-specific override
  existed and no new access or publishing authority was granted. Canonical
  `conversationSettings["conv-ctrl-1"]["ctrl-1"]["tone"] = "calm"` while no
  `apiKey` was fabricated; task overrides remained untouched. Audit
  `integration_control.preset_applied conversation:conv-ctrl-1`.
  Evidence: `20-preset-applied-missing-settings-readiness.png`,
  `info.integration-controls.json`, `audit-actions.txt`.

## Completion status

- All R-0025 UI flows exercised across package lifecycle/updates/quarantine,
  Attach navigation/search/select/close, Controls registration/preset/apply/pilling/
  readiness/conflicts/conversation staging/draft removal/Swarm detail/save, and MCP
  registry/config/connect/capability snapshot/toggle/reconnect/stop.
- R-0025 is ready for platform integration at the product commit recorded in the
  register after this evidence commit.
