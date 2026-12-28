# Helium Review 14 Verification — `fa220de55f24bedf32cac3161eacd7bd86592446`

Branch: `helium/chat-progress-team-swarm-20261228`  
Evidence directory: [helium-r14-fa220de55-evidence-20261228](file:///home/jacob/Documents/GitHub/9to1-worktrees/helium-chat-progress-team-swarm-20261228/docs/development/helium-r14-fa220de55-evidence-20261228) (`SHA256SUMS`, all `0644`).

## Guarded Offline Release Build (`fa220de55`)
- SDK slot acquired: `2026-12-28T23:42:06Z`
- App build finished: `2026-12-28T23:44:54Z` (`exit_code: 0`, `168.4s`, 0 errors, 1 pre-existing `WebRtcVadSharp` warning, `min_mem_available_mib: 17403`, `peak_process_tree_rss_mib: 805`, `floor_mib: 8192`)
- SDK lock released: `2026-12-28T23:44:54Z` (confirmed `LOCK_FREE` immediately after release; not reacquired)
- `Haven.dll` SHA-256: `97752bf9131b31d861d5d736b5805eb54be127cc258132917ffb8df0c9d7d2f4`
- `Haven.dll` MVID: `33962391-b1b2-462b-81f2-0053c4d82cc8`
- Build guard JSON: `build.guard.json` (plus preserved prior failed `ed818c677` build receipt `prior-ed818c677-build.FAILED.guard.json`)
- Fixture reused unchanged (no `Haven.Core`/`Application`/`Infrastructure` changes since `166463817`): `/tmp/helium-r14-fixture-build/bin/Release/net10.0/SyntheticReview14Fixture.dll`
- Terra Pass 2 DB untouched: `/tmp/dot-terra-fourth-chat-review-20261228/profile/haven/haven.db: OK`

## Isolated Xvfb `:197` Run Summary
- Profile: `/tmp/helium-r14-fa220-profile-20261228` (mode `700`, cloned from closed `/tmp/helium-r14-profile-20261228`, `env -i`, private dbus, bogus proxy `127.0.0.1:9`, no `:0`, no live profile, no provider/inference calls)
- App exit: `143` (`SIGTERM`) after `xdotool windowclose` / `Alt+F4` did not dismiss the window; `:197` verified free after exit.
- Route-owner receipts (both match MVID `33962391-b1b2-462b-81f2-0053c4d82cc8`):
  - `receipt-team-chat.json`: `SpacesHomePage` (`matched-embedded-text`), `ChatSpacePage` (`matched-embedded-text`), `ChatTranscriptBindings` (`admitted-compiled-embedded-document`)
  - `receipt-ordinary-chat.json`: `SpacesHomePage` (`matched-embedded-text`), `ChatConversationHeaderBindings` (`admitted-compiled-embedded-document`), `ChatTranscriptBindings` (`admitted-compiled-embedded-document`)

## Verification Matrix (`fa220de55`)

| Area | Status | Evidence / Notes |
| --- | --- | --- |
| `ChatSpace.cui` header above `team-setup-drawer` | **PASS** | `01-initial.png`, `03-team-scroll-top.png`: `conversation-toolbar` sits cleanly above `team-setup-drawer`; unconfirmed-setup notice shown; `Send to team` disabled. Note: `Set up roster` and `Send to team` wrapped vertically at `1440px` due to `model-choice`/`branch-choice` min widths (tightened in follow-up commit). |
| `Edit roster` height cap & scroll | **PASS** | `05-edit-roster-capped.png`, `06-edit-roster-refreshed.png`, `07-edit-roster-scrolled.png`: `MaxHeight="320"` with scrollbar keeps composer visible at bottom. |
| `"Message copied"` slot & Team X11 clipboard | **PASS** | `02-team-copy-status.png`: `"Message copied"` renders cleanly below composer (`Row="6"` slot); X11 clipboard readback returned full synthetic assistant markdown. |
| Ordinary Chat `New chat` & saved header switcher + long title | **PASS (with -68px offset note)** | `13-chat-after-assistants.png`, `14-ordinary-saved-bottom.png`, `15-ordinary-saved-top.png`: long title truncates cleanly left of `[ Single Model | Team | Swarm ]` with zero overlap; `Latest ↓` visible when scrolled up; `"Add a model..."` sits cleanly below transcript. Measured switcher center on `New chat`: `x=797` vs `"How can I help?"` center `x=865` (`-68px`, because `ConversationToolsHost` occupies `124px` in `Column="2"` of `ChatHavenScene.cs:1136`). |
| Narrow `720x760` layout (Team & Ordinary Chat) | **PASS** | `09-team-narrow-720.png`, `19-ordinary-narrow-720.png`: titles truncate cleanly, switchers wrap cleanly to row 2 with zero overlap. Added `Margin="6 0"` on `chat-conversation-mode-switcher` for breathing room next to `Temporary`. |
| Independent per-occurrence progress disclosures | **PASS** | `15-ordinary-saved-top.png` (all collapsed; aggregate-only `Loaded model · 0s` has no fake chevron), `16-thought-27-only.png` (`27s` only open), `17b-thought-12-only.png` (`12s` only open), `18-both-thoughts-open.png` (both `12s` and `27s` open simultaneously, `Checked · 4s` still collapsed, 2px left guide line). Measured pixel x: `LoadedModel=530`, `Thought12s=533`, `Thought27s=533`, `Checked4s=533`, `Heading=529`, `SyntheticHelper=545` (`+16px` from two hidden `<If>` `CellGap="8"` slots in `chat-message-identity`; fixed in follow-up commit). |
| Ordinary Chat → Team Chat handoff preserving draft/attachments | **PASS** | `20-ordinary-to-team.png`: clicking `Team` on saved Ordinary Chat routed to the exact saved conversation preserving `ROOT-r14-source.txt`, `ROOT-r14-pending.txt`, and `"SYNTHETIC ROOT r14 draft - do not send"`. Note: assistant backing threads appeared as `Main` entries under `Recent chats` after creating `Lead Planner` and `Code Reviewer` (`11c`, `12`, `20`). |
| **`ChatSpace.cui` `Single Model` / `Team` / `Swarm` click & pointer `@` mention** | **FAIL on `fa220de55` (fixed in follow-up commit)** | `04-team-swarm-empty.png` + `app-fa220.log`: clicking `Swarm` threw `InvalidOperationException: Chat Space command 'chat.set-mode' is not owned by this host.` Root cause: `framework/CUI/Runtime/CuiControlLoader.cs` never reads legacy `action-argument` (only `<Actions><Action name="..." command="..." parameter="..." /></Actions>`). `ChatSpace.cui` used `action-argument` on `mode-single`, `mode-team`, `mode-swarm`, `chat-mention-suggestion`, and pre-existing `recent-row`. **Fixed** by migrating all 5 to explicit `<Actions><Action ... /></Actions>`. |
| **Live Assistants catalogue in cached `ChatSpacePage`** | **FAIL on `fa220de55` (fixed in follow-up commit)** | `07-edit-roster-scrolled.png`, `20-ordinary-to-team.png`: `TeamChatPageFactory.cs:67` captured `App.CurrentAssistantCanonicalBridge` once at page creation time (`null` before Assistants opened). After creating real enabled Assistants `Lead Planner` (`11b`, `11c`) and `Code Reviewer` (`12`) in the Assistants hub, returning to cached Team Chat still showed `"Assistant catalogue unavailable here"`. **Fixed** with a lazy `Func<IAssistantCanonicalBridge?>` resolver passed to `AssistantTeamsPanel` and `ChatSpaceCollaborativeRoster.Factory` (capturing only `fallbackBridge`, not `IServiceProvider`). |
| Saved `Team` / `Swarm` roster persistence, fail-closed mismatch, `@` mention keyboard/pointer, `Single Model` round-trip, cold reopen | **BLOCKED on `fa220de55` by the 2 bugs above** | Must be re-verified natively on `:197` after the follow-up commit is built under a newly granted SDK slot. |

## Follow-up Corrective Commit (source-only; awaiting next SDK slot)
Modified files:
- `9to1 Workspace/Spaces/UI/Chat/ChatSpace.cui` (migrated 5 `action-argument` attributes to `<Actions><Action ... />`, tightened `model-choice`/`branch-choice` min widths so header controls fit on one row at `1440px`)
- `9to1 Workspace/Spaces/UI/Chat/ChatTranscript.cui` (eliminated `16px` hidden-`<If>` phantom `CellGap="8"` on `chat-message-identity`)
- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatConversationHeader.cui` (`Margin="6 0"` on mode switcher for narrow breathing room)
- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatSpaceCollaborativeRoster.cs` (added lazy `Func<IAssistantCanonicalBridge?>` `Factory` overload)
- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/AssistantTeamsPanel.cs` (added lazy `Func<IAssistantCanonicalBridge?>` constructor overload)
- `9to1 Workspace/shared/src/Haven.Desktop/Services/TeamChatPageFactory.cs` (lazy `resolveBridge` closure; retains `fallbackBridge` only, not `IServiceProvider`)
- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatSpacePage.ModeAndMentions.cs` & `ChatSpacePage.cs` (refresh roster on `ApplyHostedInitialMode` / `chat.toggle-roster` when `_activeRoster` is null)

Static verification passed:
- XML well-formedness, zero `action-argument` left, zero direct `<If>` inside `Grid`, zero duplicate IDs, all actions resolved (`ChatSpace.cui`: 5 actions / 61 ids; `ChatTranscript.cui`: 10 actions / 54 ids; `ChatConversationHeader.cui`: 12 actions / 34 ids)
- `python3 eng/spec-coverage/surface_conformance.py check` (see commit receipt)
- `git diff --check` exit `0`

## Unchanged Scope & Backend Dependencies
- `NewChatPage.cs` and `GeneratedContentSlot`: **0 changes**.
- Sidebar `Team chat` item and `team-chat` compatibility deep links retained until verified migration.
- Unchanged backend gaps (not faked): automatic coordinator→worker Swarm delegation in `CollaborativeConversation.RunTurnAsync` / `ChatSessionService.RunCollaborativeParticipantAsync`, live collaborative `ChatExecutionSnapshot` streaming, unconfirmed draft mode persistence, cross-repo team CAS, Team inline attachments.
- Overlapping files for integration note: `ChatHavenScene.cs` (unrelated hunks vs Terra P0 generated-content lifetime), `SpacesBrowseAppContentSession.cs` (+5 lines in `PublishChatPage`).
- Note: `docs/development/helium-r14-fa220de55-verification-20261228.md` and `docs/development/helium-r14-fa220de55-evidence-20261228/` are committed with the follow-up fix. No `main` merge, push, install, promotion, or live profile edits.
