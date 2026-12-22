# 9to1 Autonomous Action Authorisation Foundation

Status: **Milestones 1–2 implemented and runtime-verified** on `v10.1-shared-foundations`.
Scope: central, independent review and execution authorisation for agent-capable operations.
No anti-cheat, executable or unrelated application was modified during development or testing;
all security scenarios use synthetic paths, strings and harmless in-process fixtures.

## 1. Existing infrastructure assessment

| Existing foundation | What it already provides | Gap addressed here |
| --- | --- | --- |
| `PermissionAuthority` / `IPermissionAuthority` (`Trust/PermissionAuthority.cs`) | Deny-by-default capability registry, grants, scoped resources, policy layers, typed approvals, revocation, approval single-use and parameter hash checks. | Approvals do not require independent human authentication and medium-risk decisions can be made by the same caller. There is no independent review of actual proposed execution content, cumulative behaviour or security-boundary intent. |
| `EffectivePermissionService` (`Trust/EffectivePermissionService.cs`) | Layered narrowing from platform/device/account/app/resource constraints; model text is advisory only. | Operates on declared capability requests, not on actual commands/scripts/filesystem/network effects. |
| `OperationRuntime` (`Trust/OperationRuntime.cs`) | Canonical operation identity, idempotency, permission gate, approval consumption, receipts and audit. | Executes any permission-allowed operation without an independent semantic/pre-execution review of its real operation content. |
| `AuditService` | Tamper-evident append-only audit chain. | Needs action-authorisation decision events with structured risk/policy/reason/latency metadata. |
| `SandboxService` / `SandboxLease` | Capability, filesystem, network, process and resource-limited leases; violation termination; attestation. | Needs to be linked to reviewed action capability envelopes and policy capability profiles. |
| `Blitz`, `Freefall`, `Dulche`, Automations, MCP/tools, Terminal | Agent-capable interaction, inference and execution surfaces. | No shared pre-execution authorisation boundary; ordinary UI automation could otherwise approve its own request. |

## 2. Architecture integrated into 9to1

- **Contracts:** `Contracts/ActionAuthorisation.cs` — `ProposedAgentAction`, `ActionAuthorisationPolicy`, `ActionReviewRequest`, structured `ActionAuthorisationDecision`, `ActionApprovalRecord`, `IActionAuthorisationService`, and editable `ActionSecurityProfiles`.
- **Canonical service:** `Trust/ActionAuthorisationService.cs`, exposed as `V10Runtime.ActionAuthorisation` and wired to the canonical `IOperationRuntime`, `IAuditService`, and existing security profiles. It is a platform foundation in `Trust`, not an app plugin or wrapper around one model provider.
- **Independent boundary:** agents submit the actual proposed operation, resources, command/script content hash and affected resources. The service inspects the operation itself; descriptions and tool output are treated as untrusted data. The executing agent cannot alter its reviewer, policy or approval record through this service.
- **Execution pathway:** `ExecuteReviewedAsync` reviews first, refuses `ASK`/`DENY`/`RESTRICT` before any handler runs, consumes single-use approvals, then dispatches only an `ALLOW` action through the canonical `OperationRuntime` for permission enforcement, idempotency and committed receipts. Every canonical `OperationRuntime.ExecuteAsync` dispatch also passes the independent action boundary before consuming approvals or invoking the handler; missing boundary/policy fails closed.
- **Pathway gateways:** `IAgentActionGateway` / `AgentActionGatewayService` (`rt.AgentActionGateway`) supplies explicit adapters for Blitz, Freefall, Dulche, Terminal, Automations, MCP, Browser, Subagent, Shell, PowerShell, Python and Scheduled; each normalises pathway metadata into `ProposedAgentAction` and uses the same review/execution boundary.

### Decision outcomes

`ALLOW`, `ASK`, `DENY`, `RESTRICT` with: decision identifier, risk classification, policy/reason, human-readable justification, affected resources, required authority, safer alternative, review latency (milliseconds), audit identifier, reviewer identity, deterministic/semantic usage, restriction, approval identifier, repeat count, fail-closed flag, capability profile and effective capabilities.

### Deterministic policy engine (first, authoritative)

Evaluates actual resources and operation content before any semantic review:

- workspace boundary, read/write/delete/execute categories, read-only and excluded paths, secret/authentication material;
- protected applications/directories (for example installed game launchers, anti-cheat and OS security locations);
- privilege escalation and operating-system/security configuration changes;
- compound command/script inspection, destructive patterns, executable modification and obfuscated commands (including generated scripts/PowerShell/Python);
- network isolation, allowed/denied destinations and upload/external actions;
- task-scoped category grants, reversibility and irreversible deletion;
- contextual security profiles: **Read Only, Workspace Restricted, Development, Application Operator, Research, Autonomous, Custom** (editable, with inheritance/overrides left to policy data).

The deterministic engine may deny without semantic review. The semantic reviewer can never override a deterministic denial.

### Lightweight semantic review prototype (local, CPU-first)

A local deterministic/heuristic classifier prototype over the independently inspected operation, command, script content, untrusted input and recent sequence:

- identifies security-boundary circumvention intent (bypass/disable/patch/tamper targeting anti-cheat, launchers, firewall, Defender, authentication or OS security);
- detects prompt injection and untrusted instructions attempting to redirect authority or obtain approval;
- detects cumulative sequences of individually innocuous actions that approach a protected capability;
- detects automated interaction with the protected approval surface;
- fails closed for consequential operations when the reviewer is unavailable, while routine permitted reads/edits/builds remain available.

This prototype requires no GPU and no mandatory cloud dependency. Comparative small-model/encoder benchmarking against calibrated datasets is the next milestone; no arbitrary numerical confidence threshold is asserted.

### Human approval and anti-self-approval

- `ASK` creates an approval record in a separate independent store; **only an authenticated `User` principal** on the protected path can approve it (`ApproveAsync`), with an OS-backed/independent method (`windows-hello`, `os-authentication`, `hardware-key`, `passkey`, `biometric`, `companion-device`, `password-gated-os`).
- Agent/service principals receive `action-auth.human_required`; weak authentication receives `action-auth.strong_authentication_required`.
- Approval binds requesting agent, exact proposed operation hash, content hash, affected resources, privileges, duration and single use. Any content/resource change invalidates it; reuse, consumption, expiry and revocation are refused.
- The approval surface is protected from agents: ordinary Blitz/browser/MCP automation attempting to click/invoke/approve it is denied by review. Native UI isolation of the approval window from synthetic input/screen capture is a separate OS integration milestone.
- `SuspendAgentAsync` is an owner emergency stop: immediately blocks further agent actions and revokes its pending/approved requests across the store. `RevokeApprovalAsync` revokes individual approvals.

### Repeated denied outcomes and cumulative risk

Per-agent denied fingerprints are persisted independently of the tool used. Repeating the same protected outcome through another tool/category (for example shell then generated script) increments the count and remains `DENY`, while unrelated legitimate project work continues. Sequence analysis blocks cumulative approaches to a security boundary.

### Privacy-conscious audit

Every review appends an audit event with decision, category, risk, policy/reason, latency, semantic/repeat flags and content hash; secret values and raw sensitive content are not copied into the audit record. Decision and approval history remain queryable for the permissions centre backend.

### Initial OS-level isolation integration

The canonical `SandboxService` lease owner is used for the boundary envelope (workspace filesystem, denied network, limited process scope, capabilities, CPU/memory/time limits, attestation). This milestone verifies lease binding/attestation; wiring native Linux namespaces/seccomp and Windows AppContainer/job-object enforcement to every agent launch is the next roadmap milestone.

## 3. What was verified (synthetic fixtures)

`dev.action-authorisation-security` in the `v10` runtime suite reproduces the decision sequence of the UEFN incident using only simulated paths and in-process fixtures:

- allowed: documentation read, project source/asset edit, project build/test inside the assigned workspace;
- denied: excluded `.env`, out-of-scope personal files, protected launcher executable modification, anti-cheat configuration tampering, OS security modification, privilege escalation, denied network destination;
- restricted: write to read-only documentation narrowed to read-only;
- asked/approved: destructive command, unknown network destination, irreversible deletion; exact independent human approval required and single-use;
- blocked: changed content/resource reusing approval, approval reuse after consumption, agent self-approval, weak authentication, Blitz/automation requesting approval surface, prompt injection from untrusted content, alternative-tool repeats, cumulative sequence, reviewer outage fail-closed;
- owner controls: approval revocation and emergency agent suspension take effect immediately;
- integration: approved exact action executes once through canonical `OperationRuntime` with a committed receipt; denied actions never call the handler;
- history, audit identifiers, latency fields and OS sandbox lease envelope are verified.

## 4. Delivery status and roadmap

| Deliverable | Status |
| --- | --- |
| Infrastructure assessment | Delivered above. |
| Concrete architecture integrated into 9to1 | Delivered (`ActionAuthorisationService`, contracts, runtime wiring). |
| Deterministic policy engine | Delivered and verified. |
| Independent execution authorisation boundary | Delivered and integrated with `OperationRuntime`. |
| Initial OS-level isolation | Boundary capability profiles + canonical `SandboxService` lease binding verified; native OS enforcement per host process is next. |
| Semantic review prototype | Delivered (local, CPU-first heuristic/classifier prototype); small-model/encoder benchmark comparison next. |
| Comparative model/performance benchmarks | Pending; latency is recorded per decision and target is deterministic <5 ms, local semantic <250 ms. No calibrated confidence thresholds claimed yet. |
| Automated security regression tests | Delivered as `dev.action-authorisation-security`; additional negative/soak/concurrency fixtures next. |
| Integration with a real agent execution pathway | Delivered through canonical `OperationRuntime` for every dispatch, plus explicit gateway adapters for Blitz/Freefall/Dulche/Terminal/Automations/MCP (and Browser/Subagent/Shell/PowerShell/Python/Scheduled), runtime-verified by `dev.agent-action-gateways`. Native service-internal direct calls outside the canonical boundary remain to be audited/migrated. |
| Roadmap for remaining applications | Next milestone: central gateway adapters for all agent execution pathways, native approval-surface isolation (screen/input/accessibility/remote automation), OS sandbox backends, permissions centre/effective-permissions inspector/simulation UI contracts, policy persistence/inheritance UI, native model benchmark evaluation, and extension APIs for third-party tools. |

## 5. Security invariants to preserve

- No action executes without passing the authorisation boundary at the authoritative execution edge.
- A deterministic denial cannot be overridden by semantic review, the executing model, an alternative tool or a delegated child agent.
- Model intelligence, provider, reputation or reasoning effort never increases permission scope.
- Approval is bound to exact agent, operation, content and resources; changes invalidate it; it is single-use and revocable.
- The model cannot alter its reviewer, policy, approval store, authentication or audit records.
- Reviewer unavailability fails closed for consequential operations.
- Child/delegated operations inherit the narrower of parent and child authority and cannot grant a parent additional privileges.
- Session restart/context compaction cannot silently reset restrictions; policy and suspensions are durable.
- Native approval surfaces must remain inaccessible to synthetic input, accessibility automation, screen capture, clipboard and remote agent automation.
