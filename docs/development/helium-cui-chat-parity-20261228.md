# Helium Pass 3 — Shared Chat Transcript Parity (2026-12-28)

- **Branch**: `helium/cui-chat-parity-20261228` (parent source checkpoint `c15fcb46ae936c87064c99ef8b339f40f3cffed5`, branched from verified Pass 2 `87ba26ddaad19c5970c347338ad8dae07e484d21`)
- **Worktree**: `/home/jacob/Documents/GitHub/9to1-worktrees/helium-cui-chat-parity-20261228`
- **Status**: **BUILT & NATIVELY VERIFIED ON ISOLATED XVFB (`:196`)** under Elliot's granted serial SDK slot. SDK lock released immediately after build/fixture prep; no auto-reacquire. No merge, push, install, or promote performed. No user `:0` interaction, live profile access, provider inference, or fake tool/permission receipts.
- **Branch overlap check**: zero 3-dot merge-base file overlap against `main`, `c3b5ca894955659b832046488a8d874900f6aa94`, `d1914082765f9cd788624e203b752d5f1a1a7f51`, or any `refs/heads/dot/terra-*` branch. `NewChatPage*.cs` and `ChatSpaceController*.cs` were NOT modified. Terra's closed Pass 2 DB (`/tmp/dot-terra-fourth-chat-review-20261228/profile/haven/haven.db`) remained SHA-256 `OK` throughout.

## Serial SDK Slot Timing (UTC)

- `SDK_ACQUIRE_UTC`: `2026-12-28T23:06:26Z`
- `APP_BUILD_DONE_UTC`: `2026-12-28T23:09:29Z` (`Haven.Desktop.csproj`, Release, `-f net10.0`, offline pinned `/home/jacob/.nuget/packages`, `-p:NuGetAudit=false`, `--floor-mib 8192`, `183.0s`, exit `0`, `0` errors, `1` pre-existing `WebRtcVadSharp` warning, `min_mem_available_mib: 15963`, `peak_process_tree_rss_mib: 839`)
- `FIXTURE_BUILD_DONE_UTC`: `2026-12-28T23:09:34Z` (`SyntheticChatParityFixture.csproj`, Release, `--no-dependencies`, `5.1s`, exit `0`, `peak_process_tree_rss_mib: 105`)
- `SDK_RELEASE_UTC`: `2026-12-28T23:09:34Z` (released before any Xvfb native runs)
- Built `Haven.dll` SHA-256: `0a9d21715acc7969992ee198f6005b3d7cb528ff3355f253ea48576fd39e74ea`
- Loaded `Haven.dll` MVID (from both route-owner receipts): `04189a50-7c88-4c23-8b62-4987cabde10f`

## Source Changes (`c15fcb46a`)

1. **Shared CUI text selection theme tokens** (`framework/CUI/Themes/CuiThemeResourceApplier.cs`, `CuiCustomThemeResourceApplier.cs`): added `CuiTextSelectionBrush` and contrast-checked `CuiTextSelectionForegroundBrush` (`>= 4.5:1`), refreshed after custom fills.
2. **Visible selection & context-menu copy** (`framework/CUI/Runtime/CuiMarkdownView.cs`): added `ApplyTextSelection(SelectableTextBlock)` (`Ibeam`, `SelectionBrush`/`SelectionForegroundBrush`, `ContextMenu` with `Copy` / `Select all`) on `BuildInlineText` and `BuildEquation`, plus `TextBox.SelectionBrush`/`SelectionForegroundBrush` on read-only code blocks in `BuildCodeBlock`.
3. **Citation source tooltip** (`9to1 Workspace/Spaces/UI/Chat/ChatTranscript.cui`): added `Tooltip="{Binding citation.Source}"` on `chat-citation-chip`.
4. **Opaque modal & `Escape` / backdrop / `Cancel` dismissal + opener focus restoration** (`9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Chat/ChatHavenScene.cs`): opaque `ChatModalCard` over translucent `CuiShellBrush` backdrop (`Opacity = 0.72d`), backdrop/outside-card click dismissal, tunnel `Key.Escape` handlers on popup surface and `transcript` in `ShowModal` and `ShowAnchoredChoiceMenu`, idempotent close helpers (`FinishModalClose`, `FinishChoicePopupClose`), and safe `RestoreOpenerFocus`.

## Native Xvfb Verification Results (Isolated `:196`, Disposable Profile `/tmp/helium-cui-chat-parity-profile-20261228`)

Fixture seeded via canonical Haven repositories (`SyntheticChatParityFixture.dll`, receipt `docs/development/helium-cui-chat-parity-evidence-20261228/fixture-receipt.json`; conversation `c2316306-a81d-431a-aaea-4d87116b0d44`, `Main` branch `37a7e784-0e56-485a-8a2a-a958b0cbec67`, `SYNTHETIC parity fork` branch `dcbd73b5-fb85-4641-8dcb-2aceb364dc84`). All three process runs exited cleanly (`app-fresh.exit = 0`, `app-parity.exit = 0`, `app-cold.exit = 0`).

### Passed Checks
- **Route-owner receipts** (`receipt-team-chat.json`, `receipt-ordinary-chat.json`): shell `UnifiedWorkspaceHost`, `directChildOwner: SpacesHomePage`, MVID `04189a50-7c88-4c23-8b62-4987cabde10f`, `ChatSpace.cui` SHA-256 prefix `7FB20B43EC1D82F8`, `SpacesHome.cui` SHA-256 prefix `1588B1A318DAABE5`.
- **Visible selection highlight** (`12-team-select-all.png`, `19-ordinary-code-selection.png`): `CuiTextSelectionBrush` / `CuiTextSelectionForegroundBrush` visibly highlighted both `SelectableTextBlock` (`Select all` context menu) and read-only `csharp` code block (`string` double-click).
- **Private X11 clipboard readback (`read_x11_clipboard.py` via GTK3 `gi`)**:
  - Team Chat context-menu `Copy` (`11-team-context-menu.png` -> `12-team-select-all.png`): `'Plain text with bold, italic, inline code, and example link (https://example.invalid/synth).'`
  - Ordinary Chat fenced code-block `Copy`: `'public static string SyntheticGreeting(string name) => $"Hello, {name}!";'`
  - Ordinary Chat user message `Copy` button: `'SYNTHETIC user record FIRST (equal timestamp, sequence 1). No model or tool was invoked.'`
- **Modal & choice menu dismissal + opener focus restoration**:
  - `Message sources` modal (`20-ordinary-sources-open.png`): opaque card over dimmed backdrop, displaying `ROOT-parity-source.txt` and SHA-256.
  - `Escape` (`21-ordinary-sources-esc.png`), backdrop click (`22-ordinary-sources-backdrop.png`), and `Cancel` (`27-ordinary-sources-cancel.png`) all dismissed the modal and restored focus ring onto `Sources`.
  - `Branch` anchored choice menu (`23-ordinary-branch-menu.png`): `Escape` dismissed menu and restored focus ring onto `Branch` (`24-ordinary-branch-esc.png`).
- **Equal-timestamp ordering, markdown, hidden reasoning, branch isolation, cold reopen**:
  - Equal-timestamp user record rendered strictly before assistant record on both Team (`09-team-synth-root.png`) and Ordinary Chat (`18-ordinary-root.png`).
  - Heading, **bold**, *italic*, `inline code`, link, bullets, table, `E = mc²` equation, `csharp` fenced code block, and `"Stopped · partial response"` rendered properly.
  - `SYNTHETIC-HIDDEN-REASONING-MUST-NOT-RENDER` did **not** appear anywhere.
  - Cold reopen (`28-cold-start.png`) restored `Main` with `ROOT-parity-pending.txt` + `SYNTHETIC ROOT parity draft - do not send`.
  - Team Chat branch switch to `SYNTHETIC parity fork` (`29-cold-team-fork.png`) showed only fork assistant record, `FORK-parity-source.txt` + `ROOT-parity-source.txt`, and `SYNTHETIC FORK parity draft - do not send` (zero cross-branch projection).
- **Evidence bundle**: `docs/development/helium-cui-chat-parity-evidence-20261228/` (all files `0644` + `SHA256SUMS`).

### Real Native Issues Confirmed (Open / Next Slices)
1. **Team Chat `Copy` button no-op (confirmed live)**: clicking user message `Copy` button at `(1062, 386)` on `12-team-select-all.png` left X11 clipboard stale at `'Plain text with bold, italic, inline code, and example link (https://example.invalid/synth).'` — caused by `PlatformShellService.SetClipboardTextAsync` returning `Task.CompletedTask` (`TeamChatPageFactory.cs:81` passes it to `ChatSpacePage`, so both `ChatSpaceController.CopyMessageAsync` and `OnTranscriptCodeActionRequested` hit the no-op stub).
2. **Transcript vertical scroll / composer overlap (confirmed live on both surfaces)**:
   - On `09-team-synth-root.png`, `14-team-scrolled.png`, `15-team-scroll2.png`, `18-ordinary-root.png`, `25-ordinary-scrolled.png`, and `26-ordinary-narrow.png` (`720x760`), the transcript below the `csharp` code block — including `[1]`/`[2]` citation chips and tool-activity disclosure cards — was covered by the bottom composer/status area and did not scroll upward on wheel events at `(900, 500)`, `(1380, 400)`, or `(800, 500)`.
   - On `18-ordinary-root.png` (`1440x900`) and `26-ordinary-narrow.png` (`720x760`), `"Add a model or connect a provider to start chatting. Manage local models"` visually overlapped the code block / table border.
   - Because citations `[1]`/`[2]` and tool-activity disclosures sat below the un-scrolled fold, their hover tooltip and auto-expanded failure card were **not** visually proven in this run (source/fixture-verified only until transcript scrolling is fixed).
3. **Review 14 P1 progress regression**: `ChatTranscript.cui:37-50` + `ChatTranscriptBindings.cs:156-188,289` flatten all stages into one indented bordered panel with duplicate live status (`Show progress` + `StageText`).
4. **Review 14 Team Chat debug UI** (`07-team.png`, `09-team-synth-root.png`): raw `Assistant teams` GUID/namespace editor, empty toolbar dropdowns, `Send to team` / `Run next assignment` / `Run procedure` buttons — to be replaced per owner direction by top-middle `Single Model | Team | Swarm` switcher with visual setup.
5. **Unchanged external/follow-up dependencies**:
   - P0 Review 14 `GeneratedContentSlot` already-has-visual-parent crash (`22:52:11`) is assigned separately to Terra Haven; not modified here.
   - Ordinary Chat inline attachment/citation chips blocked on `NewChatPage.cs` overlap (7 Terra/combined branches).
   - Assistants live transcript convergence blocked on moving `ChatTranscript.cui` below `Haven.Desktop` / `HavenOS.Spaces` while preserving `IsOriginalMarkdownCurrent`.
   - Team Chat code-block `Ask to run` / `Ask to apply` remain unimplemented pending a Team composer draft-staging adapter.
   - Remaining Pass 1 legacy scene deletions deferred until parity and scrolling are verified.
