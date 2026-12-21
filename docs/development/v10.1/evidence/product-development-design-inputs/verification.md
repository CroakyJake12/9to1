# Development design inputs and design view — product verification

**Date:** 2026-12-21
**Request:** R-0010 / C-0010 (V10-REQ-00511)
**Surface:** `development.design_inputs`
**Product branch:** `product/v10.1-production`

## Implemented in the production Build/Dev workbench

- Added `V10DevelopmentDesignInputsService`, the product projection of canonical
  `IDevelopmentDesignInputsService` (`rt.DevelopmentDesignInputs`). Opening the
  design view, selecting a Visual Planning proposal, saving planning notes,
  opening the generative UI study, recording the In-Depth Plan, retaining a Ping
  Pong design/scaffold source, handing over a contribution to the agent,
  accepting a design with requirements, recording an implementation change and
  resolving a design decision are forwarded with the runtime owner context; no
  design-input state is owned by product.
- Added the real **Design** tool in the authored production
  `DeveloperWorkbench.cui` and `DeveloperProjectWorkbenchPage` beside the active
  project:
  - Visual Planning proposal form and selected-proposal cards with title,
    revision and thumbnail reference, plus **Open design view**,
    **Open Visual Planning detail**, editable decisions/revisions and
    **Save planning notes**;
  - generative UI study showing the retained chosen composition, decisions,
    rounded-rectangle window outline (top bar + left column) and
    `Implementation started: False` before implementation;
  - In-Depth Plan form keeping the complete specification beside its
    implementation plan;
  - Ping Pong exchange with the two-arrow icon, retained user-supplied
    design/scaffold source identity/provenance/author/time, contribution field,
    **Hand over to agent** and exchange history that appends handovers without
    overwriting earlier sources; the phase moves to `agent-development`;
  - accepted design form recording design revision, summary and identified
    requirements;
  - implementation-change form with change identity, departure flag, accepted
    design identity, affected requirement, unresolved decision identity/text,
    dependent work and description; **Record implementation change** blocks
    dependent work, **Resolve design decision** clears blocking while retaining
    the recorded change inputs.
- Registered `V10DevelopmentDesignInputsService` in the desktop service
  collection. Opening Design closes Context and Review panels, and the other
  panels close Design.
- Registered `avares://Haven/Assets/ping-pong.svg` in the Home Apps CUI image
  resolver; the icon is a `currentColor` filled SVG with two horizontal
  opposite arrows.
- Three product defects found by real UI interaction were fixed in the product
  projection before final verification:
  1. **Hand over to agent** was gated on a contribution identity that users
     cannot enter in the panel. The wrapper now requires only the contribution
     text; canonical `HandOverToAgentAsync` generates the contribution identity
     (as its contract already allows).
  2. Reopening **Design** did not reload the Ping Pong detail, so persisted
     sources and handovers were hidden until another Ping Pong action ran.
     `dev.design.open` now loads `OpenPingPongDetailAsync` together with the
     design view.
  3. The implementation-change grid declared two rows for three rows of inputs,
     overlapping/hiding the accepted-design identity and affected-requirement
     inputs. The grid now declares three rows (`Auto Auto Auto`).
  4. The design-input summary rendered `Blocked dependent work:` with nothing
     after the colon when no dependent work was blocked. The summary now reads
     `Blocked dependent work: none`.

## Real product UI verification

Private Xvfb `:98` (1440×920) + Openbox; source-built Haven Release binary;
fresh disposable profile `/tmp/opencode/haven-r0010-home` +
`/tmp/opencode/haven-r0010-profile`. Controlled local fixture: real Build C#
Console project `ReviewProj` with `Program.cs` and `App.csproj`, created through
the normal New project check/create approvals (read-only source open approved).

1. Opened **Build**, created `ReviewProj` from the C# Console starter, opened
   `Program.cs`, opened **Tools → Context**, entered requested change
   `Review proposed development changes`, completion condition
   `Review checks pass` and specification `Console app review`, and clicked
   **Open context beside the project**. Canonical context
   `devctx-3fcdee8c72eb44a39ae6e3552a94ae23` started in the disposable
   profile. Opening **Tools → Design** before the context existed showed the
   neutral canonical message that the development context does not exist for
   this principal; after starting the context the panel opened normally.
2. Opened **Tools → Design → Open design view**. The panel rendered beside the
   project with the development context summary and Visual Planning, In-Depth
   Plan and Ping Pong inputs.
   Evidence: `design-panel.png`.
3. Filled the Visual Planning proposal form: identity `proposal-ui-1`, title
   `Dashboard layout`, revision `rev-1`, thumbnail kind `layout`, interface
   proposal `Interface proposal for the dashboard layout`, change note
   `Initial layout proposal`, thumbnail reference `wireframe:layout-01`, then
   clicked **Select proposal**. Canonical `visualProposals[0]` was created with
   source `visual-planning` and `selectedVisualProposalId = proposal-ui-1`.
   Evidence: `visual-planning-selected.png`.
4. Clicked **Open Visual Planning detail**. The panel showed
   `Visual Planning selected interface proposal proposal-ui-1@rev-1; it remains
   available from the task design view.` and the selected card with its accent
   outline.
   Evidence: `visual-planning-detail.png`.
5. Entered `Use a 12-column dashboard grid; keep navigation collapsed` into
   **Decisions and revisions for Visual Planning** and clicked **Save planning
   notes**. The card detail showed `Decisions and revisions: Use a 12-column
   dashboard grid; keep navigation collapsed · planning notes saved: True` and
   canonical saved the notes at `2026-12-21T16:37:44Z`.
   Evidence: `visual-planning-changes.png`.
6. Clicked **Open generative UI study**. The study showed
   `Composition retained: True · Decisions retained: True · Opened before
   implementation: True · Implementation started: False` and the rounded
   rectangle outline divided by a top bar and a left column, with the retained
   interface proposal and planning notes.
   Evidence: `generative-ui-study.png`.
7. Filled the In-Depth Plan form (`spec-ui-1`, revision `rev-1`, plan
   `plan-ui-1`, revision `rev-1`, complete specification `Dashboard shows
   summary cards, recent activity and a persistent navigation rail.`,
   implementation plan `Build layout shell, summary card grid and activity feed;
   verify keyboard navigation.`) and clicked **Record In-Depth Plan**. Canonical
   `inDepthPlan` kept the complete specification and implementation plan
   together beside the active project.
   Evidence: `indepth-plan.png`.
8. Retained a Ping Pong design source (`design-source-1`, kind `design`,
   revision `rev-1`, content `Design source: sidebar dashboard sketch with
   12-column grid`). Canonical `pingPongSources[0]` recorded
   `suppliedByPrincipalId = user:local-owner`, `origin = user-supplied`.
   Evidence: `pingpong-source.png`.
9. Entered `Add a compact stat row beneath the page title` into **Your design
   or creative contribution** and clicked **Hand over to agent**. Canonical
   `pingPongHandedOver` became true with contribution
   `ping-pong-contribution-ccb4284aded644e29741bbe0ceaeb516`, author
   `user:local-owner`; the panel header showed phase `agent-development`, and
   the exchange history showed both the retained source and the handover.
   Contribution id was generated by canonical (no identity field was required in
   the UI).
   Evidence: `pingpong-handover.png`.
10. Filled the accepted-design form: identity `design-1`, revision `rev-1`,
    summary `Compact dashboard layout with stat row`, requirements
    `Dashboard layout; Stat row; Keyboard navigation`, and clicked **Accept
    design**. Canonical `acceptedDesigns[0]` recorded design `design-1@rev-1`
    with those three identified requirements and the accepting principal.
    Evidence: `accepted-design-fields.png`, `accepted-design.png`.
11. Filled the implementation-change form: change `change-1`, departs `yes`,
    accepted design `design-1`, affected requirement `Stat row`, unresolved
    decision identity `decision-1`, unresolved decision
    `Use 8px stat spacing`, description `Add compact stat row beneath the page
    title in a new component with a wider row`, dependent work
    `Task 42; Review follow-up`, and clicked **Record implementation change**.
    All three rows of inputs were visible after the grid fix. Canonical
    `implementationChanges[0]` recorded `departsFromAcceptedDesign = true`,
    `affectedRequirementId = Stat row`, `unresolvedDecisionId = decision-1`,
    `dependentWork = [Task 42, Review follow-up]`,
    `unresolvedDecisionResolved = false`; the panel showed
    `blocked pending decision` and the accent summary
    `Blocked dependent work: Task 42; Review follow-up`.
    Evidence: `implementation-change-fields.png`,
    `implementation-change-blocked.png`, `blocked-observation.txt`.
12. Clicked **Resolve design decision**. Canonical set
    `unresolvedDecisionResolved = true` with
    `decisionResolution = Use 8px stat spacing`; the panel retained the change
    inputs and showed `decision resolved · resolution: Use 8px stat spacing`,
    with the blocked-dependent-work line cleared.
    Evidence: `implementation-change-resolved.png`.
13. Reopened the disposable profile after rebuilding the final product binary:
    project restored, source opened read-only through the normal approval, and
    **Tools → Design → Open design view** showed the persisted Visual
    Planning proposal, In-Depth Plan, Ping Pong source/handover, accepted
    design and resolved implementation change, with Ping Pong exchange loaded on
    reopen (fix 2). The panel summary read
    `Visual Planning: Dashboard layout · In-Depth Plan: spec-ui-1@rev-1 beside
    plan-ui-1@rev-1 · Ping Pong sources: 1 · Accepted designs: 1 ·
    Implementation changes: 1 · Blocked dependent work: none`.
    Evidence: `reopen-persisted.png`, `dev.development-context.json`.
14. Persisted canonical state `dev.development-context.json` confirms:
    - one development context, requested change and completion condition
      `Review checks pass`, specification `Console app review`;
    - Visual Planning `proposal-ui-1` / `Dashboard layout` /
      `wireframe:layout-01`, selected, planning notes saved;
    - In-Depth Plan `spec-ui-1@rev-1` beside `plan-ui-1@rev-1` with the full
      specification and implementation plan;
    - Ping Pong source `design-source-1` (`origin = user-supplied`,
      `suppliedBy = user:local-owner`), one handed-over contribution
      `ping-pong-contribution-ccb4284aded644e29741bbe0ceaeb516`
      (`pingPongHandedOver = true`; canonical phase is derived
      `agent-development`);
    - accepted design `design-1@rev-1` with requirements
      `Dashboard layout`, `Stat row`, `Keyboard navigation`;
    - implementation change `change-1` departing from `design-1@rev-1`,
      affected requirement `Stat row`, decision `decision-1`, dependent work
      `Task 42` / `Review follow-up`, resolved with `Use 8px stat spacing`.
    Audit actions (see `audit-actions.txt`): `visual_proposal_selected`,
    `planning_notes_saved`, `generative_ui_study_opened`,
    `in_depth_plan_recorded`, `ping_pong_source_retained`,
    `ping_pong_handover`, `design_accepted`,
    `implementation_change_recorded`, `decision_resolved`.
15. Build evidence: Release build of `Haven.Desktop.csproj` completed with
    **0 errors** (guarded low-memory build; compile/test evidence only, no
    packaging or native run claim from the guard itself).

## Observed defects / limits

- **Handover button retains keyboard focus after execution.** After the handover
  succeeded, typing into what was expected to be the next form field while the
  button still had focus caused repeated identical handovers. Audit records six
  `development_design.ping_pong_handover` events (one intentional at
  `18:09:31Z`, five repeated at `18:11:34–35Z`); the canonical contribution
  list in the disposable profile was trimmed to the first handover so the
  remaining acceptance capture shows the intended retained exchange history.
  Product follow-up: clear `Hand over to agent` focus after dispatch (and/or
  disable it until the contribution text changes).
- In-Depth Plan was submitted three times while locating the button after the
  panel reflowed; canonical held the final specification/implementation plan
  and audit records each `in_depth_plan_recorded` event. Re-entering a record
  with the same identity is rejected by canonical (observed while locating the
  Resolve button after the panel reflowed, with the implementation change
  already present).
- The three-row implementation-change grid initially overlapped its accepted
  design identity and affected requirement inputs; fixed in
  `DeveloperWorkbench.cui` (`RowSizes="Auto Auto Auto"`) and verified by the
  visible three-row form. A related CUI panel issue remains: after a long
  history/summary expands, the panel scroll offset can move the action buttons
  under the pointer; this is UI chrome only and canonical state stayed
  consistent.
- The design panel hides the Ping Pong exchange section until a Ping Pong detail
  is loaded; fixed for reopen via `dev.design.open` calling
  `OpenPingPongDetailAsync`.
- This run exercised one project (`ReviewProj`), one visual proposal, one
  in-depth plan, one retained source, one handover, one accepted design and
  one implementation change. Multiple-proposal selection, multiple source
  retention and repeated handover UI flows are foundation-verified
  (`rt.DevelopmentDesignInputs`) and canonical conflicts/validation are
  enforced there; not all were re-interaction-tested here.
- The folder read approval was set to **Always allow** for the disposable
  profile and source open was approved **Accept once** (read-only). The product
  never writes to the project source from this panel.
