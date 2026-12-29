# Helium R2 Verification — `5f5b71f728a55543a55853b33741b18fc48cc4e7`

Branch: `helium/cui-coordination-r2-20261229`  
Evidence directory: [helium-r2-5f5b71f72-evidence-20261229](file:///home/jacob/Documents/GitHub/9to1-worktrees/helium-cui-coordination-r2-20261229/docs/development/helium-r2-5f5b71f72-evidence-20261229) (`SHA256SUMS` SHA-256 `68d19d4365a6cfc159cf764111fe2955be059bd2539970dfddee60d6f56e89ae`; note `.log` files are gitignored and retained on disk in the evidence directory and `/tmp/helium-r2-5f5b-profile-20261229`).

## Guarded Offline Release Builds
1. **Preserved failed build (`849329fad`):** `2026-12-29T00:39:38Z` → `00:42:18Z`, `exit_code: 1`, `160.3s`, `min_mem_available_mib: 16383`, `peak_process_tree_rss_mib: 764`, `floor_mib: 8192`. See [helium-r2-849329fad-build-failure-20261229.md](file:///home/jacob/Documents/GitHub/9to1-worktrees/helium-cui-coordination-r2-20261229/docs/development/helium-r2-849329fad-build-failure-20261229.md) and `build-8493-failed.guard.json`.
2. **Succeeded incremental build (`5f5b71f72`):** `2026-12-29T00:45:46Z` → `00:48:35Z`, `exit_code: 0`, `168.5s`, `0` errors, `1` pre-existing `WebRtcVadSharp` warning, `min_mem_available_mib: 16682`, `peak_process_tree_rss_mib: 818`, `floor_mib: 8192`.
   - `Haven.dll` SHA-256: `c7c1d3560d84c0dcc3001d65de7f7e64d1d260a4bf1278a58680f7d1c79671cb`
   - `Haven.dll` MVID: `8a3dc620-be27-40ee-b8c6-8c4af0455520`
   - SDK lock released immediately (`LOCK_FREE` verified at `00:48:35Z`; not reacquired).

## Isolated Xvfb `:197` Profile
- Cloned from closed `/tmp/helium-r14-341b-profile-20261228` (original untouched) into `/tmp/helium-r2-5f5b-profile-20261229` (mode `700`).
- Removed restored Assistants tab (`8d6e140c-8497-4c4f-8d0a-15f757f64290`, `9to1://spaces/assistant`) from `workspace_session` before `run1` so **zero** Assistants tab was mounted. Verified in `close-preflight-diagnostic.log` participants: `[browse://home, 9to1://spaces/selected/b1000000-0000-0000-…, browse://newtab]`.
- `assistant_teams` SQLite table confirmed absent before `run1` (still absent after `run1` due to Blocker #1 below).
- No provider calls, no model sends, no tool execution, no test suites, no live profile/main/install touched. Terra DB `/tmp/dot-terra-fourth-chat-review-20261228/profile/haven/haven.db` untouched.

## Verified Results & Real Failures

| Area | Status | Evidence / Exact Root Cause |
| --- | --- | --- |
| Cold persisted Assistants catalogue **without** Assistants tab | **PASS** | `01-run1-cold-initial.png`, `02-cold-swarm-picker.png`: `App.ReadChatRosterAsync` loaded both persisted Assistants (`Code Reviewer`, `Lead Planner`) directly into the visual picker on cold launch with zero Assistants tab mounted. |
| Visual picker `Team` ↔ `Swarm` `Set lead` & chip toggle | **PASS (UI only; save blocked)** | `02-cold-swarm-picker.png` (`Set lead` buttons visible in Swarm mode), `05-back-to-team.png` (`Swarm` → `Team` switch), `07-picker-toggled.png` (`Code Reviewer` chip toggles selected blue). |
| `720x760` narrow Team Chat wrap | **PASS (minor inner stack below)** | `06-team-narrow-720.png`: clean 3-row header stack (title → centered switcher → controls), zero overlap, draft + `ROOT-r14-pending.txt` intact. |
| Saved roster read/save & SQLite migration (`assistant_teams`) | **FAIL (BLOCKER — Astra R2 / DI wiring)** | `01-run1-cold-initial.png` shows `"This host cannot save a shared roster."` (`ChatSpaceController.Coordination.cs:16`), and `assistant_teams` was never created/imported. **Root cause:** `App.OriginalAssistantDevelopmentOwners.cs:50` replaces DI's `ConversationRepository(ISqliteConnectionFactory, AssistantTeamStore)` singleton with the 1-arg constructor `new(_actualAssistantSqliteDatabase)`, leaving `ConversationRepository.Coordination == null` on the real desktop host. (Not edited here; outside Helium UI scope.) |
| `1440px` single-row Team right header (`Set up roster` / `Send to lead`) | **FAIL (UI bug)** | `01-run1-cold-initial.png`, `02-cold-swarm-picker.png`: `Set up roster` and `Send to team`/`Send to lead` still stack vertically inside `Type="Horizontal Stack"` because `<If Condition="{Binding Mode.IsCollaborative}">` in `ChatSpace.cui:42` wraps its children in a default vertical `StackPanel`. Fix: wrap the two buttons in `<Container Type="Horizontal Stack" CellGap="6">` inside `<If>`. |
| `Single Model` mode switch from Team Chat | **FAIL (UI regression)** | `03b-click-single.png`, `03c-single-mousedown.png`, `03d-single-key-return.png`, `08-single-model-check.png`: `ApplyConversationModeAsync("single")` (`ChatSpacePage.ModeAndMentions.cs:691-707`) sets `_mode = SingleModel`, calls `_hostedSingleModelReturn(...)` while `chat.set-mode` is still active in `DispatchOriginalAsync`, and returns without `_bindings.Refresh()`. Result: stays on Team with `Swarm` visually blue while `_mode` is internally `SingleModel`, causing the subsequent `Edit roster` click (`04-edit-roster.png`) to fail with `Chat Space command 'chat.toggle-advanced-editor' is unavailable.` (`ChatSpacePage.cs:274`) and show `"Action interrupted"`. |
| Duplicate notice copy in empty drawer | **FAIL (minor polish)** | `01-run1-cold-initial.png`: `setupSummary` and `emptyReason` both show `_catalogueNotice` verbatim (`"This host cannot save a shared roster."` twice). |
| Window close (`run1`) | **FAIL (vetoed; unclean cleanup)** | `09-after-close-click.png`, `close-preflight-diagnostic.log` (`00:52:13Z`): authored close button vetoed (`prepared=False`, `RegisteredSession[reversible=True, owner=#B24F13]`) after the `chat.toggle-advanced-editor` fault permanently poisoned `DemandHostedActionsSettledAsync`. Process cancelled via `manage_task kill` (NOT a clean `rc=0` exit); `:197` freed afterwards. |
| Real SQLite `Revision`/branch CAS, `Single Model` preserving roster, `New chat` header centering (`delta ≈ 0px`), active-roster `@` mentions + caret, clean `rc=0` close + cold reopen | **BLOCKED (not run)** | Blocked by Blocker #1 (`Coordination == null`) and Blocker #3 (`Single Model` return regression). |

## Next Steps Required
1. **Astra / Root owner:** update `App.OriginalAssistantDevelopmentOwners.cs:50` so `_actualAssistantSqliteConversations` receives the same-database `AssistantTeamStore` (preserving `ConversationRepository.Coordination` and single `ISqliteConnectionFactory` identity).
2. **Helium UI follow-up (separate commit after direction):**
   - Put `<Container id="conversation-header-collab-actions" Type="Horizontal Stack" CellGap="6">` inside `<If Condition="{Binding Mode.IsCollaborative}">` in `ChatSpace.cui:42`.
   - Fix `ApplyConversationModeAsync("single")` to defer `_hostedSingleModelReturn` until after `chat.set-mode` finishes (and call `_bindings.Refresh()` so visual state never drifts from `_mode`).
   - Deduplicate `emptyReason` when `setupSummary` already displays `_catalogueNotice`.
3. Compatibility sidebar item and deep link (`9to1://spaces/selected/.../team-chat`) remain preserved untouched.
