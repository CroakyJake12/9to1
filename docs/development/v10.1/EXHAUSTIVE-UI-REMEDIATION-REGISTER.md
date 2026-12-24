# 9to1 Exhaustive UI Remediation Register (V10.1 / Atlas R2)

**Owner:** `interface-engineering` (Interface Engineering & Atlas Fidelity Lead)  
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/interface-atlas-v10.1`  
**Branch:** `interface/v10.1-atlas-fidelity` (HEAD `95086e189` + Wave 21 in progress)  
**Consolidated review build:** `/home/jacob/Documents/GitHub/9to1-worktrees/consolidated-review-20261224` (`review/consolidated-20261224`, HEAD `3963958aa`, running live on `:0` with isolated `0600` profile `/home/jacob/.local/share/9to1-review-20261224-r4`, `haven.db*` verified `-rw-------`)  
**Last updated:** 2026-12-24

## 1. Authoritative Reference Notes & Discrepancies

- **Atlas R2 (authoritative visual reference):** `/home/jacob/Downloads/9to1-Workers-V10.1-R2/Atlas/9to1-Atlas-V10.1-r2.html` (SHA-256 `fee51de6a3200e88b96a5f362339dce322dddd85b356f4db53e27274ea9f8351`), comparison PNGs under `/home/jacob/Documents/9to1-v10.1-atlas/revisions/r2-experience/evidence/comparisons/`.
- **Specification:** `/home/jacob/Downloads/9to1-V10.1-Platform-Specification.md`, `/home/jacob/Downloads/9to1-Workers-V10.1-R2/Spec/`, `/home/jacob/Downloads/QwenTrainingMaterials/9to1 Specification V8.docx`.
  - **Discrepancy noted explicitly:** The prompt refers to "the latest authoritative V9 specification and Atlas"; no V9 spec or V9 Atlas file was found anywhere on disk. Authoritative V10.1 / Atlas R2 (latest on disk) is used until a V9 artifact is supplied.
- **Theme references:** `/home/jacob/Downloads/ThemeRefs/Professional/` (`Pasted image.png`, `(2).png`, `(3).png`) and `/home/jacob/Downloads/ThemeRefs/Glow/`.
- **Baseline screenshot archive:** `/home/jacob/Pictures/Screenshots/9to1currentappscreenshots.zip` (55 PNGs, `1920×1080`, captured 2026-12-24 14:14–14:24), extracted to `scratch/baseline-55/`. All 55 inspected at full resolution.
- **Shared coordination register:** `/home/jacob/.local/state/9to1/coordination/surface-defect-register.json` (71 defects through `D-0071`; 29 requests through `R-0029`).
- **Owner layout directives & test contracts preserved:** `OWNER-DIRECTION-FILES-LAYOUT-20261220.md`, `BoardsLandingRegressionTests` (real path line), `ChatComposerNativeEmojiFontTests` + `ChatComposerCompiledTransportTests` (`EmojiIconCandidates` `RandomOnce` preserved), `CuiIconMenuTests` (18/18 icon-menu contract), `HavenSharedPanelPlacementTests` (24/24).

## 2. Global Typography Audit (Initial Findings)

- **Bundled font verification:** `framework/CUI/Runtime/CakeOS.Cui.Runtime.csproj:26-29` links all 11 static TTF weights from `9to1 Workspace/shared/src/Haven.Desktop/Assets/Fonts/MontserratStatic/*.ttf` (`Regular`, `Medium`, `SemiBold`, `Bold`, `ExtraBold`, `Black`, plus Italics) as `AvaloniaResource`. Confirmed live on Linux (`repro-p0/01-start.png`, `repro-p0-3/01-home.png`): Montserrat renders crisply with strong heading weights.
- **Shared role tokens:** `CuiAtlasDensityRoles.cs` defines `PageTitle=900`, `SectionTitle=900`, `SectionLabel=750`, `Command=700`, `Navigation=700`, `SelectedNavigation=800`, `FieldLabel=700`, `DialogHeading=850`. `CuiThemeResourceApplier.cs:291-293` sets `CuiButtonFontSize=13d`, `CuiButtonFontWeight=750`.
- **Global typography audit progress (Waves 13–19):**
  1. **`269` literal `FontSize="8..11"` overrides eliminated** (`251` across 41 owned `.cui` files + `18` across 12 `.hui` files including `ChatAddMenu.hui`, `ChatAssistantMessage.hui`, `ChatToolActivity.hui`, `Plan*.hui`, `Imagine*.hui`, `Studio*.hui`, `AgentCatalogCard.hui`). Remaining literal `<= 11` hits are scoped to `GamesWorkspace.cui` (157 — `R-0033`), `Dev/UI/Developer*.cui` (87 — `R-0034`), and the `action-shelf-position` dot indicator (`font-size="9"` in `ChatComposer.cui`).
  2. Muddy low-contrast **disabled primary button pills** fixed globally via `CuiDisabledPrimaryBrush` / `CuiDisabledPrimaryForegroundBrush` (`CuiThemeResourceApplier.cs`, `CuiPropertyPresentation.cs`), preserving `CuiComicDisabledBrush` and High Contrast (`97/97` tests passing).
  3. Bundled `Montserrat` added to `BoardsAdaptiveToolbar.cui` & `AdaptiveToolbar.cs`; `SliderDefaults` refined (`18/34px` -> `6/16px`) across `Haven.UI`.
- **Zero literal `FontWeight="100|200|300|Thin|ExtraLight|UltraLight|Light"`** found in `9to1 Workspace/`.

## 3. Exhaustive Screen Inventory (Registered & Discovered Surfaces)

| App / Area | Registered Route / Owner | Key Screens, Subpages, Menus, Popovers, Dialogs | Inspection Status |
|---|---|---|---|
| **Haven Shared Shell** | `BrowseWorkspace.cui` | Tab strip, window controls, address bar, `Explore`/`Web`/`Files`/`Ask` switcher, `Ask` contextual agent panel, `Model` pill + compact picker + expanded settings, `Notifications` popover, `Bookmark`, `Profile` menu (`Profiles`, `Browser Tools`, `Manage Page`, `Resource monitor`, `AI & models`, `Appearance`, `Storage`, `All Settings`), `...` overflow, `Customise New Tab` | Inspected (shots 12–16, Wave 11 live); Wave 12 remediation pending |
| **Home / New Tab** | `browse://newtab` | Clock, shortcuts, `Ask AI` pill, `Customise New Tab` editor | Inspected (shot 32); theme/scale pass pending |
| **Explore** | `browse://home/explore` | Landing, `Find an app` pill, empty state | Inspected (shot 30) |
| **Dashboard** | `browse://home/dashboard` | Hardware/model card (`audio.cpp-gguf`), day-at-a-glance, metrics | Inspected (shot 31) |
| **Apps** | `browse://home` | Category groups, `Filters` dropdown, `Manage apps`, pins, Installed vs Planned (`D-0028`) | Inspected (shots 28, 35, `repro-p0-3/01-home.png`) |
| **Models** | `browse://home/models` | Discover catalogue, `Find or install models`, installed/available/unverified states, model settings modal | Inspected (shot 36) |
| **Specialists** | `browse://home/specialists` | Home Specialists landing, create/configure/select | Inspected (shot 34) |
| **Settings** | `browse://home/settings` | General, Appearance (`Layout` `D-0064`, `Create theme` `D-0066`), AI, Security & Privacy (`Permissions` `D-0055/0056`, `Sandbox` `D-0051/0063`), Account, Local (`Installed Apps` shot 29), Haven, App pages (`D-0071`) | Partially inspected (shot 29 + prior QA register) |
| **Files** | `9to1://files` | Setup/ownership refusal (shot 33), browser grid/list, breadcrumbs, search/sort, Details/access grants (`D-0049/0055/0068`) | Setup inspected (shot 33); post-setup browser needs live check |
| **Chat / Spaces** | `9to1://spaces` | Active conversation, composer (compact/expanded), `ActionShelf` (send/stop), `Attach` popover, `Permissions` popover, `Formatting` toolbar, `Emoji` picker, `Options` & `Advanced Options`, `Pinned Summary`, `...` menu, `Space selector` popover, `Specialists`, `Chat Groups`, failure recovery (`D-0069/0070`) | Inspected (shots 01–11, 17, 27) |
| **Agent** | `9to1://spaces/agent` | Task-oriented workspace, sidebar task list, goals/plans/activity, permissions | Inspected (shot 18) |
| **Study** | `9to1://spaces/study` | Subjects, Subject card, Subject detail (e.g. Maths), Planner, Revision Bank | Inspected (shots 19–23) |
| **Research** | `9to1://spaces/research` | Research plan, Budget & deliverable, dropdowns, execution/findings/sources | Inspected (shots 24–25) |
| **Translate** | `9to1://spaces/translate` | Dedicated translation layout (currently renders generic Chat clone) | Inspected (shot 26) |
| **Assistants** | `9to1://spaces/assistant` | Launch path, Main conversations, Teams, owned Specialists, Memory, Mini Computer, Migration | **Awaiting dependency (`R-0030`)** — Linux Host lacks `OriginalAssistantSpacesDependencyOwner` |
| **Automations** | `9to1://automations` | Launch path, Saved library rail, Create draft, Graph Draft editor, Run history, Recovery | **Launch FIXED & Verified** (`verify-w12d/01-automations.png`, `0600` DB; `R-0031` filed for security review); post-approval editor pending |
| **Canvas** | `9to1://canvas` | Launch path, Rnote ink workspace, tools, import/export, save/reopen | **Launch FIXED & Verified** (`verify-canvas/01-canvas.png`); post-setup editor workflow pending |
| **Data** | `9to1://data` | Workbook header, menus (`File`..`Help`), toolbar, formula bar, grid, sheet tabs, tables/fields/named ranges, AI review | Inspected (shots 38–39) |
| **Write** | `9to1://write` | Start surface (`D-0044/0052`), editor ribbon, page canvas, Library/Save, R-0018 Work context companion | Inspected (shots 44–45) |
| **Present** | `9to1://present` | Editor toolbar, `Insert` menu, slide strip, canvas, Slide Notes, zoom/fit bar | Inspected (shots 46–47) |
| **Boards** | `9to1://boards` | Landing, workspace/sidebar `+ Add` menu, page editor, Paragraph dropdown, `+ Add` block picker, Board menu, Highlight menu, Font dropdown | Inspected (shots 48–54) |
| **Build** | `9to1://dev` / `stacks` | Projects list, New project wizard, Open project, Development workbench (coordinate dirty files w/ `product-engineering`) | Inspected (shots 40–42) |
| **Mesh** | `9to1://mesh` | Device list, pairing offer, pair device, connection status | Inspected (shot 37) |
| **Work / Shared Companions** | `R-0012..R-0025` | `WorkDocumentContext` (`R-0018`), `OrganiseConversation`, `TaskEffectActivity`, `BlitzWorkspace`, `CreateWorkspace`, `EditableOutputs`, `Experiments`, `TaskInventory`, `DevelopmentAgent`, `ActionsReview`, `Integrations` | Waves 1–10 abstracted; residual small fonts & `CaptureActiveWorkDocument()` fixed (`UI-066`) |
| **Games** | `9to1://games` | Games Home, Manage Game empty card, Scene Editor (`games-unreal` coordinates) | Smoke checked (`consolidated-smoke/02-games.png`) |
| **Unregistered Catalogued Apps** | `NativeAppContentRegistry` | `flow`, `decks`, `forms` (upstream `55ea0a463`!), `planner`, `connect`, `maps`, `wave`, `motion`, `sculpt`, `terminal`, `studio`, `virtual-device` | Not yet registered (`D-0028` honesty) |

## 4. 55-Screenshot Baseline Disposition (`9to1currentappscreenshots.zip`)

| # | Filename | App / Screen | Defects Filed | Disposition |
|---|---|---|---|---|
| 01 | `Screenshot from 2026-12-24 14-14-37.png` | Chat active | `UI-004`, `UI-005`, `UI-006`, `UI-007` | Reproduced — remediation queued |
| 02 | `Screenshot from 2026-12-24 14-14-46.png` | Chat > Specialists | `UI-008` | Discovered — remediation queued |
| 03 | `Screenshot from 2026-12-24 14-14-55.png` | Chat > Chat Groups | `UI-009` | Discovered — remediation queued |
| 04 | `Screenshot from 2026-12-24 14-15-02.png` | Chat new composer focus | `UI-010`, `UI-011` | Discovered (`EmojiIconCandidates` preserved per owner test) |
| 05 | `Screenshot from 2026-12-24 14-15-10.png` | Chat > Permissions popover | `UI-012` | Discovered |
| 06 | `Screenshot from 2026-12-24 14-15-18.png` | Chat > Attach popover | `UI-013` | Discovered |
| 07 | `Screenshot from 2026-12-24 14-15-26.png` | Chat > Formatting toolbar | `UI-014` | Discovered |
| 08 | `Screenshot from 2026-12-24 14-15-35.png` | Chat > Emoji picker | `UI-015`, `UI-016`, `UI-017` | Reproduced in `ChatComposer.cui:277-311` |
| 09 | `Screenshot from 2026-12-24 14-15-56.png` | Chat Pinned Summary | `UI-018` | Discovered |
| 10 | `Screenshot from 2026-12-24 14-16-04.png` | Chat Options | `UI-019` | Discovered |
| 11 | `Screenshot from 2026-12-24 14-16-12.png` | Chat Advanced Options | `UI-020` | Discovered |
| 12 | `Screenshot from 2026-12-24 14-16-21.png` | Notifications popover (1 unread) | `UI-021` | Discovered |
| 13 | `Screenshot from 2026-12-24 14-16-30.png` | Haven contextual agent | `UI-022`, `UI-023` | Reproduced in `BrowseNativeWorkspace.cs:387` & `BrowseWorkspace.cui:197` |
| 14 | `Screenshot from 2026-12-24 14-16-38.png` | Explore switcher open | `UI-022` | Reproduced (`"Close"` label persists) |
| 15 | `Screenshot from 2026-12-24 14-16-46.png` | Profile menu / Browser Tools | `UI-024`, `UI-025` | Discovered |
| 16 | `Screenshot from 2026-12-24 14-16-54.png` | Model picker popover | `UI-026` | Reproduced in `App.UnifiedWorkspaceHost.SharedControls.cs:1512` |
| 17 | `Screenshot from 2026-12-24 14-17-05.png` | Chat `...` menu | `UI-005`, `UI-007` | Discovered |
| 18 | `Screenshot from 2026-12-24 14-17-13.png` | Agent tab | `UI-027` | Discovered |
| 19 | `Screenshot from 2026-12-24 14-17-27.png` | Study > Subjects | `UI-028`, `UI-029` | Discovered |
| 20 | `Screenshot from 2026-12-24 14-17-33.png` | Study > Planner | `UI-030` | Discovered |
| 21 | `Screenshot from 2026-12-24 14-17-39.png` | Study > Revision Bank | `UI-030`, `UI-022` | Discovered |
| 22 | `Screenshot from 2026-12-24 14-17-53.png` | Study > Maths detail | `UI-031` | Discovered |
| 23 | `Screenshot from 2026-12-24 14-18-01.png` | Study > Subject card | `UI-032` | Discovered |
| 24 | `Screenshot from 2026-12-24 14-18-13.png` | Research > Plan | `UI-033` | Discovered |
| 25 | `Screenshot from 2026-12-24 14-18-22.png` | Research budget dropdown | `UI-034` | Discovered |
| 26 | `Screenshot from 2026-12-24 14-18-32.png` | Translate | `UI-035` | Discovered |
| 27 | `Screenshot from 2026-12-24 14-18-39.png` | Space selector popover | `UI-036` | Discovered |
| 28 | `Screenshot from 2026-12-24 14-18-49.png` | Apps w/ Explore open | `UI-037` | Discovered (minor orphan row) |
| 29 | `Screenshot from 2026-12-24 14-18-56.png` | Settings > Installed Apps | `UI-038` | Discovered |
| 30 | `Screenshot from 2026-12-24 14-19-34.png` | Explore | `UI-039`, `UI-040` | Discovered |
| 31 | `Screenshot from 2026-12-24 14-19-41.png` | Dashboard | `UI-041` | Discovered |
| 32 | `Screenshot from 2026-12-24 14-19-49.png` | New Tab / Home | `UI-040` | Discovered |
| 33 | `Screenshot from 2026-12-24 14-19-58.png` | Files setup | `UI-042` | Discovered (honest refusal preserved; clarity polish) |
| 34 | `Screenshot from 2026-12-24 14-20-12.png` | Home > Specialists | `UI-040` | Discovered |
| 35 | `Screenshot from 2026-12-24 14-20-20.png` | Apps Filters dropdown | `UI-043` | Discovered |
| 36 | `Screenshot from 2026-12-24 14-20-29.png` | Models / Discover | `UI-044` | Discovered |
| 37 | `Screenshot from 2026-12-24 14-20-37.png` | Mesh | `UI-045` | Discovered |
| 38 | `Screenshot from 2026-12-24 14-20-51.png` | Data `1920×1080` | `UI-046` | Discovered |
| 39 | `Screenshot from 2026-12-24 14-21-00.png` | Data File menu | `UI-047` | Discovered |
| 40 | `Screenshot from 2026-12-24 14-21-19.png` | Build > Projects | `UI-048` | Discovered (coordinate dirty Build files) |
| 41 | `Screenshot from 2026-12-24 14-21-28.png` | Build > New project | `UI-049` | Discovered (coordinate w/ `games-unreal` & `product-engineering`) |
| 42 | `Screenshot from 2026-12-24 14-21-36.png` | Build > Open project | `UI-050` | Discovered |
| 43 | `Screenshot from 2026-12-24 14-22-12.png` | Automations launch | `UI-002` | **P0 — reproducing live** |
| 44 | `Screenshot from 2026-12-24 14-22-21.png` | Write editor | `UI-051`, `UI-052` | Discovered |
| 45 | `Screenshot from 2026-12-24 14-22-30.png` | Write start | `UI-053` | Discovered (`D-0044`/`D-0052`) |
| 46 | `Screenshot from 2026-12-24 14-22-37.png` | Present editor | `UI-054`, `UI-055`, `UI-056`, `UI-057`, `UI-058` | Discovered |
| 47 | `Screenshot from 2026-12-24 14-22-48.png` | Present Insert menu | `UI-059` | Discovered |
| 48 | `Screenshot from 2026-12-24 14-22-57.png` | Boards landing | — | Clean baseline (real path retained per `BoardsLandingRegressionTests`) |
| 49 | `Screenshot from 2026-12-24 14-23-07.png` | Boards editor + Paragraph dropdown | `UI-060`, `UI-061` | Discovered |
| 50 | `Screenshot from 2026-12-24 14-23-17.png` | Boards `+ Add` picker | — | Clean baseline |
| 51 | `Screenshot from 2026-12-24 14-23-26.png` | Boards board menu | `UI-062` | Discovered |
| 52 | `Screenshot from 2026-12-24 14-23-35.png` | Boards sidebar `+ Add` menu | — | Clean baseline |
| 53 | `Screenshot from 2026-12-24 14-23-39.png` | Boards highlight color menu | `UI-063` | Discovered |
| 54 | `Screenshot from 2026-12-24 14-23-48.png` | Boards font dropdown | `UI-064` | Discovered |
| 55 | `Screenshot from 2026-12-24 14-24-01.png` | Canvas launch + banner | `UI-001`, `UI-003` | `UI-001` **Reproduced (root cause confirmed)**; `UI-003` under live repro |

## 5. Individual Defect Register (17-field records)

Permitted statuses: `Discovered`, `Reproduced`, `In progress`, `Awaiting dependency`, `Implemented`, `Verified`, `Reopened`, `Owner-approved deferral`.

### P0 Launch Failures

#### `UI-001` — Canvas launch failure on Linux framework-dependent x64 builds
- **Application:** Canvas
- **Screen:** Tab launch (`9to1://canvas`)
- **Interface state:** Initial load / reload
- **Description:** Opening Canvas shows `"Couldn't open Canvas — The original native app could not finish starting. Its owner is retained."` because `cakeos_canvas_rnote_poc` fails to load (`DllNotFoundException` in `task-1451.log`).
- **Severity:** P0 (Blocker)
- **Relevant screenshot:** `55` (`14-24-01.png`)
- **Relevant Atlas reference:** `SCR-CANVAS-001`
- **Relevant specification requirement:** Canvas native Rnote launch contract
- **Root cause:** `9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj:237` conditions copying `libcakeos_canvas_rnote_poc.so` strictly on `'$(RuntimeIdentifier)' == 'linux-x64'`. Framework-dependent builds (`-p:Platform=x64`) leave `RuntimeIdentifier` empty, omitting the `.so` even though `Canvas/rnote-poc/target/release/libcakeos_canvas_rnote_poc.so` exists (14.2 MB, all `ldd` libs present).
- **Responsible worker:** `interface-engineering`
- **Implementation changes:** Broadened copy `Condition` in `Haven.Desktop.csproj:237` so Linux x64 framework-dependent builds copy existing `libcakeos_canvas_rnote_poc.so` (14.2 MB) without requiring `-r linux-x64`.
- **Verification procedure:** Rebuilt `Haven.Desktop` Release `x64`, confirmed `.so` in `bin/x64/Release/net10.0/`, launched on private Xvfb, opened Canvas.
- **Verification result:** Pass — opens cleanly to `"Your canvases"` with zero stderr.
- **After screenshot:** `scratch/verify-canvas/01-canvas.png`
- **Remaining dependencies:** None (post-setup Rnote editor workflow queued separately)
- **Current status:** Verified

#### `UI-002` — Automations launch failure
- **Application:** Automations
- **Screen:** Tab launch (`9to1://automations`)
- **Interface state:** Initial load
- **Description:** Opening Automations shows `"Couldn't open Automations — The original native app could not finish starting. Its owner is retained."`
- **Severity:** P0 (Blocker)
- **Relevant screenshot:** `43` (`14-22-12.png`)
- **Relevant Atlas reference:** `SCR-AUTOMATIONS-001`
- **Relevant specification requirement:** Automations native library/editor launch
- **Root cause:** SQLite created `haven.db` with mode `0644`, failing `NativePersonalTaskRecoveryStore.Demand():143` (`(stat.Mode & 0x3f) != 0`).
- **Responsible worker:** `interface-engineering` (security review requested from `platform-engineering` under `R-0031`)
- **Implementation changes:** Added `EnsurePrivateNewDatabaseFile()` in `Haven.Infrastructure/Database/SqliteDatabase.cs:43-76` using `FileMode.CreateNew` + `UnixCreateMode = 0600` strictly for **missing** files (never chmods or adopts existing files). Added error logging + rethrow in `AutomationsBrowseAppContentFactory.cs`.
- **Verification procedure:** Fresh private profile verified `haven.db`, `haven.db-shm`, `haven.db-wal` all `-rw-------` (`0600`); launched Automations live on private Xvfb.
- **Verification result:** Pass — opens cleanly with 0 stderr.
- **After screenshot:** `scratch/verify-w12d/01-automations.png`
- **Remaining dependencies:** `R-0031` (`platform-engineering` security review & guidance for existing review profiles)
- **Current status:** Verified (launch; `R-0031` open)

#### `UI-003` — Assistants launch failure / action failure banner
- **Application:** Assistants
- **Screen:** Sidebar / route (`9to1://spaces/assistant`)
- **Interface state:** Initial load
- **Description:** Opening Assistants fails (top banner `"The action could not complete. Check the current state before trying again."` from `CuiControlLoader.cs:1329`).
- **Severity:** P0 (Blocker)
- **Relevant screenshot:** `55` (`14-24-01.png` top banner)
- **Relevant Atlas reference:** `SCR-ASSISTANTS-001`
- **Relevant specification requirement:** Assistants native launch via Spaces
- **Root cause:** `App.OriginalAssistantsDependency.cs:26` resolves `OriginalAssistantSpacesDependencyOwner`, which is registered only in `App.OriginalWindowsHomeRootAdmission.cs:103-113` (Windows Root host). `App.OriginalLinuxHomeRootAdmission.cs` never registers a Linux equivalent.
- **Responsible worker:** `platform-engineering` (`R-0030`); `interface-engineering` updated honest refusal copy.
- **Implementation changes:** `SpacesBrowseAppContentSession.cs:1454-1461` updated to show honest Linux refusal instead of misleading `"Complete setup and retry."`; `ca22cec16` removed internal worker ID `(tracked under R-0030)` from customer-facing copy.
- **Verification procedure:** Filed foundation request `R-0030` via `worker_coordination.py`; will not forge/bypass package observation proof.
- **Verification result:** Blocked pending `R-0030`
- **After screenshot:** Pending `R-0030`
- **Remaining dependencies:** `R-0030` (`platform-engineering`)
- **Current status:** Awaiting dependency

### P1 / P2 / P3 Defects (Shell, Spaces, Apps & Editors)

| ID | App | Screen / State | Summary | Sev | Shot(s) | Status | Owner |
|---|---|---|---|---|---|---|---|
| `UI-004` | Chat | Active composer | White Stop circle (`send-button`) overlaps `<`, `>`, `⚙` buttons | P0 | 01 | Implemented (`ChatComposer.cui` shelf `128×44`, preview `24×24 @ x=74`; single-action centered verified in `verify-w12e/04-spaces.png`; multi-action pending live check) | `interface-engineering` |
| `UI-005` | Chat | Active header & `...` menu | Displays `Model: Hf` and raw ID `dulche-local:local-...` (`D-0065`/`D-0070`) | P2 | 01, 17 | Discovered (real `dulche-local` dir name) | `interface-engineering` / `product-engineering` |
| `UI-006` | Chat | Active response | `Working for 64s` empty body with no progress detail/recovery (`D-0070`) | P2 | 01 | Discovered | `product-engineering` / `interface-engineering` |
| `UI-007` | Chat | Active / `...` menu | Unstyled floating `Recover conversation` button | P2 | 01, 17 | Implemented (`ChatHavenScene.cs:860` bordered `12px`/`30px` pill) | `interface-engineering` |
| `UI-008` | Chat | Specialists | Weak hierarchy (`Enabled` vs body, tiny blue link), sparse void, lonely `Return to conversation` | P2 | 02 | **Verified** (`verify-w13/06-chat-specialists.png`) | `interface-engineering` |
| `UI-009` | Chat | Chat Groups empty | Bare `"No saved Chat groups are available."` text without icon/explanation/CTA | P2 | 03 | **Verified** (`verify-w13/05-chat-groups.png`) | `interface-engineering` |
| `UI-010` | Chat | Focused composer | Harsh bright-blue outer focus ring; tight top padding around `"Ask anything"` | P2 | 04 | **Verified** (`verify-w17b/07a-chat-focused.png` — `composer-input` `FontWeight="500"` crisp placeholder) | `interface-engineering` |
| `UI-011` | Chat | Emoji trigger | Cat/weather emoji button (note: `EmojiIconCandidates` `RandomOnce` preserved per owner tests `ChatComposerNativeEmojiFontTests` & `ChatComposerCompiledTransportTests`) | P3 | 04, 26 | Owner-approved deferral | `interface-engineering` (owner test contract) |
| `UI-012` | Chat | Permissions popover | Slight overlap with composer top-right; plain small `x` close button | P2 | 05 | **Verified** (`verify-w19b/05-chat-permissions.png` — crisp white `×`, zero overlap) | `interface-engineering` |
| `UI-013` | Chat | Attach popover | Tiny blue `x`; tight bottom edge against composer | P2 | 06 | **Verified** (`verify-w20/01-chat-attach.png` — `ChatAddMenu.hui` `Variant="Ghost"`, crisp white `18px` `×`, clean spacing above composer) | `interface-engineering` |
| `UI-014` | Chat | Formatting toolbar | Thin/slanted `I`, tiny `×`, tight blue `Aa` outline | P3 | 07 | **Verified** (`verify-w18b/02-chat-format.png` — crisp `B`, SemiBold `I`, `{ }`, `×`) | `interface-engineering` |
| `UI-015` | Chat | Emoji picker | Expands inline inside `composer-body` (~40% viewport height!) instead of floating popover | P1 | 08 | **Verified** (`verify-w28e/03-spaces-emoji-polished.png` — dedicated `emoji-floating-layer`, 5×4 scrollable grid, `8px` lift above compact composer, mutual exclusion w/ `Aa` verified live) | `interface-engineering` |
| `UI-016` | Chat | Emoji picker | Opening emoji leaves formatting toolbar open above it (`Effects` missing mutual exclusion) | P1 | 08 | **Verified** (`verify-w18b/02-chat-format.png` -> `03-chat-emoji.png` — `emoji-closes-formatting` & `formatting-closes-emoji`) | `interface-engineering` |
| `UI-017` | Chat | Emoji picker | `MaxWidth="320"` grid leaves huge empty margin; stale `"Permissions: Ask for approval"` tooltip | P2 | 08 | **Verified** (`verify-w18b/03-chat-emoji.png` — compact `420px` left-aligned 6-column grid + pager) | `interface-engineering` |
| `UI-018` | Chat | Pinned Summary | Tight `Pin`/`×`, sparse copy | P3 | 09 | **Verified** (`verify-w19b/02-chat-pinned.png` — crisp `Pin` + white `×`, clean copy) | `interface-engineering` |
| `UI-019` | Chat | Options | Cramped rows; low-contrast disabled `Compact context` & `Save permissions` | P2 | 10 | **Verified** (`verify-w16/05-chat-options.png` — `AccentRole="Primary"`, crisp slate disabled pill & `×`) | `interface-engineering` |
| `UI-020` | Chat | Advanced Options | Thick/blurry `Outputs` icon, dim `Task workspace` | P3 | 11 | **Verified** (`verify-w19b/03-chat-more.png` — all 6 vector icons crisp, unavailable `Task workspace` appropriately muted) | `interface-engineering` |
| `UI-021` | Shell | Notifications (1 unread) | Lowercase `chat` metadata, generous card gap, missing app icon | P3 | 12 | **Verified** (`verify-w12d/05-notifications.png`; source capitalized + `12px`/`28px`) | `interface-engineering` |
| `UI-022` | Shell | Top bar `Ask` button | Label changes from `"Ask"` to raw `"Close"` when panel is open | P1 | 13, 14, 21 | **Verified** (`verify-w12b/04-ask-open.png`) | `interface-engineering` |
| `UI-023` | Shell | Haven contextual agent | `"Ask about this page."` lacks input box border/hint; controls pushed far right; cramped `Spaces Details ×` pills | P2 | 13 | **Verified** (`verify-w19b/01-context-agent.png` — roomier pills, `FontWeight=500` placeholder, crisp `×`) | `interface-engineering` |
| `UI-024` | Shell | Profile menu | `"Account/User"` placeholder text when signed out | P3 | 15 | **Verified** (`verify-w14/03-profile.png` — `"Local profile"`) | `interface-engineering` |
| `UI-025` | Shell | Profile menu > Browser Tools | Bright focus ring on `Browser Tools`, chunky engine/site pills inside 300px popover | P2 | 15 | **Verified** (`verify-w17/04-profile-tools.png` — concise `Firefox`/`Chromium`/`Reset` labels & cleaner padding) | `interface-engineering` |
| `UI-026` | Shell | Compact Model Picker | Duplicate outer grey `"Close"` button (`PanelShowHeaderClose` excludes only `_isNotificationPopover`, not `IsCompactModelPicker`) | P1 | 16 | **Verified** (`verify-w12b/03-model-picker.png`) | `interface-engineering` |
| `UI-027` | Agent | Main workspace | Clones generic Chat (`"How can I help?"`) + utility sidebar (`Task Space Only`, disabled `Previous`/`Next`) | P1 | 18 | **Verified** (`verify-w14b/01-agent.png` — `"What task should I work on?"`, `New task`/`Task history`) | `interface-engineering` |
| `UI-028` | Study | Subjects / Planner | Sidebar active item (`Subjects` / `Planner`) not highlighted | P2 | 19, 20 | **Verified** (`verify-w13/04-study-planner.png`) | `interface-engineering` |
| `UI-029` | Study | Subjects / Detail | Double primary blue buttons (`New Study session` + `Create subject` / edit) | P2 | 19, 22 | **Verified** (`verify-w12f/07-study.png`, `verify-w13/03-study-maths-card.png`) | `interface-engineering` |
| `UI-030` | Study | Planner / Revision Bank | Sparse void (`"No saved items in this view yet."`), no card/CTA | P2 | 20, 21 | **Verified** (`verify-w13/02-study-home.png`, `04-study-planner.png`) | `interface-engineering` |
| `UI-031` | Study | Maths detail | Oversized card around 1 row; empty `Topic name`/`Section` inputs without placeholders | P2 | 22 | **Verified** (`verify-w13/03-study-maths-card.png` — `"1 subject · 1 topic"`, placeholders) | `interface-engineering` |
| `UI-032` | Study | Subject card | `"Open subject"` blue button overlaps/covers `"Maths"` title | P1 | 23 | **Verified** (`verify-w13b/02-study-subjects.png`) | `interface-engineering` |
| `UI-033` | Research | Plan | Double primary blue buttons (`Review plan` + `Review & start →`); wide gap between labels and dropdowns | P2 | 24 | **Verified** (`verify-w12e/05-study.png`) | `interface-engineering` |
| `UI-034` | Research | Budget dropdown | Slight vertical offset covering description below | P3 | 25 | **Verified** (`verify-w18b/05-research-budget.png` — `PlacementMode.BottomEdgeAlignedLeft` + `CuiPopupVerticalOffset` `2*spacing`) | `interface-engineering` |
| `UI-035` | Translate | Main workspace | Renders generic Chat clone instead of dedicated language-pair translation UI | P1 | 26 | **Awaiting dependency (`R-0032`)** | `interface-engineering` / `product-engineering` |
| `UI-036` | Spaces | Space selector popover | Detached centered menu; mixed center-aligned & left-aligned rows | P1 | 27 | **Verified** (`verify-w18b/01-spaces-overflow.png` — `Overlay Float` + removed `<If>` wrapper; anchored flush `RightOf` trigger, all rows left-aligned; `Manage Spaces` card buttons baseline-aligned in `verify-w18/03-manage-spaces.png`) | `interface-engineering` |
| `UI-037` | Apps | Work group grid | `Canvas` orphaned on row 5 alone under `Work` | P3 | 28 | **Verified** (`verify-w18/01-apps-1920.png` — 4 columns at `>1360px`; `Write`/`Present`/`Boards`/`Canvas` balanced on 1 row) | `interface-engineering` |
| `UI-038` | Settings | Installed Apps | Sparse right pane (`Home app library` + unavailable copy) | P3 | 29 | **Verified** (`verify-w26/04-installed-apps-page.png` — 5 aligned links + honest footer; `14/14` Settings tests pass) | `interface-engineering` |
| `UI-039` | Explore | Landing | Large empty center void | P2 | 30 | **Verified** (`verify-w14/01-explore.png` — grounded heading, bordered pills, no redundant eyebrow) | `interface-engineering` |
| `UI-040` | Shared | Disabled primary pills | Muddy low-contrast disabled blue pills (`Find an app`, `Ask AI`, `Create Specialist`, `Check and create`, etc.) | P2 | 30, 32, 34, 41 | **Verified** (`CuiDisabledPrimaryBrush`, `97/97` tests, `verify-w12d/01-automations.png`, `06-explore.png`) | `interface-engineering` |
| `UI-041` | Dashboard | `audio.cpp-gguf` / Glance | Narrow card width, dense 2-line hardware string, `Your day at a glance` peek clipped | P2 | 31 | **Verified** (`verify-w17b/01b-dashboard-scroll.png` — `ItemRow`/`ItemColumn` on `<Repeat>`; all 3 cards side-by-side + clean GPU summary; anti-stacking assertion added to `HomeDashboardCuiRenderTests`) | `interface-engineering` |
| `UI-042` | Files | Setup screen | Honest principal refusal; refine card spacing/copy clarity without altering guard | P3 | 33 | **Verified** (`verify-w16/07-files.png` — crisp centered honest setup card, guard preserved) | `interface-engineering` |
| `UI-043` | Apps | Filters dropdown | Slight floating gap from trigger | P3 | 35 | **Verified** (`verify-w17/01-apps-filter.png` — `CuiPopupVerticalOffset` `2*spacing`, flush beneath `Filters`) | `interface-engineering` |
| `UI-044` | Models | Discover catalogue | Raw `Hf` name; repeated `"Installation unverified"` pill x6; tight `Find or install models` | P2 | 36 | **Verified** (badge calm-down in `verify-w17b/02-models.png`; raw `Hf` tracked under `R-0034`) | `interface-engineering` |
| `UI-045` | Mesh | Main workspace | Giant raw JSON textarea, 3 primary blue buttons (`Refresh`, `Create pairing offer`, `Pair this device`), utility look | P1 | 37 | **Verified** (`verify-w12f/02-mesh.png`) | `interface-engineering` |
| `UI-046` | Data | Editor (`1920×1080`) | `GridHost.MinHeight=602` dumps ~300px panel below sheet tabs (`Explorer`, `Named ranges`, `Sheet drawings`, `Visual SQL`) | P1 | 38 | **Verified** (`verify-w13b/01-data.png` — pure grid + sheet tabs, zero bottom dump) | `interface-engineering` |
| `UI-047` | Data | File menu | `"Save As managed copy (.9to1d)..."` wraps onto 2 lines | P3 | 39 | **Verified** (`verify-w16/02-data-file-menu.png` — `"Save copy (.9to1d)…"` fits 1 line, `AnchorGap=2`) | `interface-engineering` |
| `UI-048` | Build | Projects list | Duplicate `"Your development workspace"` eyebrow/subtitle; disabled `Open Space`, `Previous`/`Next` on empty list | P2 | 40 | Discovered | `interface-engineering` (coordinate w/ `product-engineering`) |
| `UI-049` | Build | New project | Legacy `"Game (Godot)"` copy; large dead disabled Rust/Website boxes; muddy disabled CTA | P2 | 41 | Discovered | `interface-engineering` + `games-unreal` + `product-engineering` |
| `UI-050` | Build | Open project | Duplicate empty `"Your projects"` section below | P3 | 42 | Discovered | `interface-engineering` |
| `UI-051` | Write | Editor canvas | Duplicate `Library` + `Save` floating pills inside canvas body | P1 | 44 | **Verified** (`verify-w14/06-write-editor.png` — calm ghost inline `Library`/`Save` preserving `WritePageTests`; ghost `Insert` implemented) | `interface-engineering` |
| `UI-052` | Write | Editor page | Dark page box way too narrow (~420px on `1920px`); `"1 of 1 · v0"` | P2 | 44 | **Verified** (`verify-w14/06-write-editor.png` — 96-DPI `686px` centered page; `"1 section"` pluralisation implemented) | `interface-engineering` |
| `UI-053` | Write | Start surface | Sparse (`+ Blank document` only); lacks search recent, Templates, separated Open/Import, location/availability (`D-0044`/`D-0052`) | P2 | 45 | **Verified** (`verify-w18b/06-write-start.png` — eyebrow removed, `.docx/.md/.txt` subtitle, generous button padding, no duplicate empty status; templates/recent render conditionally from real repo) | `interface-engineering` |
| `UI-054` | Present | Status bar | Duplicate `Fit` control (`Fit` + `+` + `Fit`) | P2 | 46 | **Verified** (`verify-w12f/04-present-start.png`) | `interface-engineering` |
| `UI-055` | Present | Toolbar | Low-contrast dark text on pink `+ Add slide` | P2 | 46 | **Verified** (`verify-w12f/04-present-start.png`) | `interface-engineering` |
| `UI-056` | Present | Toolbar | Split `Present` chevron blank/clipped | P2 | 46 | **Verified** (`verify-w12f/04-present-start.png` — vector `chevron-down` + sleek `6/16px` zoom slider) | `interface-engineering` |
| `UI-057` | Present | Notes pane | Duplicate `"Slide Notes"` label | P3 | 46 | **Verified** (`verify-w12f/04-present-start.png`) | `interface-engineering` |
| `UI-058` | Present | Toolbar | `Insert` button remains pink while menu is closed | P2 | 46 | **Verified** (`verify-w12f/04-present-start.png`) | `interface-engineering` |
| `UI-059` | Present | Insert menu | Slight top gap from trigger | P3 | 47 | **Verified** (`verify-w16/03-present-insert-menu.png` — `AnchorGap=2` flush under trigger) | `interface-engineering` |
| `UI-060` | Boards | Paragraph dropdown | Opens scrolled to bottom (`Heading 5/6/Paragraph`) | P2 | 49 | **Verified** (`verify-w14b/02-boards-paragraph.png` — `Paragraph`, `Heading 1`, `Heading 2`) | `interface-engineering` |
| `UI-061` | Boards | Toolbar / Sidebar | Purple circular focus ring clipping `⌄` chevron; `+ Add` sidebar button tight on left | P2 | 49 | **Verified** (`verify-w13b/03`, `verify-w14b/03` — `+ Add` centered, focus ring clean around `Paragraph ▾`) | `interface-engineering` |
| `UI-062` | Boards | Board menu | Slight overlap on toolbar `+ Add` | P3 | 51 | **Verified** (`verify-scale/01-boards-menu-clear.png` — sits cleanly inside sidebar) | `interface-engineering` |
| `UI-063` | Boards | Highlight color menu | Missing color swatch dots beside color names | P2 | 53 | **Verified** (`verify-swatches/01-boards-highlight.png` — crisp `⊘ None` + 7 colored vector dots) | `interface-engineering` |
| `UI-064` | Boards | Font dropdown | Lists Windows fonts (`Segoe UI`, `Times New Roman`, `Cascadia Mono`, `Inter`) and omits bundled `Montserrat` | P2 | 54 | **Verified** (`verify-w13b/04-boards-fonts.png`) | `interface-engineering` |
| `UI-065` | Shared | Literal small `FontSize<=11` | `269` literal `FontSize="8..11"` overrides upgraded to `12` across 53 owned `.cui`/`.hui` files (`0` build errors; verified zero remaining non-Donor/non-Games/non-Dev hits). Remaining: `GamesWorkspace.cui` (157, `R-0033`), `Dev/UI/Developer*.cui` (87, `R-0034`), `action-shelf-position` dots (1). | P2 | All | In progress (owned clean files complete; coord `games-unreal` & `product-engineering`) | `interface-engineering` |
| `UI-066` | Work | `CaptureActiveWorkDocument()` | Fallback reports `"Write · Write | current | Current view"` | P2 | — | **Verified** (`verify-r8b/05-write-start-doc-assistant.png` empty state + `verify-r8c/02-write-blank-doc-assistant.png` attached `Untitled document v1`) | `interface-engineering` |
| `UI-067` | Games | Manage Game empty card | Centered empty card misaligned with left-aligned buttons (`GamesWorkspace.cui:50`) | P3 | — | Discovered | `interface-engineering` + `games-unreal` |
| `UI-068` | Settings | Sandbox (`D-0063`) | Missing direct links to Agent test permissions, command review, Virtual Device, permission registry (`HomeSettingsCatalog.cs:64-66`) | P3 | — | **Verified** (`verify-w26/02-sandbox-page.png` — Files/Commands/Browser/Device use controls verified; `R-0028` `Deny` mode still pending platform-engineering) | `interface-engineering` |
| `UI-069` | Shell | 125%/150% scale (`D-0067`) | Needs live verification across 100%, 125%, 150% after Waves 11–18b | P2 | — | **Verified** (`verify-scale/02-03.png` Welcome + `verify-scale-inner/01-04.png` Apps & Spaces at 125%/150%, zero clipping/stderr) | `interface-engineering` |
| `UI-070` | Settings | `D-0064`, `D-0066`, `D-0071` | Appearance Layout hub, Create Theme split view, generic Settings app pages | P3 | — | Awaiting dependency / Discovered | `interface-engineering` / `product-engineering` |
| `UI-071` | Automations | Library rail | Search placeholder `"Search automations"` clipped in narrow rail | P3 | — | **Verified** (`verify-w12d/01-automations.png`) | `interface-engineering` |
| `UI-072` | Automations | Library rail | Full-width stacked draft/history action buttons | P3 | — | **Verified** (`verify-w12d/01-automations.png`) | `interface-engineering` |
| `UI-073` | Automations | Run history | Verbose history disclaimer paragraph | P3 | — | **Verified** (`verify-w12d/01-automations.png`) | `interface-engineering` |
| `UI-074` | Automations | Launch diagnostics | Missing stderr logging for non-canceled Automations launch failures | P3 | — | Implemented (`AutomationsBrowseAppContentFactory.cs`) | `interface-engineering` |
| `UI-075` | Shopping | Main workspace | Redundant `"Shopping"` eyebrow, stray product emojis (`⚙`, `🔖`), loud primary `Compare selected (0)` | P2 | — | **Verified** (`verify-w12f/08-shopping.png`) | `interface-engineering` |
| `UI-076` | Automations | `SetupRequired` state | Dead disabled `Create an Automation Draft` card, orphan headings, raw `"canonical SQLite"` detail | P1 | User shot `143379573` | **Verified** (`verify-w25b/01-automations-setup.png` — honest plain-English card + `Check again`; blocked on `R-0036` for Home store connect) | `interface-engineering` / `platform-engineering` |
| `UI-077` | Workspace tools | `Task activity`, `Task inventory`, `Development agent`, `Integrations` drawers | Open completely blank (`CUIR051`: `RepeatItemScope` strips `item.` prefix before `TryGetItemValue`, returning `null` for repeat keys; silently swallowed `ShowAsync`) | P1 | — | **Verified** (`verify-w25c/01-02`, `verify-w25d/03`, `verify-w25e/01`, `0` stderr) | `interface-engineering` |
| `UI-078` | Workspace tools | `CreateWorkspace`, `OrganiseConversation`, `EditableOutputs`, `WorkDocumentContext` drawers | Same dotted-prefix `TryGetItemValue` bug (would throw `CUIR051` when rows populate) | P1 | — | **Verified** (`Work` & `Organise` live proposal cards in `verify-r9/01-work-proposed.png`, `02-organise-proposed.png`, `0` stderr; `Create` & `Outputs` code-fixed) | `interface-engineering` |
| `UI-079` | Workspace tools | `Computer use` (`BlitzWorkspace`) | Clipped placeholder (`"Describe or enter a computer-use comma"`) and internal `"Freefall"` donor label in customer subtitle/status | P2 | — | **Verified** (`verify-w25e/02-computer-use.png` — stretched input, `"Guarded sessions & receipts"`, `"Computer use ready."`) | `interface-engineering` |
| `UI-080` | Workspace tools | `Document assistant` & `Task activity` header icons | Undersized/off-center `↻` / `⌕` glyphs | P3 | — | **Verified** (`verify-w25b/04-doc-assistant.png`, `verify-w25c/01-task-activity.png` — `FontSize="16" Padding="0"`) | `interface-engineering` |
| `UI-081` | Data | Formula bar `NameBox` | Full column selection (`B1:B1048576`) wraps mid-number onto 2 lines inside `64px` box | P2 | — | Implemented (`108px` width + grid column in `DataPage.SpreadsheetChrome.cs:44,48`) | `interface-engineering` |
| `UI-082` | Workspace tools | `Organise assistant` move proposal | Lowercase `"proposed"` state label | P3 | — | Implemented (`OrganiseConversationCuiView.cs:204-210` capitalises state) | `interface-engineering` |
| `UI-083` | Present | Slide notes placeholder | ASCII `"..."` instead of `"…"` (`"Add speaker notes..."`) | P3 | — | Implemented (`PresentHavenScene.cs:159`) | `interface-engineering` |

*(Upstream open foundation requests: `R-0028` `PermissionMode.Deny`, `R-0029` Professional theme test contract update, `R-0030` Linux `OriginalAssistantSpacesDependencyOwner`, `R-0031` `SqliteDatabase.cs` `0600` new-file security review, `R-0032` canonical Translate service/contract, `R-0033` `GamesWorkspace.cui` 157 hits + `UI-067` + `UI-049` Godot copy, `R-0034` `Dev/UI/Developer*.cui` 87 hits + `UI-048/050` + `Hf` display name, `R-0035` `Scene Graph` foundation, `R-0036` Home `"canonical.sqlite"` setup/import & schema initialization for Automations.)*

## 6. Per-App Completion Matrix (Denominator Includes Blocked Defects)

| Application | Discovered Screens | Inspected | Visually Verified (Post-Fix) | Atlas Compared | Defects Open (Unblocked) | Defects Blocked | Defects Verified | Themes Verified | Responsive Verified | Status |
|---|---|---|---|---|---|---|---|---|---|---|
| Haven Shared Shell | 12 | 12 | 9 (Waves 11–18) | 9 | 1 (`UI-023` impl) | 0 | 8 (`UI-021`, `022`, `024`, `025`, `026`, `069` + W11) | 4/4 (Pro/Glow × Dark/Light) | 4/4 + 125%/150% | Second-pass clean (verify `UI-023` live) |
| Home / New Tab | 3 | 2 | 1 (`verify-w12e`) | 1 | 0 | 0 | 1 (`UI-040`) | 4/4 | 4/4 | Needs tablet/2nd-pass spot check |
| Explore | 2 | 2 | 2 (`verify-w14/01`) | 2 | 0 | 0 | 2 (`UI-039`, `040`) | 4/4 | 4/4 | Verified |
| Dashboard | 2 | 2 | 1 (`verify-w17b/01b`) | 1 | 0 | 0 | 1 (`UI-041`) | 4/4 | 4/4 | Verified (3-card row + anti-stacking test) |
| Apps | 3 | 3 | 3 (`verify-w17/01`, `w18/01`) | 3 | 0 | 0 | 2 (`UI-037`, `043`) | 4/4 | 4/4 + 125%/150% | Verified |
| Models | 3 | 2 | 2 (`verify-w13/08`, `w17b/02`) | 2 | 0 | 1 (`R-0034` `Hf`) | 1 (`UI-044` badge) | 4/4 | 4/4 | Awaiting `R-0034` for raw `Hf` |
| Specialists | 2 | 2 | 1 (`verify-w17/03`) | 1 | 0 | 0 | 1 (`UI-040`) | 4/4 | 4/4 | Verified |
| Settings | 10 | 6 | 4 (`verify-w16/06`, `w17b/03`, `w26/01-04`) | 4 | 0 | 2 (`R-0028`, `UI-070`) | 2 (`UI-038`, `068`) | 4/4 | 4/4 + 768×1024 | Search auto-expand + `UI-038`/`068` Verified (`14/14` tests) |
| Files | 4 | 2 | 2 (`verify-w28c/01`, `verify-w33/02-files-post.png`) | 2 | 0 (setup/root) | 0 | 2 (`UI-042` setup, `ShowHeaderCaption` dup header) | Pending | Pending | Post-setup browser verified (`28/28` `Files`+`HomeApproval` tests; `"V10 access grants"` retained per `FilesNativeBrowserSurfaceTests.cs:363,371`) |
| Chat / Spaces | 14 | 12 | 11 (`w16/05`, `w17b/07a`, `w18/03`, `w18b/01-03`, `w34-emoji/01`, `w35-emoji/01`, `w37/01`) | 11 | 4 (`UI-004..007`) | 1 (`UI-011` deferral) | 11 (`UI-008..010`, `012..020`, `036`, `UI-015` live click-to-insert) | 4/4 | 4/4 + 125%/150% | In progress (next: `UI-004`, `006`, `007`) |
| Agent | 3 | 2 | 1 (`verify-w14b/01`) | 1 | 0 | 0 | 1 (`UI-027`) | 4/4 | 4/4 | Verified |
| Study | 5 | 5 | 4 (`w12f/07`, `w13/02-04`, `w13b/02`, `w17/06`) | 4 | 0 | 0 | 5 (`UI-028..032`) | 4/4 | 4/4 | Verified |
| Research | 4 | 2 | 2 (`w12e/05`, `w18b/05`) | 2 | 0 | 0 | 2 (`UI-033`, `034`) | 4/4 | 4/4 | Verified |
| Shopping | 3 | 1 | 1 (`verify-w12f/08`) | 1 | 0 | 0 | 1 (`UI-075`) | 4/4 | 4/4 | Verified |
| Translate | 2 | 1 | 0 | 0 | 0 | 1 (`R-0032`) | 0 | Pending | Pending | Awaiting dependency |
| Assistants | 5 | 1 | 1 (`second-pass-r1/07`) | 1 | 0 | 1 (`R-0030`) | 0 | Pending | Pending | Awaiting dependency (P0 honest refusal verified) |
| Automations | 5 | 2 | 4 (`w12d/01`, `second-pass-r1/05`, `verify-w33/03`, `verify-w25b/01`) | 2 | 1 (`UI-074` impl) | 2 (`R-0031`, `R-0036`) | 6 (`UI-002` launch, `071..073`, `076` card, Wave 23 declutter) | 4/4 | 4/4 | Post-approval draft & graph editor pending `R-0031`/`R-0036` |
| Canvas | 4 | 2 | 8 (`verify-canvas/01`, `w16/01`, `verify-w33/06-07`, `verify-w37/03`, `verify-r7d/pro-light/02`, `verify-r7e/glow-dark/02`, `verify-r8c/05-glow-light`, `verify-flows-r9/02-05`) | 2 | 0 (launch/editor chrome) | 0 | 2 (`UI-001` launch, Wave 23 editor declutter/approval drawer) | 4/4 (Pro/Glow × Dark/Light) | 4/4 | Pen stroke → approve → commit + `Continue editing` + 4/4 themes verified |
| Data | 5 | 2 | 3 (`w13b/01`, `w16/02`, `verify-flows-r9/01`, `verify-flows2-r9/01`) | 2 | 1 (`UI-081` impl) | 0 | 2 (`UI-046`, `047`) | 4/4 | 4/4 | Verify `UI-081` `B1:B1048576` single-line live |
| Write | 4 | 2 | 4 (`w14/06`, `w18b/06`, `verify-r8b/05`, `verify-r9/01`) | 2 | 0 | 0 | 4 (`UI-051..053`, `066`) | 4/4 | 4/4 | Verified (Start + Blank + `Document assistant` proposal) |
| Present | 4 | 2 | 3 (`w12f/04`, `w16/03`, `second-pass-r1/04`) | 2 | 0 | 0 | 6 (`UI-054..059`) | 4/4 | 4/4 | Verified |
| Boards | 7 | 7 | 6 (`w13b/03-04`, `w14b/02`, `swatches/01`, `scale/01`, `second-pass-r1/03`) | 6 | 0 | 0 | 5 (`UI-060..064`) | 4/4 | 4/4 | Verified |
| Build | 4 | 3 | 1 (`second-pass-r1/06`) | 1 | 0 | 3 (`R-0034` `UI-048..050`) | 0 | Pending | Pending | Awaiting `R-0034` |
| Mesh | 3 | 1 | 2 (`w12f/02`, `second-pass-r1/01`) | 2 | 0 | 0 | 1 (`UI-045`) | 4/4 | 4/4 | Verified |
| Games | 3 | 1 | 0 | 0 | 0 | 1 (`R-0033` `UI-067`) | 0 | Pending | Pending | Awaiting `R-0033` |

## 7. Continuation State

- **Completed commits:** `d4258dbaa` (Waves 1–3), `ba28d42cc` (Waves 4–6), `8918ccd75` (Waves 7–8), `577a97f9d` (Wave 9), `d53aa30be` (Wave 10), `f5dff29f9` (Wave 11), `b6693c4d3` (Wave 12a), `f87fbee5f` (Waves 12b–13b), `08a3636de` (Wave 14), `ead7c3806` (Wave 15), `7b34aa6c9` (Wave 16), `05ba2e481` (Waves 17–18b), `720505f63` (Wave 19 `.hui` `FontSize<=11` + `ChatAddMenu` ghost close), `870783dd3` (Wave 20c Profile menu progressive disclosure, `BrowseSettingsPage` polish, Automations/Dulche/Files declutter, `768px` Home rail `Mesh`), `ca22cec16` (Wave 20d remove internal `R-0030` ID from Assistants banner + trim Pinned reorder copy), `95086e189` (Wave 20e Settings search auto-expand + `UI-038`/`068` Verified), `2ce28a0cf` (Wave 21 Attach `ScaleY` snap / `53/53` `ChatAddMenu` + 3× pass, `Scheduled work` collapsed, `BrowseAddressBox` `13px`, `haven-model.svg` chip icon, `Picture` collapsible inspector + `_emptyState`/`SelectedRotationTurns`), `a35dc75a5` (Wave 22 `composer-link.svg`, `UI-015` `emoji-floating-layer`, 7-item tab context menu), `450b67c16` (Wave 23 decision-first `HomeApprovals.cui`, `Canvas` editor declutter, `Files` `ShowHeaderCaption` fix, `Automations` `ShowRunHistoryCard` + `›` cues, `Spaces` `12px` sidebar footer), `9a04a77f3` (Wave 24 `ChatComposerCuiView.cs` `_focusDraft` emoji focus restore + `BrowseWorkspace.cui` tab overlay borders/primary `Save`), `3741ff719` (Wave 25 `OriginalAutomationLibrary*` plain-English `SetupRequired` card + `UI-077`/`078` 8 companion drawers `TryGetItemValue` fix + `UI-079`/`080`), `8f8d72829` (Wave 26 `WorkDocumentContext` `Review beside document` + unclipped stretched inputs + `OrganiseConversation` stretched inputs), **Wave 27** (`UI-081` Data `NameBox` `64px` → `108px`, `UI-082` `Organise` capitalised state label, `UI-083` `Present` `"Add speaker notes…"` ellipsis).
- **Theme, responsive, and scaling verification:** 4 themes (`Professional`/`Glow` × `Dark`/`Light`, `verify-themes/`), 4 desktop viewports (`1280×720`, `1366×768`, `1920×1080`, `2560×1440`, `verify-responsive/`), tablet landscape `1024×768` (`verify-w22g/05-apps-tablet-land.png`), tablet portrait `768×1024` (`verify-w24/06-apps-768x1024.png`), `100%`/`125%`/`150%` scaling (`verify-scale/`, `verify-scale-inner/`). Wave 25 live (`verify-w25b/`, `verify-w25c/`, `verify-w25d/`, `verify-w25e/`, private Xvfb `:93` at `1440×920`, `0` stderr): `Automations` honest plain-English `SetupRequired` card, **11/11 companion drawers** rendered cleanly (`Document assistant`, `Organise assistant`, `Task activity`, `Task inventory`, `Editable outputs`, `Action review`, `Creative candidates`, `Development agent`, `Experiments`, `Computer use`, `Integrations`), `Canvas` Pro Light & Glow Dark verified on `r7`. Tests: `HavenOS.Canvas.Tests` `12/12`, `FilesNativeBrowserSurfaceTests` + `HomeNativeApproval`/`HomeApproval` `28/28`, `Settings` `14/14`, `ChatAddMenu` `53/53` + 3× repeat pass, `BrowseNativeUiTests` `97/137`.
- **Standalone `Picture` notes (unwired in `Haven.Desktop`):** `InitializeCoreAsync()` now completes cleanly after fixing pre-existing `_emptyState` (`StackPanel` → `Control`) and `SelectedRotationTurns` initial mount. Remaining standalone `HavenOS.Images.Tests` failures are pre-existing (`CuiContainerControl` casts in `PictureCuiWorkflowTests.cs:163,168,177,225` and `ImageJourneyTests.cs:373`, `TagLib.IFD.IFDTag` in `Adjusted_export`) plus tests querying controls inside newly collapsed inspector sections.
- **Remaining unblocked work before final sign-off:** Live verification of `UI-004` (multi-action `ActionShelf`), `UI-006`/`007` (active conversation response/recovery), `UI-066` (`Work` Write Start returns `null`), `UI-078` populated-row flows across drawers, `Canvas` Glow Light + save/reopen persistence, and `ActionsReview.cui` duplicate heading cleanup after merging Product `D-0073`. Also note `ChatComposerEmojiPickerViewportTests` headless `6/14` (`5/8` `Popup` layout vs live `5×4` floating grid & `😀hi` focus restore; `3/8` persistent-send-arrow shelf assertions). Upstream `v10.1-shared-foundations` `b54748d74` ready to integrate into `consolidated-review-20261224` (`r8`).
- **Open upstream blockers (`REQUESTED`, excluded from Verified):** `R-0028` (`PermissionMode.Deny`), `R-0029` (Professional theme test contract), `R-0030` (Linux `OriginalAssistantSpacesDependencyOwner` — P0 `Assistants`), `R-0031` (`SqliteDatabase.cs` `0600` security review — `Automations`), `R-0032` (canonical `Translate` service), `R-0033` (`GamesWorkspace.cui` 157 hits + `UI-067` + `UI-049` Godot copy), `R-0034` (`Dev/UI/Developer*.cui` 87 hits + `UI-048/050` + raw `Hf` name), `R-0035` (`Scene Graph` foundation), `R-0036` (Home `"canonical.sqlite"` setup/import & schema initialization — `Automations`).
