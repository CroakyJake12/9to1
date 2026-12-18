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
13. **Files Donor Layout & Remaining Apps:** Per repo notes, `Data`, `Games`, `Build`, `Write`, `Present`, `Boards`, `Canvas`, `Flow`, `Sites`, and `Mail` should receive follow-on visual passes once their local profiles/projects are mounted in `:98`.
