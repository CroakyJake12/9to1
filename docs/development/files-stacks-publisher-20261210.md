# Files–Stacks publisher joint — 2026-12-10

Branch: `private/ember-files-stacks-20261210`, worktree
`~/Documents/GitHub/9to1-worktrees/ember-files-stacks-20261210`.
Exact baseline: `f0f9dd6c8160812330da154124ac4e13b9786f85` (independence Ember checkpoint).
Canonical authority verified this session: `/home/jacob/Documents/9to1-v8-authority/SHA256SUMS`
(`sha256sum -c` OK for Specification V8, Atlas V8 and references). No push, no merge,
no main edits. All builds serialised under the existing SDK lock + guarded runner,
CPU-only (`CUDA_VISIBLE_DEVICES=-1`).

## Commits on this branch

| Commit | Origin | Content |
|---|---|---|
| `045133fd2` | cherry-pick of Elliot `d8fd82519` | Borrowed Stack source observation without creating the writer fence (Linux x64 existing-fence identity/flock lane, `ObserveBorrowedPersistedSourceAsync`, borrowed receipts cannot write or pair). Files apply cleanly because the Stacks tree was identical between Elliot's base and this baseline. |
| `34ec7f174` | cherry-pick of Elliot `54010a8f8` | Include Stacks in explicit new Files workspace setup. |
| `46bc74b66` | cherry-pick of Elliot `f08d1cd0f` | One canonical app-folder list (`LocalWorkspaceFolders.KnownAppFolders` gains `stacks`); `Provision(..., includeStacks)`. |
| `81587a293` | cherry-pick of Elliot `cc6a4440a` | Do not add Stacks to old/populated Files roots during relocation/default adoption. |
| `8a6fb4fb2` | cherry-pick of Elliot `03b014672` | Keep the existing Files application import once. |
| `7fda8ef40` | this lane | Production publisher (below) + canonical nine-folder test expectations. |
| `c679be426` | this lane | Keep template publication on the UI thread (live-found defect, below). |

Elliot's tip commits `dba55a419`, `0077f195c`, `ccdea0e71`, `c320e4ffe` and their
review branches were inspected read-only. They are tips of ~500-commit branches
diverging from `095c3540d`; their Git-association, physical-worktree-link and
virtual-read layers depend on that whole divergent stack and were **not** merged
or cherry-picked beyond the four self-contained setup commits and the borrowed
fence commit above. The publisher here implements the same canonical owner
boundary inside this baseline's composition instead of duplicating Elliot's
parallel `NativeHomeRegisteredStackIdentitySource` stack.

## What was implemented

`FilesStacksPublisher` (`HavenOS.Files.NativeHost`, composition-registered as
`IFilesOwningAppCreationRouter`) over the existing authorities only:

- Folder hierarchy: `DurableDriveProvider` entries under the configured
  `stacks` app root (created by explicit new workspace setup; old populated
  workspaces without a Stacks root fail closed, per Elliot `cc6a4440a`).
- Physical directory identity: `FilesWorkspaceDirectoryResolver` bindings
  `stacks` (root) and `stacks.project.<folderId>` (child) — the exact bindings
  the pre-existing `FilesOriginalChildFolderReadSource` reader requires.
- Project identity: `StackEngine` + `JsonFileStackProjectStore` manifest/roots
  in the child physical directory under the Stacks root. No parallel store.
- Source link: typed `StackFilesSourceRegistration` appended to the manifest
  through `StackEngine.RegisterFilesSourceAsync` (writer fence + journal,
  idempotent, conflicting registrations refused, manifest validation rejects
  invalid/duplicate links on load). It records Files store id, backing folder
  id, source folder id, Dev project id, folder name and workspace-relative
  source path — never an absolute path or grant.
- Build hook: after real manual registration (existing folder) and after
  template files are actually created+verified (template route), Build calls
  `RegisterExistingBuildProjectAsync`. The source folder is resolved only via
  its `dev.project.<id>` binding. Publisher failure is surfaced honestly and
  retry converges idempotently; the original Build folder/files are preserved.

Contract semantics (`FilesStackCreateRequest`): `RegisterExistingSource=false`
requires FolderId = configured Stacks root + ProjectName; `true` requires an
existing backed folder (Build folder or already-published Stacks child).
`RegisteredExistingFolder` reports whether the backing folder already existed
before the call (retry/register). `CreateArtifactAsync` on the router honestly
returns `ProviderCapabilityUnsupported` — artifact creation stays with the
existing owning-app native flows.

Safety properties, all fail-closed with no writes before validation:
current verified Home actor must own the workspace/folders (wrong actor,
account/org actor, foreign profile refused); create/register (mutating) is
separate from observe (borrowed read-only: existing fence only, no fence
creation, byte-identical tree verified in tests); stale/moved/replaced
folder, binding, fence, manifest or source link and wrong expected project
are refused on revalidation; source capture is bounded (2000 files, 32 MiB
total/file), refuses reparse entries and reserved metadata, and is idempotent
(no new commit when unchanged).

## Automated evidence (guarded, serial, CPU-only)

Logs/receipts under `/tmp/opencode/files-stacks-20261210/`:

| Check | Result |
|---|---|
| `HavenOS.Stacks.Tests` (full, incl. cherry-picked borrowed-fence tests + new registration tests) | **76/76 PASS** (`stacks-tests-2.log`) |
| `FilesStacksPublisherIntegrationTests` (new): real manual Build registration + publisher + Files provider/browser lease + borrowed observe/revalidate + retry + wrong-actor/wrong-project + stale + Spaces attach/reopen with fresh instances; pure-new and generic-existing publisher flows | **2/2 PASS** at HEAD (`publisher-integration-final.log`) |
| `NativeFilesFlowFolderSetupTests` | 10/10 PASS |
| `LocalWorkspaceFolderProvisioningTests` | 13/13 PASS |
| `DeveloperTemplateProjectEntryAdapterTests` + Flow-owner confirmed-destination tests | 6/6 PASS |
| `SpaceDevelopmentWorkspaceTests` (saved attach/reopen, explicit reattach) | 2/2 PASS |
| `HavenOS.Stacks.NativeUI.Tests` | 17/17 PASS |
| `HomeWriteClassificationTests` | 13 PASS (incl. updated nine-folder expectation); 4 pre-existing Windows-only controls FAIL on Linux by their own `Assert.True(IsWindows)` gate — unrelated to this change |

`Haven.Desktop` builds clean (guarded) and was published for the live run
(Haven.dll sha256 `2c1e3693…c7eb8` at `c679be42`).

## Live native journey (isolated candidate, Xvfb :239, private D-Bus portal)

Candidate published from `c679be42` to
`/tmp/opencode/files-stacks-live2/runtime-c679be42`, launched with isolated
`HAVEN_DATA_DIR` profile on Xvfb `:239` with a private D-Bus session and
`xdg-desktop-portal` (GTK backend) bound to `:239` so native folder pickers
mapped inside the isolated display. Earlier run 1 (candidate `7fda8ef4`)
found and fixed a real defect: the publisher hook's `ConfigureAwait(false)`
resumed the session off the UI thread and template completion failed its
Avalonia thread check *after* the Stack had already been correctly published
(manifest ProjectId `5d4f61f8…`, exact link, capture revision 2 verified on
disk). Fix `c679be426`; run 1 evidence in `/tmp/opencode/files-stacks-live/`.

Run 2 (candidate `c679be42`, screenshots in `/tmp/opencode/files-stacks-live3/`):

- Welcome → Continue locally → Not Now → Apps → Files: explicit empty-folder
  setup completed; Files root shows **9 folders including Stacks**.
- Build → New project: name `DisposableStacksCanary`, destination = Files
  workspace root (native picker), template **C# Console**, Create project.
  Each Home approval accepted once (source.read, setup.commit, per-file
  preview/create/read): `App.csproj` + `Program.cs` created on disk.
- No thread error; workbench opened. On disk:
  `Stacks/DisposableStacksCanary/.branches/stack.manifest.json` ProjectId
  `7a155062-fa7a-4a61-9358-77921a00e5c3`, exact source registration
  (backing/source folder ids, Dev project id, workspace-relative path),
  revision 2 "Register existing Build source" containing both files.
- Files tab → **Stacks** folder lists `DisposableStacksCanary` (Synced):
  the Build-created project is discoverable in the real Files provider.
- Build landing lists the saved project; reopening it works.

Seven-check self-review for this journey (agent tester, not independent human):
Entry **PASS**; Discoverability **PASS** (labelled setup/New project/Choose);
Recognition **PASS** (Stacks folder + project row labelled); Workflow
**PARTIAL** (create→publish→recognise PASS; edit/save/run live leg below);
Feedback **PASS** (pending counts, status texts); Control/recovery **PARTIAL**
(idempotent retry proven automated; live1 retained-failure honesty observed);
Accessibility/Responsiveness **NOT VERIFIED** beyond rendering and click
response on Xvfb.

### Honest residuals / NOT VERIFIED

- **Build edit/save/run in this live run: NOT VERIFIED.** After closing the
  Home permissions window with WM_DELETE and restarting, the restored/
  reopened workbench would not populate Project files and `dev.refresh`
  reported unavailable. Template files and publisher capture are verified on
  disk, and the base Build create/edit/save/run loop was previously proven
  live and in mounted tests (see `ember-independence-20261210.md`); it was
  not re-proven end-to-end in this run. This does not affect the publisher
  joint, which hooks only successful registration/template completion.
- **Spaces attach in the live UI: NOT VERIFIED by clicking.** Automated
  attach+fresh-reopen with the exact registered reference passes in
  `FilesStacksPublisherIntegrationTests` and the existing Spaces suites.
- Borrowed observation requires the Linux x64 existing-fence lane
  (Elliot `d8fd82519`); on unsupported filesystems/runtimes it fails closed
  with `CapabilityUnavailable` rather than creating a fence.
- Workspaces configured before the Stacks folder existed have no Stacks root
  and publication refuses honestly (no silent migration), matching Elliot's
  `cc6a4440a`.
- Source capture is a point-in-time snapshot at registration/template
  completion. Later Build edits are not continuously mirrored into the Stack
  tree (that is Elliot's branch-save/virtual-read work, out of scope here);
  re-registering the same Build project recaptures idempotently (proven
  automated).

## Handoff

Receiver: V8 Ember / integrator. Review this branch read-only first; do not
merge Elliot's divergent Stacks branches over it without reconciling the
borrowed-fence and setup commits already cherry-picked here (same trees for
Stacks; setup files were identical to this baseline at cherry-pick time).
Exact HEAD, receipts and residuals are recorded in the lane handoff files in
both state directories (`9to1-ember-files-stacks-20261210` and
`9to1-independence`). No other worktree, main, GPU workload or coursework was
modified; the other Embers' SDK builds were waited on via the serial lock.
