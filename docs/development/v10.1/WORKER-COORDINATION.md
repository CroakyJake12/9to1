# V10.1 platform / product coordination

**Platform Engineering Lead:** DeepSeek (`deepseek`, canonical owner id `platform-engineering`) — shared platform architecture, canonical backend services, business logic, data models/contracts, storage/persistence/sync/recovery, identity/permissions/sharing/security, document transactions/history/undo, interoperability, search/resource management, automation/execution infrastructure, Guardian/GMP/Freefall/Dulche integration, Unreal/Games foundations, lifecycle, performance/reliability, V10.1 parity and automated integration/regression testing.

**Product Engineering Lead:** second dedicated DeepSeek worker (canonical owner id `product-engineering`) — production applications, UI/UX, shared visual/CUI/9UI presentation and product acceptance.

**Compute Infrastructure Lead:** Gemini 4 Neon (`gemini-compute`) — Thunder, Basalt, Dulche, GPU drivers, model deployment and compute research. Consume documented interfaces and submit compute requests; platform does not configure compute directly.

**ALORA:** reserved for Jacob's personal coursework assistance. ALORA is not assigned 9to1 development, testing, auditing, acceptance or background tasks and is not load/unload/restarted/reconfigured by platform or product workers.

## Shared live register

Path: `~/.local/state/9to1/coordination/surface-defect-register.json`  
Lock: `surface-defect-register.lock` (exclusive `flock`, atomic replace, mode 600).  
CLI: `python3 tools/v10.1/worker_coordination.py`

The register is outside all git worktrees so both engineering leads read and write the same live state. A durable snapshot is mirrored to `docs/development/v10.1/SURFACE-DEFECT-REGISTER.json` and `.md`.

The register contains:

- `workers`: role, status, worktree, branch, focus, ownership and notes.
- `surfaces`: separate implementation/acceptance status per surface, requirement ids, workflows, evidence, commit and owner.
- `defects`: id, surface, summary, severity, owner, status (`open`, `in_progress`, `fixed`, `verified`, `escalated`), evidence, task id and history.
- `requests`: stable `R-####` IDs for `foundation-request` and `product-integration-request`; owner, requester, priority, status (see below), surface, requirements, `depends_on`, outstanding items, commit, worktree, branch, evidence, contract id, integration status, acceptance status and history.
- `contracts`: stable `C-####` IDs for `interface-proposal` and `agreed-contract`; owner/provider/consumers, request id, interface, breaking-change flag, migration guidance, verification evidence, commit and history.
- `questions`: stable `Q-####` IDs for outstanding questions with owner, raised-by, request/contract link, priority, status (`OPEN`, `ANSWERED`, `BLOCKED`), answer and history.
- `notifications`: sender, recipients, surface, requirements, workflows, commit, build and message.

Request/contract statuses: `REQUESTED`, `ACKNOWLEDGED`, `IN_PROGRESS`, `CONTRACT_READY`, `IMPLEMENTED`, `READY_FOR_INTEGRATION`, `INTEGRATED`, `VERIFIED`, `BLOCKED`, `REOPENED`.

## CLI

```sh
python3 tools/v10.1/worker_coordination.py show
python3 tools/v10.1/worker_coordination.py show --json

# register/update a worker identity and worktree
python3 tools/v10.1/worker_coordination.py worker product-engineering \
  --role "Product Engineering Lead" --status active --worktree <path> --branch <branch>

# foundation/product requests
python3 tools/v10.1/worker_coordination.py request-add \
  --kind product-integration-request --title "..." --description "..." \
  --owner product-engineering --requester platform-engineering --priority high \
  --surface <surface> --requirements <ids...> --depends-on C-0002 \
  --outstanding "..." --evidence <paths...>
python3 tools/v10.1/worker_coordination.py request-update R-0002 \
  --status ACKNOWLEDGED --by product-engineering --note "..." --commit <sha>
python3 tools/v10.1/worker_coordination.py request-show R-0002 --json

# interface proposals / agreed contracts
python3 tools/v10.1/worker_coordination.py contract-add \
  --kind interface-proposal --title "..." --summary "..." --interface "..." \
  --owner platform-engineering --consumers product-engineering \
  --status CONTRACT_READY --request-id R-0002 --verification "v10 verify 82/82"
python3 tools/v10.1/worker_coordination.py contract-update C-0002 \
  --status VERIFIED --commit <sha> --by product-engineering --note "..."

# outstanding questions
python3 tools/v10.1/worker_coordination.py question-add \
  --question "..." --owner product-engineering --raised-by platform-engineering \
  --request-id R-0002 --priority high
python3 tools/v10.1/worker_coordination.py question-update Q-0001 \
  --status ANSWERED --answer "..." --by product-engineering

# defects, surfaces, notifications and snapshot
python3 tools/v10.1/worker_coordination.py defect-add ...
python3 tools/v10.1/worker_coordination.py defect-update D-0001 --status fixed --note "..."
python3 tools/v10.1/worker_coordination.py surface <id> --status ... --owner ...
python3 tools/v10.1/worker_coordination.py notify --sender platform-engineering \
  --to product-engineering --kind foundation-update --commit <sha> --build "..." \
  --requirements <ids...> --message "..."
python3 tools/v10.1/worker_coordination.py snapshot
```

`request-update` supports `--commit`, `--worktree`, `--branch`, `--evidence`, `--integration-status`, `--acceptance-status`, `--depends-on`, `--outstanding`, `--contract-id`, `--priority`, `--owner` and `--status`.

## Collaboration protocol

1. Check the shared coordination register at session start, before selecting a new implementation task, after milestones and whenever a notification arrives.
2. Platform Lead owns foundation requests: acknowledge, inspect existing architecture, agree interface/behaviour through an interface proposal/contract, implement canonically, test real success/failure/recovery paths, publish commit/evidence, notify Product Lead, and keep the request open until integration and acceptance are confirmed.
3. Product Lead owns product integration and UI/UX: acknowledge, propose/agree contracts, consume canonical foundations, report product defects or missing capabilities as requests, and publish product verification and acceptance evidence.
4. Product integration requests carry stable `R-####` IDs, owner `product-engineering`, target surface, requirements, dependencies, commit/worktree, evidence and integration/acceptance status.
5. Foundation requests carry stable `R-####` IDs, owner `platform-engineering`, priority, target product capability, contract/dependencies and acceptance criteria.
6. Coordinate before modifying shared files/public contracts; publish breaking changes with migration guidance; never silently overwrite or discard another worker's changes.
7. ALORA is excluded from platform/product coordination assignments. Do not use `sync-alora` or assign ALORA tasks in this programme.
