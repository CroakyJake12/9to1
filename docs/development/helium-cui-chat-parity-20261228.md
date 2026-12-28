# Helium Pass 3 — Shared Chat Transcript Parity Source Checkpoint (2026-12-28)

- **Branch**: `helium/cui-chat-parity-20261228` (branched from verified Pass 2 commit `87ba26ddaad19c5970c347338ad8dae07e484d21`)
- **Worktree**: `/home/jacob/Documents/GitHub/9to1-worktrees/helium-cui-chat-parity-20261228`
- **Status**: **SOURCE / STATIC CHECKPOINT ONLY** — NOT yet built or natively executed because `/home/jacob/.local/state/9to1-sdk.lock` was held by Elliot / Terra guarded builds during this slice (PID `2218209` on `d19140827`, then PID `2225748` on `08fa37f92`). No SDK lock was acquired. No merge, push, install, or promote performed.
- **Branch overlap check**: zero 3-dot merge-base file overlap against `main`, `c3b5ca894955659b832046488a8d874900f6aa94`, `d1914082765f9cd788624e203b752d5f1a1a7f51`, or any `refs/heads/dot/terra-*` branch. `NewChatPage*.cs` and `ChatSpaceController*.cs` were NOT modified (7 active branches overlap `NewChatPage.cs`).

## Source Changes

1. **Shared CUI text selection theme tokens**
   - `framework/CUI/Themes/CuiThemeResourceApplier.cs`: added `ApplyTextSelectionResources(resources, accent, panel, text, highContrast)` defining `CuiTextSelectionBrush` (`Blend(panel, accent, 0.44 dark / 0.30 light)` or opaque `accent` in high contrast) and contrast-checked `CuiTextSelectionForegroundBrush` (`>= 4.5:1` via `CuiContrast.EnsureForegroundContrast`). Called from both core theme setup and `ApplyProfessionalActions` (with `highContrast: false`, matching its line 769 guard).
   - `framework/CUI/Themes/CuiCustomThemeResourceApplier.cs`: refreshes `CuiTextSelectionBrush` and `CuiTextSelectionForegroundBrush` after custom primary fills (`SolidColorBrush`, `LinearGradientBrush` midpoint stop, or safe `TryGetValue("CuiAccentPrimaryColor")` fallback).

2. **Visible selection & context-menu copy in shared `CuiMarkdownView`**
   - `framework/CUI/Runtime/CuiMarkdownView.cs`:
     - Added `ApplyTextSelection(SelectableTextBlock)` binding `SelectionBrushProperty` → `CuiTextSelectionBrush`, `SelectionForegroundBrushProperty` → `CuiTextSelectionForegroundBrush`, setting `Ibeam` cursor, and attaching a `ContextMenu` with `Copy` (enabled only when `!string.IsNullOrEmpty(block.SelectedText)`) and `Select all`.
     - Applied to both `BuildInlineText` and `BuildEquation`.
     - Bound `TextBox.SelectionBrushProperty` and `TextBox.SelectionForegroundBrushProperty` on read-only code blocks in `BuildCodeBlock`.
     - Benefits Ordinary Chat, Team Chat, and Assistants simultaneously with no separate editor.

3. **Citation source tooltip in shared `ChatTranscript.cui`**
   - `9to1 Workspace/Spaces/UI/Chat/ChatTranscript.cui`: added `Tooltip="{Binding citation.Source}"` to `chat-citation-chip` (verified `Tooltip` is a common property on `Container` in `CuiControlRegistry.cs:390,481`).

4. **Modal & choice popup `Escape` / backdrop / `Cancel` dismissal & focus restoration**
   - `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatHavenScene.cs`:
     - `CreateModalOverlay`: when `TranscriptView is not null`, keeps outer `overlay` transparent (no `Opacity = .82d` dimming the card itself) so `ChatModalCard` renders 100% opaque.
     - `ShowModal`: layers a theme-bound translucent Avalonia `Border` backdrop (`CuiShellBrush`, `Opacity = 0.72d`) behind `HavenSceneControl`, dismisses on backdrop press or clicks outside `card.Bounds`, attaches tunnel `Key.Escape` handlers on both `sceneControl` and `transcript`, focuses `sceneControl` on `DispatcherPriority.Input`, and uses idempotent `FinishModalClose` to detach handlers, clear logical parentage, and restore focus to the captured `opener` only if still visible/enabled/attached and no other modal/choice popup is open.
     - `ShowAnchoredChoiceMenu`: adds `Focusable = true` on `border`, tunnel `Key.Escape` handlers on both `border` and `transcript`, focuses the first choice button on `DispatcherPriority.Input`, and uses idempotent `FinishChoicePopupClose` with safe opener focus restoration.
     - `Dispose()`: closes active choice and modal popups with `restoreFocus: false`.

## Assistants Transcript Parity Audit (No Premature Migration)

- `9to1 Workspace/Assistants/NativeUI/HavenOS.Assistants.NativeUI.csproj` references `HavenOS.Assistants.Core`, `Haven.UI`, `HavenOS.Assistants.Migration.Contracts`, and `CakeOS.Cui.Runtime` — it does **not** reference `Haven.Desktop` or `HavenOS.Spaces` (where `ChatTranscriptCuiView` and `ChatTranscript.cui` currently live).
- `9to1 Workspace/Assistants/NativeUI/UI/AssistantConversation.cui` interleaves branch search, project selection, draft attachment details, task progress, cold task recovery, and branch controls around `assistant-message-history`, and `AssistantsNativeCuiSurface.Markdown.cs` enforces strict `IsOriginalMarkdownCurrent` driver identity checks (`view.DataContext` binding to `AssistantMessagePresentation` inside `_richConversationScene`).
- Verified `AssistantConversationPresentation.cs:102-104`: `ThinkingDelta` sets only `Progress = new(null, "🧠", "Thinking")` — raw reasoning deltas are never exposed.
- Assistants automatically gains the shared `CuiMarkdownView` selection/copy theme treatment (`CuiTextSelectionBrush` / `CuiTextSelectionForegroundBrush` / `ContextMenu`). Converging `assistant-message-history` onto `ChatTranscript.cui` requires lifting the shared transcript package into a lower assembly shared with `HavenOS.Assistants.NativeUI` while preserving `IsOriginalMarkdownCurrent` and all surrounding sections — tracked as an explicit follow-up dependency.

## Static Verification Completed (No Build/Runtime Claim)

- `python3 -B eng/spec-coverage/surface_conformance.py check`: exit `0` (`own .cui 129 (was 73) | mirror .cui 1784 (was 1784) | foreign 76 (was 93, shell 42)`).
- `git diff --check`: exit `0`.
- 3-dot merge-base overlap check against `main`, `c3b5ca894`, `d19140827`, and all `refs/heads/dot/terra-*`: zero overlap.
- Prepared (outside repo, unexecuted) native verification tools in conversation scratch:
  - `read_x11_clipboard.py` (reads private Xvfb clipboard via installed GTK3 `gi` bindings; `xclip`/`xsel` not installed).
  - `SyntheticChatParityFixture.cs` (standalone canonical-repository fixture builder for a closed mode-700 `/tmp/helium-*` profile: equal-timestamp branch sequence, synthetic assistant markdown/heading/table/equation/fenced-code-block, recorded `citations`, completed + failed/follow-up `toolActivities`, `responseState: "Stopped"` + `isPartial: true`, dummy `thinking` string verifying hidden-reasoning exclusion, and distinct root/fork attachments & drafts).

## Next SDK Slot Request (for Elliot)

When `/home/jacob/.local/state/9to1-sdk.lock` is free:
1. Run one guarded offline Release build of `9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj` (`-c Release -m:1 -p:UseSharedCompilation=false -f net10.0 -p:EnableWindowsTargeting=true -p:RestoreSources=/home/jacob/.nuget/packages -p:NuGetAudit=false`, `--floor-mib 8192`).
2. Seed a fresh closed mode-700 `/tmp/helium-cui-chat-parity-profile` via `SyntheticChatParityFixture.cs` (no provider/tool execution).
3. Verify on private Xvfb:
   - Visible `CuiTextSelectionBrush` highlight + `Ctrl+C` + context-menu `Copy` + real X11 clipboard readback via `read_x11_clipboard.py` in Ordinary and Team Chat (plus code-block `Copy`).
   - `Message sources` modal (`Escape`, backdrop click, `Cancel`, opaque card, focus restored to opener) and `ShowAnchoredChoiceMenu` (`Escape`, outside click, selection, focus restored).
   - User + assistant messages, headings/tables/equations/code blocks, `[N]` citation chips + source tooltip, completed + failed/follow-up tool-activity disclosures, visible `"Stopped · partial response"` status, absence of `SYNTHETIC-HIDDEN-REASONING-MUST-NOT-RENDER`, equal-timestamp canonical branch order, zero cross-branch projection, wide (`1440x900`) and narrow (`720x760`) layouts, route-owner receipts, and normal close + cold reopen (`exit 0`).

## Open Blockers / Dependencies

- **Blocked on SDK lock**: build & native Xvfb verification pending Elliot releasing `~/.local/state/9to1-sdk.lock`.
- **Ordinary Chat inline attachment/citation chips**: `NewChatPage.cs:2770` overlaps 7 Terra/combined branches; defer adding `Attachments`/`Citations` to `ChatSceneMessage` until Terra merges.
- **Team Chat code-block `Ask to run` / `Ask to apply`**: `CuiMarkdownView` displays those buttons; `ChatSpacePage.cs` handles `Copy` only until a Team composer draft-staging adapter exists.
- **Assistants live transcript convergence**: deferred until shared transcript owner moves below `Haven.Desktop` / `HavenOS.Spaces` and preserves `IsOriginalMarkdownCurrent`.
- **Remaining legacy deletions**: deferred until common `ChatTranscript.cui` parity is built and natively verified.
