# Development context conversation — product verification

**Date:** 2026-12-20
**Request:** R-0008 / C-0008 (V10-REQ-00509)
**Surface:** `development.context`

## Implemented in the production Build/Dev workbench

- Added `V10DevelopmentContextService`, the product projection of canonical
  `IDevelopmentContextService` (`rt.DevelopmentContexts`). Start, inspect,
  proposed instruction/configuration changes and the review view are forwarded to
  the canonical service with the runtime owner context; no context, proposal,
  conversation or review state is owned by the adapter.
- Added a real **Development context** panel in the authored production
  `DeveloperWorkbench.cui` and `DeveloperProjectWorkbenchPage`, beside the active
  project editor, with:
  - explicit rounded context pills for each selected file, the specification and
    the current project revision, each with its item-type icon, actual
    label/identity and revision;
  - a task header with the **Requested change** and the **Completion conditions**
    list;
  - existing project instructions/configuration shown in use;
  - an input for proposed instruction or configuration content and affected work,
    with **Propose instructions** and **Propose configuration** actions that call
    canonical `ProposeChangeAsync`;
  - the review queue showing the canonical review identity, `same review` and
    same `QueueEntryId` as affected work, with zero/many proposed changes and
    the existing instructions/configuration explicitly remaining in use while
    changes remain proposed.
- Wired actions `dev.context.start`, `dev.context.toggle`,
  `dev.context.close`, `dev.context.propose-instructions` and
  `dev.context.propose-configuration` through the workbench's original
  publication guard and property refresh.

## Real product UI verification

Private Xvfb `:98`; source-built Haven Release binary; disposable profile
`/tmp/opencode/haven-r0016-home` + `/tmp/opencode/haven-r0016-profile`.

1. Opened **Build**, created the real project `DevContextProj` from the **C# Console**
   starter (existing Files/Home approvals: read project files, register project,
   create `App.csproj` and `Program.cs`), and opened the project workbench.
2. Opened `Program.cs` (read-only approval `Open this source file`). The
   workbench showed the real `Console.WriteLine("Hello, world!");` source and
   status **“Program.cs; manual source tab. Reviewed edits use the current Home
   write permission.”**
3. Opened **Tools → Context**. Typed the requested change
   `Add context entry to Program.cs`, completion conditions
   `Program.cs shows Hello world;Context entry present in the project editor`,
   and specification `Console app entry point and file structure`, then clicked
   **Open context beside project**.
4. The canonical development context opened beside the active project and the panel
   rendered:
   - three explicit rounded pills with their icons before the labels:
     `Program.cs` (`file` identity/revision `draft-r1`),
     `Console app entry point and file structure` (`specification:specification-1@1`)
     and `Current project revision` (`project-revision:project-0ccb1e73…@1`);
   - task header **Requested change and completion conditions** with
     `Requested change: Add context entry to Program.cs` and
     `Completion conditions (2)` listing both conditions;
   - existing inputs `Instructions: DevContextProj project instructions` and
     `Configuration: unconfigured build · unknown`, source `existing-project /
     existing-project` with the note that existing project inputs remain active
     until reviewed.
   Evidence: `development-context-pills-task-header.png`.
5. Typed proposed content `Keep Program.cs focused on the console entry point`
   and affected work `Program.cs`, then clicked **Propose instructions**. The
   review queue updated in the same panel:
   - `Review devctx-539999e4… · same review: True · queue devctx-539999e4… · 1 proposed change(s)`;
   - `Instructions change · proposed`;
   - `Current: DevContextProj project instructions`;
   - `Proposed: Keep Program.cs focused on the console entry point`;
   - `Affected work: Program.cs`;
   - `Existing project instructions and configuration remain in use while changes are proposed.`
   Evidence: `development-context-proposed-review.png`.
6. Persisted canonical state `V10/dev.development-context.json` (copied alongside)
   contains the context with `entrySurface: "code"`, `conversationPosition:
   "beside-active-project"`, the three selected-file/specification/project-revision
   identities, `requestedChange`, both `completionConditions`, and the single
   proposal with `state: "proposed"`, `currentContent`, `proposedContent` and
   `affectedWork: ["Program.cs"]`.

## Limits and foundation request

- **Missing foundation capability:** canonical `IDevelopmentContextService.StartAsync`
  only accepts a project ID that already exists in the canonical `rt.Projects`
  store and has no idempotent binding from an existing product `DeveloperProject`
  identity. Product currently registers the canonical Project record from the actual
  active project name, type, destination, environment and targets before starting
  the context, so the context's `ProjectId` is the canonical owner ID rather than
  the product workspace Guid. Filed as **R-0026** for an idempotent project
  identity bridge/registration.
- Verified surface is **Code** in the workbench. Sites, Stacks and the Build landing
  start entry were not opened in this fresh profile; all use the same canonical
  service and the same panel binding of the actual surface selection.
- Foreign/unknown neutral not-found and canonical validation boundaries are
  foundation-verified in `info.development-context-conversation`; product forwards
  canonical errors and does not create a substitute context or proposal.
