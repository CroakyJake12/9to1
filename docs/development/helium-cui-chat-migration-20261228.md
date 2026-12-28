# Helium Pass 2 — Live Chat Transcript Migration to Canonical CUI (2026-12-28)

- Branch: `helium/cui-chat-migration-20261228` (branched from verified Helium Pass 1 commit `09fc33f2f45dbcbe988be3b290e8526abf505fa6`)
- Combined review candidate `c3b5ca894955659b832046488a8d874900f6aa94`, `main`, existing checkouts, installed Haven, and all `dot/terra-*` branches were left untouched. No merge, push, install, or promote performed.
- Zero 3-dot merge-base file overlap against `main`, `c3b5ca894955659b832046488a8d874900f6aa94`, or any `refs/heads/dot/terra-*` branch. `NewChatPage*.cs` was not modified.

## Summary

Replaced the still-live Haven.UI message templates (`ChatUserMessage.hui`, `ChatAssistantMessage.hui`, `ChatToolActivity.hui`) and Team Chat's inline `<Repeat>` transcript inside `ChatSpace.cui` with **one shared canonical compiled CUI conversation transcript** (`UI/Chat/ChatTranscript.cui`) hosted by `ChatTranscriptCuiView` and bound by `ChatTranscriptBindings`.

Key technical changes:

- **Single shared CUI owner (`9to1 Workspace/Spaces/UI/Chat/ChatTranscript.cui`)**
  - SHA-256: `94060c1711915ba18a51b606e274345ee81b87820a03182c4104c85789f90cb1`
  - Compiled by `CakeOS.Cui.targets` into `HavenOS.Spaces`'s genuine stateless **`CUI.Compilation.v1`** bundle (no local `<Variable>` or `LocalTarget` actions; all state remains in `ChatTranscriptBindings`).
  - Added `SpacesCompiledCuiDocument.LoadStateless(string source)` mirroring `BoardsCuiDocuments.cs` (`CuiV1ArtifactReader.ReadArtifact`, `CuiRuntimeCompatibility.ValidateArtifactHostSupport`, and `CuiEmbeddedLayoutProvenance.CaptureBundle`).
  - Uses `<Actions>` for all 10 transcript commands, live Professional brushes (`CuiPanelBrush`, `CuiLineBrush`, `CuiTextBrush`, `CuiTextSoftBrush`, `CuiTransparentBrush`), Montserrat theme typography, avatar clipping, `ChatMarkdown` object renderer (`CuiMarkdownView`, `BodySize = 15`), `ChatGeneratedContent` slot, collapsible progress history and tool activity disclosures, live stage status (without exposing hidden chain-of-thought reasoning), attachment chips (`paperclip` icon), citations (`[N] Title`), role-appropriate chromeless icon actions (`Copy`, `Edit`, `Read`, `Retry`, `Branch`, `Sources`, `Forget`, `Delete`), responsive `ActionHeight` (`44` compact / `30` normal), and dynamic `ReadingInset`.
- **Two live callers converged onto `ChatTranscriptCuiView`**:
  1. **Ordinary Chat (`NewChatPage` / `ChatHavenScene`)**: mounts `ChatTranscriptCuiView` into `TranscriptHost` when `content == null`, preserves `StartHeaderClose` / `JoinHeaderCloseAndReleaseAsync` lifetime semantics without modifying `NewChatPage*.cs`, and moves `ShowModal` / `ShowAnchoredChoiceMenu` into logical-parented Avalonia `Popup` overlays (`ShouldUseOverlayLayer = OperatingSystem.IsLinux()`) matching `ChatHavenScene.AddMenu.cs:239` to prevent native airspace bleed over `TranscriptHost`.
  2. **Team Chat (`ChatSpacePage` / `ChatSpace.cui`)**: replaces the inline message `<Repeat>` in `ChatSpace.cui` (SHA-256 `7fb20b43ec1d82f82bd0e81e9a3b970f5fdcfcba0b004988fbb9e4f14ad4153b`) with `<Container id="transcript-mount" Row="1" ... />` hosting the exact same `ChatTranscriptCuiView`, sets `ReadingInset = 0` and `ContentMaxWidth = 820`, wires `chat.copy` / `chat.edit` / `chat.branch` / `chat.regenerate` / `chat.delete` / `chat.forget` plus code-block `Copy` via `IPlatformShellService.SetClipboardTextAsync`, keeps `Conversation.CurrentBranchId` intact while adding `Conversation.CurrentBranchName`, removes the redundant raw-GUID `branch-choice-current` label from `ChatSpace.cui`, and vertically centers the toolbar controls. Does not render raw `message.Thinking` tokens (only visible `ProgressLabel` status such as `"Reasoning…"`).
- **Shared Markdown selection (`framework/CUI/Runtime/CuiMarkdownView.cs`)**: changed `BuildInlineText` from `new TextBlock` to `new SelectableTextBlock` (retaining `OfType<TextBlock>()` compatibility) for Ordinary Chat, Team Chat, and Assistants.
- **Tombstones & guard (`eng/spec-coverage/retired_surface_owners.json`)**: added the 3 deleted `.hui` paths and 3 symbols (`ChatUserMessage`, `ChatAssistantMessage`, `ChatToolActivity`).

## Removed Legacy Files

Deleted via `git rm` (zero remaining production callers):

- `9to1 Workspace/shared/src/Haven.Desktop/DynamicUI/ChatUserMessage.hui`
- `9to1 Workspace/shared/src/Haven.Desktop/DynamicUI/ChatAssistantMessage.hui`
- `9to1 Workspace/shared/src/Haven.Desktop/DynamicUI/ChatToolActivity.hui`

## Shared Owner & Dependency Matrix

| Surface / Template | Status | Owner / Remaining Callers | Verification |
| --- | --- | --- | --- |
| Ordinary Chat transcript (`NewChatPage` / `ChatHavenScene`, `content == null`) | Migrated | `UI/Chat/ChatTranscript.cui` via `ChatTranscriptCuiView` (`CUI.Compilation.v1`) | Native Xvfb + route receipt `c9d41c12` |
| Team Chat transcript (`ChatSpacePage` / `ChatSpace.cui`) | Migrated | `UI/Chat/ChatTranscript.cui` via `ChatTranscriptCuiView` (`CUI.Compilation.v1`) | Native Xvfb + route receipt `87a41645` |
| Assistants composer (`NativeAssistantsDesktopPage.Composer`, `content != null`) | Unchanged (`TranscriptView` stays null) | Mounts its own CUI `OwnerTranscript`; shares `ChatHavenScene` chrome and gains `SelectableTextBlock` via `CuiMarkdownView.cs` | Hub opened cleanly (`08-assistants-hub-r8.png`); live conversation composer is **source/compile-only** (no assistant configured in offline profile) |
| `ChatUserMessage.hui`, `ChatAssistantMessage.hui`, `ChatToolActivity.hui` | Deleted & tombstoned | Zero production callers; preserved historical test references noted below | `surface_conformance.py check` exit `0` |
| `Chatbox.hui` | Retained | Still used by `GoHavenScene`, `ImagineWorkspaceScene`, `ProjectHavenScene`, `StudioProjectHavenView` | Source inventory only |
| `ChatAddMenu.hui` | Retained | Still used by `GoHavenScene` (`ChatAddMenuSurface` also used by `MainView.axaml.cs`, `SpacesBrowseAppContentSession.cs`, `ChatAttachmentMenu.cs`) | Source inventory only |
| Windows / Android / standalone alternate hosts | Retained | ABI preserved; not executed on Linux Xvfb | **Source/compile-only** (`net10.0` Linux with `-p:EnableWindowsTargeting=true`) |

## Build & Static Guard Evidence (Separate from Runtime Evidence)

- `python3 -B eng/spec-coverage/surface_conformance.py check`: exit `0`
  - `own .cui 129 (was 73) | mirror .cui 1784 (was 1784) | foreign 76 (was 93, shell 42)` (from Pass 1 `own .cui 128 | foreign 79`: +1 authored `.cui`, -3 retired `.hui`)
  - No new foreign rendering; no CUI surface lost; retired-owner paths and symbols passed.
- Offline guarded Release build (`build-r8.guard.json`): exit `0`, `35.3s`, `0` errors, `1` pre-existing `WebRtcVadSharp` AnyCPU warning, `min_mem_available_mib: 33348`, `peak_process_tree_rss_mib: 718`, built under `flock -n --close ~/.local/state/9to1-sdk.lock` without disrupting Jacob's build slot.
- Verified zero generated `obj/**/*.cs` references to `ChatUserMessage`, `ChatAssistantMessage`, or `ChatToolActivity`.
- `Haven.dll` MVID (from `r8` receipts): `0d0c10df-7c1d-45fd-96f7-ff9a63b4b660`.

## Native Xvfb Interaction Evidence

Tested with isolated disposable clone `/tmp/helium-cui-chat-synthetic-r8` of the closed synthetic fixture `/tmp/dot-terra-fourth-chat-review-20261228/profile` (source `haven.db` SHA-256 `b85722c75e30065e2545b4389f79a256b0d72d13b4e455770ceb806076c65832` verified unchanged before and after). No provider calls, inference, fabricated messages, or live user profiles used.

- Evidence directory: `docs/development/helium-cui-chat-migration-evidence-20261228/` (SHA-256 verified via `SHA256SUMS`).
- `r8` mounted route-owner receipts (build MVID `0d0c10df-7c1d-45fd-96f7-ff9a63b4b660`):
  - `receipt-team-chat-r8.json` (`87a4164548ce4819b31ba0636290c602`): `ChatSpacePage` → `ChatSpace.cui` (`7FB20B43EC1D82F8...`), `ChatTranscriptBindings` → `admitted-compiled-embedded-document` `UI/Chat/ChatTranscript.cui` (`94060c1711915ba1...`, `CUI.Compilation.v1`).
  - `receipt-ordinary-chat-r8.json` (`c9d41c126b5443fe83f810fda1e0c4f7`): `ChatConversationTools.cui` (`CUI.Compilation.v2`), `ChatTranscriptBindings` → `admitted-compiled-embedded-document` `UI/Chat/ChatTranscript.cui` (`94060c1711915ba1...`, `CUI.Compilation.v1`).
- Curated screenshots:
  - `01-team-fork-r8.png`: Team Chat on `SYNTHETIC fork` showing clean centered header (raw GUID removed, duplicate branch text removed), bordered paperclip source chips aligned under message 1, chromeless icon actions (no disabled `Regenerate` on user turns).
  - `02-team-root-branch-switch-r7.png` / `03-team-narrow-720x760-r7.png` (`r7`, same `ChatTranscript.cui`/`ChatSpace.cui` hashes): branch switch `SYNTHETIC fork` → `Main` swaps message 2, source chips, and composer draft + pending attachment chip; `720x760` narrow layout remains legible without clipping.
  - `04-ordinary-fork-r8.png`: Ordinary Chat on `SYNTHETIC fork` via the shared `ChatTranscript.cui`.
  - `05-ordinary-sources-modal-r8.png`: `Message sources` modal opened from `Sources` button, rendered solidly above the live native `TranscriptView` with zero airspace bleed (light-dismisses on outside click).
  - `06-ordinary-tab-focus-r7.png` / `07-ordinary-narrow-720x760-r7.png` (`r7`, same `ChatTranscript.cui` hash): crisp blue `Tab` focus ring and `"Delete message"` tooltip; clean `720x760` narrow layout.
  - `08-assistants-hub-r8.png`: Assistants hub opened cleanly with zero errors.
  - `09-ordinary-cold-reopen-r8.png`: Cold reopen restored `SYNTHETIC persisted b...` tab (`SYNTHETIC fork` branch + unsent draft) and `Spaces` (Assistants tab). Both `r8` runs exited normally with code `0`.

## Bugs Caught & Fixed During Native Testing

1. `ChatTranscript.cui:187` missing `Type="Vertical Stack"` (`CUIC022`).
2. `ChatTranscriptBindings.cs` missing `ICuiRepeatItemBindingContext.TrySetItemValue`.
3. `ChatSpacePage.cs:520` missing `CancellationToken.None` on `SetClipboardTextAsync`.
4. `ChatTranscriptCuiView.cs` registered a second image-source resolver after `BrowserCanonicalIcons.Register(...)` (`ArgumentException`); combined into `ResolveTranscriptImage`.
5. `ChatTranscriptCuiView.cs` collided with pre-registered `"Markdown"` object renderer (`ArgumentException`); renamed to `"ChatMarkdown"` (matching `"AssistantMessage"`).
6. `ChatTranscriptCuiView.cs` called `SpacesCompiledCuiDocument.Load(...)` (V2 stateful only) for stateless `ChatTranscript.cui`; added `SpacesCompiledCuiDocument.LoadStateless(...)` for `CUI.Compilation.v1`.
7. `ChatTranscript.cui` action/toggle buttons lacked `Background="{Resource CuiTransparentBrush}" BorderWidth="0"`, leaving faint outlines; `ChatSpace.cui` had duplicate `branch-choice-current` label and uncentered toolbar items.
8. Ordinary Chat's `Message sources` modal and choice menus painted behind native `TranscriptHost` (airspace Z-order bug); moved into Avalonia `Popup` overlays (`ShouldUseOverlayLayer = OperatingSystem.IsLinux()`), and attached logical parentage via `((ISetLogicalParent)popup).SetParent(transcript)` (matching `ChatHavenScene.AddMenu.cs:239`).

## Preserved-Test Drift & Outstanding Parity Blockers

- **Preserved historical tests (not deleted or run, per owner interaction-first directive)**:
  - `9to1 Workspace/shared/tests/Haven.Desktop.Tests/HavenUiComponentSystemTests.cs:195` references `"ChatUserMessage"`.
  - `9to1 Workspace/shared/tests/Haven.Desktop.Tests/ChatConversationPresentationTests.cs:387` asserts `TemplateName == "ChatAssistantMessage"`.
- **Known UI polish / parity gaps remaining**:
  1. **Selection highlight visibility on `SelectableTextBlock`**: `CuiMarkdownView.BuildInlineText` now uses `SelectableTextBlock`, but `r8-09` double-click/drag in Xvfb showed no visible blue highlight because `CuiControlTemplates` does not supply an explicit `SelectionBrush` resource for `SelectableTextBlock` (needs explicit `SelectionBrush` binding in `CuiMarkdownView.cs` and verification with `xclip` or clipboard read).
  2. **`Message sources` modal `Escape` key & SHA-256 label**: `Escape` did not dismiss the `HavenSceneControl` modal `Popup` in `r8-04` (outside-click light-dismiss and `Cancel` work); `NewChatPage`'s `Message sources` text still prints raw `Source SHA-256:` (untouched in `NewChatPage.cs` to avoid Terra overlap).
  3. **Ordinary Chat inline attachment/citation chips**: `ChatSceneMessage` does not yet carry inline attachments/citations (Ordinary Chat presents attachments through the `Sources` button modal); `ChatTranscript.cui` already supports both inline attachment and citation chips once supplied.
  4. **Assistant-turn/tool-activity/streaming visual parity**: the synthetic historical fixture contains user-only records (no assistant turns, tool activity rows, citations, or live streaming — no inference or fabricated turns were used). Exercise those states during a future authorised live/recorded-fixture check.
  5. **Existing labels outside Pass 2 scope**: `AssistantTeamsPanel` still shows `"Bound conversation (Guid; empty = unbound)"`.
  6. **Remaining legacy surfaces from Pass 1**: `NativeChatSidebar` / `ChatSidebarHavenScene`, `NativeSpacesPage` / `SpacesHavenScene`, `Classic` / `Sidebar.axaml` / `PlanView.axaml`, `OverlayShellHavenScene`, `TextToSpeechHavenScene.cs`, `TasksHavenScene*.cs`, `PlanHavenScene.cs`, `HavenAppearanceSettingsView.axaml`.
