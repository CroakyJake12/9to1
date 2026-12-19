# 9to1 V10.1 — UI/UX Audit & Remediation Register

**Branch:** `uiux/v10.1-remediation-20261218`
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/uiux-v10.1-remediation`
**Base commit:** `ebcd430dd` (`v10.1-shared-foundations`)
**Environment:** Isolated private Xvfb `:98` (1600×1100×24) + Openbox; disposable `HAVEN_DATA_DIR=/tmp/uiux-audit/profile2`; ALORA's `:99` display, worktree, and main checkout untouched.
**Build:** `Haven.Desktop` Release (`net10.0`, 0 errors, 1 pre-existing WebRtcVadSharp warning).

---

## Summary of Fixed & Verified Defects

| ID | Surface | Severity | Spec / Gate | Defect | Fix Owner (Canonical) | Status |
|---|---|---|---|---|---|---|
| `SPC-001` | Spaces / Chat (`SpacesHome.cui`) | **Critical** | `G-IFACE`, `INT-NAV`, `G-ATLAS` | `Open this Space` and `Space settings` rendered stacked directly on top of each other as an unreadable white smear; root cause was CUI runtime `BuildConditionalBranch` using a bare `Panel` for multi-child `<If>` branches (affecting 12 `<If>` blocks platform-wide). | `framework/CUI/Runtime/CuiControlLoader.cs` + `9to1 Workspace/Spaces/UI/Home/SpacesHome.cui` | **Fixed & pixel-verified** |
| `FIL-001` | Files Details / V10 Sharing (`FilesBrowser.cui`) | **Critical** | `V10-ADD-019`, `V10-ADD-020`, `V10-ADD-038`, `G-IFACE` | Details panel wasted `175px` on the folder icon, misaligned the `×` close button, placed `files-v10-share-recipient` inside a `Wrap` row (clipping `user:` on the left edge), and sliced `Revoke latest V10 grant` off at the bottom. | `9to1 Workspace/Files/NativeUI/UI/FilesBrowser.cui` | **Fixed & compiled** (live `:98` re-capture queued for ALORA `files.sharing` pass) |
| `FIL-002` | Files Toolbar (`FilesBrowser.cui`) | High | `G-IFACE`, `INT-COMMAND` | `Name A–Z` sort dropdown lacked rounded border alignment and `List`/`Grid` view toggles used `Chromeless="True"`, hiding the active view mode distinction. | `9to1 Workspace/Files/NativeUI/UI/FilesBrowser.cui` | **Fixed & compiled** |
| `DRP-003` | Universal Inputs & Dropdowns (`CuiThemeResourceApplier`) | **High** | `G-IFACE`, universal dropdown/input contract | In `CuiTheme.Professional`, `InputSurface()` returned `palette.TideColour` (identical to `CuiWorkspaceBrush`), causing every `ComboBox` (`Name A–Z`, `All locations`, `Choose a model`) and search box (`Search this folder`, `Search settings`) to render flat/transparent with no interactive affordance. | `framework/CUI/Themes/CuiThemeResourceApplier.cs` (`InputSurface` → `palette.Panel2`) | **Fixed & pixel-verified** (Dark & Light) |
| `SHL-003` | Platform-wide Scrollbars (`CuiThemeResourceApplier`) | **High** | `G-IFACE`, Atlas density/polish | Every scrollable surface (`Apps`, `Dashboard`, `Models`, `Settings` sidebar & main, `Files` details) rendered chunky 12px opaque light-grey scrollbars (`#A7ABC0`). | `framework/CUI/Themes/CuiThemeResourceApplier.cs` (`CuiScrollThumbThickness = 6d`, translucent `CuiScrollThumbBrush` with hover lift; full 12px preserved in High Contrast) | **Fixed & pixel-verified** (Dark & Light) |
| `ACC-001` | Universal Accent Token Propagation | **High** | `G-IFACE`, `CUI-PREF-203` | `ApplyLegacyScopeAliases` in `CuiThemeResourceApplier` omitted `HavenInformationBrush`, `HavenLinkBrush`, `HavenNubBrush`, and `HavenAccentBorderBrush`, leaving them stuck on hardcoded cyan (`#00BCD4` / `#00ACC1`). Standalone `DefaultTheme.axaml` also had a broken `ComboBoxItem:pointerover` selector (dark tertiary fill without `/template/ ContentPresenter`), duplicate `ToolTip` style, and unreadable light-pink `HavenErrorState` text on light backgrounds. | `framework/CUI/Themes/CuiThemeResourceApplier.cs` + `9to1 Workspace/shared/src/Haven.Desktop/Styles/DefaultTheme.axaml` | **Fixed & unit-tested** |
| `SET-001` | Settings AI Sidebar (`HomeSettingsCatalog`, `SettingsCatalogue.json`) | **High** | V10.1 `DECISIONS.md` (Actions/External App Connectors & MIP replace Plugins/MCP-first categories) | Sidebar label read `Plugins/MCPs`. | `HomeSettingsCatalog.cs` + `SettingsCatalogue.json` (`Actions & Connectors` / MIP; legacy search keywords preserved) | **Fixed & pixel-verified** |
| `SET-006` | Settings Display (`Home.cui`, `NativeHomeThemePreferences`) | Medium | `G-IFACE`, responsive layout | `Light | Dark | Follow system` wrapped awkwardly onto two rows inside a `280px` column despite ample horizontal space. | `NativeHomeThemePreferences.cs` (`1fr 340`) + `Home.cui` fallback | **Fixed & pixel-verified** (Dark & Light) |
| `NTF-001` | Notifications Panel (`SharedControls`, `HavenNotifications.cui`) | Medium | `INT-NOTIFICATION`, `G-IFACE` | Bell icon opened an oversized ~1152×720 black modal slab displaying only `"No notifications."`. | `App.UnifiedWorkspaceHost.SharedControls.cs` (anchored 420×560 top-right popover) + `HavenNotifications.cui` (empty-state heading + guidance) | **Fixed & pixel-verified** |
| `APP-001` | Apps Search Bar (`UnifiedHomeApps.cui`) | Medium | `INT-SEARCH`, `G-IFACE` | `"23 apps"` wrapped onto a second line *inside* the rounded `Search apps` input pill. | `UnifiedHomeApps.cui` (single-row `1fr Auto Auto` layout with inline right-aligned count) | **Fixed & pixel-verified** |
| `ONB-001` | Onboarding Welcome (`Onboarding.cui`) | Medium | `G-IFACE`, visual hierarchy | Primary CTA `Continue locally` lacked accent styling (flat grey pill nearly indistinguishable from secondary `Sign in to sync`), and bottom guidance card lacked matching border. | `9to1 Workspace/Home/UI/Onboarding.cui` (`AccentRole="Primary"` + matching `BorderColor`/`BorderWidth`) | **Fixed & pixel-verified** |

---

## Before & After Screenshot Evidence

| Surface | Before | After |
|---|---|---|
| Onboarding Welcome | [before/01-onboarding.png](screenshots/before/01-onboarding.png) | [after/01-onboarding.png](screenshots/after/01-onboarding.png) |
| Apps Catalogue & Search Pill | [before/02-apps.png](screenshots/before/02-apps.png) | [after/02-apps.png](screenshots/after/02-apps.png) |
| Apps Filters Dropdown | [before/03-apps-filters.png](screenshots/before/03-apps-filters.png) | — (verified in code; remaining `DRP-001` below) |
| Explore | [before/04-explore.png](screenshots/before/04-explore.png) | — (remaining `EXP-001` below) |
| Dashboard | [before/05-dashboard.png](screenshots/before/05-dashboard.png) | [after/07-models.png](screenshots/after/07-models.png) |
| Spaces Home (overlapping buttons) | [before/06-spaces-home.png](screenshots/before/06-spaces-home.png) | [after/06-spaces-home.png](screenshots/after/06-spaces-home.png) |
| Models Catalogue (`All locations` dropdown + scrollbar) | [before/07-models.png](screenshots/before/07-models.png) | [after/07-models-catalogue.png](screenshots/after/07-models-catalogue.png) |
| Settings Appearance (`Actions & Connectors` + `Search settings` + scrollbars) | [before/08-settings-appearance.png](screenshots/before/08-settings-appearance.png) | [after/08-settings-appearance.png](screenshots/after/08-settings-appearance.png) |
| Model Picker Dropdown | [before/09-model-dropdown.png](screenshots/before/09-model-dropdown.png) | [after/09-model-dropdown.png](screenshots/after/09-model-dropdown.png) |
| Notifications Panel | [before/10-notifications.png](screenshots/before/10-notifications.png) | [after/10-notifications.png](screenshots/after/10-notifications.png) |
| Settings Display (`Light \| Dark \| Follow system`) | [before/11-settings-display.png](screenshots/before/11-settings-display.png) | [after/11-settings-display.png](screenshots/after/11-settings-display.png) |
| Settings Light Mode | — | [after/12-settings-light-mode.png](screenshots/after/12-settings-light-mode.png) |
| Files Details / V10 Sharing | [before/13-files-details-sharing.png](screenshots/before/13-files-details-sharing.png) | Pending ALORA `:99` live re-capture |

---

## Automated Verification Results

- `dotnet build "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj" -c Release -m:2` — **Succeeded** (0 errors, 1 pre-existing WebRtcVadSharp warning). All CUI documents recompiled (`Haven.SharedHeader`, `Browse`, `Files`, `Spaces`, `Home`, `Boards`, `Canvas`, `Flow`, `Sites`).
- `dotnet test "framework/CUI/Runtime.Tests/CakeOS.Cui.Runtime.Tests.csproj" -c Release --filter "CuiThemeRolePresentationTests|CuiOwnedTemplateTests|CuiSelectPopupLifecycleTests"` — **67 passed, 0 failed, 0 skipped**.
- `dotnet test "9to1 Workspace/shared/tests/Haven.Desktop.Tests/Haven.Desktop.Tests.csproj" -c Release --filter "Atlas_Files_actual_list_grid_and_details_render_at_720_and_1440"` — **2 passed, 0 failed** (`Glow` and `Professional`, after setting `MinWidth="28" MinHeight="28"` and `VerticalAlignment="Top"` on `files-details-close` so `files-details-title` keeps `Y == 22`).
- `FilesNativeBrowserMutationTests` (full class) — **74 passed, 4 failed** prior to the `files-details-close` fix above; 2 of those 4 were `Atlas_Files_actual_list_grid_and_details_render_at_720_and_1440` (now **fixed & passing 2/2**). The remaining 2 (`Canonical_role_button_stages_decline_and_apply_without_new_recipient_or_duplicate_effect`, `Canonical_existing_recipient_scope_editor_uses_real_expiry_switch_UTC_and_Home_review`) expect pre-existing removed `"Add recipient"` UI from commit `2c4729c80` — escalated to DeepSeek.
- `FilesNativeBrowserSurfaceTests` — **1 passed, 1 failed** (`Native_CUI_lists_canonical_folders_routes_original_package_selection_and_clears_revoked_Home_sources` line 90 `retainedRow` identity check after window resize to `1000px`) — escalated to DeepSeek for investigation (unrelated to `CuiThemeResourceApplier` / `FilesBrowser.cui` toolbar/details changes).

---

## Remaining Issues / Escalations (for DeepSeek & ALORA)

1. **`SHL-001` (High — Escalate to DeepSeek/Owner):** Active tab pill (`Apps`, `Files`, `Dashboard`, `Spaces`, `Theme and accent preferenc`) renders as a stark `#F2F3F5` white pill on dark `#151619` chrome. **Intentionally NOT changed** because `BrowseSelectedTabSurfaceTests.cs:107` explicitly asserts `Color.Parse("#F2F3F5")` / `#18202D`. Owner decision required before softening dark-mode active tab contrast.
2. **`SET-002` (High):** Long tab title `Theme and accent preferences` clips mid-word (`Theme and accent preferenc`) without ellipsis in `BrowseTabRow` (`MaxWidth="260"`). Fix should add `TextTrimming="CharacterEllipsis"` on the rendered tab title element inside `BrowseTabButton`.
3. **`DRP-001` (High — Apps Filter Radio Sync):** In `03-apps-filters.png`, the `Filters` menu shows `Installed` checked while the page header reads `ALL APPS` (including unimplemented apps). Verify binding state between `apps.filterInstalled` / `apps.filterAll` and the rendered catalogue.
4. **`DRP-002` (Medium — Popup Border Contrast):** `CuiPopupBorderBrush` is `Brushes.Transparent` in `Professional` mode (explicitly asserted by `CuiOwnedTemplateTests.cs:92`), causing dark popups (`Filters`, `Choose model`) to rely solely on soft drop shadows against dark cards. Consider subtle elevation/border adjustment with test-contract review.
5. **`APP-002` (Medium):** Unimplemented app cards in `UnifiedHomeApps.cui` (`Voice & Vision`, `Frame`, `Motion`, `Terminal`, `Planner`, `Maps`, `Launcher`, `Collection`) still display `↗` open arrow and pin controls looking clickable.
6. **`MDL-001` (Medium):** `Choose model` compact popover (`ModelPicker.cui`) has an orphaned `Close` button row above `Inference | Vision | Voice` and low contrast on the `Choose a model ⌄` trigger button inside the dark popup.
7. **`DSH-001` (Medium):** Dashboard `Models for your device` card displays `0 GiB download` for `audio.cpp-gguf` alongside `"About 1 GiB including estimated overhead"`.
8. **`EXP-001` (Medium):** Explore page leaves a ~600px blank gap between starter chips and the bottom composer, aligned left rather than balanced vertically/horizontally.
9. **`SET-010` (Medium):** On Settings → Local → General, the selected button in `Keep Models Loaded` (`Never`) has weak visual contrast against unselected options, requiring the redundant `"Selected: Never"` caption.
10. **`THM-LIGHT-001` (Low):** In Light mode (`after/12-settings-light-mode.png`), the slider thumb on `Brightness` / `Colour contrast` renders solid black (`#000000`) due to `ThumbContrast()` preferring black over white against `#C4C8CE`.
11. **`FIL-001` / `FIL-002` live `:99` capture:** ALORA should independently re-open Files → Boards → Details → V10 sharing on its pre-configured `:99` workspace and capture `after/13-files-details-sharing.png` to confirm zero clipping of `files-v10-share-recipient` and `Revoke latest V10 grant`, plus inspect `files-list-header` alignment and `List`/`Grid` active contrast.
12. **`ONB-002` / `ONB-003` (Low):** Onboarding welcome icons lack subtle labels/containers and the step indicator doesn't highlight `1 · Welcome` as active.
13. **Files Donor Layout & Remaining Apps:** Per repo notes, `Write`, `Present`, `Boards`, `Canvas`, `Flow`, `Sites`, and `Mail` should receive follow-on visual passes once their local profiles/projects are mounted in `:98`.

---

## Waves 2–5 — Additional Fixed & Pixel-Verified Defects

| ID | Coords ID | Surface | Severity | Defect | Canonical Fix Owner | Status |
|---|---|---|---|---|---|---|
| `SET-002` | `D-0008` | Browse / Settings Tabs | **High** | Long tab titles (`Theme and accent preferences`) clipped mid-word without ellipsis. | `9to1 Workspace/Browse/NativeUI/UI/BrowseWorkspace.cui` (`CharacterEllipsis`, `MaxLines="1"`) | **Fixed & pixel-verified** (`after/tabs-ellipsis-after.png`) |
| `DRP-001` | `D-0009` | Apps Filter Heading | **High** | `INSTALLED APPS` / `ALL APPS` header out of sync with active filter. | `UnifiedHomeApps.cui` + `HomeAppsCuiBindings.cs` (`apps.catalogueHeading`) | **Fixed & pixel-verified** (`after/apps-heading-arrows-after.png`; see DeepSeek escalation re: unimplemented apps registered with `IsInstalled == true`) |
| `APP-002` | `D-0011` | Apps Catalogue Cards | Medium | Unimplemented app cards displayed clickable `↗` launch arrow. | `UnifiedHomeApps.cui` (`IsVisible="{Binding app.canOpen}"`) | **Fixed & pixel-verified** (`after/apps-heading-arrows-after.png`; pin/filter state escalated to DeepSeek) |
| `MDL-001` | `D-0012` | Model Picker Popover | Medium | `Choose a model ⌄` trigger had flat low contrast inside dark popover. | `9to1 Workspace/Home/UI/ModelPicker.cui` (`CuiInputSurfaceBrush` + `1px` `CuiLineBrush`) | **Fixed & pixel-verified** (`after/model-picker-after.png`; orphaned `Close` row in shared shell noted for follow-on) |
| `DSH-001` | `D-0013` | Dashboard Recommendations | Medium | `FormatBytes` rendered `0 GiB download` for sub-GiB models (`audio.cpp-gguf`). | `9to1 Workspace/shared/src/Haven.Application/LocalModelRecommendations.cs` (`< 1 MiB` / `MiB`) | **Fixed & pixel-verified** (`after/dashboard-after.png`) |
| `EXP-001` | `D-0014` | Explore Home | Medium | Unbalanced vertical spacing and composer width collapse during Wave 2 centering. | `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Home/HomeExplore.cui` (`HorizontalAlignment="Stretch"`, `MaxWidth="820"`, balanced vertical margin/gap) | **Fixed & pixel-verified** (`after/explore-after.png`) |
| `SET-010` | `D-0015` | Borderless Selected Pills | Medium | Selected non-primary buttons (`Light / dark`, `Discover`, `Keep Models Loaded`, `Projects`) lacked clear outline contrast in borderless themes. | `framework/CUI/Runtime/CuiPropertyPresentation.cs` (`1.5px` `CuiSelectionIndicatorBrush` outline when `CuiButtonBorderWidth == 0`) | **Fixed & pixel-verified** (`after/settings-theme-options-after.png`, `after/dashboard-after.png`) |
| `THM-LIGHT-001` | `D-0016` | Light-mode Sliders | Low | Slider thumb rendered solid black in Light mode. | `framework/CUI/Themes/CuiThemeResourceApplier.cs` (white thumb framed by accent edge in standard modes; black reserved for High Contrast) | **Fixed & pixel-verified** (`after/light-sliders-after.png`) |
| `ACT-001` | `D-0017` | Legacy `Haven.UI` Button Contrast | **High** | `HavenAvaloniaThemeResolver` mapped `ButtonTextPrimary`/`TextOnAccent` to neutral `CuiButtonForegroundBrush` and `TextOnDanger` to dark ink regardless of fill luminance, producing mixed white/black labels with poor contrast across all legacy `Haven.UI` scenes. | `framework/CUI/Themes/CuiThemeResourceApplier.cs` + `HavenAvaloniaThemeResolver.cs` (contrast-guaranteed `CuiAccent*ForegroundBrush` aliases + luminance-checked `TextOnDanger`) | **Fixed & pixel-verified** (`after/settings-actions-toggle-after.png`, `after/settings-sandbox-after.png`) |
| `ACT-002` | `D-0018` | Universal `Haven.UI` `Input` & `Select` | **High** | `Input` and `Select` defaulted to `SurfaceRaised` (same as cards), zero border, and no chevron — rendering invisible text-only dropdowns across `Actions & Connectors`, `Skills`, `Permissions`, `Personalisation`, `Privacy`, and `Sandbox`. | `Haven.UI/Components/Input/Input.cs`, `Select/Select.cs`, `Rendering/HavenSceneRenderer.cs` (`SurfaceSecondary` inset, `1px` `Border`, `12px` radius, right-aligned `chevron-down`) | **Fixed & pixel-verified** (`after/settings-actions-toggle-after.png`, `after/settings-permissions-after.png`, `after/settings-sandbox-after.png`) |
| `ACT-003` | `D-0019` | Settings Offline Model Status | Medium | Raw socket exception `Connection refused (127.0.0.1:11434)` shown verbatim across all legacy Settings pages. | `SettingsHavenPage.axaml.cs` (calm actionable message for `HttpRequestException`/`SocketException`) | **Fixed & pixel-verified** (`after/settings-actions-toggle-after.png`) |
| `ACT-005` | `D-0020` | Settings Actions & Skills Terminology | Medium | Legacy `BuildExtensions()` still showed `"Plugins"` copy instead of V10.1 `Actions & Connectors (MIP)` and stretched buttons full card width. | `SettingsHavenScene.cs` (`Actions & Connectors (MIP)` copy + compact `AvatarActionRow`) | **Fixed & pixel-verified** (`after/settings-actions-toggle-after.png`) |
| `PRV-001` / `PRV-002` | `D-0021` | Settings Providers (`DulcheProvider.cui`) | Low | Multiline JSON textarea had zero internal padding and `provider-models` (`Width="300"`) truncated `qwen3.8-flash-next-unsloth-ud-iq4_xs`. | `DulcheProvider.cui` (`Padding="12 10"`, `Width="420"`) | **Fixed & pixel-verified** (`after/settings-providers-after.png`) |
| `THM-OPT-001` | `D-0022` | Settings Theme Options | Low | `Create theme` button rendered as flat borderless text beside bordered/pill actions. | `HomeSettings.cui` (`CuiButtonBrush`, `1px` `CuiLineBrush`, `CuiControlRadius`) | **Fixed & pixel-verified** (`after/settings-theme-options-after.png`) |
| `TGL-001` | `D-0023` | Universal `Haven.UI` `Toggle` | **High** | Unchecked `Toggle` defaulted to bright blue `AccentSecondary` with dark knob, making OFF indistinguishable from ON across `Personalisation`, `Privacy`, `Actions & Connectors`, and `Skills`. | `Haven.UI/Components/Toggle/Toggle.cs` + `Rendering/HavenSceneRenderer.cs` (`SurfaceSecondary` + `1px` `Border` when OFF; `Accent` when ON; contrast-appropriate thumb) | **Fixed & pixel-verified** (`after/settings-actions-toggle-after.png`) |
| `SBX-001` | `D-0024` | Settings Sandbox / Legacy Button Overflow | **High** | `CAKE ID account` button attached directly to `_route.Content` stretched ~1050px wide outside the `860px` card boundary; `Save*Button` controls stretched full card width across legacy Settings cards. | `SettingsHavenPage.NativeCakeAccount.cs` + `SettingsHavenScene.cs` + `SettingsHavenScene.Governance.cs` (constrained `MaxWidth=860` / compact `AvatarActionRow`) | **Fixed & pixel-verified** (`after/settings-sandbox-after.png`) |
| `TAB-OVR-001` | `D-0025` | Shared Tab Strip Overflow Arrows | **High** | When 9+ tabs overflowed, `<` and `>` arrows overlaid directly on top of the `Apps` and `Build` tab titles (`CuiHorizontalOverflowControls` used a bare `Panel`). | `framework/CUI/Runtime/CuiHorizontalOverflowControls.cs` (3-column `Auto,*,Auto` `Grid` with symmetric reserved gutters while overflowing) | **Fixed & pixel-verified** (`after/tabs-overflow-build-after.png`, `after/data-toolbar-after.png`) |
| `DAT-001` | `D-0026` | Data Spreadsheet Toolbars | **High** | 40+ Data toolbar buttons rendered as bloated `48px`-tall `24px`-radius green oval blobs wrapping across 4 rows, pushing controls into the bottom status strip. | `DataHavenScene.cs` (`StyleToolbarButton` canonical owner) + `DataPage.AtlasChrome.cs`, `DesktopChrome.cs`, `SpreadsheetChrome.cs`, `SpreadsheetEditing.cs` (compact `30px` neutral `7px`-radius buttons; opaque status bar; emerald reserved for brand accent) | **Fixed & pixel-verified** (`after/data-toolbar-after.png`) |

### Waves 2–5 Automated Test Results

- `Haven.Desktop` Release build (`-m:4 --no-restore`): **Succeeded** (`0` errors, `1` pre-existing WebRtcVadSharp warning).
- `Haven.UI.Tests` (full suite): **207 passed, 0 failed, 0 skipped**.
- `CakeOS.Cui.Runtime.Tests` (`CuiThemeRolePresentationTests|CuiOwnedTemplateTests|CuiSelectPopupLifecycleTests|CuiThemeAuthorityTests`): **81 passed, 0 failed, 0 skipped**.
- `CakeOS.Cui.Runtime.Tests` (`CuiHorizontalOverflowTests`): **15 passed, 2 failed** (both escalated to DeepSeek for contract decision):
  - `Scoped_thin_scrollbar_keeps_native_hit_area_drag_and_contrast_fallback` line 310 asserts old default `12px` scrollbar thickness instead of our `verified` Wave 1 `6px` (`D-0005`).
  - `Authored_reveal_waits_for_layout_then_reveals_once_without_focus_or_manual_scroll_snapback` line 153 measures `origin.X == 160` on first `BringIntoView` pass before symmetric overflow gutter reserves `34px` on `ScrollChanged`.

### Additional Newly Audited Items (Open / Escalated)

- **`BLD-001` (Medium — Build):** Left sidebar `Projects` active button uses stark royal blue (`#0044DD`) contrasting with soft Atlas blue (`#7FA9F6`) on `New project` / `Recent`; `Your projects` search row sits tightly above filter tabs.
- **`GAM-001` (Low — Games):** Header repeats `"Projects"` (`Manage Game Projects` + `Projects` section heading).
- **`MOD-001` (Low — Models):** `Installation unverified` runs flush next to model titles without subtle badge separation; raw slug `Hf` displayed as title.
- **`SPC-UI-001` (Low — Specialists):** Disabled `Invite` buttons lack visible tooltip/reason.
- **`TAB-CASE-001` (Low — Browse):** `spaces` and `mesh` tab titles render lowercase while all sibling tabs are Title Case.
- **`APP-REG-001` (Escalate to DeepSeek — Apps Catalogue):** Unimplemented apps (`Voice & Vision`, `Frame`, `Motion`, `Terminal`, `Planner`, `Maps`, `Launcher`, `Collection`) are registered with `IsInstalled == true`, causing them to appear under `INSTALLED APPS` with enabled pin buttons.
- **`SET-STAT-001` (Low — Settings):** Offline model status message appears globally across non-Models tabs (`Permissions`, `Sandbox`, `Actions & Connectors`, `Skills`, `Privacy`).
- **`SET-SKL-001` (Escalate to DeepSeek — Settings):** `Skills` and `Actions & Connectors` currently render identical `Sources / Repositories` cards.

---

## Waves 6–8 — Additional Fixed & Pixel-Verified Defects

| ID | Surface | Severity | Defect | Canonical Fix Owner | Status |
|---|---|---|---|---|---|
| `ERR-001` | Shared Native-App Startup Error Card (`Browse`) | **Critical** | When a native app failed to start, `BrowseNativeSurface` rendered an unstyled 1,600px-wide wall of raw nested `(One or more errors occurred. (...)))` text with duplicate cleanup lines, no card container, and no heading. | `BrowseChrome.NativeObservation.cs` (recursive `AggregateException` unwrap, nested-wrapper peel, substring dedup, trailing `.` trim) + `BrowseNativeSurface.cs` (centered `MaxWidth="560"` theme-aware card with heading & bounded `ScrollViewer`) | **Fixed & pixel-verified** (`before/error-wall-before.png` → `after/error-card-after.png`) |
| `MSH-001` | Mesh Devices & Work Mode | **High** | `Create pairing offer`, `Pair this device`, `Add to team`, `Send directly`, `Send to everyone`, and `Run with Work Mode` stretched across the entire `1,520px` card width; `Refresh` rendered as a chunky tall rectangle; multiline pairing JSON field had zero top padding. | `MeshHavenScene.cs` (`Button` `38px`/`10px` radius + `ActionRow` + centered `Refresh`), `MeshHavenScene.Devices.cs`, `MeshHavenScene.WorkMode.cs` + canonical `Haven.UI/Components/Input/Input.cs` (`Multiline` default padding `10px 14px`) | **Fixed & pixel-verified** (`after/mesh-devices-after.png`, `after/mesh-workmode-after.png`, `after/mesh-workmode-bottom-after.png`, `after/glow-mesh-verified.png`) |
| `INP-ML-001` | Universal `Haven.UI` Multiline `Input` | Medium | Every multiline `Input` in `Haven.UI` defaulted to `0px 14px` (zero vertical padding), so placeholder/JSON text kissed the top border. | `9to1 Workspace/shared/src/Haven.UI/Components/Input/Input.cs` (`Padding = "10px 14px"` when `Multiline` is enabled) | **Fixed & pixel-verified** |
| `TAB-CASE-001` | Shared Browse Tab Titles | Low | Fallback tab titles rendered raw lowercase authority slugs (`spaces`, `mesh`) instead of Title Case (`Spaces`, `Mesh`). | `BrowseChrome.TabContext.cs` (`FormatAuthorityTitle`), `BrowseChrome.cs`, `BrowseChrome.AppContent.cs`, `BrowseChrome.ClosePreparation.cs` | **Fixed & pixel-verified** (`after/mesh-devices-after.png`, `after/spaces-chat-live.png`) |
| `SET-STAT-001` | Settings Status Banner | Medium | Offline local model status message leaked globally onto non-Models tabs (`Permissions`, `Sandbox`, `Actions & Connectors`, `Skills`, `Privacy`). | `SettingsHavenPage.axaml.cs` (scoped to `ActiveSection == "models"`) | **Fixed & pixel-verified** (`after/settings-sandbox-no-banner-after.png`) |
| `MOD-001` | Models / Discover Cards | Low | `Installation unverified` / status label sat flush beside model titles without visual badge separation. | `9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Home/Discover.cui` (subtle bordered `Panel2` pill badge) | **Fixed & pixel-verified** (`after/discover-badges-after.png`) |
| `BLD-001` | Build Landing Search Row | Low | `Your projects` and `Search projects` sat cramped in a `Wrap` row directly above filter pills (`#0020AF` sidebar fill intentionally preserved — locked by `CuiAtlasSurfaceRoleTests`). | `9to1 Workspace/Dev/UI/DeveloperLanding.cui` (`1fr Auto` grid row with breathing room) | **Fixed & pixel-verified** (`after/build-search-row-after.png`) |
| `GAM-001` | Games (`Manage Game`) | Low | Inner section heading repeated `"Projects"` directly under the `"Manage Game Projects"` header. | `GamesWorkspace.cui` (`Saved projects`) | **Fixed & pixel-verified** (`after/games-saved-projects-after.png`) |

### ALORA `D-0018` (`ALORA-FS-002`) Keyboard Input Root-Cause Reproduction

- Reproduced on isolated `:98`: calling `xdotool type` without real X11 window focus (`windowfocus --sync <win>`) produced **0 changed pixels**.
- Calling `xdotool windowfocus --sync <win>` + clicking inside `Build`'s `Search projects` input + `xdotool type` produced **13,669 changed pixels** (`after/keyboard-focus-verified.png`): `"hello9to1"` appeared cleanly with the active focus ring and live-filtered the list (`"No projects match this search."`).
- `xdotool key --window <win>` (`XSendEvent`) is ignored by Avalonia X11; **CUI text input itself works normally**. ALORA's `:99` `desktop_act` bridge should ensure real X11 window focus (`windowfocus --sync`) and send `XTest` events rather than `XSendEvent`.

---

## Platform lead follow-up (2026-12-19)

| ID | Surface | Severity | Defect | Canonical Fix Owner | Status |
|---|---|---|---|---|---|
| `FIL-001` / `D-0017` | Files Details / V10 access at `1440×920` | **High** | The authored `files-v10-share-recipient` TextBox was bound to a pre-created `_v10ShareRecipient` with fixed `Width=240`, overflowing the 250px Details pane and clipping the placeholder/actions; `Manage access` did not reveal the V10 card. | `9to1 Workspace/Files/NativeUI/FilesNativeBrowserSurface.cs` (remove fixed width, shorten placeholder) + `9to1 Workspace/Files/NativeUI/UI/FilesBrowser.cui` (`BringIntoView`, fitted `Revoke latest` copy + full accessible name) | **Fixed & verified in real `:98` UI** — typed recipient, Grant viewer, Revoke latest all observed; evidence in `docs/development/v10.1/evidence/product-haven-files-sharing/platform-details-access-verification.md` |
| `D-0030` | CUI overflow/reveal tests | Medium | Two stale overflow contracts: expected old 12px default face and measured reveal before the 34px arrow gutters were reserved. | `framework/CUI/Runtime/CuiHorizontalOverflowControls.cs` + `CuiContainerControl.cs` + `CuiLayoutProperties.cs` (reserve gutters before one-shot reveal; default 6px contract) + `CuiHorizontalOverflowTests.cs` | **Fixed & verified** — targeted CUI suite **98 passed, 0 failed** |
| `D-0028` / `APP-REG-001` | Apps Catalogue (`Installed apps`) | **High** | Unimplemented built-in apps (`Voice & Vision`, `Frame`, `Motion`, `Terminal`, `Planner`, `Maps`, `Launcher`, `Collection`) inherited default `IsInstalled=true` from `new HomeAppItem`, so they appeared under **INSTALLED APPS** with active pin/open affordances. | `UnifiedHomePage.cs` + `HomeExploreDestinationPage.cs` (derive `IsInstalled` from actual native workspace availability, not the record default) | **Fixed & pixel-verified** (`after/apps-installed-truthful-after.png`): Installed now shows only actually available apps; unimplemented entries remain discoverable as unavailable references. |
| `D-0029` / `SET-SKL-001` | Settings → Actions & Connectors / Skills | High | Both routes opened the same legacy `extensions` section with identical `Sources / Repositories` heading, copy and unfiltered package lists. | `HomeSettingsDestinationPage.cs` (pass `actions`/`skills` route scope) + `HomeAtlasSettingsView.cs` + `SettingsHavenPage.axaml.cs` + `SettingsHavenScene.cs` (distinct copy, section headings, and package filtering by `ExtensionPackageType`) | **Fixed & pixel-verified** (`after/settings-actions-sources-after.png`, `after/settings-skills-sources-after.png`) |
| `FIL-FRESH-001` | Files Canonical Search | Medium | Renaming an indexed folder made its canonical search result disappear or open a stale anchor. | `V10FoundationService.cs` + `FilesCanonicalOperationRecorder.cs` (current-revision resolution, freshness/current-revision fields, stale anchor refusal) | **Fixed & real-UI verified** (`product-haven-files-search-freshness/haven-search-updated-source.png`): result shows **Updated since search · run Search to refresh this source**; test passed |

- `Haven.Desktop` Release build: 0 errors (1 pre-existing WebRtcVadSharp warning).
- `Haven.UI.Tests`: 207 passed, 0 failed, 0 skipped.
- Real UI environment: private `Xvfb :98` `1440×920×24` + Openbox; disposable profile; shared `:0` and ALORA `:99` untouched.

---

### Waves 6–8 Automated Verification

- `Haven.Desktop` Release build (`-m:4 --no-restore`): **Succeeded** (`0` errors, `1` pre-existing WebRtcVadSharp warning).
- `Haven.UI.Tests` (full suite): **207 passed, 0 failed, 0 skipped**.
- `HavenOS.Apps.Browse.Tests` (`BrowseCleanupDedupTests|BrowseBannerAccuracyTests`): **10 passed, 0 failed, 0 skipped**.
- Cross-theme pixel verification: verified `Professional` Dark AND `Glow` Deep Sapphire/Violet (`after/glow-appearance-verified.png`, `after/glow-mesh-verified.png`, `after/glow-spaces-verified.png`), plus `Spaces / Chat`, `Layout`, and `Accessibility` toggles/dropdowns.
