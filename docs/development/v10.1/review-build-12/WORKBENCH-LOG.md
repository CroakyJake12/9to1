# 9to1 Workbench log — Review Build 12 / 13

Durable integration log for the Principal Coordinator session `ses_d482777bdffd7l2klur53WnovO`. Append entries; never delete earlier entries.

## 2026-12-27 14:36 UTC — Step 0 pre-flight complete

### Git state
- Authoritative local `main`: `a87e29455875edbfce4c4fb4ba6eca244f9fbf9b` at `/home/jacob/Documents/GitHub/9to1-worktrees/consolidated-review-20261224`.
- `git ls-remote origin main`: `a87e29455875edbfce4c4fb4ba6eca244f9fbf9b` — local == remote.
- Integration checkout `git status --short --ignore-submodules=all`: clean (no tracked/untracked source changes). Legacy Avalonia gitlinks share stale worktree metadata; use `--ignore-submodules=all`, never rewrite them.
- Pre-existing `/home/jacob/Documents/GitHub/9to1` checkout remains on `v10.1-shared-foundations` with earlier uncommitted work (BrowseChrome.cs + surface registers + QA artifacts). NOT touched, NOT overwritten. Coordinator integration uses the `main` worktree above.
- `AGENTS.md` read in full: interaction-first acceptance directive effective 12 Dec 2026; CUI/Haven/Dulche/shared-services architecture; donor parity rules; preserved V8 authority.

### Review 11 fixes verified intact on `main`
- Spaces store ownership: `4a34104d4` (provision new-empty Spaces store ownership for fresh profiles; strict ownership review preserved for existing stores) is an ancestor; `OriginalSpaceRequestPolicySource.cs:106` still fails closed with `SPACE_POLICY_STORE_OWNERSHIP_UNAVAILABLE`, and `NewChatPage.ResponseFailure.cs:20` routes the error to Home review.
- Model context reporting & profile setup: `127d39715` (resolve context metadata; open added profiles; Home sees new empty local settings store), `ec399e8ab` (follow current Dulche installation into exact profile; simplify saved context), `b30f19c6b` (Edit again on saved-context profiles; `contextCanEdit` binding) are ancestors. `Discover.cui` on `main` contains `discover-model-profile`, `profile-tab-general/behaviour/runtime/access`, `profile-context-*`, `cloud-limit`, `cloud-model-choice`. `git status` clean, no local modifications.

### Workers & live sessions inspected
- W1 `9to1 Independence` — `ses_d4826fb4bffdmfhGWKG0zchg7V` — OpenScale #1 — active on its branch.
- W2 `9to1 Donor Parity` — `ses_d4826cfe0ffdihZhYcHXmtMrAD` — OpenScale #2 — active on its branch; received Boards addendum.
- W3 `9to1 Games` — `ses_d48268ff2ffdxoVIBve7OaWX62` — OpenScale #3 — active on its branch; Canvas addendum dispatched by Coordinator.
- W4 `9to1 CUI` — `ses_d4827316dffdaANZ7ma6SanNMY` — Mistral #1 via Strata — active; was reading main checkout, redirected to owned worktree.
- W5 `9to1 QA` — `ses_d482652efffdfxvM1XbiebVc6f` — Mistral #2 via Strata — active; baseline pilot on private display `:97` with `/tmp/opencode/worker5-review12` disposable profile/evidence.

### Worktrees (all off `a87e29455`, clean)
- W1: `/home/jacob/Documents/GitHub/9to1-worktrees/worker1-openscale-20261227`, branch `worker1/openscale-phase1-20261227`.
- W2: `/home/jacob/Documents/GitHub/9to1-worktrees/worker2-openscale-20261227`, branch `worker2/openscale-phase1-20261227`.
- W3: `/home/jacob/.codex/worktrees/9to1-openscale-3/9to1`, branch `codex/openscale-3-20261227`.
- W4: created by Coordinator: `/home/jacob/Documents/GitHub/9to1-worktrees/worker4-cui-20261227`, branch `worker4/cui-phase1-20261227`.
- W5: QA — no source worktree; never merges to main.

### Trackers created
- `/home/jacob/Documents/9to1/Workbench/BUG-TRACKER-52.json` — 52 items (Haven & CUI 24, Spaces 6, Write 19, Browser Engines 3), tiers OPEN → WRITTEN → COMPILED → LIVE_VERIFIED → RESTART_VERIFIED → QA_SIGNED → MERGED_PUSHED.
- `/home/jacob/Documents/9to1/Workbench/BUG-TRACKER-52.md` — human-readable live checklist.
- `/home/jacob/Documents/9to1/Workbench/WORKER-ASSIGNMENTS.md` — ownership, scopes, private-display rules, gates and addendum.
- Mirror committed to `main` under `docs/development/v10.1/review-build-12/`.

### Gates
- Gate 1 — Review Build 12: 52-item burn-down + Write overhaul; W5 independent packaged-build verification with clean exit + cold-restart persistence; no Phase 2 integration before pass.
- Gate 2 — Review Build 13: verified Phase 2 work + donor parity addendum (Boards W2, Canvas W3, Present W4); Motion + non-core OAuth stretch.
- Gate 3 — Proof A Native Self-Hosting (disposable 9to1 branch, restart mid-run recovery, apply) and Proof B Cross-Ecosystem Chain (fresh profile end-to-end), witnessed by W5.

### Next actions
1. Deliver worktree + tracker instructions to W1–W4 and Gate 1 scope to W5 via OpenCode inbox (steer/queue).
2. Await W4's shared CUI primitives; review diff, build, interaction-verify, merge to `main`, then instruct W1–W3 rebase.
3. Collect W1/W2/W3 branch commits; independently review each changed line; integrate in order (W4 shared first, then W1/W3/W2 as ready); rebuild and interaction-verify combined build; queue W5 audit.
