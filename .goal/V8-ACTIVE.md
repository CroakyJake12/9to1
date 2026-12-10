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

## Final state (2026-12-10)
Candidate integrated to LOCAL main `b19db405c` (no push - not authorised).
Ember 3 publisher integrated via reviewed receipt (4147645b1 line).
Verification: guarded builds OK; CUI workspace 15/15; Desktop targeted
10/10; Games regression 32/32; publisher integration 2/2; Stacks 81/81;
native Xvfb launch + screenshots archived. Workbench class 111 pass /
4 baseline-identical merge defects tracked in ledger (not parity
regressions). Cleanup: 365->160 branches, 389->271 worktrees (proven
merged/equivalent + clean only). Remaining: 160 branches / 271 worktrees
are unique, dirty, detached, submodule or active lanes - retained.
Live joint clickthrough on candidate runtime VERIFIED (Build create ->
approvals -> publisher Stacks project -> Files listing; Edit-layout
tiles native). Workbench defects all resolved (117 pass/1 documented
skip). Games entity toolbar, camera settings menu and contents strip
implemented + tested (Games regression 43 pass). NOT VERIFIED:
independent human UI/UX review (unavailable), native Games screenshot
of new overlays, Build Collaborate/Version-history/Comments (no real
workbench surfaces exist; not fabricated).
