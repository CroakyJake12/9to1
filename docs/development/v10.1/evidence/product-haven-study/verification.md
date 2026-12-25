# Haven Desktop — Study production workspace and Team visibility V10 verification

**Verified:** 2026-12-25T12:00:43.863351+00:00

**Workflow ID:** `product.haven-study-ui.study-contract-catalogue-topics-team-visibility`

## Integration

- `V10StudyService` consumes canonical `V10Runtime.SpacesStudy`; registered in `App.axaml.cs` and passed from `SpacesBrowseAppContentSession.Study.cs` into `StudyWorkspaceView`.
- Real production `StudyWorkspace.cui` renders `study-v10-contract` with Refresh Study contract action (`study.v10.*` bindings in `StudyWorkspaceView`).
- `V10TeamVisibilityService` consumes canonical `V10Runtime.SpacesTeamVisibility`; production Settings Assistant contract card renders Team message visibility All/Relevant/None controls with canonical selection/sentence/semantics.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Opened `9to1://spaces/selected/b1000000-0000-0000-0000-000000000001`: real production **Study** workspace rendered with sidebar and **Study contract integrity (V10)** panel — `study-v10-contract.png`.
2. Clicked **Refresh Study contract**: canonical V10 Study contract state displayed (retained views/shared composer/sidebar/action row/Overview panels/below/Response modes/icons/accent/source group/mode-change preservation; subject catalogue rules; import review/preview mapping/commit/invalid issue; topic management columns/actions/dialogs/ordering/unlink/add fields/Not assessed) — `study-v10-contract.png`.
3. Created a real subject **Mathematics** via Subject name + **Create subject**; production workspace opened the subject with Topics table (General default topic), Import structure and Add a topic panel — `study-subject-created.png`.
4. Added topic **Algebra** in Section **Section A**; row appeared Not assessed with 0 recorded sessions/minutes and visible Rename/Study actions — `study-topic-added.png`.
5. Opened **Import structure**; clicked **Preview import** with empty text: inline issue `Enter at least one topic, one per line.` appeared, hierarchy stayed editable and no commit was offered — `study-import-empty-error.png`.
6. Entered valid hierarchy `Section B > Geometry`, clicked Preview import: text stayed visible, table showed Section B / Geometry / **New user-defined topic**, explanatory note and filled **Add reviewed topics** — `study-import-preview.png`.
7. Clicked **Add reviewed topics**: existing General and Algebra retained, new Section B / Geometry added, all Not assessed — `study-import-committed.png`.
8. Clicked **Rename** on Algebra: focused Rename topic dialog opened with identity/records retention note; typed `Algebra II` and saved; row updated retaining Section A and Not assessed, focus returned to Add a topic — `study-rename-dialog.png`, `study-rename-saved.png`.
9. Relaunched against the same profile and reopened Study: subject Mathematics persisted with 3 topics; opened subject and observed General/General, Section A/Algebra II, Section B/Geometry persisted; final log clean — `study-relaunch-persisted.png`, `study-relaunch-topics.png`.
10. In production **Settings → Tabs & address** Assistant contract card, Team message visibility rendered All/Relevant/None with Relevant primary, selection-naming sentence and presentation-only semantics; clicking All updated selection/sentence/outcome — `team-visibility-default.png`, `team-visibility-all.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **335/335 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Study UI evidence covered subject creation, topic add, import empty-error recovery/preview/commit, rename and relaunch persistence; Overview/Progress/Revision Bank/Planner session flows, full subject identity edit/source-version, move/unlink/arrows and mixed Existing-topic mapping were not separately clicked and remain canonical contract verified.
- Team visibility evidence is the real Settings Assistant contract card; the full Assistants Home route remains blocked by the installed Spaces package dependency.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
