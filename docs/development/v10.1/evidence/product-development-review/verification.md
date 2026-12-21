# Development review and verification workspace — product verification

**Date:** 2026-12-21
**Request:** R-0009 / C-0009 (V10-REQ-00510)
**Surface:** `development.review`
**Product branch:** `product/v10.1-production`

## Implemented in the production Build/Dev workbench

- Added `V10DevelopmentReviewService`, the product projection of canonical
  `IDevelopmentReviewService` (`rt.DevelopmentReviews`). Open workspace,
  propose edit, select file, open file, save, commit, deploy, record run/test
  output, open conflict, resolve conflict, record check result and open result
  summary are forwarded with the runtime owner context; no review state is owned
  by product.
- Added a real **Review** tool in the authored production
  `DeveloperWorkbench.cui` and `DeveloperProjectWorkbenchPage` beside the
  active project:
  - changed-file list from the canonical workspace with the selected file,
    change kind and separate proposed-edit / saved-change / commit / deployed
    state labels;
  - **Open file** navigation at the affected location, with the workbench
    opening the real source tab and moving to the canonical line/column;
  - selected difference shown beside the active project conversation;
  - **Propose edit** form (path, change kind, difference, affected location,
    proposed content);
  - selected-change lifecycle inputs and **Save change**, **Commit change**,
    **Deploy version** actions, each reflected as a separate state;
  - **Record run output** and **Record test output** controls that store the
    actual output/exit code against the shared `project-terminal` and
    `project-preview` surfaces, with run and test outputs shown separately;
  - conflict-review form and **Open conflict review**; conflicting
    contributions open conflict review before replacement with explicit
    **Keep current**, **Replace with incoming** and **Merge** actions and
    disabled replacement while open;
  - check-result form and result summary showing recorded checks, linked check
    references and checks that could not run with their reason.
- Registered `V10DevelopmentReviewService` in the desktop service collection.
  Opening Review closes the Development context panel and opening the context
  closes Review; both use the same canonical `devctx-<projectId>` context.
- Reused existing canonical review state in `dev.development-context.json`
  (`changedFiles`, `selectedFileId`, run/test output fields, `conflicts`,
  `checks`); no duplicate store was introduced.

## Real product UI verification

Private Xvfb `:98`; source-built Haven Release binary; fresh disposable profile
`/tmp/opencode/haven-r0009-home` + `/tmp/opencode/haven-r0009-profile`.
Controlled local fixture: real Build C# Console project `ReviewProj` with
`Program.cs` and `App.csproj`.

1. Opened **Build**, created `ReviewProj` from the C# Console starter through the
   normal New project approvals, opened `Program.cs`, opened **Tools → Context**
   with requested change `Review proposed development changes`, completion
   conditions `Review checks pass` and specification `Console app review`, and
   started the canonical development context.
2. Opened **Tools → Review** and clicked **Open review workspace**. The real panel
   rendered beside the editor with Open review workspace, Load result summary,
   Propose edit, selected-change lifecycle and run/test output controls.
   Evidence: `review-panel.png`.
3. Filled the Propose edit form with a real project path and clicked
   **Propose edit**. The changed-file list showed `Program.cs` selected as
   `modified`; the selected detail showed change kind, affected location
   `Program.cs:1:1`, separate states
   `Proposed edit: proposed · Saved change: unchanged · Commit: not-committed · Deployed: not-deployed`,
   the difference `Old line -> Console.WriteLine(Hello world);`, and the canonical
   message that proposed, saved, commit and deployed version states remain
   separate.
   Evidence: `review-proposed-changed-file.png`.
4. Clicked **Open file** on the changed file. Canonical `OpenFileAsync` returned
   `Navigated=true` with affected location `Program.cs:1:1`; the panel showed
   **“Opened file Program.cs and navigated to affected location
   Program.cs:1:1.”**, the real source tab opened after the ordinary read
   approval, and the workbench status showed **“Moved to 1:1 in the current
   source draft.”**
   Evidence: `review-open-file-navigation.png`.
5. Clicked **Save change**, then committed with `commit-abc` via
   **Commit change**, then deployed `v-1.0.0` via **Deploy version**. The
   selected-file detail changed independently at each step:
   `Proposed edit: proposed · Saved: saved · Commit: committed (commit-abc) · Deployed: deployed (v-1.0.0)`.
   Evidence: `review-separate-lifecycle-states.png`.
6. Ran the real local command `dotnet --version` (observed output `10.0.301`,
   exit code `0`) and recorded it with **Record run output**. The panel showed
   `Run · output surface: project-terminal · recorded`, the command, actual
   output `10.0.301` and `Exit code: 0`, while Test remained `not-run-yet`.
   Then ran `printf "Passed 2 fixture checks"` (observed output
   `Passed 2 fixture checks`, exit code `0`) and recorded it with
   **Record test output**. The panel showed
   `Test · output surface: project-preview · recorded` with its own actual output
   and exit code, while the run output remained unchanged.
   Evidence: `review-run-test-output.png`.
7. Entered incoming contribution `contribution-77`, author `actor-liam` and content
   `incoming from liam`, then clicked **Open conflict review**. Canonical
   `conflicts[0]` became:
   - `conflictId = conflict-e0e21a4468dc4eaf959f7d3468664f0d`,
   - `state = open`, `replacementBlocked = true`, `reviewOpened = true`,
   - `currentContent = Console.WriteLine(Hello world);`,
   - `incomingContent = incoming from liam`, `incomingAuthor = actor-liam`.
   The panel showed the current/incoming content and **Keep current**,
   **Replace with incoming** and **Merge** actions; the file content was not
   replaced before review.
   Evidence: `review-conflict-open.png`.
8. Clicked **Replace with incoming**. Canonical conflict state became `resolved`,
   `resolution = replace-with-incoming`, `replacementBlocked = false`, the
   conflict actions disabled, and the selected changed file's `content` and
   `diff` updated to `incoming from liam` with `savedChangeState = saved`; the
   panel showed the resolved message.
   Evidence: `review-conflict-resolved.png`.
9. Recorded check `check-build` (`Build`, `passed`, output
   `Build succeeded.`, link `check://build/123`), then check `check-preview`
   (`Device preview`, `could-not-run`, reason
   `The selected preview device is offline.`). The result summary showed
   `Result summary · 2 recorded check(s)`, the passed check with output and
   linked check, the could-not-run check with its reason, and:
   `Linked checks: check://build/123`
   `Could not run: check-preview`
   `Result summary links 1 check(s) and identifies check(s) that could not run: check-preview.`
   Evidence: `review-result-summary.png`.
10. Reopened the same disposable profile after the final rebase onto platform
    main `a91808342`: the project restored, **Tools → Review → Open review
    workspace** showed the persisted changed file, all separate lifecycle
    states, the resolved difference `incoming from liam` and the recorded summary
    message. Final product commit `18f1d61c4` built with **0 errors**.
    Evidence: `review-final-reopen.png`.
11. Persisted canonical state `dev.development-context.json` (copied alongside)
    confirms one context `devctx-01e3c75d82554dc4ae4913a0681c5526`, one changed
    file `Program.cs` with all separate lifecycle states and committed/deployed
    identities, run output `10.0.301`, test output `Passed 2 fixture checks`,
    resolved conflict `conflict-e0e21a4468dc4eaf959f7d3468664f0d`, and both checks
    with linked/could-not-run results. Audit actions recorded (see
    `audit-actions.txt`): `started`, `edit_proposed`, `file_opened`,
    `change_saved`, `change_committed`, `version_deployed`, `control_output`,
    `conflict_opened`, `conflict_resolved`, `check_result`.

## Limits / defects

- This run exercised one changed file (`Program.cs`). Multiple changed-file
  selection refresh is foundation-verified and the list is a real canonical
  Repeat, but adding and selecting a second file was not interaction-tested in
  this pass.
- `Open file` triggered the ordinary read approval for `Program.cs`; after the
  approval it opened the real source tab and moved to `1:1`. The source editor
  text remains the actual project file; the proposed/review content and diff
  live in canonical review state and do not overwrite the project file.
- The run/test controls record the actual output from commands executed in the
  controlled local environment; they do not launch a separate project process
  from this panel and do not claim the workbench Run target executed them.
- The result summary is projected from the canonical recorded checks and message;
  there is no separate list operation for old summaries beyond opening the
  current context summary.
- Unknown file and foreign-context neutral errors, invalid check link/reason and
  invalid conflict resolution are canonical/foundation verified; product displays
  the canonical error message without creating a local review record.
