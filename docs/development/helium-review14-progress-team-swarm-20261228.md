# Helium Review 14 Slices — Per-Stage Progress, Scroll Fix, Team Clipboard, and `Single Model | Team | Swarm` (2026-12-28)

- **Branch**: `helium/chat-progress-team-swarm-20261228` (branched from verified Pass 3 checkpoint `5f0ffbdbc3082083e3796f6db5c278469a174de9` on `helium/cui-chat-parity-20261228`)
- **Worktree**: `/home/jacob/Documents/GitHub/9to1-worktrees/helium-chat-progress-team-swarm-20261228`
- **Status**: **SOURCE-ONLY CHECKPOINT** — no `dotnet build` run and `/home/jacob/.local/state/9to1-sdk.lock` NOT acquired after releasing the Pass 3 slot at `2026-12-28T23:09:34Z`. Needs Elliot's next granted SDK slot for guarded Release build + isolated Xvfb native verification.
- **No overlap with Terra Haven P0**: `ChatTranscriptCuiView.GeneratedContentSlot` (`chat-message-generated-host`) lifetime/ownership was **NOT** touched. `NewChatPage*.cs` and `ChatSpaceController*.cs` were **NOT** modified.
- **Merge note for Elliot**: `dot/terra-generated-content-lifetime-20261228` also edits `ChatHavenScene.cs` on unrelated hunks (`_generatedContent` / `_generatedHosts` / `RetireGeneratedProjection`). In `PublishTranscript()`, keep Terra's `var hasGenerated = _generatedHosts.ContainsKey(id);` alongside this branch's `progressSteps` / `ScopeKey` addition.

## Slice A — P1 Progress Regression & Transcript Scroll/Overlap Fix (`d0e3a3d41`)

1. **Stable per-occurrence identity & sanitized public detail**:
   - `9to1 Workspace/shared/src/Haven.Core/DomainLogic/ChatExecutionTracker.cs`: added `OccurrenceSequence` (`init`, default `0`) to `ChatExecutionLogEntry` and optional `OccurrenceSequence`, `Succeeded`, `SafeDetail` to `ChatStageDuration` (preserving existing positional constructors). Added `SanitizePublicDetail` which strictly excludes `"Running command: ..."`, file paths (`/` / `\`), JSON payloads (`{` / `}`), prompts, tool outputs, and hidden reasoning.
   - `9to1 Workspace/shared/src/Haven.Application/Chat/ChatExecutionTracker.cs`: monotonic `_nextLogSequence` assigned under `_gate` on initial entry, `Update`, and `Finish` so bounded 128-entry rollover never shifts disclosure identity.
   - `9to1 Workspace/shared/src/Haven.Application/Chat/ChatResponseProgress.cs`: added `ChatProgressStep` and `ChatResponseProgress.Steps`. Uses `op:{OperationId}:seq:{OccurrenceSequence}` for live steps, `msg:{MessageId}:seq:{OccurrenceSequence}` for sequenced persisted steps, and honest non-expandable rows (`Detail = null`, no fake chevron) for aggregate-only legacy records.
   - `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatProgressText.cs`: preserves `chatMemory` metadata notices as static non-expandable `ChatProgressStep` rows.
2. **Compact left-aligned independent per-stage disclosures**:
   - `9to1 Workspace/Spaces/UI/Chat/ChatTranscript.cui`, `ChatTranscriptModels.cs`, `ChatTranscriptBindings.cs`: replaced the monolithic indented `Show progress` / `Hide progress` bordered panel with flush left-aligned `chat-message-progress-steps` (`Padding="0 2"`, `CellGap="2"`, aligned with `ConversationMessageLayout(IsUser: false).Padding == "0"`).
   - Steps with permitted public detail render as independent chevron buttons keyed by `"{ScopeKey}|{step.Id}"` (scoped by conversation/branch/message/participant, never stage label or moving array index). Steps without detail render as static non-interactive rows (no fake disclosure).
   - Expanded detail uses a minimal 2px left guide line (`CuiLineBrush`), not a giant bordered card.
   - Duplicate live status eliminated via `HasStandaloneLiveStage = hasLiveStage && !hasActiveProgressStep`.
3. **Transcript vertical scroll & composer overlap fix** (discovered live in Pass 3 `c15fcb46a` Xvfb testing):
   - `ChatTranscript.cui`: changed `chat-transcript-root` from `Type="Vertical Stack"` (which granted infinite height so `ScrollViewer` never scrolled on either surface) to `Type="Grid" ColumnSizes="1fr" RowSizes="1fr"`.
   - `ChatHavenScene.cs` + `ChatHavenScene.Presentation.cs`: changed `ConversationBody` to `Layout="Grid" Rows="1fr Auto"` with `Footer` docked in `Row="1"` and `ReadingInset = 12d` so `"Add a model..."` / composer no longer overlaps transcript code blocks or tables at `1440x900` or `720x760`.

## Slice B — Team Chat Real Clipboard Copy Fix (`d0e3a3d41`)

- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatSpacePage.cs`: added private `AvaloniaTopLevelClipboardService` wrapping `PlatformShellService` (or `null`) to route `GetClipboardTextAsync` / `SetClipboardTextAsync` to `TopLevel.GetTopLevel(owner)?.Clipboard` on the UI thread, throwing `NotSupportedException("Clipboard access is unavailable in this host.")` when no clipboard exists so `ChatSpaceController.CopyMessageAsync` reports truthful failure instead of fake `"Message copied"`. Preserves caller-supplied non-stub `IPlatformShellService` mocks/implementations and `OpenExternalAsync`.
- `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatSpacePage.cs`: `OnTranscriptCodeActionRequested` awaits the real adapter instead of firing into the no-op stub.
- `9to1 Workspace/shared/src/Haven.Infrastructure/Platform/PlatformShellService.cs`: replaced silent `Task.CompletedTask` / `string.Empty` stubs with `Task.FromException(new NotSupportedException(...))` so no caller anywhere silently claims fake clipboard success.

## Slice C — Unified `Single Model | Team | Swarm` Switcher, Visual Setup & Roster-Scoped `@` Mentions

1. **Shared header segmented switcher**:
   - `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatConversationHeader.cui` + `ChatConversationHeaderCuiView.cs`: added optional top-middle `Single Model | Team | Swarm` segmented switcher (`chat-conversation-mode-switcher`, `ColumnSizes="1fr Auto 1fr"` on wide widths, wrapping cleanly below `680px`). Shown only when host binds `SetModeSwitcher(...)` and `ModeSelected` (default hidden so existing standalone callers see no dead controls).
2. **Non-debug Team/Swarm experience inside `ChatSpace.cui`**:
   - `9to1 Workspace/Spaces/UI/Chat/ChatSpace.cui` + `ChatSpaceCuiBindings.cs` + `ChatSpacePage.ModeAndMentions.cs` + `ChatSpacePage.cs`:
     - Replaced raw left-rail `Assistant teams` GUID debug dump and cluttered header buttons with a clean unified header (title left, top-middle `Single Model | Team | Swarm` pill switcher, compact `model-choice`, `branch-choice`, `Roster` toggle, primary `Send to team` / `Send to lead` button preserving test ID `send-to-team`).
     - Added collapsible in-chat visual setup drawer (`team-setup-drawer`): **Team** shows peer cards (display name, role, model); **Swarm** visually separates **Lead coordinator** above **Workers**. Existing `AssistantTeamsPanel` stays mounted inside a collapsed `Edit roster` disclosure (`team-editor-mount`) with safe parent detach, preserving full store/edit functionality without cluttering the chat or breaking `AssistantTeamsPanelTests`.
     - Moved `Run next assignment` and `Run procedure` cleanly into the drawer (still 100% wired to `chat.execute-assignment` / `chat.execute-procedure`).
     - Hid redundant `"Ready"` / `"Chat Space ready"` raw `chat-status` text when neutral.
3. **Roster-scoped `@` mention autocomplete & truthful Swarm targeting**:
   - `ChatMentionHelper` extracts trailing `@<query>` (start of line or post-whitespace only), filters strictly the active admitted roster (leader first in Swarm), supports `Up`/`Down`/`Tab`/`Enter`/`Escape` keyboard navigation and pointer click insertion.
   - Team sends without `@` mention target the full team (`directedToAllAgents: true`); with `@` mention(s) target only mentioned roster members (`directedToAllAgents: false`).
   - Swarm sends **never** broadcast as Team send or fake delegation: with explicit `@` mention(s) target only those permitted members (`directedToAllAgents: false`); without mentions target **only** `[collaboration.LeaderParticipantId]` (`directedToAllAgents: false`); without a leader explicitly refuse.
   - Mode switching refuses while sending (`IsSending`), preserves drafts/history/attachments/saved rosters, and auto-opens the visual setup card if switching to Team/Swarm with no roster bound yet.
   - All mode/roster/mention UI actions dispatch on `Dispatcher.UIThread.InvokeAsync(...)`.

## Exact Backend Gap Audit (Dependencies for Elliot / Terra — NOT Faked)

1. **Automatic coordinator-to-worker Swarm delegation**: `CollaborativeConversation.AssignTask` enforces leader-only assignment, **but** `CollaborativeConversation.RunTurnAsync` (`Haven.Application/Chat/CollaborativeConversation.cs:597-665`) does not route undirected user messages exclusively to `LeaderParticipantId` when `CoordinationMode == DesignatedLeader`, and `ChatSessionService.RunCollaborativeParticipantAsync` (`ChatSessionService.Collaborative.cs:380`) always returns `new CollaborativeReply(text, Relevant: relevant)` with no delegation/assignment emission. Backend owner needed to wire leader-only routing and leader-proposed `AssignTask` / `ExecuteAssignmentAsync` delegation.
2. **Live per-participant `ChatExecutionSnapshot` streaming in collaborative turns**: `ChatSessionService.SendCollaborativeAsync` currently persists `toolActivities` and message metadata after each participant completes, without live `ChatExecutionTracker` progress streams per participant.
3. **Draft mode persistence before roster confirmation & cross-repo team CAS**: `AssistantTeam` persists once a team has >= 1 participant and is saved; unconfirmed mode selection on an empty chat is session state until confirmed. `ScopedTeamStore` (`TeamChatPageFactory.cs:110-113`) notes no atomic cross-repository CAS exists across `IAssistantTeamStore` and conversation moves/rebinds.
4. **Team inline attachments**: `ChatSpaceController.SendCollaborativeAsync` explicitly refuses attachments (`text-only`).
5. **Unified `SpacesHomePage` switcher wiring & sidebar `Team chat` retirement**: `SpacesBrowseAppContentSession.OrganisationRoutes.cs` + `TeamNavigation.cs` retain compatibility routes `9to1://spaces/selected/<spaceId>/team-chat[/<id>]`. Do **not** remove the separate sidebar item until the built candidate wires `ChatConversationHeaderCuiView.SetModeSwitcher` through `SpacesHomePage`/`SpacesBrowseAppContentSession` and passes native Xvfb verification across direct and legacy routes.
6. **Note on existing un-wired tests/runtime**: `ChatSpace.cui` compiles via `CompileCuiSourcesTask`; confirm clean compilation of `ChatSpace.cui`, `ChatTranscript.cui`, and `ChatConversationHeader.cui` under the next SDK slot (no compiler run here).

## Next SDK Slot Request (for Elliot)

When `~/.local/state/9to1-sdk.lock` is free:
1. Run one guarded offline Release build of `Haven.Desktop.csproj` (`--floor-mib 8192`, pinned `/home/jacob/.nuget/packages`, `-p:NuGetAudit=false`).
2. Verify natively on private Xvfb with closed synthetic profile:
   - Scroll fix on both Ordinary & Team Chat (`[1]`/`[2]` citation chips + hover tooltip + completed/failed tool-activity cards visible and scrollable; zero `"Add a model..."` overlap at `1440x900` and `720x760`).
   - Two identical-title per-stage progress occurrences: expand only second, append live row (including >128-entry rollover), verify only the same occurrence stays open; aggregate-only record shows no fake chevron; second Team participant unaffected; keyboard + narrow alignment.
   - Real Team Chat message `Copy` button AND code-block `Copy` read back via `read_x11_clipboard.py` on two distinct messages (confirm zero stale clipboard / zero false `"Message copied"`).
   - `Single Model | Team | Swarm` switcher, Team peer cards vs Swarm Lead+Worker cards, collapsed `Edit roster` disclosure, roster-scoped `@` mention autocomplete via keyboard (`Up`/`Down`/`Tab`/`Enter`/`Escape`) & pointer click, wide + narrow layout, normal close + cold reopen (`exit 0`).
