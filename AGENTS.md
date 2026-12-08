# 9to1 — Rules and Principles for Agents

## 1. Scope and authority

These rules apply to all 9to1 applications, services, libraries, runtimes, platforms and development agents. They apply to new work and to changes to existing work.

- MUST means a mandatory rule. MUST NOT means a prohibition.
- SHOULD means a recommended action. MAY means a permitted action.
- The owner is the person who controls the product requirements.
- A shared component is one maintained implementation that multiple applications can use.
- A canonical owner is the component or service that controls a capability or its data.

1. Read these rules before you start work and after each recovery or handoff.
2. Read the current owner instructions, product specification, relevant Atlas design and applicable local instructions before you change the product.
3. Use the latest owner-approved requirements for each affected feature. Use earlier approved requirements only if newer requirements do not replace them. Do not treat a proposal, draft or prototype as an approved requirement without evidence of approval.
4. On the development PC, consult the latest V7 working draft at `docs/specification/9to1 Spec (Latest v7 Draft).md` if it is available. Confirm its status and the current Atlas with the owner-approved source register or handoff. This file path is not a permanent version pin.
5. Keep a record of the specification version, Atlas revision, requirement IDs and user flow for the task. If the sources disagree, use the latest applicable owner decision. If you cannot resolve a material conflict, record the conflict and ask the owner for a decision. Continue independent work.
6. Do not let a historical schedule, worker assignment or proposal override current instructions. Do not change these rules to avoid a requirement.
7. Local instructions MAY add rules for a subsystem. They MUST NOT remove ecosystem rules. Keep approved third-party requirements, licences and notices.

Previous source registers: [V6 Agent and Atlas v5.2](docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/README.md), [November 22 specification and Atlas v4](docs/specification/owner-references/2026-11-22-atlas-v4/README.md). Use these as applicable historical sources, not as an automatic current baseline.

## 2. One ecosystem

**Principle: Build a capability for 9to1, not for one 9to1 application.**

1. Before you add a capability, find its canonical owner and examine its existing consumers.
2. If a shared component exists, use it. If the component does not meet the requirement, extend or correct it at its source. Do not make a second implementation in an application.
3. If two or more applications need a new capability, put the common implementation in a shared component or service. Keep only the application-specific logic in each application.
4. Use parameters, context, registered actions, adapters and extension points to adapt a shared component. Do not copy or fork it for a different application.
5. Use one canonical owner for each type of data and state. Use its supported interfaces for reading, writing, validation, permissions and persistence. Do not create parallel stores for the same authoritative data.
6. Use the same capability in embedded and standalone applications. Do not make an alternative implementation for a hosted, native, mobile or web surface. Use platform adapters where necessary.
7. Keep stable identities, existing compatible functionality and user data during a change. Do not remove a capability because a prototype does not show it.
8. Correct defects at the canonical source. Test the other consumers that the change can affect. Do not add a local patch to hide a defect in a shared component.
9. Maintain a shared component register. Record the canonical owner, source path, interface, consumers, configuration, test coverage and known duplicate implementations. Use actual repository evidence. Mark proposed or unverified components as such.
10. If a shared component cannot meet a requirement, record the technical cause and proposed correction. Do not silently create a substitute. Get owner approval before you introduce an independent implementation. Record its scope, reason, owner and removal conditions.

## 3. Mandatory platform foundations

### 3.1 CUI — all 9to1 interfaces

1. Use CUI for all 9to1-owned user interfaces. This includes Haven, applications, settings, dialogs, editors, generated interfaces, embedded panels and 9to1-authored game interfaces.
2. Use the canonical CUI controls, layout system, theme tokens, typography, icons, interaction rules and accessibility support. Do not create application-specific replacements for standard controls.
3. Use the current approved design tokens and typography. Use Montserrat while the approved design requires it. Do not hardcode alternative colours, fonts, dimensions or interaction rules when a shared token or control is available.
4. Use the same CUI component names, properties, events and layout behaviour in all CUI authoring surfaces. Do not introduce a second UI language for Games or Build.
5. Use the same CUI visual editor for Build, Games HUDs and menus, and all other CUI authoring surfaces. Use the same canvas, component tree, property inspector, source editor integration, selection, undo and preview infrastructure.
6. Support nested containers, including stacks inside a Canvas. Preserve the approved relative positioning, overlap behaviour, and minimum and maximum spacing rules. Use the canonical CUI layout engine in the editor and runtime.
7. Keep native controls and approved donor technologies behind their existing adapters. Use CUI for the 9to1-owned interface around external content, OS-owned controls and specialised rendering surfaces. Do not replace necessary rendering engines with CUI controls.

### 3.2 Dulche — all AI inference

1. Send all 9to1 AI inference requests through the canonical Dulche interface. This includes chat, agents, embedded AI, coding, image generation, vision, voice, classification, embeddings and other inference tasks that the product supports.
2. Use Dulche for local, remote and provider-hosted inference. Put provider integrations behind canonical Dulche adapters. Do not call a model backend or provider directly from an application to bypass Dulche.
3. Use the same canonical model registry, model profiles, configuration schema, validation, provider settings, context settings, reasoning controls, model selection and applicable execution policies across all applications.
4. Resolve defaults and permitted request-specific settings through Dulche. Applications MAY pass context, task requirements or explicit user-selected overrides through the supported interface. Do not make a second model settings store or silently replace the user's selected model or settings.
5. Reuse the shared Model Picker, Assistant Picker, model profiles, composer and applicable Spaces components. Use the same definitions and behaviour for equivalent controls.
6. Use canonical runtime ownership, scheduling, cancellation, health, accounting and failure reporting. Do not start a second inference service as a side effect of an application or development task.
7. Do not claim that a model, backend or configuration works if you have only verified discovery or one small operation. Test the actual model, runtime, device placement and required operation. Preserve the exact identities and evidence.

### 3.3 Haven — application hosting

1. Use Haven for hosted application navigation, tabs, windows, account controls, model picker placement, notifications and other shell functions. Do not draw a second shell inside a hosted application.
2. Use the canonical route and state owner for embedded and standalone views. Preserve application identities, routes, session state and user preferences.
3. Use existing integration interfaces for platform and donor functionality. Keep specialised application logic separate from shell logic.

### 3.4 Shared compute and platform services

1. Use the canonical compute interfaces for device discovery, capability checks, allocation, workload execution, monitoring and recovery where applicable. Do not introduce independent device schedulers or competing thermal controls.
2. Preserve stable physical device identities, memory limits, runtime ownership, thermal limits and owner-approved hardware compatibility paths. Read [GPU requirements](eng/dulche/vendor/volta-forever/SPEC.md) and the [implementation record](docs/development/gpu-connections-20261128.md) before you change these paths. Apply newer owner-approved decisions where they explicitly replace them.
3. Preserve the Modern Generation and Tesla V100 compatibility modes and maintained Volta Forever source, pins and notices unless the owner approves a change to those requirements. Do not equate native transport work with approval to remove the compatibility path.
4. Use shared services for identity, permissions, settings, files, storage, search, synchronisation, notifications, credentials, integrations, automation and other common functions. Do not create competing sources of truth.
5. If a required shared service does not exist, record the gap. Implement the approved common contract or continue independent work. Do not present a mock or an unsupported fallback as production integration.

## 4. Shared component examples

These examples describe required reuse boundaries when the product requires the capability. They do not claim that every component exists. They do not authorise new product scope. Use the actual canonical source names and paths.

| Family | Examples of shared components and services |
| --- | --- |
| Editors | CUI visual editor, image editor, rich text editor, code editor, Markdown editor, canvas and diagram editor, node editor, timeline editor, audio editor, video editor, animation editor, material editor, table and chart editor, equation editor, theme editor |
| Editor infrastructure | Viewport, selection, hierarchy tree, properties panel, resize and transform controls, snapping, alignment, layers, guides, grids, zoom, pan, undo and redo, clipboard, drag and drop, preview, validation, autosave, recovery |
| AI and Spaces | Universal composer, Model Picker, Assistant Picker, model and assistant profiles, conversation renderer, attachment manager, context controls, tool picker, plan editor, agent manager, task viewer, response actions, voice controls, AI diff viewer, approval controls |
| CUI layout | Container, vertical and horizontal stacks, Grid, Canvas, split container, scroll container, overlays, floating panels, responsive layout, spacing and overlap resolution |
| CUI controls | Buttons, short and long text inputs, dropdowns, selectors, checkboxes, sliders, menus, toolbars, tabs, trees, tables, cards, dialogs, notifications, tooltips, icons, media controls and feedback states |
| Files and assets | File browser, file tree, file and folder pickers, asset browser, import and export, preview, project browser, templates, favourites, version history, sharing, permissions, transfers and conflict resolution |
| Work and Organise | Task cards and editor, checklist, calendar and event editor, reminders, boards, comments, annotations, citations, flashcards, quizzes, contacts, widgets and automation triggers, conditions and actions |
| Develop | Terminal, console, debugger, variable inspector, log viewer, test runner, build manager, Git interface, diff and merge editor, package manager, API explorer, database and query tools, profiler and deployment controls |
| Haven | Shell, address bar, tabs, workspace switcher, application launcher, global search, command palette, account menu, notification centre, window management, settings renderer, device picker and update interface |
| Platform | Dulche inference, model registry and configuration, compute, identity, permissions, storage, file operations, project metadata, collaboration, synchronisation, commands, shortcuts, themes, search, credentials, notifications, logging and recovery |

Example: Games and Build use the same CUI visual editor. Games keeps its specialised 2D and 3D scene tools. The scene tools reuse common viewport, tree, selection and property components where their contracts permit it.

Example: If Games needs image editing, use the shared image editor. Do not implement an image editor in the Games package. Supply the Games asset context and permitted actions to the shared editor.

Example: Spaces, Write, Develop and Create use the same composer where a composer is required. Each application supplies its context and available actions.

## 5. Product quality and user experience

1. Design the interface for the user's task. Do not design the interface around internal implementation structure.
2. Make primary actions visible and easy to find. Use the approved names, icons and interaction patterns. Do not expose internal identifiers, diagnostics or permission mechanisms in ordinary interfaces unless the task requires them.
3. Implement the complete approved user flow. A static preview, placeholder, mock, disabled control or isolated utility is not a completed application feature.
4. Keep all editing views of an artifact consistent. A visual edit MUST update its canonical document state. The source view and preview MUST show that state. Undo and redo MUST operate on the same edit history.
5. Use consistent keyboard, pointer and applicable touch interactions. Preserve focus, selection, context, scrolling and saved state where appropriate. Verify accessibility, responsive layout and supported themes.
6. For visual editors, verify that a new user can add, select, move, configure, delete, save and undo an object without instructions when these actions apply. Test actual interactions, not only screenshots.
7. Preserve the approved interface hierarchy, spacing, typography and visual contrast. Fix a shared design defect in the shared component.
8. Prefer simple, stable and consistent public APIs. Use the approved naming and language requirements. For 9to1-authored Games scripts, use C# and the approved 9to1 API; do not add GDScript as an alternative.
9. Do not reduce quality to increase the number of completed tasks. Do not report progress as product acceptance.

## 6. Development and source ownership

1. Check the repository, branch, revision, working tree, assigned paths and active owners before you edit. On the PC, use `/home/jacob/Documents/GitHub/9to1` as the integration checkout unless the current owner instruction specifies another location.
2. Use the assigned branch and isolated worktree for parallel work. Keep one active write owner for an overlapping path. Keep one active owner for shared shell and theme changes.
3. Preserve user edits, documents, sessions, profiles, credentials, source history, uncommitted work and test evidence. Stage only files that you own. Do not reset, clean, overwrite or delete unrelated work.
4. Read the actual implementation before you change it. Trace the user action to the owning service and persisted state. Correct the cause of a defect, not only its visible symptom.
5. Make coherent changes that meet the requirement. Review every changed line and its surrounding section. Do not add unrelated changes to a commit.
6. Maintain upstream provenance, licences, required notices and source pins. Keep approved donor code and platform adapters behind their established interfaces. Make a reproducible source correction instead of a local binary patch.
7. Use the existing supported tools, services and workflows. Do not create a replacement project, supervisor or runtime to hide a missing dependency, failed connection or blocked task.
8. Record the requirement, affected capability, exact revision and evidence in the [feature inventory](docs/development/refactor-2026-11-18/feature-inventory.md) or its approved successor.
9. Make reasonable, reversible decisions within the assigned scope. Get owner approval before destructive, irreversible or consequential changes outside that scope. Do not change user data, security policies, access limits or production runtime settings without authorisation.

## 7. Build, test and release

1. Follow the [development workflow](docs/development/workflow.md) and [native preview procedure](docs/development/live-preview.md). Keep the approved SDK lock, memory floor, disk reserve, immutable runtime approval and managed profile safeguards.
2. On the PC, use the existing serial SDK lock and `eng/development/guarded_lowmem_build.py` for builds and owning tests. Keep the command, exit status, raw result and guard receipt. Preserve resident workloads. Do not start or reconfigure inference as a development side effect.
3. Run a focused build or owning test after each coherent change. Compare unexplained failures with a suitable baseline. Keep failed results as evidence.
4. Test new and changed behaviour in the real application when possible. Test ordinary use, invalid input, failure, cancellation, persistence and recovery where applicable. Test all affected consumers of a shared component.
5. Verify the supported platform and architecture for each acceptance claim. A Linux result does not establish Windows ARM support. A headless test does not establish native interface usability.
6. Use the normal live-preview procedure. Preserve the original profile. Respect the application's close decision. Use the documented recovery procedure after a failed exit. Do not restart or replace the user's running application without the required approval.
7. Record the exact source revision, runtime revision, environment, test command and observed result. Separate automated tests, native observations, owner reports, failures and checks not yet run.
8. Do not claim release readiness when required acceptance checks remain open. A build result, screenshot, successful import or passing kernel test is not full product acceptance.
9. Follow current, authorised resource and usage limits. At the standing observed development allowance of 10%, checkpoint and refresh the testing copy through its managed lifecycle. At 5%, stop development and preserve the handoff. Use actual allowance measurements, not elapsed time or token estimates. Apply stricter current authorised cutoffs where required.
10. Preserve a rollback path. Verify the exact candidate revision and any published revision. Do not publish an unverified build or claim that a push or deployment succeeded without evidence.

## 8. Coordination, recovery and autonomy

1. Work towards the owner's objective. Prioritise verified implementation over repeated status checks and reports. Do not require the owner to supervise routine decisions.
2. Assign workers exact paths, requirements, user flows, acceptance conditions and focused checks. Use the supported worker interface and actual tested runtime handoff. Respect worker identity, health, context and concurrency limits.
3. Review worker results independently before integration. Resolve ownership conflicts before workers edit overlapping files. Keep separate implementation and independent acceptance evidence.
4. If a method fails, identify the cause. Try an alternative method that addresses the cause. Do not repeat the same failed method without a relevant change.
5. Distinguish a missing tool, insufficient permission, runtime failure, resource limit and technical incompatibility. Record an exact blocker. Continue independent work when possible.
6. Do not bypass access controls or resource safeguards to resolve a blocker. Do not stop an unowned workload. Do not expose credentials in code, logs, tickets or handoffs.
7. Keep the action log, ownership record, working revision, dirty paths, test evidence and next action current. Preserve worker message history and recovery assets in authorised persistent storage.
8. After a restart, verify the actual repository, environment, process identity and supported execution path before you resume. Do not infer liveness from a saved label, process ID or old checkpoint.
9. At each handoff, identify the receiving worker or coordinator, revision, claimed paths, last verified result, outstanding checks and blockers. Confirm that the receiving agent can access the instructions and source. Give active agents the current rule revision.
10. Follow only current authorised schedules and assignments. Keep temporary instructions in a dated handoff or task record, not in this file. Archive them when they expire.

## 9. Completion and exceptions

Before you mark a task complete, verify the following conditions:

- The change meets the applicable approved requirement and user flow.
- The change uses CUI, Dulche, Haven and the other canonical services where applicable.
- The change reuses shared components and does not introduce unapproved duplicate ownership, state or configuration.
- The change preserves existing compatible functionality, user data and active workloads.
- The change passes the relevant build, owning tests and applicable native and cross-consumer checks.
- The record identifies the exact revision, evidence, known failures and remaining acceptance checks.
- The next owner can recover the work from the recorded handoff.

If a condition is not met, state the condition and its status. Do not label the condition as passed. Record the reason, owner and correction for each approved exception. Do not convert a temporary exception into a permanent architecture without owner approval.

**A completed task must improve the real product without creating a second ecosystem inside it.**

## 10. Maintained procedural references

- [Build and integration](docs/development/workflow.md)
- [Native preview and recovery](docs/development/live-preview.md)
- [Previous review and countermeasures](docs/development/model-performance-feedback-2026-10-29.md)
- [Feature inventory](docs/development/refactor-2026-11-18/feature-inventory.md)
- [GPU compatibility requirements](eng/dulche/vendor/volta-forever/SPEC.md)
- [GPU implementation evidence](docs/development/gpu-connections-20261128.md)
- [Historical cloud handoff, 22 November 2026](docs/development/CLOUD-HANDOFF-2026-11-22.md)

The previous root rules are preserved in Git at `8dba89237:AGENTS.md`. The earlier rules are available at `8da96dbb3:AGENTS.md`. Historical documents are not current worker assignments.
