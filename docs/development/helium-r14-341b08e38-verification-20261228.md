# Helium Review 14 Verification — `341b08e384712b09fe5609ad9818a9f44a947688`

Branch: `helium/chat-progress-team-swarm-20261228`  
Evidence directory: [helium-r14-341b08e38-evidence-20261228](file:///home/jacob/Documents/GitHub/9to1-worktrees/helium-chat-progress-team-swarm-20261228/docs/development/helium-r14-341b08e38-evidence-20261228) (`28` files, all `0644`, `SHA256SUMS` SHA-256 `bc0f71ee9baacfe1d19a4de27a8a9380b7a4c836766629398e1c7f9ba4bdd2a2`).

## Guarded Offline Release Build (`341b08e38`, unchanged)
- SDK slot acquired: `2026-12-29T00:15:24Z`
- App build finished: `2026-12-29T00:18:12Z` (`exit_code: 0`, `168.3s`, 0 errors, 1 pre-existing `WebRtcVadSharp` warning, `min_mem_available_mib: 17196`, `peak_process_tree_rss_mib: 817`, `floor_mib: 8192`)
- SDK lock released: `2026-12-29T00:18:12Z` (verified `LOCK_FREE`; not reacquired)
- `Haven.dll` SHA-256: `82aaa486f64f63f9d7eafef486093caa96d07235eeb4c9a333aa778933ada427`
- `Haven.dll` MVID: `f29e007d-83f2-4f40-96e2-2e10aa822e66`
- Build guard receipt: `build.guard.json`
- Terra Pass 2 DB untouched: `/tmp/dot-terra-fourth-chat-review-20261228/profile/haven/haven.db: OK`

## Isolated Xvfb `:197` Run Summary
- Profile: `/tmp/helium-r14-341b-profile-20261228` (mode `700`, cloned from `/tmp/helium-r14-1fce-profile-20261228` with persisted `Lead Planner`, `Code Reviewer`, `d22366fb-a8ce-442c-89bd-d9a50124ca15`, and saved `Synthetic Peer Team` `DesignatedLeader` `revision: 3`). No live profile, no provider calls, no inference, no code-test suite.
- **Run 1 (`run1`) exit:** `0` (`app-run1.exit = 0`, `haven-20261229.jsonl`: `recentUncleanStarts: "0"`, SQLite `integrityMessages: "ok"`, `shutdown-prepared` logged; `close-preflight-diagnostic.log`: `reversible chrome close preparation: joined after 31ms`, `prepared=True`, `original unified retirement: joined after 278ms`). Zero app errors in `app-run1.log`.
- **Run 2 (`run2`, true cold reopen) exit:** `0` (`app-run2.exit = 0`, `haven-20261229.jsonl`: `recentUncleanStarts: "0"`, SQLite `integrityMessages: "ok"`, `shutdown-prepared` logged). Zero app errors in `app-run2.log`.
- **Route-owner receipts (all match MVID `f29e007d-83f2-4f40-96e2-2e10aa822e66`):**
  - `receipt-run1-team.json`: `SpacesHomePage`, `ChatSpacePage`, `ChatTranscriptBindings -> admitted-compiled-embedded-document`
  - `receipt-run1-single.json`: `SpacesHomePage`, `ChatConversationHeaderBindings -> admitted-compiled-embedded-document`, `ChatTranscriptBindings -> admitted-compiled-embedded-document`
  - `receipt-run2.json`: `SpacesHomePage`, `ChatSpacePage`, `ChatTranscriptBindings -> admitted-compiled-embedded-document`
- `:197` verified free after both runs.

## Verification Matrix (`341b08e38`)

| Area | Status | Evidence / Notes |
| --- | --- | --- |
| Cold-launch Assistant catalogue without visiting Assistants tab | **UNRESOLVED (Astra dependency)** | `01-run1-cold-initial.png`, `07-run2-cold-reopen.png`: even with `Lead Planner`, `Code Reviewer`, and saved `DesignatedLeader` `revision: 3` (`assistant-teams.json`) persisted, Team Chat fails closed as unconfirmed until the restored second Assistants tab (`02a-tab4-assistants.png`) is activated (`02b`, `02c`). Explicitly marked unresolved until Astra's app/profile-owned read-only catalogue integrates. |
| Drawer `Hide roster editor` vertical alignment & `1440`/`720` headers | **PASS (minor `1440px` wrap note)** | `03a-roster-drawer-open.png`: `Hide roster editor` cleanly vertically centered alongside wrapped assignment/procedure buttons. `03b-team-narrow-720.png`: narrow `720x760` wraps cleanly with zero overlap. Note: at `1440px`, `Roster (2)` and `Send to lead` still stack vertically in the right `1fr` header column. |
| Instant `@` mention open on first keystroke | **PASS** | `04a-instant-mention-open.png`: typing ` @` immediately opened `[ @Lead Planner Lead ] [ @Code Reviewer Assistant ]` with no `Down` press. |
| Keyboard `@` mentions (`Down`, `Up`, `Escape`, `Return`) | **PASS (minor caret note)** | `04b-mention-down.png` (`@Code Reviewer` selected), `04c-mention-up.png` (`@Lead Planner` selected), `04d-mention-escape.png` (dismissed), `04e-mention-enter.png` (`@Lead Planner ` inserted). Minor pre-existing caret note: after `UpdateDraft`, caret resets after `@` (inside inserted name), keeping the chip visible until moved/typed. |
| Pointer `@` mention click (`chat.insert-mention`) | **PASS** | `05a-mention-filtered.png` (`@Code` filters to `@Code Reviewer Assistant`), `05b-mention-pointer-clicked.png` (`@Code Reviewer ` inserted into draft); **zero** `CUI action failure` / `InvalidOperationException` entries in `app-run1.log`. Same minor caret note after `UpdateDraft`. |
| Exact `Single Model` round-trip preserving chat & draft | **PASS** | `06a-roundtrip-to-single.png` + `receipt-run1-single.json` (`Swarm` → `Single Model`) and `06b-roundtrip-back-swarm.png` (`Single Model` → `Swarm`): exact same `SYNTHETIC Review14 progress & parity` conversation, transcript, `ROOT-r14-pending.txt`, and draft `SYNTHETIC ROOT r14 draft - do not send @Lead Planner @Code Reviewer`, zero errors. |
| Ordinary normal close (`rc=0`) | **PASS** | `app-run1.exit = 0`, `close-preflight-diagnostic.log` `prepared=True` and `original unified retirement: joined after 278ms`, `haven-20261229.jsonl` `shutdown-prepared`. |
| True cold reopen (`rc=0`) & persistence | **PASS (cold catalogue caveat above)** | `07-run2-cold-reopen.png`, `app-run2.exit = 0`, `recentUncleanStarts: "0"`, SQLite `integrityMessages: "ok"`, `assistant-teams.json` intact (`DesignatedLeader`, `revision: 3`), draft `SYNTHETIC ROOT r14 draft - do not send @Lead Planner @Code Reviewer` and `ROOT-r14-pending.txt` preserved across restart. |

## Remaining Gaps / Dependencies (unchanged)
1. **App/profile-owned read-only Assistants catalogue (Astra):** required for cold-launch and single-tab Team/Swarm roster loading without keeping a second Assistants tab mounted.
2. **Lower coordination/store API & Terra lead-only reconciliation (Astra / Terra / root):** `ReadCoordinationAsync` / `SaveCoordinationAsync` migration and reconciling `ChatSpaceCollaborativeRoster.cs` to drop automatic catalogue fallback in favor of bound-scope + Terra `0aa79a84`/`a1831f79`.
3. **Faulted `_host` action close-veto recovery (Astra / Elliot):** `DemandHostedActionsSettledAsync` still retains any prior faulted action permanently; zero faults occurred in `run1`/`run2`, allowing clean `rc=0` closes.
4. **Minor UI polish (non-blocking):** `Roster (2)` / `Send to lead` wrapping at `1440px`, `-68px` `New chat` switcher offset (`ConversationToolsHost` `124px` in `ChatHavenScene.cs:1136`), caret placement after `InsertMention` `UpdateDraft`, and assistant backing threads showing as `Main` entries in `Recent chats`.
5. **Unchanged backend features (not faked):** automatic Swarm coordinator→worker delegation, live collaborative `ChatExecutionSnapshot` streaming, unconfirmed draft mode persistence, cross-repo team CAS, Team inline attachments.
