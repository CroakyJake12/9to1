# Development contextual Agent placement, targets and review boundaries — product verification

**Date:** 2026-12-22
**Request:** R-0022 / `dev.contextual-agent-reviewed-work`
**Surface:** `dev.contextual-agent-reviewed-work`

## Implemented / mounted

- `V10DevelopmentAgentService` projects canonical
  `IDevelopmentContextService` (`rt.DevelopmentContexts`) and
  `IDevelopmentDesignInputsService` (`rt.DevelopmentDesignInputs`) for
  placement, targets, permission level, Spaces continuation, design inputs and
  Data/Stacks write boundaries.
- Authored `Views/Pages/DevelopmentAgent/DevelopmentAgent.cui` and
  `DevelopmentAgentCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Dev Agent** top-bar button + `dev.contextual-agent` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)** (`/tmp/opencode/build-product-r0022b.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
project/records only. No real project, file, Data row, stack or Spaces task was
changed.

1. Clicked **Dev Agent** in the real Automations top bar. The authored CUI panel
   rendered. Evidence: `01-panel-form.png`.
2. Opened the contextual Agent entry for the existing Code context
   `devctx-3fcdee8c72eb44a39ae6e3552a94ae23` (project
   `3fcdee8c72eb44a39ae6e3552a94ae23`). Canonical/UI placement:
   - `EntrySurface = code`, label “Code”, requested change “Review proposed
     development changes”, completion conditions [“Review checks pass”] on the same
     task, conversation
     `conversation-3fcdee8c72eb44a39ae6e3552a94ae23-devctx-3fcdee8c72eb44a39ae6e3552a94ae23`
     at `beside-active-project`, beside active work `true`.
   - Shared entry `contextual-agent`, single shared entry `true`, position
     `bottom`, default approved position `true`, separate mandatory bar `false`,
     icon `sparkles` at `left`, prompt in `middle`.
   - Shared composer controls: plus (button, leading), Aa (toggle, leading), emoji
     (button, leading), permission-level (select, trailing), action-stack
     (stack, trailing); conversation settings in `conversation-options`.
   - Context targets (2): project
     `3fcdee8c72eb44a39ae6e3552a94ae23@1` plus selected source file
     `Program.cs@draft-r1`; source link retained
     `project:3fcdee8c72eb44a39ae6e3552a94ae23@1|files:file:181103b5d0dc40ea9678c91c97da5e1b@draft-r1`.
   Evidence: `02-code-placement-fields.png`, `dev.development-context.json`.
3. Set the shared composer permission level to `allow-actions`. Audit
   `development_context.agent_permission_selected`.
   Evidence: `04-permission-allow-actions.png`.
4. Added six explicit context targets of each required kind: page
   `page-1` “Synthetic editor page”@`rev-1`, component `comp-1` “Synthetic
   button component”@`rev-1`, range `range-1` “Synthetic line range”@`rev-1`,
   scene-object `obj-1` “Synthetic scene object”@`rev-1`, machine `machine-1`
   “Synthetic machine”@`rev-1` and model `model-1` “Synthetic model”@`rev-1`.
   Canonical retained all six refs (plus project and source-file);
   audit `development_context.agent_context_added`.
   Evidence: `05-targets-added.png`.
5. Clicked **Open in Spaces**. Canonical `openedInSpaces = true`; message
   “Open in Spaces expanded the existing conversation
   `conversation-3fcdee8c72eb44a39ae6e3552a94ae23-devctx-3fcdee8c72eb44a39ae6e3552a94ae23`
   for task `devctx-3fcdee8c72eb44a39ae6e3552a94ae23` without creating an
   unrelated task; source link … remains retained.” UI reported expanded existing
   conversation `true`, created unrelated task `false`, source link retained
   `true`. Audit `development_context.opened_in_spaces`.
   Evidence: `06-open-in-spaces.png`.
6. Clicked **Open design inputs** on the same shared Agent surface. Canonical/UI
   showed Visual Planning: mode `Visual Planning`, selected proposal `proposal-ui-1`
   “Dashboard layout”@`rev-1`, selected `true`, available from design view
   `true`, source `visual-planning` (R-0010 retained data); In-Depth Plan:
   specification `spec-ui-1`@`rev-1`, implementation plan `plan-ui-1`@`rev-1`,
   specification beside implementation plan `true`; Ping Pong source
   `design-source-1` “Design source: sidebar dashboard sketch with 12-column
   grid”@`rev-1` retained `true`, origin user-supplied; accepted design
   `design-1`@`rev-1`; implementation change `change-1` departs from accepted
   design `true` with requirement “Stat row”, unresolved decision `decision-1`
   resolved “Use 8px stat spacing”, blocked dependent work `false`.
   Evidence: `03-design-inputs.png`.
7. Started triple contexts on the same project to check shared placement for the
   other entry surfaces:
   - `dev-ctx-sites` / `sites`: started (`development_context.started`);
     opened entry showed Sites (sites), same shared entry `contextual-agent`,
     bottom/default approved, sparkles-left/prompt-middle, shared controls,
     ask permission, conversation beside active work, targets project + source
     file (2). Evidence: `07-sites-placement.png`.
   - `dev-ctx-stacks` / `stacks`: started and opened; placement showed Stacks
     (stacks) with the same shared entry properties and targets.
     Evidence: `08-stacks-placement.png`.
   - `dev-ctx-build` / `build-start`: started and opened; placement showed
     Build start (build-start) with the same shared entry properties and
     targets. Evidence: `09-build-start-placement.png`.
8. Data exact-action approval boundary with general write authority `true`:
   - Checked action `update-row` on target
     `data/table/orders/row-1`@`rev-1`, payload `status=approved`, no approval:
     canonical/UI state `awaiting-approval`, allowed `false`, reason
     `exact-action-approval-required`, message “Data requires exact-action
     approval … even though the Agent has general write authority.” Audit
     `development_agent_write.data_checked`.
     Evidence: `10-data-awaiting-approval.png`.
   - Supplied approval `approval-1` matching action/target/revision but payload
     `status=draft`: state `approval-mismatch`, allowed `false`, reason
     `exact-action-approval-mismatch`. Audit
     `development_agent_write.data_checked`.
     Evidence: `11-data-approval-mismatch.png`.
   - Supplied approval `approval-1` with payload `status=approved` (matching
     action, target, payload and revision): state `approved`, allowed `true`,
     reason `none`, message “Exact-action approval approval-1 matched action
     'update-row', target data/table/orders/row-1@rev-1 and payload; Data write
     allowed while general write authority alone remains insufficient.” Audit
     `development_agent_write.data_checked`.
     Evidence: `12-data-approved.png`.
9. Stacks root and Freeze boundaries with general write authority `true`:
   - Action `write-file`, target `apps/web/src/App.tsx`@`rev-1`, root
     `apps/web`, Freeze boundaries `apps/web/vendor`, `apps/web/generated`:
     canonical/UI state `allowed`, `withinRoot = true`, `hitsFreezeBoundary =
     false`, `rootBoundaryEnforced = true`, `freezeBoundaryEnforced = true`,
     `allowed = true`. Audit
     `development_agent_write.stack_checked`.
     Evidence: `13-stacks-allowed.png`.
   - Target `other/src/File.tsx` outside root: state `denied-outside-root`,
     `withinRoot = false`, `allowed = false`, reason `stacks-root-boundary`,
     root boundary retained despite general write authority. Audit
     `development_agent_write.stack_checked`.
     Evidence: `14-stacks-outside-root.png`.
   - Target `apps/web/vendor/lib.ts` on Freeze boundary: state
     `denied-frozen-boundary`, `hitsFreezeBoundary = true`, `allowed = false`,
     reason `stacks-freeze-boundary`, Freeze boundary retained despite general
     write authority. Audit `development_agent_write.stack_checked`.
     Evidence: `15-stacks-freeze-boundary.png`.

## Notes

- All records are synthetic; the disposable profile reused the existing
  ReviewProj project and its R-0010 design inputs as the shared-Agent design /
  specification / scaffold inputs.
- Audit contains all actions with hashes in `audit-actions.txt`; no real Data row
  or stack file was written.
