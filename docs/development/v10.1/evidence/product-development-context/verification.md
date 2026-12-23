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

## Canonical product-project binding integration and reopen recovery (2026-12-21)

**Request:** R-0008 product adoption of foundation delivery **R-0026**
(`BindProductProjectAsync`, platform commit `b6c878166`, recorded `3a2c04533`).

- Product `V10DevelopmentContextService.BindDevelopmentProjectAsync` now calls
  canonical `rt.Projects.BindProductProjectAsync` with the actual product
  `ProjectId`, product project/workspace revisions, name/type, `RootId` as
  `RootRef`, `Root.Location` as destination and the real targets.
- The Build/Dev workbench `dev.context.start` path first inspects the deterministic
  context, then binds the existing product project identity, then starts the
  canonical development context with the **bound** `binding.ProjectId`.
- Product commit: `cdc320c26` (rebased onto current platform main `1ddb611e3`;
  same source change originally `fab3312ee`); `Haven.Desktop` Release build:
  **Build succeeded, 0 errors** with the guarded build helper.

### Real product UI and reopen verification

Private Xvfb `:98`; source-built Haven Release binary from product commit
`cdc320c26`; brand-new disposable profile
`/tmp/opencode/haven-r0008b-home` + `/tmp/opencode/haven-r0008b-profile`.

1. **Continue locally** at the fresh Welcome screen and opened **Build**. Created
   the real C# Console project `DevContextProj` through the ordinary New project
   form and its existing read/register/create approvals.
2. Opened `Program.cs`; the workbench showed the real
   `Console.WriteLine("Hello, world!");` source.
3. Opened **Tools → Context**, entered the requested change
   `Add context entry to Program.cs`, completion conditions
   `Program.cs shows Hello world;Context entry present in the project editor` and
   specification `Console app entry point and file structure`, then clicked
   **Open context beside project**.
4. The context opened beside the active project with actual canonical product
   identity instead of a generated canonical project identity:
   - canonical project and selected file/specification/project revision pills:
     `Program.cs` (`file:589b0b62a4874868b52ceeed9af6bbf1@draft-r1`),
     `Console app entry point and file structure`
     (`specification:specification-1@1`) and `Current project revision`
     (`project-revision:eec92e4cc4dd46…@1`);
   - task header **Requested change and completion conditions** with both
     conditions; existing `Instructions: DevContextProj project instructions` and
     `Configuration: unconfigured build · unknown`, source
     `existing-project / existing-project`.
   Evidence: `development-context-binding-pills-task-header.png`.
5. Proposed instructions content
   `Keep Program.cs focused on the console entry point` for affected work
   `Program.cs`. The same-review queue showed
   `Review review-devctx-eec92e4cc4dd492c9449f9ef4bacf452 · same review: True ·
   queue review-queue-devctx-eec92e4cc4dd492c9449f9ef4bacf452 · 1 proposed
   change(s)` and the proposed instructions change with existing inputs still in
   use.
   Evidence: `development-context-binding-review.png`.
6. Persisted canonical state (copies in this evidence folder):
   - `dev.projects.canonical-binding.json`: one product project with
     `projectId = eec92e4cc4dd492c9449f9ef4bacf452`, `type = existing`,
     `rootRef = c496d1ae710946bcafb664674bb0e768`, destination
     `/tmp/opencode/haven-r0008b-home/Documents/9to1/Projects/DevContextProj`,
     revisions `1`/`1`, and a matching `productBindings` entry with the **same**
     `projectId`, workspace/project revision, name/type, root/destination and
     targets. No second project record or generated canonical project ID was
     created.
   - `dev.development-context.canonical-binding.json`: one context
     `devctx-eec92e4cc4dd492c9449f9ef4bacf452` with the **same** canonical
     `projectId = eec92e4cc4dd492c9449f9ef4bacf452`, entry surface `code`,
     position `beside-active-project`, the selected file, requested change, both
     conditions, existing instructions/configuration and the single
     `proposal-51ac1914eb5649bbaa75f52b5e981c90` in `proposed` state.
7. Closed the Haven process, relaunched the **same disposable profile**, and waited
   for workspace restoration. The workbench restored `DevContextProj` and
   `Program.cs` with the same source. The persisted project and context JSON files
   were byte-identical before and after relaunch.
8. Opened **Tools → Context** in the restored workbench (the panel opens on the
   opening form), re-submitted the same requested change/conditions/specification
   and clicked **Open context beside project**. Product inspected the existing
   deterministic context and reused it:
   - still exactly **one** context and **one** project binding;
   - the reused context kept the same `contextId`, `projectId`, review/queue
     identity, existing instructions/configuration and the previously proposed
     instruction change (`proposal-51ac1914eb5649bbaa75f52b5e981c90`, `proposed`);
   - the panel re-rendered the same pills, requested change, both conditions,
     existing inputs and same-review queue with 1 proposed change.
   Evidence: `development-context-binding-reopen-project.png`,
   `development-context-binding-reopen-review.png`.

### Limits

- After relaunch the restored workspace does not automatically re-open the
  Development context panel; the panel shows its opening form until the user
  submits **Open context beside project** again. That submission recovers and
  reuses the existing context rather than creating another.
- After the final rebase onto platform main `1ddb611e3`, the Release binary was
  rebuilt (0 errors) and the restored same profile was reopened again; it reused
  the single existing project/context/proposal and re-rendered the same review
  queue. Evidence: `development-context-binding-final-reopen-review.png`.
- Verified surface in this pass is **Code** in the Build workbench; Sites,
  Stacks and Build landing entries were not opened in this profile.
- Foundation-verified foreign/unknown neutral refusal and stale/foreign binding
  refusal are not re-run in product UI in this pass; product forwards canonical
  errors without creating local substitutes.

## Sites, Stacks, Build start and restored-workspace automatic opening (2026-12-23)

**Request:** R-0008 remaining product acceptance. **Branch:** `product/v10.1-production`.
**Environment:** private Xvfb `:98`, Release `Haven` built from this product
branch, two brand-new disposable HOME/profile pairs:
`/tmp/opencode/haven-r0008d-home` + `/tmp/opencode/haven-r0008d-profile`, and
`/tmp/opencode/haven-r0008e-home` + `/tmp/opencode/haven-r0008e-profile`.

### Product changes in this pass

- `DeveloperProjectWorkbenchPage.DevContextEntrySurface` now selects the
  surface from the actual workbench project and active source: a site project or
  an `.html`/`.htm`/`.css` source is **Sites**; a `.branches/`, `.roots/` or
  `stack.manifest.json` source is **Stacks**; a code/project source is **Code**;
  a project opened through **Build → Open project** with no recognised
  code/site/stack source is **Build start**. This is still the same canonical
  `IDevelopmentContextService` call; no new context, proposal, project or
  synthetic surface state is created by the product.
- `DeveloperProjectWorkbenchPage.RestoreDevelopmentContextAsync` reads the
  existing deterministic context (`devctx-<projectIdN>`) from canonical
  `TryInspectAsync` while the restored workspace activates and reattaches the
  existing panel only when the canonical `ProjectId` matches. It runs for both
  legacy source-tab restoration and the `_queueHavenSourceDocument` path, and
  compares the dashed/dashless GUID forms. It never calls `StartAsync`, so a
  relaunch cannot create another context or proposal.
- Dismissing a Home folder approval previously left **Open project** stuck on
  “Opening the existing project folder…”. The cancel path now releases the
  manual busy state when only the approval wait was cancelled, so the same
  folder can be opened again without replaying or replacing setup/workspace IDs.

### Profile A — Sites, Stacks and Build start on real UI

1. Welcome → **Continue locally** → **Not now** → **Home → Apps → Build**.
2. **New project** `SiteProj`, **Website (HTML)** starter, typed parent
   destination, **Check and create**, accepting the real Home read/register/
   create approvals. The actual `SiteProj` project opened and Explorer showed
   `index.html`.
3. Opened `index.html` (real read-only approval), **Tools → Context**, entered
   requested change `Add site home page heading`, conditions
   `index.html shows Hello world; Site context opens beside the project`, and
   specification `Static web page with HTML and stylesheet`; clicked **Open
   context beside project**.
   - Canonical `V10/dev.development-context.json`: context
     `devctx-3ff24326d9bf433ba60a6ee5eb1446e4`,
     `entrySurface = "sites"`, `entrySurfaceLabel = "Sites"`, projectId equal
     to the product projectId.
   - Panel showed the `index.html` file pill, specification pill, project
     revision pill, requested change, completion conditions (2), existing
     project inputs and the same-review queue.
   - Evidence: `sites-development-context.png`,
     `dev.development-context.surface-verification.json`.
4. **Build → Open project** opened the representative `StackFixture` folder
   (a disposable existing folder containing `.branches/stack.manifest.json` and
   `.roots/`). Approved real read/register/folder-read approvals; Explorer
   showed `.branches`; opened `.branches/stack.manifest.json`, then
   **Tools → Context**, entered the stack requested change/conditions/
   specification and clicked **Open context beside project**.
   - Canonical context `devctx-3ea9944412e64fdab795ee019c6d7a13`,
     `entrySurface = "stacks"`, `entrySurfaceLabel = "Stacks"`.
   - Panel showed the manifest file pill, specification pill, project revision
     pill, requested change, both conditions and existing inputs.
   - Evidence: `stacks-development-context.png`.
5. **Build → Open project** opened `StartFixture` (a disposable existing
   folder with `NOTES.txt`, no configured toolchain). Opened `NOTES.txt`, then
   **Tools → Context** with requested change `Check build start workspace
   readiness`, conditions `NOTES.txt shows project notes; Build start context
   opens beside the project` and specification `Existing folder workspace with
   no configured toolchain`; clicked **Open context beside project**.
   - Canonical context `devctx-d876dc711bdb4bc794c97253a6623b96`,
     `entrySurface = "build-start"`, `entrySurfaceLabel = "Build start"`.
   - Panel showed the NOTES.txt, specification and project-revision pills,
     task header, both conditions and existing inputs.
   - Evidence: `build-start-development-context.png`.
6. **Approval cancellation recovery:** while opening a folder, dismissing the
   Home folder approval returned the form to an actionable **Open project** with
   status “Opening the project folder was cancelled. The same folder can be
   opened again.” Reopening the same folder succeeded through the normal
   approvals; it did not create a second context for an already-registered
   project.
7. **Restored-workspace automatic opening:** terminated the disposable process
   and relaunched the same profile/binary. The workspace restored the
   `SiteProj` workbench and, after the real read-only source approval, the
   **Development context** panel opened automatically with the saved
   `index.html`, specification and project-revision pills, requested change,
   completion conditions and existing inputs. **Open context beside project was
   not clicked again.** Canonical state was still exactly 3 contexts and 3
   canonical project/product-binding records, each projectId matching its
   single product workspace. Evidence:
   `restored-sites-context-auto-open.png`.

### Profile B — clean-session relaunch for Build start

1. Brand-new profile: Welcome → **Continue locally** → Home → **Files** (opened
   the real Files workspace; the local `.9to1-files` workspace and Apps/Sites/
   Projects folders rendered), then **Apps → Build → Open project** for
   `RestoreProbe` (`NOTES.txt` only).
2. Opened `NOTES.txt`, **Tools → Context**, entered requested change
   `Verify restored workspace context`, conditions `NOTES.txt shows clean restore
   probe; Context reopens automatically after relaunch` and specification
   `Disposable folder workspace restored after close`. Canonical context
   `devctx-d1dee4aaf8194d6a8dd092347b36747a` recorded
   `entrySurface = "build-start"`, `entrySurfaceLabel = "Build start"`.
   Evidence: `dev.development-context.restored-build-start.json`.
3. Relaunched the same profile. The restored workbench opened `Build ·
   NOTES.txt`; after the real read-only approval, the Development context
   panel **opened automatically** with the saved NOTES.txt/specification/
   project-revision pills, requested change and both conditions. No start
   button was clicked. Canonical state remained exactly 1 project and 1 context.
   Evidence: `restored-build-start-context-auto-open.png`,
   `dev.projects.restored-build-start.json`.
4. Files opened normally in this profile; no Files/Spaces edit was made.
   Evidence: `files-workspace-opened.png`.

### Identity and duplicate check

- Profile A: 3 product workspaces (`SiteProj`, `StackFixture`, `StartFixture`),
  3 canonical projects, 3 development contexts. Each context's `projectId`
  equals its single product project/workflow projectId; no duplicate canonical
  project, duplicate context or duplicate proposal was created.
- Profile B: 1 product workspace, 1 canonical project, 1 development context,
  all with the same projectId. Relaunch added none.
- Code surface was previously real-UI verified on `Program.cs` in R-0008
  (`development-context-binding-pills-task-header.png`). This pass did not re-run
  a separate code project; the new source mapping keeps `.cs`, `.csproj`, `.cui`
  and the other code descriptors on `code`.

### Limits and observed defects

- **Not installed / not exercised:** the disposable profile does not register
  separate Sites or Stacks native apps/routes. Home Apps listed Build, Data and
  Games under Develop; Build's New project showed “Website (Sites) ·
  unavailable” and no Stack starter. Therefore:
  - the **Sites** surface was verified with a real Website (HTML) project in the
    Build workbench, not with the separate Sites native authoring page or its
    preview/publish controls;
  - the **Stacks** surface was verified with the real Build existing-project
    workbench and a representative `.branches/stack.manifest.json` fixture; the
    Stacks native app and Stacks-engine manifest validation were not exercised;
  - **Build start** was verified through Build's real **Open project** flow with
    an existing folder whose active source is `NOTES.txt`; no separate Build
    start app route exists.
- **Graceful window close preflight failed** in both profiles and left the
  process running (logs: `shutdown-close-preflight.log`):
  - clean profile B: `UnauthorizedAccessException: The original Files Home
    binding retired` while closing the open Files tab (`PrepareClose` →
    `FilesNativeBrowserSurface.RevalidateOriginalOwnerCoreAsync`);
  - profile A: a retained `TaskCanceledException` from the dismissed Home
    approval and the saved-project host close not acknowledged.
  Automatic restored-workspace opening was therefore verified after process
  restart/relaunch, not after a clean window close. This is recorded as a defect
  on `development.context`; it is not claimed as passed.
- **Not run here:** independent first-use usability review (this is an agent
  interaction check), Sites preview/publish and Stacks conflict/domain runtime,
  cross-platform (Wayland/Windows/macOS) behaviour, real remote services, and
  the Code workflow in this profile.
