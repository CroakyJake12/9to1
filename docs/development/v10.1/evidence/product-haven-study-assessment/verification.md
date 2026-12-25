# Haven Desktop — Study assessment, practice, progress, source policy and Revision Bank V10 verification

**Verified:** 2026-12-25T12:54:06.164315+00:00

**Workflow ID:** `product.haven-study-ui.assessment-practice-progress-revision`

## Integration

- `V10StudyService.ApplyAssessmentAsync` consumes canonical `V10Runtime.SpacesStudyAssessment`; registered in `App.axaml.cs`.
- `StudyWorkspaceView` refreshes both `SpacesStudy` and `SpacesStudyAssessment` via the existing **Refresh Study contract** action and exposes `study.v10.assessment` / `study.v10.assessmentOutcome`.
- Real production `StudyWorkspace.cui` renders the canonical study/assessment contract inside **Study contract integrity (V10)** on Study Space and Revision Bank routes.

## Real workflow (private Xvfb :97 + Openbox, disposable profile)

1. Launched source-built Haven Release, clicked Continue locally, entered `9to1://spaces/selected/b1000000-0000-0000-0000-000000000001`; real Study Space workspace rendered with V10 contract panel.
2. Clicked **Refresh Study contract**: canonical V10 Study assessment state rendered with all seven sections satisfied=True — assessment title/scope/permitted-aid, Test prep timed/pause/Forms-summary/start-vs-Open-Forms/no auto-start/unavailable explanation; attempt timing/questions/Answer & working/Pause-Resume/Review confirmation/Submit once/same attempt; result Submission retained badge/marking warning/Retry/Open Forms/Back to Study/confidence separate/raw policy; Learn/Practise/hint/sources/Topic evidence/draft-vs-submit/feedback/hints not unaided/failed evaluator; tracker chips/Paper Builder/summary cards/search-filters/rows/proficiency/details/confidence/progress/Revise These/raw policy; source policy Response order/segments/My sources vs Wider knowledge/inspection/unready revocation holding; Revision Bank categories/Create New/cards/owner viewer/remove/Decks flip-not-recall/Planner schedule-not-completion. Screenshot `study-assessment-contract.png`.
3. Selected **Revision Bank** in production Study sidebar: real Revision Bank workspace rendered title/subtitle/empty resources state and canonical V10 study/assessment contract panel — `study-assessment-revision-bank.png`.
4. Relaunched against same profile, reopened Study, selected Revision Bank and clicked Refresh Study contract: workspace/panel reloaded cleanly with no exception/failure lines — `study-assessment-relaunch.png`.

## Verification commands

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:4 --nologo` → **0 errors**, 1 pre-existing WebRtcVadSharp warning (`desktop-release-build.txt`).
- V10 Host runtime verification: **336/336 passed** (`docs/development/v10.1/evidence/runtime-verification.json`).

## Limits (not claimed)

- Rendered production-surface evidence is the canonical V10 Study/assessment contract panel on real Study/Revision Bank routes; actual Test prep/attempt/result/Learn/Practise/tracker/source-policy controls were not separately clicked.
- Revision Bank was entered with no saved resources in the fresh disposable profile; Create New/resource card/Decks/Planner interactions remain canonical contract verified only.
- Complete acceptance and independent QA remain pending (independent QA 0/2,978 VERIFIED).
