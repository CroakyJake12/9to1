# 9to1 — Development Rules

## Overview

This file lists non-negotiable rules that must be followed when developing 9to1. Rules may only be broken where the owner has given explicit permission to break the rule. The use of "must", "should" or "may" does not imply that one rule is less mandatory or more mandatory than another.

These rules apply to all 9to1 applications, services, libraries, runtimes, platforms and development agents.

## Architecture

### Frameworks

- CUI is the UI framework for 9to1. All 9to1 interfaces must use CUI. If an interface does not use CUI, rewrite it in CUI.
- Use the canonical CUI controls, layout engine, theme system, typography, icons, accessibility support and interaction rules. Do not create application-specific alternatives.
- Use the same CUI component names, properties, events and layout behaviour in all applications. Use the same layout engine in the editor and runtime.
- Use the current approved design tokens. Use Montserrat for 9to1 interface typography. Do not hardcode an alternative to an applicable shared token.
- Keep operating-system-owned controls, external content and specialised rendering engines behind the established integration interfaces. Implement all 9to1 interface controls around them in CUI.
- 9to1 uses Donor Apps to provide industry-standard functionality to its apps.
  - Include the source of each Donor App in the source of the 9to1 app that uses it. The user must not need to download or install the Donor App separately.
  - If 9to1 modifies the Donor App (for example, rewrites its UI in CUI, adds a variable or changes a function), fork the Donor App. Include the forked source in the 9to1 source. Modify the fork directly.
  - If 9to1 does not modify the Donor App, include its original source without creating a fork.
  - Keep each donor source revision fixed and identifiable. Preserve licences, attribution, upstream provenance and required notices. Keep build and update instructions with the source.
  - Integrate donor functionality into the 9to1 app. Do not present a separate donor interface as a finished 9to1 interface.
  - Correct donor defects in the maintained source. Do not patch only an installed binary.

### Dulche

- Dulche is the AI inference system for 9to1. All 9to1 AI inference must use Dulche. This includes local inference, remote inference, cloud providers, chat, agents, embedded AI, code, image generation, voice, vision, embeddings and classification.
- If an application sends inference requests directly to a model or provider, replace that implementation with the canonical Dulche interface.
- Use one shared model registry, model profile system, configuration schema, provider configuration, model selection system, context configuration and reasoning configuration.
- Resolve settings and defaults through Dulche. Pass request-specific context and explicit user selections through its supported interface. Do not create independent model configurations or silently override the user's settings.
- Implement provider support in the canonical Dulche adapters. Do not implement separate provider integrations inside apps.
- Use the shared inference scheduler, cancellation, runtime health, accounting and error reporting. Do not start competing inference services.
- Use the shared Model Picker, Assistant Picker, model profiles, assistant profiles and Composer wherever the corresponding functionality is required.

### Haven

- Haven is the application host for 9to1. Use Haven for hosted navigation, windows, tabs, account controls, notifications and other shell functions.
- Do not recreate Haven inside an application.
- Use the same application identity, route, service and state owner for hosted and standalone versions of an application.
- Keep platform-specific code behind the established platform interfaces. Keep application logic separate from host logic.

### Shared compute and services

- Use the canonical compute system for device discovery, compatibility checks, allocation, workload execution, monitoring and recovery. Do not create competing schedulers or thermal controls.
- Preserve physical device identities, device memory limits, thermal limits, runtime ownership and approved hardware compatibility paths.
- Read the [GPU compatibility requirements](eng/dulche/vendor/volta-forever/SPEC.md) and [GPU implementation record](docs/development/gpu-connections-20261128.md) before changing these paths.
- Preserve the Modern Generation and Tesla V100 compatibility modes and the maintained Volta Forever source, pins and notices. Apply later explicit owner decisions to the affected requirements. Native transport work alone does not give permission to remove a compatibility path.
- Use the same shared services for identity, permissions, settings, files, assets, storage, search, synchronisation, collaboration, notifications, credentials, integrations, automation, logging and recovery.
- Use one canonical owner for each type of authoritative data. Use its supported interface to read, write, validate and persist that data. Do not create parallel authoritative stores.
- If a required shared service does not exist, implement the common service within the approved scope or record the blocker. Do not substitute a mock or unsupported fallback for real integration.

### Shared components

- Develop each common capability for 9to1, not for a single application.
- Find the existing implementation and its consumers before adding a component.
- If a shared component exists, use it. If it cannot meet the requirement, extend or correct the shared component at its source. Do not copy it or create a second implementation.
- If two or more applications need the same new functionality, put the common functionality in one shared component or service.
- Adapt shared components with configuration, context, registered actions, properties and extension interfaces. Keep application-specific logic in the application.
- Use the same shared implementation across hosted, standalone, desktop, mobile and web surfaces. Use platform adapters for platform-specific operations.
- Test changes to a shared component in each affected consumer. A correction to a shared component must benefit all its consumers.
- Keep a shared component register. Record the canonical source, owner, interface, consumers, configuration, tests and known duplicates. Distinguish existing components from proposed components.
- If a duplicate implementation exists, consolidate it into the canonical component within the approved work scope. Record unresolved duplicates and their migration requirements.

The following examples define reuse boundaries. They do not establish implementation status or authorise additional product scope.

| Category | Examples |
| --- | --- |
| Editors | CUI Visual Editor, Image Editor, Rich Text Editor, Code Editor, Markdown Editor, Canvas Editor, Diagram Editor, Node Editor, Timeline Editor, Audio Editor, Video Editor, Animation Editor, Material Editor, Table Editor, Chart Editor, Equation Editor, Theme Editor |
| Editor controls | Viewport, selection, hierarchy tree, properties panel, transform controls, resize handles, snapping, alignment, layers, guides, grid, zoom, pan, undo and redo, clipboard, drag and drop, preview, validation, autosave, recovery |
| AI | Composer, Model Picker, Assistant Picker, model profiles, assistant profiles, conversation renderer, attachment manager, context controls, tool picker, plan editor, agent manager, task viewer, response actions, voice controls, AI diff viewer, approval controls |
| CUI layout | Container, stacks, Grid, Canvas, split container, scroll container, overlay, floating panel, responsive layout, spacing and overlap resolution |
| CUI controls | Button, short and long text input, dropdown, selector, checkbox, slider, menu, toolbar, tab, tree, table, card, dialog, notification, tooltip, icon, media control, feedback state |
| Files and assets | File Browser, File Tree, file and folder pickers, Asset Browser, import, export, preview, Project Browser, templates, favourites, version history, sharing, permissions, transfers, conflict resolution |
| Work and Organise | Task Card, Task Editor, checklist, calendar, Event Editor, reminders, board, comments, annotations, citations, flashcards, quizzes, contacts, widgets, automation triggers, conditions and actions |
| Develop | Terminal, Console, Debugger, Variable Inspector, Log Viewer, Test Runner, Build Manager, Git interface, diff and merge editor, Package Manager, API Explorer, database and query tools, profiler, deployment controls |
| Haven | Shell, Address Bar, tabs, Workspace Switcher, Application Launcher, global search, Command Palette, Account Menu, Notification Centre, window management, settings renderer, Device Picker, update interface |
| Platform | Dulche, model configuration, compute, identity, permissions, storage, file operations, project metadata, collaboration, synchronisation, commands, shortcuts, themes, search, credentials, notifications, logging, recovery |

- Use one CUI Visual Editor in Build, Games and all other CUI authoring surfaces. Share the canvas, component tree, properties panel, selection, source integration, undo and preview.
- Support nested containers, including a stack inside a Canvas. Use the same relative positioning, overlap resolution and minimum and maximum spacing rules in the editor and runtime.
- Keep Games 2D and 3D scene tools separate from CUI UI authoring. Reuse their common viewport, tree, selection and properties components.
- Use one Image Editor. Supply application-specific asset context to it.
- Use one Composer. Supply application-specific context and actions to it.
- Use one Files implementation for file management. Supply application-specific file types, project context and actions to it.

## Product development

### Requirements

- Read this file before work and after each recovery or handoff.
- Read the current owner instructions, product specification, applicable Atlas design and local subsystem instructions before changing the product.
- Use the latest approved requirements for each feature. Retain earlier approved requirements that have not been replaced. Do not treat a proposal or draft as approved without evidence.
- On the development PC, consult the V7 working draft at `docs/specification/9to1 Spec (Latest v7 Draft).md` when available. Confirm its status and the current Atlas. Use newer approved sources when available.
- Record the applicable specification version, Atlas revision, requirement IDs and user flow. If requirements conflict, use the latest applicable owner decision. Ask the owner to resolve a material conflict that remains. Continue independent work.
- Subsystem instructions can add rules. They must not override these rules without explicit owner permission.
- Do not change these rules to avoid a requirement. Keep historical schedules and worker assignments in dated task records.

### User experience

- Design each interface for the user's task, not for the internal implementation structure.
- Make primary actions visible and easy to find. Use approved terminology, icons and interaction patterns.
- Do not expose internal identifiers, diagnostics or permission mechanisms in ordinary interfaces unless the user's task requires them.
- Implement the complete approved user flow. Do not classify a static preview, placeholder, mock, disabled control or isolated development utility as a completed feature.
- Use one document state for visual editing, source editing and preview. Apply changes to the canonical state. Use one edit history for undo and redo.
- Keep equivalent keyboard, pointer and touch interactions consistent. Preserve focus, selection, scroll position, context and saved state when applicable.
- Verify accessibility, responsive layout, supported themes, contrast, spacing and typography.
- In a visual editor, verify that a new user can find and use the applicable add, select, move, configure, delete, save and undo actions without documentation.
- Use simple and consistent public APIs. Use the approved naming and language requirements. Use C# for 9to1-authored Games scripts. Do not add GDScript as an alternative.
- Preserve existing compatible capabilities and stable identities. Do not remove a feature because a prototype does not show it.
- Do not reduce quality to increase the number of completed tasks.

## Engineering

### Source control

- Check the repository, branch, revision, working tree, assigned paths and active owners before editing.
- Use `/home/jacob/Documents/GitHub/9to1` as the integration checkout on the development PC unless the owner specifies another location.
- Use assigned branches and isolated worktrees for parallel development. Assign one active write owner to each overlapping path. Assign one active owner to shared shell and theme changes.
- Preserve user data, profiles, sessions, credentials, source history, uncommitted work and test evidence. Stage only owned files. Do not reset, clean, overwrite or delete unrelated work.
- Read the actual implementation. Trace the user action to its service and persisted state. Correct the cause of a defect at its canonical source, not only the visible symptom.
- Make complete, coherent changes within the assigned scope. Review every changed line and its surrounding section. Do not include unrelated changes in a commit.
- Use existing supported tools, services and workflows. Do not create replacement projects, supervisors or runtimes to hide failures.
- Record each changed capability, requirement, exact revision and evidence in the [feature inventory](docs/development/refactor-2026-11-18/feature-inventory.md) or its approved successor.
- Make reversible decisions within the assigned scope. Obtain owner permission before destructive, irreversible or consequential changes outside that scope, or unauthorised changes to user data, security, access limits or production runtime settings.

### Build and test

- Follow the [development workflow](docs/development/workflow.md) and [native preview procedure](docs/development/live-preview.md).
- On the PC, use the existing serial SDK lock and `eng/development/guarded_lowmem_build.py`. Preserve the memory floor, disk reserve, immutable runtime approval and managed profile. Retain build commands, exit statuses, raw results and guard receipts.
- Preserve resident workloads. Do not start or reconfigure inference as a side effect of development.
- Run a focused build or owning test after each coherent change. Compare unexplained failures with a suitable baseline. Keep failed test evidence.
- Test affected functionality in the real application. Test ordinary use, invalid input, failure, cancellation, persistence and recovery when applicable. Record a blocker if a required check cannot run.
- Test each affected consumer of a shared component. Verify the actual supported platform and architecture.
- Do not use a headless check as evidence of native interface usability. Do not use device discovery, a small operation or a passing kernel as evidence of full-model or mixed-device qualification. Test the actual model, runtime, placement and required operation.
- Preserve the original user profile during preview. Respect the application's close decision. Use the documented recovery procedure after a failed exit. Do not restart or replace the user's running application without the required permission.
- Record the source revision, runtime revision, environment, command and result. Separate automated tests, native observations, owner reports, failed checks and checks not run.
- Follow current authorised resource and usage limits. At an observed 10% remaining development allowance, checkpoint and refresh the testing copy through its managed lifecycle. At 5%, stop development and preserve the handoff. Use observed allowance, not estimates. Apply stricter current owner-authorised limits.
- Preserve a rollback path. Verify the exact candidate and published revisions. Do not publish an unverified build or claim a successful push or deployment without evidence.

### Coordination and recovery

- Work towards the owner's objective. Prioritise verified implementation over status checks and reports. Do not require routine owner supervision.
- Assign each worker exact paths, requirements, user flows, acceptance conditions and focused checks.
- Use supported worker interfaces and tested runtime handoffs. Respect worker identity, health, context and concurrency limits.
- Review worker output independently before integration. Resolve ownership conflicts before overlapping edits. Keep implementation evidence separate from independent acceptance evidence.
- If a method fails, identify the cause and try an alternative that addresses the cause. Do not repeat the same failed method without a relevant change.
- Distinguish missing tools, insufficient permissions, runtime failures, resource limits and technical incompatibilities. Record the exact blocker. Continue independent work when possible.
- Do not bypass access controls or resource safeguards. Do not stop an unowned workload. Do not expose credentials in source, logs, tickets or handoffs.
- Maintain the action log, ownership record, working revision, dirty paths, test evidence and next action. Preserve worker message history and recovery assets in authorised persistent storage.
- After a restart, verify the repository, environment, process identity and supported execution path before resuming. Do not infer liveness from an old process ID, saved label or checkpoint.
- At each handoff, record the receiving agent, revision, claimed paths, last verified result, remaining checks and blockers. Confirm access to the current instructions and source. Distribute the current rule revision to active agents.
- Use only current authorised schedules and assignments. Archive expired task instructions.

### Completion

- Mark a task complete only when the applicable approved user flow works, the canonical architecture is used, existing compatible functionality is preserved and all required acceptance checks pass.
- Record the exact revision, test evidence, failures and remaining checks. Do not label an unverified condition as passed.
- Do not classify a development checkpoint, build result, screenshot or isolated test as full product or release acceptance.
- Record each owner-approved rule exception, its scope, reason, responsible owner and removal conditions. Do not extend an exception beyond its approved scope.

## References

- [Development workflow](docs/development/workflow.md)
- [Native preview and recovery](docs/development/live-preview.md)
- [Previous review and countermeasures](docs/development/model-performance-feedback-2026-10-29.md)
- [Feature inventory](docs/development/refactor-2026-11-18/feature-inventory.md)
- [GPU compatibility requirements](eng/dulche/vendor/volta-forever/SPEC.md)
- [GPU implementation evidence](docs/development/gpu-connections-20261128.md)
- [V6 Agent and Atlas v5.2 source register](docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/README.md)
- [November 22 specification and Atlas v4 source register](docs/specification/owner-references/2026-11-22-atlas-v4/README.md)
- [Historical cloud handoff](docs/development/CLOUD-HANDOFF-2026-11-22.md)

Previous rules are retained in Git history at `90fffd095:AGENTS.md`, `8dba89237:AGENTS.md` and `8da96dbb3:AGENTS.md`. Historical references do not establish current assignments.
