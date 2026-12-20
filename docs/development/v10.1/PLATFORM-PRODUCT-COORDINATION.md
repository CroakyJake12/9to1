# Platform–Product engineering coordination (V10.1)

**Recorded:** 2026-12-20  
**Platform Engineering Lead:** `platform-engineering` (operator session `deepseek`, branch `v10.1-shared-foundations`)  
**Product Engineering Lead:** `product-engineering` (second dedicated DeepSeek worker; register worktree/branch/sender on first contact)  
**Compute Infrastructure Lead:** `gemini-compute` (Gemini 4 Neon; Thunder/Basalt/Dulche/GPU/deployment/compute research)  
**ALORA:** reserved for Jacob's coursework; excluded from platform/product assignments.

## Persistent coordination source

- Live register: `~/.local/state/9to1/coordination/surface-defect-register.json` (locked, atomic writes)
- CLI: `python3 tools/v10.1/worker_coordination.py`
- Durable snapshot: `docs/development/v10.1/SURFACE-DEFECT-REGISTER.json` / `.md`
- Operator guide: `docs/development/v10.1/WORKER-COORDINATION.md`

The register includes workers, surfaces, defects, notifications, requests, contracts and questions. Request/contract statuses are `REQUESTED`, `ACKNOWLEDGED`, `IN_PROGRESS`, `CONTRACT_READY`, `IMPLEMENTED`, `READY_FOR_INTEGRATION`, `INTEGRATED`, `VERIFIED`, `BLOCKED`, `REOPENED`.

## Initial handoff state

| ID | Kind | Owner | Status | Summary |
| --- | --- | --- | --- | --- |
| `C-0001` | agreed-contract | platform-engineering | VERIFIED | Files canonical sharing/search interface (`IFilesCanonicalSharing.EnsureItemAsync`, `V10FoundationService` search/resolve/grant/revoke, shared-CUI `files-v10-access`). |
| `R-0001` | product-integration-request | product-engineering | READY_FOR_INTEGRATION | Files document sharing + canonical search product acceptance; platform commit `03f568cd6`, functional tests 3/3, headless CUI pass; actual product UI/visual acceptance still owned by Product Lead. |
| `C-0002` | interface-proposal | platform-engineering | CONTRACT_READY | Action Log and Assumptions Bank typed review-workspace contracts in `NineToOne.V10.Contracts` (`IActionLogService`, `IAssumptionBankService`, review views/drawers). |
| `R-0002` | product-integration-request | product-engineering | REQUESTED | Integrate verified foundations `V10-REQ-00495`–`V10-REQ-00501` into production shared CUI/9UI review workspaces; report missing foundation capabilities as requests. |
| `Q-0001` | outstanding question | product-engineering | OPEN | Register Product Lead worktree/branch/sender and confirm canonical owner id `product-engineering`. |
| `Q-0002` | outstanding question | product-engineering | OPEN | Confirm Product Lead owns product UI/visual acceptance for Files sharing/search/lifecycle and Action Log/Assumptions Bank now that ALORA is reserved for coursework. |

Surface `intel.review-workspaces` is recorded as `awaiting_ui_ux_acceptance`, owned by `product-engineering`, with requirements `V10-REQ-00495`–`V10-REQ-00501` and platform verification `v10 verify 82/82` (`b72a78c7a`).

## Ownership boundary

- **Platform Lead** owns shared architecture, canonical services, typed contracts, persistence/sync/recovery, identity/permissions/security, transactions/history/undo, interoperability, search/indexing/resources, automation/execution infrastructure, platform integrations, lifecycle, performance/reliability, V10.1 parity, automated integration/regression tests.
- **Product Lead** owns production applications, shared visual components, layout, interaction design, UX and product acceptance; consumes platform contracts and reports product defects or missing foundation capabilities as coordination requests.
- **Compute Lead** owns Thunder, Basalt, Dulche, GPU drivers, model deployment and compute research; platform/product consume documented compute interfaces and do not touch the compute lane directly.
- **ALORA** is reserved for Jacob's personal coursework. No ALORA tasks, load/unload/restart/reconfigure or acceptance assignments are issued by platform/product workers.

## Recovery and discipline

- Every request has a stable ID, owner, priority, status, dependencies, commits/worktrees and verification/integration/acceptance fields with history.
- If an interface is unsuitable, record the architectural issue in the contract/request and propose an alternative; do not silently overwrite another worker's changes.
- Publish breaking changes with migration guidance before integration.
- Keep work in authorised isolated branches/worktrees; integrate through a coherent revision both workers can test.
- Continue independent unblocked foundation work while product/compute dependencies are outstanding.
