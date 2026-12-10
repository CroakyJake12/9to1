# V8 parity and consolidation · active checkpoint

Goal: complete Specification V8 parity and canonical consolidation in
`private/ember-v8-consolidation-20261210` (candidate based on main
`c60d8b75e91986b0d4eae3e087295ba8cc2fb7ae`). Owner superseding order
10 Dec 2026 13:50 GMT. Ember 3 owns Files–Stacks publisher and native
independence acceptance (`private/ember-files-stacks-20261210`, preliminary
`7fda8ef407ffcba363d61bfeaeae08e167d816f8` — not assumed accepted).

Authority: `docs/specification/owner-references/2026-12-10-v8/README.md`
(Specification V8 SHA-256 `3f56f8c5…`, Atlas V8 SHA-256 `0c604f26…`).
Progress/ledger: `docs/development/ember-v8-consolidation-20261210.md`.
Archive: `/home/jacob/Documents/9to1-v8-consolidation-archive-20261210/`
(bundle verified + restoration-tested, dirty patches, untracked tar).

Prior `.goal/CURRENT` and `ATLAS-V6-ACTIVE.md` preserved under
`.goal/revisions/2026-12-10-before-v8/`.

## Final state (updated 2026-12-10 ~17:35 GMT)
Candidate integrated to LOCAL main `e69d82911` (fast-forward only, no
push - not authorised; origin/main still `c60d8b75e`). Ember 3
publisher integrated via reviewed receipt. Verification: CUI
workspace 15/15; Desktop targeted 10/10; GamesWorkspaceTests 13/13;
CuiMenuFocusTests 5/5 (incl. new detach-idempotence regression);
publisher 2/2; Stacks 81/81; workbench class 117 pass/1 documented
skip; native-agent suites green (see ledger).
Games V3.1 native-verified on final7/final8: entity toolbar,
snap-toggle, dead-action delegation fixed (diagnosed by
instrumentation). Camera settings popup RESIDUAL: opens
programmatically, invisible natively under 3 hostings; recorded.
Spaces Atlas tour (37 screens) native on final8: 14 VERIFIED
(chat/compose/emoji/formatting/attach/permissions/specialists/
temporary/study/manage/tasks-route et al.), menu-detach Escape
crash found+fixed+verified, Assistant-route mount desync defect
and Research/Shopping generic-shell gaps recorded in ledger
counted checklist. Populated running/subagent/generated-file
states NOT VERIFIED (Ember 3 owns live Dulche acceptance).
Independent agent review COMPLETE (separate opencode run): Goals
1/2/4 FAIL, 3 NOT VERIFIED on screenshot evidence alone; valid
defects accepted in ledger. Supplementary final8 captures after
review verify Games move/properties and Build Done-return;
game-template/run and populated Spaces states remain NOT
VERIFIED in our evidence. Review archived:
archive native-joint/independent-review.md.
Remaining: 160 branches / 271 worktrees retained (unique/dirty/
detached/active). Archive verified:
`/home/jacob/Documents/9to1-v8-consolidation-archive-20261210/`
(screenshots incl. native-joint/spaces-tour/).
Assistant desync fixed+verified (selection revert on refusal);
camera settings rebuilt as in-page CUI panel, fully verified
(slider/attach/detach/reset/toggle). Remaining: Research/
Shopping dedicated surfaces, Assumptions Bank, Export Recovery,
generated-files receipts, populated subagent/thinking/running
(needs Root composition + live runs; Ember 3 lane).
Research dedicated surface implemented+verified (plan/sources/
findings/report/outputs/review, persisted across restart).
Remaining Spaces: Shopping surface, Assumptions Bank, Export
Recovery, populated subagent/thinking/running/generated-files,
populated Assistants (Root composition).

## Update 2026-12-10 ~19:40 GMT (post-restart resume)
Server restart wiped /tmp/opencode (runtimes/logs); committed
sources intact. Republished runtime-final22 from 5ba1f9208;
recreated launch infra (Xephyr :97 nested, private portal bus,
HAVEN_DATA_DIR profile; Xvfb/xdotool absent in this env -
Xlib XTEST used for input).
Shopping dedicated surface implemented+native-verified (final21;
ledger). Assumptions Bank implemented (5ba1f9208: filters,
provenance cards, confirm/correct/revision-history/apply,
honest states; per-task settings-store persistence) +
new mounted test SpaceTaskWidgetAssumptionsTests PASS 1/1
(load/search/time-filter/confirm-persist/correct->Received/
apply->Applied). Native final22 (ab-* archived): shell/Spaces/
Agent route verified; task send without model creates no task
record (honest), so populated bank pixels remain NOT VERIFIED
pending live-task lane. Commits 5ba1f9208 + 5d8a747ae;
LOCAL main fast-forwarded to 5d8a747ae (clean, no push;
origin/main still c60d8b75e). Remaining: Export Recovery,
generated-files receipts (populated), populated subagent/
thinking/running, populated Assistants + populated Assumptions
(Root composition/live lane), Shopping candidate/offer/purchase
(provider lane).
