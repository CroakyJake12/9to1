# Review Build 12/13 — Worker assignments & isolation

Main integration checkout (sole writer: Coordinator): `/home/jacob/Documents/GitHub/9to1-worktrees/consolidated-review-20261224` (branch `main`)
Main base for all worktrees: `a87e29455875edbfce4c4fb4ba6eca244f9fbf9b` (= `origin/main`, verified 2026-12-27)

Use `git status --short --ignore-submodules=all` / `git diff --ignore-submodules=all` in the integration checkout: two legacy Avalonia gitlinks have stale worktree metadata. Never rewrite those entries.

| Worker | Session | Model | Worktree | Branch | Write scope | Phase 1 | Phase 2 (after Gate 1) |
|---|---|---|---|---|---|---|---|
| W1 | `ses_d4826fb4bffdmfhGWKG0zchg7V` | OpenScale #1 | `/home/jacob/Documents/GitHub/9to1-worktrees/worker1-openscale-20261227` | `worker1/openscale-phase1-20261227` | Haven Home, Models, Mesh, Settings, Assistants overview, Build/Workforce | Haven Home/Models/Mesh/Settings fixes (H02, H08–H23) | Native Agentic Independence (Build/Workforce & Assistants) |
| W2 | `ses_d4826cfe0ffdihZhYcHXmtMrAD` | OpenScale #2 | `/home/jacob/Documents/GitHub/9to1-worktrees/worker2-openscale-20261227` | `worker2/openscale-phase1-20261227` | Write (+ donor core), then Boards/Connect/Planner/Automations | Write overhaul (W01–W19) | Connect, Universal MCP, Planner, Automations + Boards donor parity |
| W3 | `ses_d48268ff2ffdxoVIBve7OaWX62` | OpenScale #3 | `/home/jacob/.codex/worktrees/9to1-openscale-3/9to1` | `codex/openscale-3-20261227` | Spaces, Browse engines, then Create/Canvas/Games | Spaces polish (S01–S06) + Browser Engines (B01–B03) | Frame/Wave (Motion stretch), Games UE6, Canvas (Rnote) donor parity |
| W4 | `ses_d4827316dffdaANZ7ma6SanNMY` | Mistral #1 via Strata | `/home/jacob/Documents/GitHub/9to1-worktrees/worker4-cui-20261227` | `worker4/cui-phase1-20261227` | Shared CUI controls, Haven shell layout/style primitives, build-time UI validation | Shared CUI primitives (H01, H03–H07, H24, Colour Picker, badge, Switch/Dropdown) — LAND FIRST | Voice & Vision real capture, Data context menus + Present donor parity |
| W5 | `ses_d482652efffdfxvM1XbiebVc6f` | Mistral #2 via Strata | No source worktree (QA never merges to main). Evidence live at `/tmp/opencode/worker5-review12`; mirror final to `/home/jacob/Documents/9to1/Workbench/qa/` | n/a | QA report + evidence only | Independent 52-item audit on packaged build (Gate 1) | Phase 2 QA + Proof A & Proof B |

## Mandatory rules distributed to every worker
1. Interaction-first verification ONLY: no new/expanded automated unit/component/integration suites, no mocked assertions. Verify by launching built app in isolated Xvfb display (`DISPLAY` unique per worker, never Jacob's :0) + disposable `XDG_STATE_HOME`/profile, real mouse/keyboard/drag/restart flows, screenshots, clean shutdown exit 0.
2. Private displays in use: W5 `:97` (and isolated `:540+` style pilots). Every worker must claim its own private display; never target Jacob's live desktop windows (:0), `9to1-latest-profile`, or other owners' profiles/windows.
3. No placeholders, hardcoded sample data, disconnected demos or simulated success. Donor depth in native CUI/9UI.
4. Hardware safety: two Mistral models are loaded via Strata. No competing heavy local weights/training on GPU. No real cloud jobs/keys without owner selection.
5. Workers 1–4 commit only to their branch/worktree, never push to `main`, never rebase or switch the main checkout. Report commit SHA + files + per-item evidence.
6. Gate 1: Review Build 12 is locked to the 52-item bug list + Write overhaul. Do NOT start Phase 2 implementation/integration until Worker 5 QA passes all 52 items on a packaged build with clean exit and cold-restart persistence and Coordinator publishes Review Build 12.
7. Donor parity addendum: Present, Boards, Canvas are covered; reuse shared editor primitives; Motion and non-core OAuth are stretch only after core passes QA.

## Shared-primitive landing order
Worker 4 lands first: compile-time CUI guard → Global Content Width → dropdown sizing → hover tint → tab focus pill → root scrollbars → animations → shared Colour Picker → yellow `!` badge → standard Switch/Dropdown. Coordinator reviews W4 commit, merges to `main`, tells W1–W3 to rebase.

## Tracker & log
- `Workbench/WORKBENCH-LOG.md` — durable integration log (append-only; survives compaction/restart)
- `Workbench/BUG-TRACKER-52.json` / `.md` — live 52-item checklist and tier state
- `Workbench/WORKER-ASSIGNMENTS.md` — this file
- Versioned mirror: `docs/development/v10.1/review-build-12/` on `main`
