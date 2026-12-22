# Experiment trials, comparison, selection and Train qualification — product verification

**Date:** 2026-12-22
**Request:** R-0020 / `composer.experiment-trials`
**Surface:** `composer.experiment-trials`

## Implemented / mounted

- `V10ExperimentService` projects canonical `IExperimentService`
  (`rt.Experiments`) and canonical `ITrainingService` (`rt.Training`) for the
  model-training qualification/promotion/rollback path used by selection.
- Authored `Views/Pages/Experiments/Experiments.cui` and
  `ExperimentsCuiView` (`CuiRichParser` + `CuiSceneHost`).
- Mounted **Experiments** top-bar button + `experiments.trials` host in the real
  production shell (`App.UnifiedWorkspaceHost` → `BrowseNativeWorkspace` +
  `BrowseWorkspace.cui`).
- Release build: **Build succeeded, 0 Error(s)** (`/tmp/opencode/build-product-r0020c.log`).

## Real UI verification (synthetic only)

Private Xvfb `:98`; disposable profile
`/tmp/opencode/haven-r0010-profile`; source-built Release binary; synthetic
records only. No real inference or GPU job was started, no weights were trained
and no real serving model, artifact or destination was changed.

1. Clicked **Experiments** in the real Automations top bar. The authored CUI
   panel rendered with trial, outcome, compare, Train qualification and
   selection controls. Evidence: `01-panel-form.png`.
2. Clicked **Open trial** with defaults: trial `trial-1`, surface `ai-studio`,
   question “Which synthetic prompt setting is faster?”, selected inputs
   `synthetic-input-1`, `synthetic-input-2`, effective model
   `synthetic/model-a`, settings `temperature=0.2; max_tokens=256`, baseline
   `synthetic-baseline-1`, measurements latency 120ms (measured, evidence
   `synthetic://evidence/run-1`) and quality 0.82 (estimated, evidence
   `synthetic://evidence/quality-1`).
   Canonical `platform.experiments.json` recorded `trial-1` in state `running`
   with all fields, and `intel.training.json` did not change. Audit
   `experiment.trial_opened`. Evidence: `02-trial1-opened.png`,
   `platform.experiments.json`, `audit-actions.txt`.
3. Clicked **Record outcome** for `trial-1` completed with measurements
   latency 95ms (measured, evidence `synthetic://evidence/run-1`) and quality
   0.86 (estimated, evidence `synthetic://evidence/quality-2`). Canonical
   `trial-1` became `completed`, retained 3 evidence items and reported
   “Trial trial-1 completed with 2 result measurement(s), 3 evidence item(s)
   and 1 labelled limitation(s).” Audit `experiment.trial_outcome_recorded`.
   Evidence: `03-trial1-completed.png`.
4. Opened a second distinct trial `trial-2` with question “Which synthetic
   prompt setting is more accurate?”, effective model `synthetic/model-b`,
   settings `temperature=0.7; max_tokens=256`, same baseline, measurements
   latency 210ms (measured, evidence `synthetic://evidence/run-2`) and quality
   0.71 (measured). Canonical retained both `trial-1` (completed) and
   `trial-2` (running). Audit `experiment.trial_opened`. Evidence:
   `04-trial2-opened.png`.
5. Clicked **Record outcome** for `trial-2` as `failed` with failure reason
   “Synthetic trial run timed out” and no replacement measurements. Canonical
   `trial-2` became `failed` with failure reason recorded, retained evidence
   `synthetic://evidence/run-2` and retained its opening measurements; message
   “Trial trial-2 failed: Synthetic trial run timed out; retained 1 available
   evidence item(s) and 1 limitation(s).” Audit
   `experiment.trial_outcome_recorded`.
   Evidence: `05-trial2-failed-evidence-retained.png`.
6. Clicked **Compare trials** for `trial-1` vs `trial-2`. Comparison showed
   “3 configuration difference(s) and 6 result difference(s); 1 estimated
   measurement(s) are labelled”: question, effective-model and settings differ
   (surface, selected-inputs and baseline same); state, failure-reason,
   evidence (including `synthetic://evidence/run-2`), limitations and both
   measurements differ; estimated measurement listed as
   `trial-1:quality=0.86 (estimated)`. The failed run's evidence remained
   available in the result differences.
   Evidence: `06-comparison-config.png`, `07-comparison-results-estimated.png`.
7. Attempted an `experiment-result` candidate for a `serving-model`
   destination. The UI refused it: “experiments.select-result could not
   complete: An experiment result alone cannot silently replace the serving
   model; select a model-training candidate that uses Train's evaluation,
   qualification, promotion and rollback workflow.” No selection was stored.
   Evidence: `08-experiment-result-serving-refused.png`.
8. Selected `selection-1`: trial `trial-1`, candidate `experiment-result`
   version `v1`, destination `synthetic://artifacts/result-v1` (artifact).
   Canonical `selection-1` showed state `selected`, version/destination
   alongside 3 retained evidence items and limitation
   `Estimated measurement: quality=0.86`. Audit
   `experiment.candidate_selected`.
   Evidence: `09-selection1-selected.png`.
9. Clicked **Apply selection** for `selection-1` with destination succeeded
   `true` and acknowledgement “Synthetic artifact destination accepted v1”.
   Canonical `selection-1` became `applied` with acknowledgement and retained
   evidence (3)/limitations (1). Audit `experiment.candidate_applied`.
   Evidence: `10-selection1-applied.png`.
10. Selected `selection-2` (version `v2`, destination
    `synthetic://artifacts/result-v2`) and applied with succeeded `false` and
    failure “Synthetic artifact destination unavailable”. Canonical
    `selection-2` became `apply-failed`, failure recorded, retained evidence
    (3) and limitations (1), `rolledBack = false`. Audit
    `experiment.candidate_applied`.
    Evidence: `11-selection2-selected.png`, `12-selection2-apply-failed.png`.
11. Clicked **Admit Train run** with synthetic base model
    `synthetic/base-model`, hash `sha256:synthetic-base`, method `lora`,
    runtime `synthetic-runtime`, licence evidence
    `synthetic://licences/base-1`, dataset provenance
    `synthetic://datasets/dataset-1`, trainable modules `down,up`, frozen
    modules `router,shared-experts`, hyperparameters `lr=0.0001`.
    Canonical `intel.training.json` created run
    `training-65b6271a8ff34be1ace9213085016f01` in state `admitted` with
    `servingQualified = false`, `promoted = false`. The UI filled the training
    run identity field from the canonical result.
    Evidence: `13-train-admitted.png`, `intel.training.json`.
12. Clicked **Run** then **Checkpoint** (`sha256:synthetic-checkpoint`,
    `synthetic-optimizer`). Canonical run state became `running` with one
    checkpoint at step 1. Evidence: `14-train-checkpoint.png`.
13. Clicked **Evaluate** with held-out tasks `synthetic-heldout-1`,
    `synthetic-heldout-2`, baseline artifact
    `synthetic://artifacts/baseline-1`, scores 0.60 vs 0.80, evidence
    `synthetic://evidence/eval-1`, loss only `true`. Canonical evaluation
    `passed = false`, method `loss-only (not sufficient)`, run state
    `evaluated`. Evidence: `15-train-loss-only-failed.png`.
14. Clicked **Qualify serving** while evaluation had not passed. The UI refused
    it: “experiments.qualify-training could not complete: Serving
    qualification requires a passed independent evaluation.” Canonical
    `servingQualified` stayed `false`.
    Evidence: `16-qualify-refused.png`.
15. Set loss only `false` and clicked **Evaluate** again (candidate 0.80 vs
    baseline 0.60, held-out tasks). Canonical evaluation `passed = true`,
    method `held-out task comparison`, run state `evaluated`, still
    `servingQualified = false`, `promoted = false`.
    Evidence: `17-train-evaluated-passed.png`.
16. Clicked **Qualify serving** then **Promote**. Canonical run became
    `qualified` with `servingQualified = true`, then `promoted` with
    `promoted = true`; the UI showed “Promoted Train run … state promoted”.
    Evidence: `18-train-qualified.png`, `19-train-promoted.png`.
17. Selected `selection-3`: trial `trial-1`, candidate `model-training` version
    `v2`, destination `synthetic://serving/model` (serving-model), training run
    `training-65b6271a8ff34be1ace9213085016f01`. At selection time canonical
    Train state was `evaluated`, `promoted = false`; selection retained 3
    evidence items and 1 limitation.
    Evidence: `20-selection3-selected.png`.
18. Before qualification/promotion, attempted to apply `selection-3` with
    succeeded `true` and acknowledgement “Synthetic serving destination
    accepted v2”. The UI refused it: “experiments.apply-selection could not
    complete: A model-training candidate requires Train's passed evaluation,
    serving qualification and promotion before applying; an experiment result
    alone cannot replace the serving model.” `selection-3` stayed `selected`.
    Evidence: `21-apply-before-promote-refused.png`.
19. After promotion, clicked **Apply selection** for `selection-3`. Canonical
    `selection-3` became `applied` with acknowledgement “Synthetic serving
    destination accepted v2”, retained evidence (3) and limitations (1),
    `rolledBack = false`; the UI showed Train run after destination apply with
    state `promoted` and `promoted = true`. Audit
    `experiment.candidate_applied`.
    Evidence: `22-selection3-applied-promoted.png`.
20. Selected `selection-4` (same model-training `v2` and serving destination,
    Train run promoted at selection) and applied with succeeded `false` and
    failure “Synthetic serving destination rejected v2”. Canonical
    `selection-4` became `apply-failed`, `rolledBack = true`,
    `trainingState = rolled-back`, `trainingPromoted = false`; canonical Train
    run became `rolled-back` with `promoted = false`, and the UI message
    confirmed the run was rolled back through Train's rollback workflow so the
    serving model was not silently replaced. Audit
    `experiment.candidate_applied`.
    Evidence: `23-selection4-apply-failed-rolledback.png`,
    `intel.training.json`.
21. Clicked **Open selection** for `selection-4`; the persisted
    apply-failed/rolled-back selection reopened from canonical state.
    Evidence: `24-selection4-opened.png`.

## Notes

- All references are synthetic; Train operations only recorded canonical
  bookkeeping state and started no GPU/inference workload.
- No Connect/Planner or other cross-request blocker is involved in this request.
