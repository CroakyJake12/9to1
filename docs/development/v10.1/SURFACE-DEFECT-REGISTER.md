# V10.1 shared surface, defect and worker coordination register

Schema: `9to1.v10.1.surface-defect-register/1.0`  
Updated: `2026-12-21T12:43:32Z`  
Live source: `/home/jacob/.local/state/9to1/coordination/surface-defect-register.json`

## Workers

### alora

- Role: Persistent UI/UX acceptance engineer and remediator
- Status: active
- Worktree: `/tmp/opencode/alora-workspace`
- Branch: `alora/task-<task-id>`
- Instance: `35900d9cc67141fc8043aac6fb1679e1`
- Focus: UI/UX acceptance, Files, shared 9UI/CUI
- Ownership: ALORA acceptance tasks and isolated worktree only
- Notes: Independent ALORA model conversation; real X11 computer use on :99; fixes UI/UX defects centrally and escalates architectural/backend blockers.

### deepseek

- Role: Platform Engineering Lead (operator session alias: deepseek)
- Status: active
- Worktree: `/home/jacob/Documents/GitHub/9to1`
- Branch: `v10.1-shared-foundations`
- Focus: Shared platform architecture, Canonical backend services, V10.1 foundation parity, Storage/persistence/sync/recovery, Identity/permissions/sharing/security, Search/indexing/resource management, Platform-product coordination
- Ownership: NineToOne.V10 foundations, Shared contracts and data models, tools/v10.1 coordination
- Notes: Platform Engineering Lead owns shared platform architecture, canonical services, foundation parity, and platform-product coordination. Current verified main checkpoint: 661ed1c27; v10 verify 82/82; Haven.Desktop Release 0 errors.

### gemini

- Role: UI/UX engineer
- Status: active
- Worktree: `/home/jacob/Documents/GitHub/9to1-worktrees/uiux-v10.1-remediation`
- Branch: `uiux/v10.1-remediation-20261218`
- Focus: Waves 1-8 committed (6808939b1, 1174bb27d, 56199493c); cross-theme verified on Professional Dark & Glow
- Ownership: Files/NativeUI/UI/FilesBrowser.cui, Home/UI/Home.cui, Spaces/UI/Home/SpacesHome.cui, CUI runtime/theme, Notifications
- Notes: Committed 56199493c (14 source files + 18 screenshots + UIUX-REGISTER.md). Diagnosed ALORA D-0018 as X11 windowfocus/XSendEvent issue (CUI input verified working). Build 0 errors; Haven.UI.Tests 207/207; Browse dedup/banner 10/10.

### gemini-compute

- Role: Compute Infrastructure Lead (Gemini 4 Neon)
- Status: registered
- Focus: Thunder, Basalt, Dulche, GPU drivers and deployment, Compute research
- Ownership: Compute infrastructure interfaces, GPU/model deployment
- Notes: Gemini 4 Neon exclusively owns compute infrastructure. Consume documented interfaces and submit compute requests; no platform worker configures compute directly.

### platform-engineering

- Role: Platform Engineering Lead
- Status: active
- Worktree: `/home/jacob/Documents/GitHub/9to1`
- Branch: `v10.1-shared-foundations`
- Focus: Shared platform architecture, Canonical backend services, V10.1 foundation parity, Platform-product coordination
- Ownership: NineToOne.V10 foundations, Shared contracts and data models, tools/v10.1 coordination
- Notes: Canonical owner id for Platform Engineering Lead; same operator session as deepseek.

### product-engineering

- Role: Product Engineering Lead
- Status: active
- Worktree: `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering`
- Branch: `product/v10.1-production`
- Focus: Production applications, UI/UX, shared CUI/9UI presentation, product integration and acceptance
- Ownership: Production application interfaces and UX, Product integration verification, End-to-end acceptance evidence
- Notes: Sender alias: product-engineering. Isolated product worktree rebased onto platform main e3ffc57e5; integrated Haven.Desktop Release build 0 errors. Settings permissions product slice verified; Files product acceptance partial with D-0039 fixed and D-0041 open. Continuing R-0002/3/4 integration.

## Surfaces

| Surface | Status | Owner | Requirements | Commit | Notes |
| --- | --- | --- | --- | --- | --- |
| `atlas.v10.1` | `implemented` | atlas | V10-ADD-055, V10-ADD-056, V10-ADD-060 | `-` | V10.1 HTML Atlas built on preserved attached V8; 527 screens and 3,286 interactive controls verified in Chromium; requirement register 2,978 rows. |
| `browser.contextual-agent` | `integrated_acceptance_pending` | product-engineering | V10-REQ-00506 | `43ed19389` | Foundation extension delivered for R-0024 (commit 43ed19389, C-0023): AddTargetAsync + UpdateDraftInstructionAsync in rt.HavenBrowserContexts, verified 111/111. Product Lead can now expose +/Attach and typed draft sync; native UI acceptance remains pending. |
| `build.section-ownership` | `integrated_acceptance_pending` | product-engineering | V10-REQ-00508, V10-REQ-00512, V10-REQ-00516, V10-REQ-00519 | `202a65406` | Product declarations R-0007/R-0011/R-0016 merged into main via 202a65406 after clean product build/verify 109/109; merged main verify 111/111 and Haven.Desktop Release 0 errors; acceptance evidence remains tracked. |
| `composer.create-candidates` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00517, V10-REQ-00518 | `067974366` | Platform foundation verified through v10 verify 100/100; Product Engineering Lead owns production Create candidate UI integration and acceptance via R-0017/C-0015. |
| `composer.editable-outputs-review` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00521 | `7e7706a6a` | Platform foundation verified through v10 verify 102/102; Product Engineering Lead owns production editable-output card/review UI integration and acceptance via R-0019/C-0017. |
| `composer.experiment-trials` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00522, V10-REQ-00523, V10-REQ-00524 | `f2f4fd6b7` | Platform foundation verified through v10 verify 103/103; Product Engineering Lead owns production Experiment/AI Studio trial, comparison and result-selection UI integration and acceptance via R-0020/C-0018. Requirement identifiers normalised to separate register entries. |
| `composer.organise-context` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00513 | `47359eca9` | Platform foundation verified through v10 verify 93/93; Product Engineering Lead owns production embedded-conversation UI integration and acceptance via R-0012/C-0011. |
| `composer.scheduled-work` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00515, V10-REQ-00588, V10-REQ-00589, V10-REQ-00590 | `db3dbcf33` | Platform foundation V10-REQ-00588/00589/00590 delivered: Repeat detail and check lifecycle in rt.ScheduledWork, verified 113/113; Product Lead to integrate production Repeat UI and acceptance. |
| `composer.task-effects` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00514 | `0df02065d` | Platform foundation verified through v10 verify 94/94; Product Engineering Lead owns production task activity list UI integration and acceptance via R-0013/C-0012. |
| `composer.work-document-context` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00520 | `3e1544951` | Platform foundation verified through v10 verify 101/101; Product Engineering Lead owns production Work document content UI integration and acceptance via R-0018/C-0016. |
| `dev.contextual-agent-reviewed-work` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00528, V10-REQ-00529, V10-REQ-00530, V10-REQ-00531 | `2a6fe7869` | Platform foundation verified through v10 verify 106/106; Product Engineering Lead owns production Code/Sites/Stacks/Build start contextual Agent placement/design inputs and acceptance via R-0022/C-0020. Requirement identifiers normalised to separate register entries. |
| `dev.organisation-composer-action-review` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00532, V10-REQ-00533 | `5fb0d59b5` | Platform foundation verified through v10 verify 108/108; Product Engineering Lead owns production Org composer binding and ACT-01 action review UI integration and acceptance via R-0023/C-0021. Requirement identifiers normalised to separate register entries. |
| `development.context` | `integrated_product_binding_pending` | product-engineering | V10-REQ-00509 | `b0450688f` | Product R-0008 merged via b0450688f and verified 111/111 + Haven.Desktop 0 errors; R-0026 BindProductProjectAsync delivered in b6c878166/C-0024, product to replace pre-context registration and record acceptance. |
| `development.design_inputs` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00511, V10-REQ-00575, V10-REQ-00576, V10-REQ-00577, V10-REQ-00578 | `0e86146a5` | Platform foundation V10-REQ-00577/00578 delivered: OpenPingPongDetailAsync and HandOverToAgentAsync in rt.DevelopmentDesignInputs, verified 111/111; Product Lead to integrate production Ping Pong UI/acceptance (R-0010). |
| `development.review` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00510 | `7e4221282` | Platform foundation verified through v10 verify 90/90; Product Engineering Lead owns production development review UI integration and acceptance via R-0009/C-0009. |
| `files.lifecycle` | `awaiting_ui_ux_acceptance` | alora | V10-ADD-020, V10-ADD-038 | `542a817d9` | Existing lead UI evidence is recorded; ALORA independent visual acceptance is pending. |
| `files.search` | `awaiting_ui_ux_acceptance` | alora | V10-ADD-019 | `542a817d9` | Existing lead UI evidence is recorded; ALORA independent visual acceptance is pending. |
| `files.sharing` | `acceptance_in_progress` | alora | V10-ADD-019, V10-ADD-020, V10-ADD-038 | `519174847` | Independent acceptance on the running main build (:99, disposable profile, Boards fixture) FAILED to reach the V10 access grants panel: Details pane clips below "Manage access" with no scroll affordance (D-0017, same family as Gemini FIL-001 fixed in 6808939b1 - not duplicated here), and keyboard text entry never reaches CUI inputs (D-0018). Grant viewer/editor, revoke and canonical search therefore NOT VERIFIED in this session. Re-acceptance required after integrating 6808939b1 and triaging D-0018. |
| `haven.active-work` | `product_empty_state_verified_remaining_acceptance` | product-engineering | V10-REQ-00507 | `84ce3fddd` | R-0006 merged via 84ce3fddd; empty state verified, active-item workflow remains. |
| `intel.freefall-blitz` | `foundation_verified_product_integration_pending` | product-engineering | V10-REQ-02800, V10-REQ-02801, V10-REQ-02802, V10-REQ-02811 | `03879d7f1` | Existing Freefall implementation located/inspected/integrated through canonical Blitz interfaces; donor source not executed; product UI/platform-adapter qualification remains Product Lead/qualification work (R-0014/C-0013). |
| `intel.integration-management` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00534, V10-REQ-00535, V10-REQ-00536, V10-REQ-00537, V10-REQ-00538, V10-REQ-00539, V10-REQ-00540, V10-REQ-00541, V10-REQ-00542, V10-REQ-00543, V10-REQ-00544, V10-REQ-00545, V10-REQ-00546, V10-REQ-00547, V10-REQ-00548, V10-REQ-00549, V10-REQ-00550, V10-REQ-00551, V10-REQ-00552, V10-REQ-00553, V10-REQ-00554, V10-REQ-00555, V10-REQ-00579, V10-REQ-00580, V10-REQ-00581, V10-REQ-00582, V10-REQ-00583, V10-REQ-00584, V10-REQ-00585, V10-REQ-00586, V10-REQ-00587, V10-REQ-00591, V10-REQ-00592, V10-REQ-00593, V10-REQ-00594, V10-REQ-00595, V10-REQ-00596, V10-REQ-00597, V10-REQ-00598, V10-REQ-00599, V10-REQ-00600 | `664f478e8` | Platform foundation V10-REQ-00598/00599/00600 delivered: canonical rt.DevelopmentCombinedControls combination behaviour, verified 117/117; Product Lead to integrate production Combined behaviour UI and native acceptance (runtime only; no UI acceptance claimed). |
| `intel.review-workspaces` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00495, V10-REQ-00496, V10-REQ-00497, V10-REQ-00498, V10-REQ-00499, V10-REQ-00500, V10-REQ-00501 | `b72a78c7a` | Platform foundations verified through v10 verify 82/82; product UI integration and visual acceptance owned by Product Engineering Lead via R-0002. |
| `manage.task-inventory` | `awaiting_ui_ux_acceptance` | product-engineering | V10-REQ-00525, V10-REQ-00526 | `15beeeb03` | Platform foundation verified through v10 verify 104/104; V10-REQ-00527 remains verified via trust.inspect-control-work. Product Engineering Lead owns production Manage task inventory/Spaces workbench UI integration and acceptance via R-0021/C-0019. Requirement identifiers normalised to separate register entries. |
| `platform.contextual-agent` | `product_empty_state_verified_remaining_acceptance` | product-engineering | V10-REQ-00505 | `84ce3fddd` | R-0004 merged via 84ce3fddd; empty state verified, row interactions remain. |
| `settings.context-compaction` | `product_ui_verified_remaining_acceptance` | product-engineering | V10-REQ-00504 | `19f2b1683` | R-0003 integrated via 19f2b1683; real UI verified for recent-conversation projection; remaining multi-conversation/correction/audit-receipt UI acceptance pending. |
| `settings.permissions` | `product_ui_workflow_verified_remaining_acceptance` | product-engineering | V10-REQ-00603, V10-REQ-00604, V10-REQ-00605, V10-REQ-00607, V10-REQ-00608 | `e908cba34` | Rebased onto platform main e3ffc57e5 (runtime 89/89); integrated Haven.Desktop Release build 0 errors. Authored HomeSettings CUI panel + V10GuardianService wired. Real UI verified on private Xvfb :98. Approval defaults is read-only projection; independent acceptance pending. |

## Defects

- **D-0001** `fixed` [critical] files.sharing — Files Details / V10 Sharing: 175px folder icon wasted width, close misaligned, recipient Wrap clipped user: and Revoke button sliced off. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0002** `fixed` [high] files.search — Files toolbar: Name A-Z sort dropdown border misaligned and List/Grid view toggles hid active view distinction. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0003** `verified` [critical] spaces.home — Open this Space and Space settings rendered stacked as unreadable smear; multi-child CUI If branches used a bare Panel. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `6808939b1`
- **D-0004** `verified` [high] shared.controls — Professional InputSurface matched workspace background, making ComboBoxes and search fields flat/transparent. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0005** `verified` [high] shared.scrollbars — Scrollbars rendered as chunky 12px opaque grey instead of compact translucent 6px. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0006** `fixed` [high] shared.theme — Accent aliases omitted Information/Link/Nub/AccentBorder tokens and DefaultTheme had broken ComboBoxItem pointerover and unreadable light error text. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0007** `escalated` [high] shared.tabs — Dark active tab pill is stark white and conflicts with dark chrome; test contract requires owner decision before change. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0008** `verified` [high] settings.tabs — Long tab title Theme and accent preferences clips mid-word without ellipsis. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0009** `verified` [high] apps.filters — Apps Filters menu shows Installed checked while header says ALL APPS. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0010** `escalated` [medium] shared.popups — Professional popup border is transparent, so dark popups rely only on shadow. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`
- **D-0011** `verified` [medium] apps.catalogue — Unimplemented app cards still show clickable open arrow and pin controls. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0012** `verified` [medium] models.picker — Choose model compact popover has orphaned Close row and low-contrast trigger. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0013** `verified` [medium] dashboard.models — Models for your device shows 0 GiB download for audio.cpp-gguf alongside about 1 GiB overhead. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0014** `verified` [medium] explore.home — Explore page leaves a ~600px blank gap and unbalanced composition. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0015** `verified` [medium] settings.local — Keep Models Loaded selected option has weak visual contrast. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0016** `verified` [low] settings.appearance — Light-mode slider thumb renders solid black. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0017** `fixed` [high] files.sharing — ALORA-FS-001: Details pane clips its content at the bottom edge with no visible scroll affordance, so the V10 access grants panel (recipient input, Grant viewer/editor, Revoke latest V10 grant) cannot be reached. On the main build at 1440x920, selecting Quarterly Report shows Details down to "Manage access" at the pane's lower boundary and the provider sharing header "Existing recipients shown" is cut in half; clicking "Manage access" produced no visible change in three attempts (steps 70-72). This blocks the entire grant/revoke workflow. Overlaps Gemini FIL-001 (recipient Wrap clipping / sliced Revoke button) but the unreachable-panel/scroll symptom at this window size is what blocks acceptance; do not duplicate the fix - verify against 6808939b1 during re-acceptance. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/platform-details-access-verification.md`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-details-before-width-fix.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-details-after-width-fix.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-grant-viewer-granted.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-revoke-latest.png`, `3e4f8d8ba`
- **D-0018** `not_reproduced` [high] files.sharing — ALORA-FS-002 (input routing, needs lead triage - possibly environment): keyboard text entry never reaches any CUI text input in the running main build on :99. Verified with the desktop_act type/key tools and with `xdotool type`/`xdotool key` against the focused window 0x200018 (name "9to1"): typing into the New folder "Folder or item name" field (after click and double-click), and into the Files search field, produced zero pixel change (step-050 vs step-051 vs step-053 diff over the field band = 0 changed pixels). Mouse clicks on the same window register normally. Because no text could be entered, the recipient field for V10 grants could not be exercised at all. Not covered by Gemini FIL-001/FIL-002 (layout fixes). If this reproduces outside the computer-use bridge it is a critical accessibility/keyboard defect for the sharing surface. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/platform-recipient-typed.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-grant-viewer-granted.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/platform-revoke-latest.png`, `56199493c`, `3e4f8d8ba`
- **D-0019** `verified` [high] shared.havenui.buttons — ACT-001: HavenAvaloniaThemeResolver mapped ButtonTextPrimary/TextOnAccent to neutral CuiButtonForegroundBrush and TextOnDanger to dark ink; fixed via contrast-guaranteed accent foreground tokens and luminance check. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0020** `verified` [high] shared.havenui.inputs — ACT-002: Haven.UI Input and Select defaulted to card SurfaceRaised with zero border and no chevron; fixed via SurfaceSecondary inset, 1px Border, 12px radius, and right-aligned chevron-down across all legacy Settings pages. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0021** `verified` [medium] settings.actions — ACT-003/ACT-005: Replaced raw socket Connection refused error with calm offline message, updated Plugins copy to Actions & Connectors (MIP), and grouped action buttons into compact horizontal rows. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0022** `verified` [low] settings.providers — PRV-001/PRV-002: Added internal padding to DulcheProvider JSON textarea and widened provider-models Select from 300px to 420px. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0023** `verified` [low] settings.theme-options — THM-OPT-001: Styled Create theme button with matching secondary bordered chrome. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0024** `verified` [high] shared.havenui.toggle — TGL-001: Unchecked Haven.UI Toggle defaulted to bright blue AccentSecondary with dark knob; fixed to neutral SurfaceSecondary + 1px Border with contrast-appropriate thumb. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0025** `verified` [high] settings.sandbox — SBX-001: CAKE ID account button overflowed outside 860px cards across legacy Settings pages and Save* buttons stretched full card width; constrained into MaxWidth=860 horizontal action rows. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0026** `verified` [high] shared.tabs.overflow — TAB-OVR-001: CuiHorizontalOverflowControls overlaid < and > arrows on top of Apps/Build tab titles; switched to 3-column Auto,*,Auto Grid with symmetric reserved overflow gutters. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0027** `verified` [high] data.toolbar — DAT-001: Data toolbar buttons rendered as 48px green oval blobs across 4 rows colliding with bottom status strip; unified through DataHavenScene.StyleToolbarButton (30px neutral 7px-radius buttons, opaque status bar). (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `1174bb27d`
- **D-0028** `fixed` [medium] apps.catalogue — APP-REG-001: Unimplemented apps (Voice & Vision, Frame, Motion, Terminal, Planner, Maps, Launcher, Collection) are registered with IsInstalled==true, appearing under INSTALLED APPS with enabled pin controls. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/screenshots/after/apps-installed-truthful-after.png`, `f90d20a22`
- **D-0029** `fixed` [low] settings.skills — SET-SKL-001: Settings Skills and Actions & Connectors render identical Sources / Repositories cards. (owner: deepseek)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/screenshots/after/settings-actions-sources-after.png`, `docs/development/v10.1/evidence/uiux-remediation/screenshots/after/settings-skills-sources-after.png`, `f90d20a22`
- **D-0030** `fixed` [medium] shared.tests.overflow — CuiHorizontalOverflowTests: 2 contract failures after Wave 1/5 (line 310 asserts old 12px default scrollbar vs verified 6px D-0005; line 153 measures BringIntoView before 34px overflow gutter reserves on ScrollChanged). (owner: deepseek)
  - evidence: `framework/CUI/Runtime/CuiHorizontalOverflowControls.cs`, `framework/CUI/Runtime/CuiContainerControl.cs`, `framework/CUI/Runtime/CuiLayoutProperties.cs`, `framework/CUI/Runtime.Tests/CuiHorizontalOverflowTests.cs`, `98/98 targeted CUI tests`
- **D-0031** `verified` [critical] shared.browse.errors — ERR-001: Native-app startup failure rendered 1,600px unstyled wall of nested AggregateException text with duplicate cleanup lines; fixed via recursive unwrap/dedup in BrowseChrome.NativeObservation and centered 560px card in BrowseNativeSurface. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0032** `verified` [high] mesh.devices — MSH-001: Mesh Devices and Work Mode stretched action buttons 1,520px wide, Refresh rendered chunky/tall, and multiline JSON box lacked top padding; fixed via ActionRow/38px Button defaults and canonical Input.Multiline padding. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0033** `verified` [medium] shared.havenui.inputs — INP-ML-001: Haven.UI Input defaulted to 0px vertical padding when Multiline=true; fixed canonically to 10px 14px. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0034** `verified` [low] shared.tabs — TAB-CASE-001: Fallback tab titles rendered lowercase authority slugs (spaces, mesh); added FormatAuthorityTitle. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0035** `verified` [medium] settings.status — SET-STAT-001: Scoped RefreshModelsAsync offline status banner to ActiveSection==models so non-Models tabs stay clean. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0036** `verified` [low] models.discover — MOD-001: Wrapped model availability label (e.g. Installation unverified) in a subtle bordered Panel2 pill badge. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0037** `verified` [low] build.landing — BLD-001: Changed Build Your projects + Search projects row to clean 1fr Auto grid; preserved locked #0020AF nav fill contract (CuiAtlasSurfaceRoleTests). (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0038** `verified` [low] games.library — GAM-001: Renamed duplicate inner Projects heading to Saved projects. (owner: gemini)
  - evidence: `docs/development/v10.1/evidence/uiux-remediation/UIUX-REGISTER.md`, `56199493c`
- **D-0039** `verified` [high] files.sharing — Files V10 Grant viewer/editor/revoke click threw InvalidOperationException on UI thread: InvokeCanonicalShareAsync awaited EnsureCanonicalSharingItemAsync with ConfigureAwait(false), so the continuation updated CUI/UI state off the UI thread. Removed ConfigureAwait(false) so the continuation stays on the Avalonia UI thread; rebuilt and real UI Grant viewer succeeded and created the canonical grant. (owner: product-engineering)
  - evidence: `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.md`, `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.json`, `docs/development/v10.1/evidence/product-haven-settings-permissions/files-v10-grant-viewer.png`, `08feebd82`
- **D-0040** `verified` [high] settings.permissions — Completed the V10 Guardian Settings permissions product page in the authored shared CUI: Grants table/detail, Narrow editor and preview, Revoke, Block caller, Review history and Approval defaults now render real canonical Guardian state. Verified on private Xvfb :98 (narrow replacement scopes read/use, revoked old grant, caller block access revocation, audit chain verified). (owner: product-engineering)
  - evidence: `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.md`, `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.json`, `08feebd82`
- **D-0041** `verified` [medium] files.sharing — Files Details V10 access summary is retained from the last grant/revoke action and not refreshed when the same item is re-selected after grants change in Settings (revoked/blocked grants remain listed until another grant action). (owner: product-engineering)
  - evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/product-acceptance-20261220.md`, `docs/development/v10.1/evidence/product-haven-files-sharing/product-files-canonical-search-guardian.png`
- **D-0042** `verified` [high] spaces.task-workspace — Fresh isolated profile cannot send a Spaces message / create a task: send fails with retained error 'Home has not verified this profile's current Space store ownership' (SPACE_POLICY_STORE_OWNERSHIP_UNAVAILABLE). Home/state.json only records home.local-store-ownership for ResourceKind files; no spaces receipt. Settings -> Permissions Spaces storage 'Inspect Spaces storage' did not visibly produce a snapshot/ownership options. Blocks R-0002 real task-workspace UI acceptance. (owner: platform-engineering)
  - evidence: `docs/development/v10.1/evidence/d0042-spaces-store-provisioning/platform-fix.md`, `docs/development/v10.1/evidence/d0042-spaces-store-provisioning/d0043-ui-thread-continuation.md`
- **D-0043** `verified` [high] spaces.task-workspace — After D-0042 fix 4a34104d4, opening Spaces in a brand-new isolated profile shows native startup error card 'Couldn't open Spaces: The original native app could not finish starting. Its owner is retained.' Earlier restored-tab path shows 'The calling thread cannot access this object because a different thread owns it.' Blocks R-0002 real task-workspace UI acceptance. (owner: platform-engineering)
  - evidence: `docs/development/v10.1/evidence/d0042-spaces-store-provisioning/d0043-ui-thread-continuation.md`

## Foundation and product integration requests

| ID | Kind | Status | Priority | Owner | Requester | Surface | Requirements | Dependencies | Commit | Worktree | Integration | Acceptance |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `R-0001` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | files.sharing | V10-ADD-019, V10-ADD-020, V10-ADD-038 | C-0001 | `b2698bd0a` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production c671cf2cc into main via merge b2698bd0a; merged Haven.Desktop build 0 errors; v10 verify 90/90 | partial: Files folder creation/persistence, Grant viewer, canonical search Guardian exact anchor, Settings review history/narrow/revoke/block verified; full Files canonical search/remaining acceptance pending |
| `R-0002` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | intel.review-workspaces | V10-REQ-00495, V10-REQ-00496, V10-REQ-00497, V10-REQ-00498, V10-REQ-00499, V10-REQ-00500, V10-REQ-00501 | C-0002 | `3d98d507d` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | D-0041 fix ffeba1f91 rebased onto a2060f057; integrated build 0 errors; ready for main integration. R-0002 source integrated at 6c6106a91. | blocked: after D-0042 fix 4a34104d4, fresh-profile Spaces native app still fails to start ('Its owner is retained' / thread error on restored tab) — D-0043; no task workspace reachable |
| `R-0003` | `product-integration-request` | `INTEGRATED` | medium | product-engineering | platform-engineering | settings.context-compaction | V10-REQ-00504 | C-0003 | `19f2b1683` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production 3d98d507d into main via merge 19f2b1683; product branch Haven.Desktop Release 0 errors and v10 verify 93/93; merged tree Haven.Desktop Release 0 errors and v10 verify 94/94 | product real UI verified: Settings -> AI -> Context compaction opened canonical policy for current conversation and saved Summary as future policy (policy-r2) while current cycle retained Cumulative; product evidence recorded; multi-conversation selection/correction/audit-receipt UI limitations remain |
| `R-0004` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | platform.contextual-agent | V10-REQ-00505 | C-0004 | `84ce3fddd` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production 22ad83ce6 into main via merge 84ce3fddd; merged Haven.Desktop Release 0 errors and v10 verify 95/95 | partial: Settings -> Local -> Contextual agents empty state real-UI verified; row activation/stop/close-host/capability/lease interaction pending a real registered contextual agent |
| `R-0005` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | browser.contextual-agent | V10-REQ-00506 | C-0005 | `202a65406` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production into v10.1-shared-foundations via merge 202a65406; clean detached product branch built (Haven.Desktop Release 0 errors) and verified 109/109; merged main Host build/verify 111/111 and Haven.Desktop Release 0 errors. | Product real-UI verified on private Xvfb :98 with fresh profile: explicit rounded tab (Example.com) and workspace (Browse workspace) pills with item-type icons, identity, distinct Details/Remove; Details showed captured revision/source/available target-only scope and permitted operations; separate Read page/Control current tab/Operate selected tabs choices toggled independently; navigation invalidation marked the tab stale, preserved the draft instruction and showed the fresh-target chooser and filter input. Contextual-option query narrowing, fresh-choice selection and denied/revoked access rendering are not interaction-verified in this run; foundation verified canonical filtering/denial. Independent acceptance pending. |
| `R-0006` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | haven.active-work | V10-REQ-00507 | C-0006 | `84ce3fddd` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production 22ad83ce6 into main via merge 84ce3fddd; merged Haven.Desktop Release 0 errors and v10 verify 95/95 | partial: Settings -> Local -> Active work empty state real-UI verified; active row/open/return/close/interruption interaction pending a canonical active-work item from Spaces task |
| `R-0007` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | build.section-ownership | V10-REQ-00508 | C-0007 | `0d72f6ea4` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production 9ca65f17a (R-0007 commit e5e7cb184 rebased on a2060f057) into main via merge 0d72f6ea4; committed product branch clean detached build 0 errors and v10 verify 93/93; merged tree Haven.Desktop Release 0 errors and v10 verify 93/93 | product runtime verification evidence: canonical platform.section-ownership.json audit s4.C.c valid=true issues=0 registeredItems=5; merged product declaration preserved |
| `R-0008` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | development.context | V10-REQ-00509 | C-0008 | `0e556daf2` | `/home/jacob/Documents/GitHub/9to1` | Final product branch rebased onto current platform main 1ddb611e3 with code commit cdc320c26 + evidence b3f622580 (adopts canonical R-0026 BindProductProjectAsync). Haven.Desktop Release build succeeded 0 errors on this candidate. Earlier merge b0450688f integrated product commit 86b5a37bb before canonical binding adoption; integrate cdc320c26/b3f622580 for the final R-0008 verification. | Real UI verified on private Xvfb :98 with brand-new disposable profile then reopened same profile: created real DevContextProj C# Console project, opened Program.cs/Development context. Context uses canonical product projectId eec92e4cc4dd492c9449f9ef4bacf452 equal to product ProjectId and productBindings entry (rootRef c496d1ae..., destination /tmp/opencode/haven-r0008b-home/Documents/9to1/Projects/DevContextProj, revisions 1/1); one project record and one product binding, no duplicate canonical project/access grant. Context pills/task header/existing instructions+configuration, proposed instruction review under same review/QueueEntryId (review-devctx-eec92e..., 1 proposed change). After process close + relaunch same profile: persisted JSON byte-identical, workspace restored project/file; re-submitting same context request reused the single context devctx-eec92e... and proposal-51ac1914eb5649bbaa75f52b5e981c90, preserving existing instructions/configuration. Limit: after relaunch panel opens on the opening form until Open context beside project is submitted again; only Code surface exercised. |
| `R-0009` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | development.review | V10-REQ-00510 | C-0009 | `7e4221282` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0010` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | development.design_inputs | V10-REQ-00511 | C-0010 | `e24f765c5` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0011` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | build.section-ownership | V10-REQ-00512 | C-0007 | `202a65406` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production into v10.1-shared-foundations via merge 202a65406; clean detached product branch built (Haven.Desktop Release 0 errors) and verified 109/109; merged main Host build/verify 111/111 and Haven.Desktop Release 0 errors. | Real UI boot on private Xvfb :98 with fresh profile (Settings -> Permissions) persisted canonical s4.C.d audit valid=true, issues=0, 7 registered items, no unregistered items/competing capabilities; Build s4.C.c checked valid first. Negative/unauthorised audits and competing invalidation remain foundation-verified. |
| `R-0012` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.organise-context | V10-REQ-00513 | C-0011 | `47359eca9` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0013` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.task-effects | V10-REQ-00514 | C-0012 | `0df02065d` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0014` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | intel.freefall-blitz | V10-REQ-02800, V10-REQ-02801, V10-REQ-02802, V10-REQ-02811 | C-0013 | `03879d7f1` | `/home/jacob/Documents/GitHub/9to1` | foundation/interface verified; product integration and platform-adapter qualification pending | pending |
| `R-0015` | `product-integration-request` | `READY_FOR_INTEGRATION` | high | product-engineering | platform-engineering | composer.scheduled-work | V10-REQ-00515 | C-0014 | `41afa7819` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Production Settings -> Local -> Scheduled work integrated over canonical IScheduledWorkService (R-0015/C-0014) plus Repeat detail. Final product commit 41afa7819 is rebased onto platform main efd057ba7; Haven.Desktop Release build succeeded 0 errors. Fresh-profile smoke on the final candidate confirmed Settings -> Local -> Scheduled work renders; full real interaction sequence was captured on the identical product diff at 70efd665d before the base rebase. | Real UI verified on private Xvfb :98 with fresh disposable profile /tmp/opencode/haven-r0015-home + profile and then reopened: registered repeat-r0015 (Watch build health, trigger repeat, every 5 minutes, Europe/London, local-device, next check 2026-12-21T11:30:00+00:00) through Settings -> Local -> Scheduled work. Record opened Configured inactive with 'waiting for scheduler acknowledgement' and Acknowledge enabled, Pause/Resume/Stop disabled, Repeat detail showing rectangular-loop icon and empty target/interval/work. Acknowledge changed state to Active and enabled Pause/Stop (audit scheduled_work.acknowledged). Save Repeat settings retained Build status / 5 minute(s) / Retry failed build. Pause showed Paused and no new checks (audit paused); Resume restored Active (audit resumed). Start schedule recorded next check now+5 minutes, Sleeping=true and registered scheduler/shared recovery message (audit repeat_started). Check now recorded 'Build green' with 'No action required' and updated next/last check, sleeping true, message 'A check receipt is not Goal completion' (audit repeat_checked). Second Check now recorded 'Build failed' with 'Retry failed build'; management Last outcome became Build failed; Repeat detail showed Active · 2 recorded checks and latest-first history: Build failed / Retry failed build / 11:57 AM then Build green / No action required / 11:44 AM beside short left rule glyph. Stop schedule changed state to Stopped, Sleeping false, Next check None, retained both checks and last outcome Build failed, disabled Start/Check now/Stop and management actions, and showed 'Stop schedule prevents later checks while retaining previous check history and observed results; completed checks are not Goal completion.' Audit has registered/acknowledged/paused/resumed/repeat_settings_saved/repeat_started/repeat_checked/repeat_stopped. Canonical platform.scheduled-work.json copied alongside. |
| `R-0016` | `product-integration-request` | `INTEGRATED` | high | product-engineering | platform-engineering | build.section-ownership | V10-REQ-00516, V10-REQ-00519 | C-0007 | `202a65406` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Merged product/v10.1-production into v10.1-shared-foundations via merge 202a65406; clean detached product branch built (Haven.Desktop Release 0 errors) and verified 109/109; merged main Host build/verify 111/111 and Haven.Desktop Release 0 errors. | Real UI boot on private Xvfb :98 with fresh profile (Settings -> Permissions) persisted canonical s4.C.e Create (7 registered items) and s4.C.f Work (10 registered items) audits valid=true, issues=0, no unregistered items/competing capabilities after checking Build s4.C.c and Organise s4.C.d valid. Negative/unauthorised and competing invalidation remain foundation-verified. |
| `R-0017` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.create-candidates | V10-REQ-00517, V10-REQ-00518 | C-0015 | `067974366` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0018` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.work-document-context | V10-REQ-00520 | C-0016 | `3e1544951` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0019` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.editable-outputs-review | V10-REQ-00521 | C-0017 | `7e7706a6a` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0020` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | composer.experiment-trials | V10-REQ-00522, V10-REQ-00523, V10-REQ-00524 | C-0018 | `f2f4fd6b7` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0021` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | manage.task-inventory | V10-REQ-00525, V10-REQ-00526 | C-0019 | `15beeeb03` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0022` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | dev.contextual-agent-reviewed-work | V10-REQ-00528, V10-REQ-00529, V10-REQ-00530, V10-REQ-00531 | C-0020 | `2a6fe7869` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0023` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | dev.organisation-composer-action-review | V10-REQ-00532, V10-REQ-00533 | C-0021 | `5fb0d59b5` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0024` | `foundation-request` | `READY_FOR_INTEGRATION` | medium | platform-engineering | product-engineering | browser.contextual-agent | V10-REQ-00506 | C-0005 | `d4584c7b8` | `/home/jacob/Documents/GitHub/9to1-worktrees/product-engineering` | Rebased onto platform main efd057ba7 as commit d4584c7b8 (branch head 41afa7819 also includes R-0015); Haven.Desktop Release build succeeded 0 errors; full real UI verification remains in the R-0024 evidence. | Real UI verified on private Xvfb :98 with fresh disposable profile /tmp/opencode/haven-r0024c-home + profile and controlled local fixture URLs only (127.0.0.1:8765 alpha/beta/gamma). Context agent opened with beta tab + Browse workspace pills and the new +/Attach button. + opened the attach panel with remaining explicit alpha-tab candidate; typed draft 'Review alpha fixture before navigating' synchronized through canonical UpdateDraftInstructionAsync; clicking the candidate appended the alpha tab via canonical AddTargetAsync while retaining existing pills, draft, and Read-only operation selection (3 pills, 'No more browser targets are available to attach.'). Navigating selected beta tab to gamma.html triggered canonical target_stale, preserved the unsent draft and displayed stale message/fresh chooser; stale Details shows Stale state, stale explanation, target-only available scope, Read the page selected and Control current tab / Operate selected tabs still unselected. Canonical intel.haven-browser-context.json confirms 3 targets, retained draft, stale beta tab, freshTargetRequested=true, readPage=true, controlCurrentTab=false, operateSelectedTabs=false; audit has opened/target_added/draft_instruction_updated/target_stale and no send. |
| `R-0025` | `product-integration-request` | `REQUESTED` | high | product-engineering | platform-engineering | intel.integration-management | V10-REQ-00534, V10-REQ-00535, V10-REQ-00536, V10-REQ-00537, V10-REQ-00538, V10-REQ-00539, V10-REQ-00540, V10-REQ-00541, V10-REQ-00542, V10-REQ-00543, V10-REQ-00544, V10-REQ-00545, V10-REQ-00546, V10-REQ-00547, V10-REQ-00548, V10-REQ-00549, V10-REQ-00550, V10-REQ-00551, V10-REQ-00552, V10-REQ-00553, V10-REQ-00554, V10-REQ-00555 | C-0022 | `5930ca131` | `/home/jacob/Documents/GitHub/9to1` | foundation verified; product UI integration pending | pending |
| `R-0026` | `foundation-request` | `IMPLEMENTED` | high | platform-engineering | product-engineering | development.context | V10-REQ-00509 | C-0008 | `b6c878166` | `-` | Foundation delivery b6c878166/3a2c04533 is consumed by product R-0008 in final product commits cdc320c26/b3f622580 (rebased on main 1ddb611e3). Real UI verified the canonical project identity is the existing product ProjectId; one productBinding and one context, idempotent reopen reuse, no duplicate canonical project or access grant. | pending |

### R-0001 — Files document sharing and canonical-search product acceptance

- Description: Platform slice 03f568cd6 is on v10.1-shared-foundations: V10FoundationService.EnsureItemAsync registers/updates canonical Files document/folder resources with provenance and search entries; canonical Files search admits Folder/Document/File/Note labels; FilesNativeBrowserSurface exposes the authored shared-CUI files-v10-access panel for file documents and ensures the canonical item before a direct Guardian grant. Functional verification: targeted Haven.Desktop.Tests 3/3, Haven.Desktop Release 0 errors, v10 verify 82/82. Product Engineering Lead owns production UI/visual acceptance and should confirm integration.
- Contract: `C-0001`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to confirm Files document sharing/canonical search integration, record actual UI inspection/acceptance, and report any product defects. ALORA is reserved for coursework and is not assigned acceptance.
- Evidence: `docs/development/v10.1/evidence/product-haven-files-sharing/product-acceptance-20261220.md`, `docs/development/v10.1/evidence/product-haven-files-sharing/product-files-canonical-search-guardian.png`, `docs/development/v10.1/evidence/product-haven-files-sharing/product-files-canonical-search-open-anchor.png`, `docs/development/v10.1/evidence/product-haven-settings-permissions/verification.md`
  - 2026-12-20T13:20:04Z `READY_FOR_INTEGRATION` by product-engineering: Product UI verification found and fixed D-0039 (Files V10 share action thread-affinity exception). Rebuilt product worktree: Grant viewer created real canonical Viewer grant and updated Files UI. Settings Guardian page now exercises grant review/narrow/revoke/block end-to-end. Please integrate 08feebd82 (and D-0039 fix) into main coherently.
  - 2026-12-20T13:27:26Z `READY_FOR_INTEGRATION` by product-engineering: Product branch rebased onto 9f53a2f82 as 37abf08b0 and integrated build succeeded. D-0039 Files V10 share UI-thread fix included. Please integrate 37abf08b0 into main coherently.
  - 2026-12-20T13:35:10Z `READY_FOR_INTEGRATION` by product-engineering: Canonical Files search and exact-anchor open also verified in the real UI on candidate 37abf08b0; grant creation works after D-0039 fix. D-0041 recorded for stale grant summary on re-selection.
  - 2026-12-20T13:42:19Z `READY_FOR_INTEGRATION` by product-engineering: Product branch rebased onto e3ffc57e5: e908cba34 (Settings Guardian) + ba6e4faed (Files acceptance evidence) + register commit. Integrated build 0 errors. Please integrate.
  - 2026-12-20T13:58:00Z `INTEGRATED` by platform-engineering: Platform Lead verified branch c671cf2cc: Haven.Desktop Release 0 errors on branch; v10 verify 89/89 on branch; merged tree build 0 errors and verify 90/90. Integrated.

### R-0002 — Integrate verified Action Log and Assumptions Bank foundations into product UI

- Description: Foundations V10-REQ-00495 through V10-REQ-00501 are runtime-verified in main (Assumptions Bank placement/filters; assumption cards/provenance; confirm/correct/dismiss; received/applied corrections; Action Log discovery/filters; event details/operation evidence; receipt/diff/source inspection). Product Engineering Lead should integrate these typed platform services into production shared CUI/9UI surfaces and report any missing foundation capability as a foundation request. No duplicate stores, permissions or app-specific substitutes.
- Contract: `C-0002`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to re-run fresh isolated profile acceptance on integrated main 0d72f6ea4 after Spaces new-empty ownership provisioning fix; then record real task-workspace Action Log/Assumptions Bank UI acceptance.
- Evidence: `docs/development/v10.1/evidence/product-v10-review-workspace/r0002-spaces-startup-blocker-2.md`, `docs/development/v10.1/evidence/product-v10-review-workspace/r0002-spaces-owner-retained.png`
  - 2026-12-20T14:26:01Z `INTEGRATED` by platform-engineering: Platform Lead verified branch 36c257b75: Haven.Desktop Release 0 errors; v10 verify 90/90. Merged tree 6c6106a91: build 0 errors; v10 verify 91/91. Includes canonical Action Log/Assumptions Bank CUI panels in task workspace and product adapter; acceptance remains pending Product Lead UI verification.
  - 2026-12-20T14:55:27Z `INTEGRATED` by product-engineering: D-0041 fixed and verified in real Files UI; D-0042 recorded for fresh-profile spaces store ownership blocking R-0002 task-workspace UI acceptance. R-0002 code remains integrated at 6c6106a91; cbfe5a4e2 includes D-0041 fix. Please integrate cbfe5a4e2 and investigate D-0042.
  - 2026-12-20T15:17:30Z `INTEGRATED` by product-engineering: D-0041 fix rebased onto a2060f057 as ffeba1f91; integrated build 0 errors. R-0002 UI acceptance remains blocked by D-0042.
  - 2026-12-20T15:32:11Z `INTEGRATED` by platform-engineering: D-0042 root cause fixed and integrated via 0d72f6ea4; fresh profile Spaces store ownership now provisioned before registry seed. R-0002 implementation remains integrated; real UI acceptance pending re-run.
  - 2026-12-20T15:51:59Z `INTEGRATED` by product-engineering: Re-ran fresh-profile R-0002 UI after platform D-0042 fix; Spaces still fails to start with D-0043. R-0002 remains integrated with UI acceptance blocked.

### R-0003 — Integrate context compaction controls and retained records into Settings

- Description: Foundation V10-REQ-00504 is runtime-verified in NineToOne.V10.Trust.ContextCompactionService: Settings layout header with conversation/policy revision; Cumulative(Default)/Summary/Disabled strategy draft rows, accent/tint selection and pending-change Save for next response; saving changes future policy while current cycle retains captured strategy; Active context & candidate rows with stale/missing audit explanation; Records retained in every strategy with check icons and retained-work/Review assumptions actions; shield-check note; correction invalidation and audit boundary rules. Product Engineering Lead should integrate into production Settings shared CUI/9UI and report any missing foundation capability as a request.
- Contract: `C-0003`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to acknowledge target Settings surface, confirm integration plan and record visual/end-to-end acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-settings-context-compaction/verification.md`, `docs/development/v10.1/evidence/product-settings-context-compaction/verification.json`
  - 2026-12-20T11:41:29Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T12:34:49Z `ACKNOWLEDGED` by product-engineering: Acknowledged. Context compaction product integration into Settings will consume V10-REQ-00504 foundations; no duplicate store.
  - 2026-12-20T15:43:25Z `READY_FOR_INTEGRATION` by product-engineering: R-0003 Settings Context compaction integration implemented and real-UI verified; rebased onto 01f0605f3 as 3d98d507d. Correction/audit-receipt controls remain for follow-up.
  - 2026-12-20T15:59:24Z `INTEGRATED` by platform-engineering: Integrated R-0003 Settings Context compaction product integration (V10ContextCompactionService, Settings destination/CUI panel, evidence). Product branch independently verified and merged tree verified. Marked INTEGRATED with product UI evidence; remaining product acceptance limitations noted in product verification.md.

### R-0004 — Integrate contextual-agent runtime lifecycle into product shell/contextual agent surfaces

- Description: Foundation V10-REQ-00505 runtime-verified in PlatformHost/rt.ContextualAgents: private runtime registration refused; installed registration with declared capabilities; activation only with Guardian-granted capabilities and acknowledged resource lease; stop releases lease; failed start names component/remedy, leaves no ready registration and preserves previous version/workspace; host close stops agents, releases resources and preserves durable work references without cancelling durable jobs. Product Engineering Lead should integrate into production contextual-agent/app shell UI and report any missing foundation capability as a request.
- Contract: `C-0004`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to acknowledge target shell/contextual-agent surfaces, register identity/worktree, plan integration and record product/native acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-settings-contextual-agents/verification.md`
  - 2026-12-20T12:18:26Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T12:34:49Z `ACKNOWLEDGED` by product-engineering: Acknowledged. Contextual-agent runtime lifecycle product integration into shell/contextual-agent surfaces will consume V10-REQ-00505 foundations; no duplicate provider.
  - 2026-12-20T16:45:00Z `READY_FOR_INTEGRATION` by product-engineering: R-0004 Settings Contextual agents page implemented over canonical IContextualAgentService; empty state verified in real UI. Rebased as 22ad83ce6 on e94a14ce3; build 0 errors.
  - 2026-12-20T16:45:22Z `INTEGRATED` by platform-engineering: Verified merged product branch; product empty-state verification evidence included. Marked INTEGRATED with partial UI evidence.

### R-0005 — Integrate Haven/browser contextual-agent context into shared composer UI

- Description: Foundation V10-REQ-00506 runtime-verified in rt.HavenBrowserContexts: shared canonical composer controls plus/Aa/emoji/permission-level/action-stack; explicit rounded context pills for tab/Group/workspace/artifact with item-type icon before title, actual item identity, distinct Remove/Details; opening details shows captured source/available scope; contextual option filtering; separate read page/control current tab/operate selected tabs choices; navigation invalidation marks target stale and requests fresh target while preserving instruction; revoked/unauthorised access denied neutrally without leaking source. Product Engineering Lead should integrate in production Haven/browser shared CUI composer and report missing foundation capabilities as requests.
- Contract: `C-0005`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to acknowledge target Haven/browser surfaces, register identity/worktree, plan integration and record product/native acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-browser-contextual-agent/verification.md`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-composer.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-operations.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-stale-fresh.png`
  - 2026-12-20T13:42:48Z `ACKNOWLEDGED` by product-engineering: Acknowledged on product branch rebased to e3ffc57e5. Target surfaces and integration plan will be recorded; completing R-0002/3/4 first in priority order.
  - 2026-12-20T20:38:02Z `READY_FOR_INTEGRATION` by product-engineering: R-0005 integrated in production BrowseNativeWorkspace CUI + shared ChatComposerCuiView; canonical service wrapper and host. Rebased 2dd0940dc on 30e1cf6a1; build 0 errors; real UI evidence recorded. Missing AddTargetAsync/draft update filed as R-0008.
  - 2026-12-20T20:39:21Z `READY_FOR_INTEGRATION` by product-engineering: Correction: the missing canonical AddTargetAsync/draft-update capability is filed as R-0024 (not R-0008).
  - 2026-12-20T21:14:51Z `READY_FOR_INTEGRATION` by product-engineering: Rebased R-0005 (2b47b53a5) onto current main 7b901b7ef with build 0 errors; evidence unchanged.
  - 2026-12-20T22:27:14Z `INTEGRATED` by platform-engineering: Platform integrated R-0005 product commit 2b47b53a5 with the merged main; canonical foundation filtering/denial and merged runtime are verified, while independent native UI acceptance for contextual-option narrowing/fresh-choice selection/revoked rendering remains pending.

### R-0006 — Integrate Haven active-work continuation and interruption UI

- Description: Foundation V10-REQ-00507 runtime-verified in rt.HavenActiveWork: active-work items with task icon/title, labelled state badge and smaller latest-activity line; open restores existing workspace/selected page/draft/pending decisions with same task title/state and recognisable return destination; return-to-app and close-view preserve recorded execution policy; unavailable selected machine/model/provider shows interruption while preserving saved progress, restores only when all selected resources return, and foreign/unknown work is neutral not-found. Product Engineering Lead should integrate in production Haven active-work/shared CUI surfaces and report missing foundation capabilities as requests.
- Contract: `C-0006`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to acknowledge target Haven active-work surfaces, plan integration and record product/native acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-settings-active-work/verification.md`
  - 2026-12-20T12:58:00Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T13:42:48Z `ACKNOWLEDGED` by product-engineering: Acknowledged on product branch rebased to e3ffc57e5. Target surfaces and integration plan will be recorded; completing R-0002/3/4 first in priority order.
  - 2026-12-20T16:23:15Z `READY_FOR_INTEGRATION` by product-engineering: R-0006 Settings Local Active work page implemented via canonical IHavenActiveWorkService; empty state real-UI verified; active-item interactions pending a real active task workspace. D-0043 is fixed in main 4a7705e25.
  - 2026-12-20T16:45:00Z `READY_FOR_INTEGRATION` by product-engineering: R-0006 rebased as 2e7a3a152 on e94a14ce3; build 0 errors.
  - 2026-12-20T16:45:22Z `INTEGRATED` by platform-engineering: Verified merged product branch; product empty-state verification evidence included. Marked INTEGRATED with partial UI evidence; D-0042/D-0043 verified so active-work item can be re-verified after model-route issue settles.

### R-0007 — Declare and verify Build section product/experience/capability ownership

- Description: Foundation V10-REQ-00508 runtime-verified in rt.SectionOwnership: register existing product/experience/capability/authority owners; audit section declarations requiring every named item to have existing registered owner and no unregistered competing capability or authority; capability owners from canonical ownership registry; conflicting/missing/mismatched owners and capability-as-owner refused; audit results persisted/inspectable; registration/audit permission checked. Product Engineering Lead should provide the Build section ownership declaration/integration and report any missing foundation owner/capability as a request.
- Contract: `C-0007`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to acknowledge Build section ownership declaration/integration, register relevant product/experience/capability/authority owners, and report missing foundation capabilities.
- Evidence: `docs/development/v10.1/evidence/product-build-section-ownership/platform.section-ownership.json`, `docs/development/v10.1/evidence/product-build-section-ownership/verification.md`
  - 2026-12-20T13:14:03Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T13:42:48Z `ACKNOWLEDGED` by product-engineering: Acknowledged on product branch rebased to e3ffc57e5. Target surfaces and integration plan will be recorded; completing R-0002/3/4 first in priority order.
  - 2026-12-20T15:12:52Z `READY_FOR_INTEGRATION` by product-engineering: Build section declaration implemented in BuildSectionOwnershipService and applied on first product V10 runtime boot; canonical audit valid and persisted. Ready for platform integration.
  - 2026-12-20T15:17:30Z `READY_FOR_INTEGRATION` by product-engineering: Rebased R-0007 declaration onto a2060f057 as e5e7cb184; integrated build 0 errors. Ready for platform integration.
  - 2026-12-20T15:32:11Z `INTEGRATED` by platform-engineering: Integrated BuildSectionOwnershipService product declaration; verified merged tree build 0 errors and runtime verify 93/93. Product runtime persisted canonical Build section audit valid. Marked INTEGRATED.

### R-0008 — Integrate development context conversation into Code/Sites/Stacks/Build surfaces

- Description: Foundation V10-REQ-00509 runtime-verified in rt.DevelopmentContexts: Code, Sites, Stacks and Build start open a conversation beside the active project; context pills identify selected files, specification and current project revision with stable identities; task header shows requested change/completion conditions; agent uses existing project instructions/configuration; proposed instruction/configuration changes remain proposed in the same review queue as affected work; foreign/unknown contexts are neutral not-found. Product Engineering Lead should integrate into production development surfaces and report missing foundation capabilities as requests.
- Contract: `C-0008`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product acceptance for Sites/Stacks/Build landing surfaces and restored-workspace auto-opening remain with Product Lead; canonical binding/reopen integration is complete on main.
- Evidence: `docs/development/v10.1/evidence/product-development-context/verification.md`, `docs/development/v10.1/evidence/product-development-context/dev.projects.canonical-binding.json`, `docs/development/v10.1/evidence/product-development-context/dev.development-context.canonical-binding.json`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-pills-task-header.png`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-review.png`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-reopen-project.png`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-reopen-review.png`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-final-reopen-review.png`
  - 2026-12-21T07:49:44Z `READY_FOR_INTEGRATION` by product-engineering: R-0008 integrated into production DeveloperWorkbench CUI as Development context panel over canonical IDevelopmentContextService; real UI context pills/task header/review queue verified and persisted. Rebased 91bab82bc on 99029a1d9; build 0 errors. Missing idempotent product-project binding filed as R-0026.
  - 2026-12-21T07:57:46Z `READY_FOR_INTEGRATION` by product-engineering: Rebased R-0008 (6cabaadc1, evidence correction efbc2ec2e) onto main 382222e00 and rebuilt Haven.Desktop Release: 0 errors.
  - 2026-12-21T08:08:12Z `INTEGRATED` by platform-engineering: Platform integrated R-0008 product branch; canonical binding follow-up remains for Product Lead.
  - 2026-12-21T08:42:51Z `READY_FOR_INTEGRATION` by product-engineering: Integrated canonical product-project binding into R-0008. Real reopen on same disposable profile reuses same project/context/review identity and preserves existing instructions/configuration/proposal; final product commits cdc320c26/b3f622580 await main integration.
  - 2026-12-21T08:56:58Z `INTEGRATED` by platform-engineering: Platform merged final product commits cdc320c26 (canonical BindProductProjectAsync consumption) and b3f622580 (canonical binding + reopen UI verification) into main as merge 0e556daf2 after clean detached product worktree verification (111/111; Haven.Desktop Release 0 errors). Merged main rebuilt/verified 111/111 and Haven.Desktop Release 0 errors. Product acceptance remains with Product Lead for Sites/Stacks/Build landing and the noted restored-workspace panel-open limit.

### R-0009 — Integrate development review changes/verification workspace UI

- Description: Foundation V10-REQ-00510 runtime-verified in rt.DevelopmentReviews: changed file list with selected diff beside conversation; Open file navigates to affected location; run/test controls expose actual output in project terminal/preview; separate proposed/saved/commit/deployed states; conflicting contributions open conflict review before replacement with explicit resolution; result summary links relevant checks or identifies checks that could not run; persisted review state and neutral foreign/unknown boundaries. Product Engineering Lead should integrate into production development workspace/shared CUI and report missing foundation capabilities as requests.
- Contract: `C-0009`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to acknowledge target development review surfaces (after rebase onto current main), plan integration and record product/native acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T13:49:36Z `REQUESTED` by platform-engineering: created

### R-0010 — Integrate development design inputs/design view UI

- Description: Foundation V10-REQ-00511 runtime-verified in rt.DevelopmentDesignInputs: Visual Planning selected interface proposal available from task design view; In-Depth Plan complete specification beside implementation plan; Ping Pong user-supplied design/scaffold retained as identified source; accepted designs record revision/requirements; implementation changes departing from accepted design identify affected requirement and unresolved decision and block dependent work until decision resolution; persisted inputs and neutral foreign/unknown boundaries. Product Engineering Lead should integrate into production development/Build task design view and report missing foundation capabilities.
- Contract: `C-0010`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase product branch onto current main 6c6106a91, plan design-view UI integration and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T14:26:00Z `REQUESTED` by platform-engineering: created

### R-0011 — Declare and verify Organise section product/experience/capability ownership

- Description: Foundation V10-REQ-00512 runtime-verified via rt.SectionOwnership (C-0007): Organise section named products (Files, Connect, Planner, Automations), experience (task activity), capability and authority resolve to existing registered owners; competing capabilities checked; unregistered competing capability/authority invalidates section; valid/invalid audits persist and are inspectable; unknown/empty/unauthorised refused. Product Engineering Lead should declare the Organise section's named items/owners in product integration and report any missing foundation capabilities.
- Contract: `C-0007`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to declare Organise section product/experience/capability/authority ownership, integrate with product/Build declaration from R-0007 and record acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-organise-section-ownership/verification.md`, `docs/development/v10.1/evidence/product-organise-section-ownership/platform.section-ownership.json`, `docs/development/v10.1/evidence/product-organise-section-ownership/runtime-boot-permissions.png`
  - 2026-12-20T14:33:01Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T21:14:52Z `READY_FOR_INTEGRATION` by product-engineering: R-0011 Organise declaration audited on runtime boot after Build declaration. Rebased 8931581a4 on 7b901b7ef; build 0 errors; persisted JSON evidence recorded.
  - 2026-12-20T22:27:14Z `INTEGRATED` by platform-engineering: Platform integrated Organise section ownership declaration commit 8931581a4; product declaration, rebased branch and real UI boot evidence are preserved in merged main.

### R-0012 — Integrate Organise embedded conversation items/proposed changes UI

- Description: Foundation V10-REQ-00513 runtime-verified in rt.OrganiseContexts: Files, Connect, Planner and Automations attach selected account/items to embedded conversations; proposed move/rename shows original and destination; calendar change shows date/time/timezone; message action opens editable draft with recipients; selecting a search result opens actual item and retains source identity; neutral unavailable/foreign boundaries. Product Engineering Lead should integrate into production Files/Connect/Planner/Automations embedded conversation UI and report missing foundation capabilities.
- Contract: `C-0011`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase product branch onto current main 47359eca9, plan embedded-conversation item/change UI integration and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T14:57:52Z `REQUESTED` by platform-engineering: created

### R-0013 — Integrate task effect activity list confirmation/reconciliation UI

- Description: Foundation V10-REQ-00514 runtime-verified in rt.TaskEffects: task activity list shows awaiting-action/completed/failed; move/event update/authorised send complete only after owning-service confirmation with current item/receipt; uncertain response shows reconciliation in progress before retry and retry only after reconciliation; completed entry opens current item/receipt with undo/reversal only where owning service supports it; failed items remain available for correction without repeating completed items. Product Engineering Lead should integrate into production task activity list UI and report missing foundation capabilities.
- Contract: `C-0012`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase product branch onto current main 0df02065d, integrate task activity list confirmation/reconciliation/correction UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T15:50:44Z `REQUESTED` by platform-engineering: created

### R-0014 — Integrate Blitz/Freefall adapter into production computer-use UI

- Description: Existing Freefall implementation located/inspected/integrated through canonical Blitz interfaces: pinned donor source at 9to1 OS/platform/Source/Freefall, IFreefallBlitzAdapter command grammar bridge, consequential review/approval, partial/unsupported refusal, Guardian permission at dispatch and canonical Blitz receipts. Product Engineering Lead should consume rt.Blitz/rt.FreefallBlitz for production Blitz/computer-use UI and platform adapter qualification; report missing foundation capabilities.
- Contract: `C-0013`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main 03879d7f1, plan Blitz UI/platform-adapter integration (Linux X11/Wayland, Windows, macOS qualification per V10-ADD-047), and record native UI/runtime acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/freefall-existing-implementation/inspection.md`, `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T16:38:35Z `REQUESTED` by platform-engineering: created

### R-0015 — Integrate scheduled work management records UI

- Description: Foundation V10-REQ-00515 runtime-verified in rt.ScheduledWork: schedule/Repeat management record fields, configured inactive until acknowledged, Pause/Resume/Stop with retained results/last outcome, validation/foreign boundaries. Product Engineering Lead should integrate into production Automations/Settings scheduled work UI and record acceptance evidence.
- Contract: `C-0014`
- Branch: `product/v10.1-production`
- Outstanding: Platform to integrate final product commit 41afa7819 onto current main efd057ba7. Limits recorded: no canonical list operation, so reopening Settings requires entering the existing work ID and Open schedule to reload the same record; CUI Repeat row template for individual check rows rendered no row text, so history is currently a canonical latest-first text block with short rule glyph and timestamp shares muted 12px style; zero-interval/timezone/canonical validation and stopped-check refusal remain foundation-verified/canonical error displayed.
- Evidence: `docs/development/v10.1/evidence/product-settings-scheduled-work/verification.md`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-form.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-configured-inactive.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-active.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-repeat-saved.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-paused.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-repeat-started.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-repeat-checked.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-repeat-history.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-stopped.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/scheduled-work-final-settings.png`, `docs/development/v10.1/evidence/product-settings-scheduled-work/platform.scheduled-work.json`
  - 2026-12-20T16:54:20Z `REQUESTED` by platform-engineering: created
  - 2026-12-21T10:48:35Z `ACKNOWLEDGED` by product-engineering: Product-engineering claims R-0015 for production Settings scheduled-work/Repeat management UI over canonical IScheduledWorkService; will verify real UI records, configured-inactive state, Pause/Resume/Stop retention and Repeat controls on a disposable profile.
  - 2026-12-21T12:41:38Z `READY_FOR_INTEGRATION` by product-engineering: R-0015 product integration complete and real-UI verified over canonical IScheduledWorkService: register/open, configured-inactive -> Acknowledge active, Pause/Resume, Stop retaining history, Repeat Save/Start/Check now/Stop with canonical latest-first check receipts and Sleeping/next-check state. Ready for main integration.

### R-0016 — Declare and verify Create/Work section product/experience/capability ownership

- Description: Foundation V10-REQ-00516 and V10-REQ-00519 runtime-verified via canonical rt.SectionOwnership (C-0007): Create section names Frame/Wave/Motion/Sculpt products and candidate experience/capability/authority; Work section names Write/Present/Boards/Canvas/Flow/Decks/Forms products and selected-content experience/capability/authority; all resolve to existing registered owners and no unregistered competing capability/authority. Product Lead should declare Create/Work ownership alongside Build/Organise and record acceptance evidence.
- Contract: `C-0007`
- Branch: `product/v10.1-production`
- Outstanding: Product Lead to declare Create and Work section product/experience/capability/authority ownership, integrate with R-0007/R-0011, and record acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/product-create-work-section-ownership/verification.md`, `docs/development/v10.1/evidence/product-create-work-section-ownership/platform.section-ownership.json`, `docs/development/v10.1/evidence/product-create-work-section-ownership/runtime-boot-permissions.png`
  - 2026-12-20T17:02:57Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T21:14:52Z `READY_FOR_INTEGRATION` by product-engineering: R-0016 Create and Work declarations audited on runtime boot after Build/Organise. Rebased 8931581a4 on 7b901b7ef; build 0 errors; persisted JSON evidence recorded.
  - 2026-12-20T22:27:14Z `INTEGRATED` by platform-engineering: Platform integrated Create/Work section ownership declaration commit 8931581a4; product declaration, rebased branch and real UI boot evidence are preserved in merged main.

### R-0017 — Integrate Create brief/candidates/save/export UI

- Description: Foundation V10-REQ-00517/00518 runtime-verified in rt.CreateWorkspace: brief beside selected asset/timeline for Frame/Wave/Motion/Sculpt; candidate previews/playback/version labels/Compare/Select/Refine; inspect vs current; exact project revision/review Save/Apply; native/flattened output format; export destination/settings separation; retained failures and incomplete partial render labels. Product Engineering Lead should integrate into production Create apps and record acceptance evidence.
- Contract: `C-0015`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate Create brief/candidate UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T17:27:32Z `REQUESTED` by platform-engineering: created

### R-0018 — Integrate Work selected document content in editors and Spaces

- Description: Foundation V10-REQ-00520 runtime-verified in rt.WorkDocumentContexts: Write/Present/Boards/Canvas/Flow/Decks/Forms agent beside active item with document and selected content pills; proposed edit in editor/difference view preserving surrounding content/formatting; inspect original location and continue same conversation in Spaces. Product Engineering Lead should integrate into production Work editors/conversation surfaces and record acceptance evidence.
- Contract: `C-0016`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate Work selected-document-content UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T17:42:09Z `REQUESTED` by platform-engineering: created

### R-0019 — Integrate editable output cards, evidence links and multi-item change review

- Description: Foundation V10-REQ-00521 runtime-verified in rt.EditableOutputs: requested editable result opens in its native app with sections, objects and relationships intact; output card distinguishes saved native item from preview, exported file and shared version; source-backed claims link to source; calculations and layout checks link evidence or show outstanding limitation; multi-item task lists related items separately and keeps completed changes available if another fails. Product Engineering Lead should integrate into production output cards/review surfaces and record native UI acceptance evidence.
- Contract: `C-0017`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate editable outputs/review UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T18:04:00Z `REQUESTED` by platform-engineering: created

### R-0020 — Integrate Experiment trial records, comparison and result selection

- Description: Foundation V10-REQ-00522/00523/00524 runtime-verified in rt.Experiments: AI Studio and other experimental surfaces open trial records with question, selected inputs, effective model/settings, baseline and labelled measurements; starting another trial creates a distinct record while retaining previous; comparison shows configuration/result differences with estimated measurements labelled and failed runs retain available evidence; selecting a candidate shows version/destination alongside retained evidence and limitations; applying shows destination acknowledgement/failure; model-training candidates use Train evaluation/qualification/promotion/rollback and an experiment result alone cannot replace the serving model. Product Engineering Lead should integrate into production Experiment/AI Studio surfaces and record native UI acceptance evidence.
- Contract: `C-0018`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate Experiment/AI Studio trial/comparison/result-selection UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T18:29:15Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T22:16:33Z `REQUESTED` by platform-engineering: Normalise requirement identifiers into separate register entries.

### R-0021 — Integrate Manage task inventory and Spaces workbench

- Description: Foundation V10-REQ-00525/00526 runtime-verified in rt.TaskInventory: owner-scoped task list rows show title, objective summary, responsible agent, current state, execution location and latest activity; search and state filters narrow read-only without changing tasks; opening a row restores the same Spaces workbench with Goal, Plan, questions, history, checkpoints and outputs; scheduled work shows its next check. Product Engineering Lead should integrate into production Manage task list and Spaces workbench surfaces and record native UI acceptance evidence. V10-REQ-00527 remains verified by trust.inspect-control-work.
- Contract: `C-0019`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate Manage task inventory/Spaces workbench UI and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T18:46:57Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T22:16:34Z `REQUESTED` by platform-engineering: Normalise requirement identifiers into separate register entries.

### R-0022 — Integrate contextual Agent placement, context targets and review boundaries

- Description: Foundation V10-REQ-00528/00529/00530/00531 runtime-verified: Code/Sites/Stacks/Build start use the single shared contextual-agent entry at default approved bottom position with sparkles-left/prompt-middle and shared permission-level/action controls/Conversation Options; conversation beside active work; context identifies project, selected source file and page/component/range/scene-object/machine/model; requested change/completion conditions remain on same task; Open in Spaces expands existing conversation retaining source link; Data exact-action approval and Stacks root/Freeze boundaries remain enforced despite general write authority; design/spec/scaffold inputs use shared Agent surfaces. Product Engineering Lead should integrate into production editor/Agent surfaces and record native UI acceptance evidence.
- Contract: `C-0020`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate shared contextual Agent placement/context targets/write boundaries/design surfaces and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T19:21:26Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T22:16:34Z `REQUESTED` by platform-engineering: Normalise requirement identifiers into separate register entries.

### R-0023 — Integrate Organisation composer binding and ACT-01 action review

- Description: Foundation V10-REQ-00532/00533 runtime-verified: Files/Planner/Connect/Maps/Collection place the compact contextual entry at bottom naming current scope/purpose/access/Voice; expansion preserves scoped references and unsent draft on the same task without launching another; ACT-01 covers real file moves/event changes/message submissions/automation activations/device actions with read-only drafting only, shared policy reuse without redundant approval, exact external approvals and canonical OperationRuntime dispatch receipts. Product Engineering Lead should integrate into production Organise composer and ACT-01 action review surfaces, wire real owning-service handlers and record native UI acceptance evidence.
- Contract: `C-0021`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate Organisation composer binding and ACT-01 review/write-boundary UI, wire real owning-service handlers and record native UI acceptance evidence.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T20:08:58Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T22:16:34Z `REQUESTED` by platform-engineering: Normalise requirement identifiers into separate register entries.

### R-0024 — IHavenBrowserContextService: add explicit AddTargetAsync and draft instruction update

- Description: Haven/browser contextual-agent product integration in the shared CUI composer exposes RemoveTarget, Details, operation choices, stale recovery, fresh-target filtering and neutral denied rendering. The canonical service can only supply targets at StartAsync and RefreshTargetAsync replaces an existing pill. Product must therefore withhold the composer +/Attach control (HasAdd=false) rather than showing a dead control. Platform foundation should add a canonical AddTargetAsync(contextId, target) that appends an explicit tab/Group/workspace/artifact pill with the same validation/identity/access semantics, plus a canonical draft-instruction update so a typed shared-composer draft remains the preserved instruction. No product-side substitute or duplicate context store was created.
- Contract: `C-0023`
- Branch: `product/v10.1-production`
- Outstanding: Platform to integrate final product commit 95e0787ea onto main db887d3b5. Limits recorded: private runtime lacks Firefox/Gecko and Chromium failed to start, so tab identity/address metadata and local fixture URLs were used without DOM text capture; owner-profile cannot exercise resource-scoped denied source access, while unselected Control/Operate capabilities remained false in canonical state and unselected in Details.
- Evidence: `docs/development/v10.1/evidence/product-browser-contextual-agent/verification.md`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-attach-open.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-target-added.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-draft-navigation-stale.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-stale-details-operations.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/contextual-agent-final-stale-details.png`, `docs/development/v10.1/evidence/product-browser-contextual-agent/intel.haven-browser-context.json`, `docs/development/v10.1/evidence/product-browser-contextual-agent/intel.haven-browser-context.final.json`
  - 2026-12-20T20:38:02Z `REQUESTED` by product-engineering: created
  - 2026-12-21T07:46:47Z `IMPLEMENTED` by platform-engineering: Foundation delivers the canonical methods requested in R-0024; product integration/native acceptance remains with Product Lead.
  - 2026-12-21T08:58:09Z `ACKNOWLEDGED` by product-engineering: Product-engineering claims R-0024 for integration in the existing browser contextual-agent shared composer over canonical AddTargetAsync and UpdateDraftInstructionAsync; will verify target addition, unsent draft retention across navigation and neutral denied rendering on a disposable profile.
  - 2026-12-21T10:05:31Z `READY_FOR_INTEGRATION` by product-engineering: R-0024 product integration complete and real-UI verified: expose shared-composer +/Attach target addition over canonical AddTargetAsync and typed draft coalesced through UpdateDraftInstructionAsync; draft retained across target addition and navigation stale; Read-only operation selection stayed intact with Control/Operate unselected. Ready for main integration and Foundations notification.
  - 2026-12-21T12:42:52Z `READY_FOR_INTEGRATION` by product-engineering: R-0024 rebased after R-0015 work; same product change and evidence, now commit d4584c7b8 on main efd057ba7. Awaiting main integration.

### R-0025 — Integrate shared integration management: packages, Controls and MCP connectors

- Description: Foundation V10-REQ-00534 through V10-REQ-00555 runtime-verified across rt.Integrations, rt.IntegrationControls and rt.McpConnectors: unified discovery and package registry/manifest/lifecycle/updates/rollback/quarantine/assignment; Attach Actions/Skills/Controls rows, query-only pilling and management sidebar; Controls catalogue/presets/prerequisites/incompatibilities/readiness/mobile persistence; MCP server registry/config form/connection states/event history/capability snapshots/reconnect without side-effect replay, second authority or access grant. Product Engineering Lead should integrate these production surfaces and record native UI acceptance evidence.
- Contract: `C-0022`
- Branch: `v10.1-shared-foundations`
- Outstanding: Product Lead to rebase onto current main, integrate production integration-management/Attach/Controls/MCP UI surfaces and record native UI acceptance evidence across all 22 requirements.
- Evidence: `docs/development/v10.1/evidence/runtime-verification.json`
  - 2026-12-20T22:12:57Z `REQUESTED` by platform-engineering: created
  - 2026-12-20T22:16:34Z `REQUESTED` by platform-engineering: Normalise requirement identifiers into separate register entries.
  - 2026-12-20T22:16:34Z `REQUESTED` by platform-engineering: Correct wording; requirement identifiers and contract link retained.

### R-0026 — DevelopmentContexts: bind an existing product Dev project identity without a duplicate canonical Project

- Description: R-0008 product integration starts the canonical development context from the real active Build project in the production Dev workbench. Canonical IDevelopmentContextService.StartAsync accepts only a ProjectId that already exists in rt.Projects; the existing product DeveloperProject identity has no idempotent registration/binding path. Product currently registers a canonical Project record from the actual project name/type/destination/environment/targets before the first context start, so the context ProjectId is a separate canonical project-<guid> rather than the product workspace Guid. Add an idempotent canonical registration/resolve operation for an existing product project reference (workspace id/revision, project id/revision, root/destination) or accept a verified project reference directly in Start/Inspect, without creating duplicate project records or granting access. Include neutral refusal for stale/foreign project references.
- Contract: `C-0024`
- Outstanding: Product adoption is complete and verified in product commits cdc320c26/b3f622580; platform to integrate those final product commits onto main and close R-0026.
- Evidence: `docs/development/v10.1/evidence/product-development-context/verification.md`, `docs/development/v10.1/evidence/product-development-context/dev.projects.canonical-binding.json`, `docs/development/v10.1/evidence/product-development-context/dev.development-context.canonical-binding.json`, `docs/development/v10.1/evidence/product-development-context/development-context-binding-final-reopen-review.png`
  - 2026-12-21T07:46:47Z `REQUESTED` by product-engineering: created
  - 2026-12-21T08:01:03Z `IMPLEMENTED` by platform-engineering: Foundation delivers the canonical existing-project binding requested in R-0026; product replacement of pre-context registration and acceptance remains with Product Lead.
  - 2026-12-21T08:43:18Z `IMPLEMENTED` by product-engineering: Product consumed BindProductProjectAsync in R-0008 and verified real reopen/reuse of the same project/context/review identity on a disposable desktop profile. R-0008 is READY_FOR_INTEGRATION with final product commits cdc320c26/b3f622580.

## Interface proposals and agreed contracts

| ID | Kind | Status | Owner | Provider | Consumers | Request | Breaking | Commit |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `C-0001` | `agreed-contract` | `VERIFIED` | platform-engineering | platform-engineering | product-engineering | R-0001 | no | `03f568cd6` |
| `C-0002` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0002 | no | `3a8c42469` |
| `C-0003` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0003 | no | `33de8e0e0` |
| `C-0004` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0004 | no | `f15e8c5da` |
| `C-0005` | `interface-proposal` | `INTEGRATED` | platform-engineering | platform-engineering | product-engineering | R-0005 | no | `202a65406` |
| `C-0006` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0006 | no | `3538c8b18` |
| `C-0007` | `interface-proposal` | `INTEGRATED` | platform-engineering | platform-engineering | product-engineering | R-0007 | no | `202a65406` |
| `C-0008` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0008 | no | `9d3fbbe17` |
| `C-0009` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0009 | no | `7e4221282` |
| `C-0010` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0010 | no | `e24f765c5` |
| `C-0011` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0012 | no | `47359eca9` |
| `C-0012` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0013 | no | `0df02065d` |
| `C-0013` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0014 | no | `03879d7f1` |
| `C-0014` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0015 | no | `4c0ad96cb` |
| `C-0015` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0017 | no | `067974366` |
| `C-0016` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0018 | no | `3e1544951` |
| `C-0017` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0019 | no | `7e7706a6a` |
| `C-0018` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0020 | no | `f2f4fd6b7` |
| `C-0019` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0021 | no | `15beeeb03` |
| `C-0020` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0022 | no | `2a6fe7869` |
| `C-0021` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0023 | no | `5fb0d59b5` |
| `C-0022` | `interface-proposal` | `CONTRACT_READY` | platform-engineering | platform-engineering | product-engineering | R-0025 | no | `5930ca131` |
| `C-0023` | `agreed-contract` | `IMPLEMENTED` | platform-engineering | platform-engineering | product-engineering | R-0024 | no | `43ed19389` |
| `C-0024` | `agreed-contract` | `IMPLEMENTED` | platform-engineering | platform-engineering | product-engineering | R-0026 | no | `b6c878166` |

### C-0001 — Files canonical sharing and search integration

- Summary: Canonical platform interface for per-item Files V10 sharing and search; implemented and functionally verified on main branch.
- Interface: IFilesCanonicalSharing.EnsureItemAsync(Guid itemId, string name, Guid? parentId, Guid storeId, string kind, CancellationToken) plus V10FoundationService.SearchAsync/ResolveAnchorAsync.ResolveAsync.GrantAsync.RevokeAsync; shared-CUI files-v10-access panel consumes the interface.
- Verification: `v10 verify 82/82`, `dotnet test Files document sharing 3/3`, `docs/development/v10.1/evidence/product-haven-files-sharing/file-document-sharing-verification.md`

### C-0002 — Action Log and Assumptions Bank review-workspace product integration

- Summary: Platform foundation views for Action Log and Assumptions Bank are verified at runtime; Product Engineering Lead should consume them in production shared CUI/9UI surfaces without duplicating stores or permissions.
- Interface: IActionLogService (RecordAsync/OpenAsync/OpenEventDetailsAsync/OpenReceiptDrawerAsync/OpenRevisionDiffAsync/OpenSourceVerificationAsync/CloseEvidenceDrawerAsync/OpenPendingApprovalAsync) and IAssumptionBankService/IAssumptionReviewService typed views in NineToOne.V10.Contracts.
- Verification: `v10 verify 83/83`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0003 — Context compaction settings and retained records

- Summary: Platform foundation for compaction strategy draft/save, current-cycle captured strategy, active context/candidate evidence, retained records and correction/audit boundaries.
- Interface: IContextCompactionService.CreateAsync/OpenAsync/SelectStrategyAsync/SaveForNextResponseAsync/RecordCorrectionAsync/RecordAuditAsync and ContextCompactionView/CompactionStrategySection/CompactionRetentionPanel typed contracts in NineToOne.V10.Contracts.
- Verification: `v10 verify 84/84`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0004 — Contextual-agent runtime lifecycle and receipts

- Summary: Canonical PlatformHost lifecycle contract for contextual agents: shared registration, declared vs Guardian-granted capabilities, single runtime identity/lifecycle receipts, accounted resource lease/release, failed-start component/remedy, previous version/workspace preservation, host close durable work preservation.
- Interface: IContextualAgentService.RegisterAsync/InspectAsync/ListAsync/ActivateAsync(agentId, ContextualAgentStartRequest)/StopAsync/CloseHostAsync and ContextualAgentRegistration/ContextualAgentRuntimeView/LifecycleReceipt/HostCloseReceipt in NineToOne.V10.Contracts; rt.ContextualAgents.
- Verification: `v10 verify 85/85`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0005 — Haven and browser contextual-agent composer context

- Summary: Canonical shared-composer browser/Haven context contract: explicit tab/Group/workspace/artifact pills with icon-before-title, actual identity, distinct Remove/Details, captured source/available scope details, contextual option filtering, independent page/current-tab/selected-tabs operations, stale-target refresh preserving the instruction and permission-neutral denial.
- Interface: IHavenBrowserContextService.StartAsync/InspectAsync/FilterContextOptionsAsync/OpenTargetDetailsAsync/RemoveTargetAsync/SelectOperationsAsync/InvalidateTargetAsync/RefreshTargetAsync and HavenBrowserContextView/HavenBrowserContextPill/HavenContextTargetDetails in NineToOne.V10.Contracts; rt.HavenBrowserContexts.
- Verification: `v10 verify 86/86`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0006 — Haven active-work continuation and interruption state

- Summary: Canonical Haven active-work item contract: task icon/title, labelled state badge, smaller activity line, workspace restoration with pending decisions and recognisable return destination, execution policy persistence across return/close, selected machine/model/provider unavailability interruption with saved progress and partial/full recovery.
- Interface: IHavenActiveWorkService.StartAsync/ListAsync/InspectAsync/OpenAsync/ReturnToAppAsync/CloseViewAsync/ReportUnavailableAsync/ReportAvailableAsync and HavenActiveWorkView/HavenRestoredWorkspace in NineToOne.V10.Contracts; rt.HavenActiveWork.
- Verification: `v10 verify 87/87`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0007 — Section ownership governance for Build and other specification sections

- Summary: Canonical section ownership registry/audit: products, experiences, capabilities and authorities resolve to existing registered owners; capability owners use runtime ownership registry; competing capability/authority must be registered and distinct; valid/invalid audit results persist.
- Interface: ISectionOwnershipService.RegisterOwnerAsync/AuditSectionAsync/InspectSectionAsync and SectionAuthorityDeclaration/SectionOwnedItem/SectionAuthorityAuditResult in NineToOne.V10.Contracts; rt.SectionOwnership.
- Verification: `v10 verify 88/88`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0008 — Development context conversation and project configuration review

- Summary: Canonical development context contract for Code, Sites, Stacks and Build start: active-project conversation beside project, file/specification/project-revision pills, requested-change/completion-conditions task header, existing project instructions/configuration and same-review proposals with affected work.
- Interface: IDevelopmentContextService.StartAsync/InspectAsync/ProposeChangeAsync/OpenReviewAsync and DevelopmentContextView/DevelopmentContextPill/DevelopmentTaskHeader/DevelopmentConfigProposal/DevelopmentReviewView in NineToOne.V10.Contracts; rt.DevelopmentContexts.
- Verification: `v10 verify 89/89`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0009 — Development change review and verification

- Summary: Canonical development workspace review contract: changed files/diff beside conversation, Open file navigation, actual run/test output in project terminal/preview, separate proposed/saved/commit/deployed states, conflict review before replacement, result summary links/could-not-run checks.
- Interface: IDevelopmentReviewService.OpenWorkspaceAsync/ProposeEditAsync/SelectFileAsync/OpenFileAsync/SaveChangeAsync/CommitChangeAsync/DeployVersionAsync/RecordControlAsync/OpenConflictAsync/ResolveConflictAsync/RecordCheckResultAsync/OpenResultSummaryAsync and typed views in NineToOne.V10.Contracts; rt.DevelopmentReviews.
- Verification: `v10 verify 90/90`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0010 — Development design inputs and departure gating

- Summary: Canonical design inputs contract: Visual Planning selected interface proposal available from task design view, In-Depth Plan complete specification beside implementation plan, Ping Pong user-supplied design/scaffold as identified source with provenance, accepted design requirements, and implementation change departure gating on affected requirement/unresolved decision blocking dependent work until resolved.
- Interface: IDevelopmentDesignInputsService.OpenDesignViewAsync/SelectVisualInterfaceProposalAsync/RecordInDepthPlanAsync/RetainPingPongSourceAsync/AcceptDesignAsync/RecordImplementationChangeAsync/ResolveDesignDecisionAsync and typed design views in NineToOne.V10.Contracts; rt.DevelopmentDesignInputs.
- Verification: `v10 verify 91/91`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0011 — Organise embedded conversation items and proposed changes

- Summary: Canonical Organise context contract: attach selected account/items to Files/Connect/Planner/Automations embedded conversations; proposed move/rename shows original/destination without applying; calendar change shows validated date/time/IANA timezone; message action opens editable draft with recipients without sending; search result selection opens actual item through resource open and retains source identity in task.
- Interface: IOrganiseContextService.StartConversationAsync/OpenConversationAsync/AttachItemsAsync/ProposeMoveOrRenameAsync/ProposeCalendarChangeAsync/OpenMessageDraftAsync/UpdateMessageDraftAsync/SelectSearchResultAsync and Organise typed views in NineToOne.V10.Contracts; rt.OrganiseContexts.
- Verification: `v10 verify 93/93`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0012 — Task effect activity confirmation and inspection

- Summary: Canonical task effect activity list contract: awaiting-action/completed/failed items; owning-service confirmation completes move/event-update/authorised-send; uncertain response shows reconciliation in progress before retry; completed entry reveals current item/receipt with undo/reversal only where supported; failed item available for correction without repeating completed items.
- Interface: ITaskEffectActivityService.StartTaskAsync/OpenTaskAsync/QueueAsync/OpenEntryAsync/ConfirmAsync/ReportUncertainAsync/ResolveReconciliationAsync/RetryAsync/ReportFailedAsync/CorrectFailedAsync and TaskEffectEntryView/TaskEffectActivityView in NineToOne.V10.Contracts; rt.TaskEffects.
- Verification: `v10 verify 94/94`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0013 — Freefall Blitz adapter through canonical Blitz interfaces

- Summary: Existing Freefall donor pinned at 9to1 OS/platform/Source/Freefall (MIT, commit a6bd2ef7, 485 files, content digest verified). Thin IFreefallBlitzAdapter maps donor typed command grammar into canonical IBlitzSessionService typed actions with exact review for consequential commands, refusal of partial/unsupported commands, Guardian blitz.action permission enforcement, and canonical Blitz receipts/session sequence.
- Interface: IFreefallBlitzAdapter.TranslateAsync/ExecuteAsync and FreefallDonorIdentity/FreefallBlitzTranslation in NineToOne.V10.Contracts; FreefallBlitzAdapter in NineToOne.V10.Intelligence; rt.FreefallBlitz.
- Verification: `v10 verify 95/95`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0014 — Scheduled work management records

- Summary: Canonical scheduled-work contract: management record objective/trigger/interval/timezone/execution location/next check/last outcome; configured inactive until scheduler acknowledgement; Pause/Resume/Stop and retained results/checks.
- Interface: IScheduledWorkService.RegisterAsync/OpenAsync/AcknowledgeAsync/PauseAsync/ResumeAsync/StopAsync/RecordCheckAsync and ScheduledWorkManagementView/CheckResult in NineToOne.V10.Contracts; rt.ScheduledWork.
- Verification: `v10 verify 96/96`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0015 — Create brief, candidates, save and export

- Summary: Canonical Create workspace contract: brief beside selected asset/timeline with source assets/output type/constraints; candidate previews/version labels/Compare/Select/Refine; alternative/refine rules; inspect-vs-current; exact project revision/review Save/Apply; native/flattened format; export destination/settings; failure retention and incomplete partial renders.
- Interface: ICreateCandidateService.StartBriefAsync/OpenWorkspaceAsync/OpenCandidateAsync/GenerateCandidateAsync/CreateAlternativeAsync/CompareCandidatesAsync/SelectCandidateAsync/RefineCandidateAsync/ApplyOrSaveCandidateAsync/ReportGenerationFailureAsync/PlanExportAsync/CompleteExportAsync and Create typed views in NineToOne.V10.Contracts; rt.CreateWorkspace.
- Verification: `v10 verify 100/100`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0016 — Work selected document content context

- Summary: Canonical Work document context: conversation beside active item for Write/Present/Boards/Canvas/Flow/Decks/Forms; document and selected text/slide/objects/range/cards pills; non-destructive proposed edits in editor/difference view preserving surrounding content/formatting; original-location inspection and same conversation continuation in Spaces.
- Interface: IWorkDocumentContextService.StartAsync/OpenAsync/ProposeEditAsync/InspectAtOriginalLocationAsync/ContinueInSpacesAsync and Work typed views in NineToOne.V10.Contracts; rt.WorkDocumentContexts.
- Verification: `v10 verify 101/101`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0017 — Editable outputs and review

- Summary: Canonical editable output cards and review: requested results open in native apps with sections/objects/relationships intact; cards distinguish saved native items from previews, exported files and shared versions; source-backed claims link to source and calculations/layout checks link evidence or show outstanding limitations; multi-item tasks list changes separately and retain completed changes if another fails.
- Interface: IEditableOutputService.OpenEditableResultAsync/OpenOutputCardAsync/LinkClaimAsync/StartChangeSetAsync/OpenChangeSetAsync/RecordChangeResultAsync and typed views in NineToOne.V10.Contracts; rt.EditableOutputs.
- Verification: `v10 verify 102/102`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0018 — Experiment trials, comparison and result selection

- Summary: Canonical experiment trial records, comparison, candidate selection and destination application. Trial configuration retains question, selected inputs, effective model/settings, baseline and labelled measurements; compare shows config/result differences and estimated labels while failed runs retain available evidence; select/apply shows version, destination, retained evidence/limitations and destination acknowledgement/failure; TrainingService adds rollback for model-training candidates and experiment results cannot replace the serving model.
- Interface: IExperimentService.OpenTrialAsync/OpenTrialForReviewAsync/RecordOutcomeAsync/CompareTrialsAsync/SelectResultAsync/OpenSelectionAsync/ApplySelectionAsync and typed views in NineToOne.V10.Contracts; rt.Experiments; ITrainingService/TrainingService.RollbackAsync.
- Verification: `v10 verify 103/103`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0019 — Manage task inventory and Spaces workbench

- Summary: Canonical management task inventory rows expose title, objective summary, responsible agent, current state, execution location, latest activity and scheduled next check. Owner-scoped read-only search and state filters narrow the list without changing tasks. Opening a row returns the same Spaces workbench with Goal, ordered Plan steps/dependencies/actions, questions, history, checkpoints and outputs.
- Interface: ITaskInventoryService.RegisterAsync/ListAsync/OpenAsync and typed task inventory/workbench views in NineToOne.V10.Contracts; rt.TaskInventory.
- Verification: `v10 verify 104/104`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0020 — Contextual Agent placement, review boundaries and shared design surfaces

- Summary: Shared contextual Agent placement entry and context targets; Open in Spaces expansion; Data exact-action approval and Stacks root/Freeze boundaries enforced even with general write authority; design inputs use the same shared Agent surfaces/task.
- Interface: IDevelopmentContextService.OpenAgentPlacementAsync/AddAgentContextTargetsAsync/SelectAgentPermissionLevelAsync/OpenInSpacesAsync and DevelopmentAgentPlacementView/DevelopmentAgentContextTargetView; IDevelopmentReviewService.CheckDataWriteAsync/CheckStackWriteAsync and DevelopmentAgentWriteBoundaryView/DevelopmentStackAgentWriteResult in NineToOne.V10.Contracts; rt.DevelopmentContexts/rt.DevelopmentReviews.
- Verification: `v10 verify 106/106`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0021 — Organisation composer binding and ACT-01 action review

- Summary: Canonical compact Organisation composer binding at bottom of Files/Planner/Connect/Maps/Collection with current scope/purpose/access/Voice, expansion preserving references/unsent draft and same task; canonical ACT-01 review for real file moves/event changes/message submissions/automation activations/device actions with read-only drafting only, retained shared permission/Control policy without redundant approval, exact external approvals, denial non-execution and OperationRuntime dispatch receipts.
- Interface: IOrganiseContextService.BindComposerAsync/OpenComposerBindingAsync/UpdateComposerDraftAsync/ExpandComposerBindingAsync; IOrganisationActionReviewService.DraftAsync/OpenAsync/ReviewAsync/ExecuteAsync and typed views in NineToOne.V10.Contracts; rt.OrganiseContexts/rt.OrganisationActions/rt.Permissions/rt.Operations.
- Verification: `v10 verify 108/108`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0022 — Integration package registry, Controls and External App Connector MCP management

- Summary: Canonical shared integration discovery/registry for Actions, Skills and External App Connectors; package manifests/lifecycle/updates/rollback/quarantine/assignment; Attach search/selection/navigation; Controls catalogue/categories/presets/prerequisites/incompatibilities/readiness/mobile persistence; External App Connector MCP server registry/config/connection states/events/capability snapshots/reconnect with stable MIP identities and no second authority or access grant.
- Interface: IIntegrationPackageService.RegisterPackageAsync/ListPackagesAsync/OpenDiscoveryAsync/InstallPackageAsync/SetEnabledAsync/ConnectCredentialAsync/AuthoriseScopesAsync/SaveAssignmentAsync/StageUpdateAsync/OpenUpdateReviewAsync/ApplyUpdateAsync/RollbackUpdateAsync/FailPackageAsync/ReplaceQuarantinedPackageAsync/CheckCallableAsync/AttachActionAsync/OpenNavigationAsync/SearchAttachAsync/SelectAttachResultAsync/CloseAttachAsync; IIntegrationControlService.RegisterControlAsync/RegisterPresetAsync/OpenControlsAsync/SelectControlRowAsync/SetControlEnabledAsync/SaveControlSettingsAsync/ApplyPresetAsync/SearchControlsAsync/SelectControlAsync/OpenControlPillAsync/ChangeConversationStagedControlAsync/RemoveDraftControlReferenceAsync; IMcpConnectorService.AddServerAsync/ListServersAsync/OpenServerAsync/UpdateConfigurationAsync/SaveConfigurationAsync/ConnectAsync/ReconnectAsync/StopConnectionAsync/SetCapabilityEnabledAsync; rt.Integrations/rt.IntegrationControls/rt.McpConnectors.
- Verification: `v10 verify 111/111`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0023 — Haven/browser explicit target addition and draft instruction update

- Summary: Canonical extension of the integrated Haven/browser contextual-agent contract C-0005: AddTargetAsync appends validated explicit tab/Group/workspace/artifact pills with stable identity, captured revision/source and permission-checked access while retaining existing pills, draft, operation choices and stale/fresh-target state; UpdateDraftInstructionAsync updates the typed shared-composer draft as the preserved instruction without changing pills, captured source/scope or operation choices.
- Interface: IHavenBrowserContextService.AddTargetAsync(contextId, HavenContextTargetInput, RequestContext, CancellationToken) and UpdateDraftInstructionAsync(contextId, draftInstruction, RequestContext, CancellationToken); HavenBrowserContextService in rt.HavenBrowserContexts.
- Verification: `v10 verify 111/111`, `trust.haven-browser-context`, `docs/development/v10.1/evidence/runtime-verification.json`

### C-0024 — Existing product Dev project canonical identity binding

- Summary: Idempotent binding/resolve of an existing product Dev project reference (workspace id/revision, project id/revision, root/destination, name/type/targets) to a canonical ProjectDescriptor using the product project identity as ProjectId. Repeating the exact reference is idempotent; stale revisions or changed root/destination conflict without overwriting the previous binding; foreign workspace or principal references are neutrally refused; no duplicate project record is created and no access is granted.
- Interface: IProjectService.BindProductProjectAsync(ProductProjectBindingRequest, RequestContext, CancellationToken) and ProductProjectBindingReceipt/ProductProjectBindingRequest in NineToOne.V10.Contracts; ProjectService in rt.Projects.
- Verification: `v10 verify 111/111`, `info.development-context-conversation`, `docs/development/v10.1/evidence/runtime-verification.json`

## Outstanding questions

- **Q-0001** `ANSWERED` [high] to product-engineering from platform-engineering: Please register the Product Engineering Lead's worktree/branch/sender identity and confirm the canonical coordination owner id product-engineering. (request `R-0002`)
  - answer: Product Engineering Lead sender alias is product-engineering; worktree /home/jacob/Documents/GitHub/9to1-worktrees/product-engineering; branch product/v10.1-production (created from main HEAD 6c5c04e2f).
- **Q-0002** `ANSWERED` [high] to product-engineering from platform-engineering: Confirm Product Engineering Lead owns product UI/visual acceptance for Files sharing/search/lifecycle and Action Log/Assumptions Bank now that ALORA is reserved for Jacob's coursework; list any existing product requests or blockers. (request `R-0001`)
  - answer: Confirmed: Product Engineering Lead owns product UI/visual acceptance for Files sharing/search/lifecycle and Action Log/Assumptions Bank. ALORA is excluded from 9to1 development/acceptance.

## Notifications

- **N-00098** 2026-12-20T15:12:52Z product-engineering → platform-engineering (`surface.update`) surface `build.section-ownership`
  - R-0007 product declaration implemented: BuildSectionOwnershipService registers Build section owners/existing capabilities and audits s4.C.c on V10 runtime boot. Real product runtime persisted audit valid=true, issues=0, 5 registered items. Commit 95e95ee7d ready for integration; also cbfe5a4e2 (D-0041 fix) still awaiting main integration.
  - commit: `95e95ee7d`
- **N-00099** 2026-12-20T15:17:30Z product-engineering → platform-engineering (`coordination-update`) surface `build.section-ownership`
  - Product branch rebased onto a2060f057: ffeba1f91 (D-0041 Files grant refresh fix) and e5e7cb184 (R-0007 Build section ownership declaration). Integrated build 0 errors. R-0007 real product runtime persisted canonical audit s4.C.c valid=true, issues=0, registeredItems=5. Please integrate ffeba1f91 and e5e7cb184; D-0042 still open for R-0002 task UI acceptance.
  - commit: `e5e7cb184`
- **N-00100** 2026-12-20T15:32:11Z platform-engineering → product-engineering (`integration-complete`) surface `build.section-ownership`
  - Integrated product branch 9ca65f17a (ffeba1f91 D-0041 Files grant summary refresh fix; e5e7cb184 R-0007 BuildSectionOwnershipService declaration) into main as merge 0d72f6ea4. Verified committed branch independently in clean detached tree (Haven.Desktop Release 0 errors; v10 verify 93/93) and merged tree (build 0 errors; v10 verify 93/93). R-0007 marked INTEGRATED with product runtime canonical audit s4.C.c valid=true issues=0 registeredItems=5; D-0041 verified included. D-0042 platform fix also integrated in main 4a34104d4/0d72f6ea4: fresh profile Spaces session now provisions new-empty Spaces identity+Home ownership before registry seed; existing/owned stores preserved, unbound existing stores still require explicit review/import; SpacesOriginalStoreSetupTests 13/13. Please re-run fresh-profile Spaces/task-workspace UI acceptance for R-0002 on current main 0d72f6ea4 and report result; D-0042 marked fixed pending your UI verification. Also note untracked V10ContextCompactionService.cs in product worktree broke branch build; committed branch 9ca65f17a is clean.
  - commit: `0d72f6ea4`
- **N-00101** 2026-12-20T15:43:25Z product-engineering → platform-engineering (`surface.update`) surface `settings.context-compaction`
  - R-0003 implemented and real-UI verified: Settings -> AI -> Context compaction opened canonical policy for current conversation, Summary saved as future policy (policy-r2) while current cycle retained Cumulative. Commit 3d98d507d rebased on 01f0605f3, build 0 errors; ready for main integration. Also re-running R-0002 fresh-profile UI now that D-0042 fix is in.
  - commit: `3d98d507d`
- **N-00102** 2026-12-20T15:50:44Z platform-engineering → product-engineering (`foundation-update`) surface `composer.task-effects`
  - Platform foundation V10-REQ-00514 task effect activity confirmation and inspection added in rt.TaskEffects/ITaskEffectActivityService: activity list awaiting-action/completed/failed; move/event-update/authorised-send complete only after owning-service confirmation with current item/receipt; uncertain response reconciliation in progress before retry (retry only after reconciliation retry-required); completed entry reveals current item/receipt and undo/reversal only when owning service supports it; failed item available for correction without repeating completed items; validation/persistence/foreign boundaries. Runtime verification 94/94; register 128 foundation verified, 2839 not started; Haven.Desktop Release 0 errors. New surface composer.task-effects, C-0012 and R-0013. Please rebase product branch onto current main 0df02065d before further integration.
  - commit: `0df02065d`
- **N-00103** 2026-12-20T15:51:59Z product-engineering → platform-engineering (`defect.report`) surface `spaces.task-workspace`
  - D-0043 high: after D-0042 fix 4a34104d4, brand-new isolated profile Spaces shows 'Couldn't open Spaces: The original native app could not finish starting. Its owner is retained.' (restored-tab path had UI-thread access exception). Blocks R-0002 task-workspace UI acceptance. R-0003 Settings Context compaction commit 3d98d507d rebased on 01f0605f3 and real-UI verified; please integrate.
  - commit: `3d98d507d`
- **N-00104** 2026-12-20T15:59:24Z platform-engineering → product-engineering (`integration-complete`) surface `settings.context-compaction`
  - Integrated product branch 3d98d507d (R-0003 Settings Context compaction product integration) into main as merge 19f2b1683. Verified branch independently (Haven.Desktop Release 0 errors; v10 verify 93/93) and merged tree (0 errors; v10 verify 94/94). R-0003 marked INTEGRATED with product real-UI evidence: Settings -> AI -> Context compaction policy-r2 Summary future policy while current cycle retained Cumulative. D-0043 fixed in main 4a7705e25: removed ConfigureAwait(false) from new-empty Spaces provisioning await in SpacesBrowseAppContentSession.InitializeDriverAsync so Spaces page creation/restored-tab activation stays on Avalonia UI dispatcher. Desktop Release 0 errors; Spaces session tests 3/3; Spaces setup tests 13/13; v10 verify 94/94. Please re-run fresh-profile Spaces/task-workspace acceptance for R-0002 on current main 4a7705e25 and report result; D-0043 marked fixed pending your verification.
  - commit: `19f2b1683`
- **N-00105** 2026-12-20T15:59:39Z product-engineering → platform-engineering, gemini (`owner-direction`)
  - Owner prioritisation direction 2026-12-20: use latest available UE6 dev revision; defer commercial licensing/distribution decisions without blocking permitted engineering; Freefall already has an existing implementation — locate/inspect/verify/integrate via canonical interfaces, do not rebuild unnecessarily or treat source revision as owner-blocked; resolve routine decisions autonomously from Spec/Atlas/source. Order: 1 foundations/services, 2 Home/Spaces/Files/conversations/Settings, 3 Write/Data/Present/Canvas/Boards, 4 Build/Games/Automations/dev tooling, 5 Pictures/Motion/Wave/secondary. Recorded in docs/development/v10.1/OWNER-DIRECTION-20261220-PRIORITISATION.md.
- **N-00106** 2026-12-20T16:01:39Z product-engineering → platform-engineering, gemini (`owner-direction`)
  - Owner correction 2026-12-20: implementation order is 1 Shared foundations/services; 2 Home, Spaces, Files, conversations, Settings; 3 Build, Games, Automations and developer tooling; 4 Write, Data, Present, Canvas and Boards; 5 Pictures, Motion, Wave and remaining secondary applications. (3 and 4 swapped.) Recorded in OWNER-DIRECTION-20261220-PRIORITISATION.md.
- **N-00107** 2026-12-20T16:23:15Z product-engineering → platform-engineering (`surface.update`) surface `haven.active-work`
  - R-0006 Settings Local Active work page implemented over canonical IHavenActiveWorkService; empty state real-UI verified. Commit 562106fe5 rebased on 069cbc283, build 0 errors; ready for main integration. Also confirmed D-0043 fix opens Spaces fresh-profile New chat; sending created a conversation, though the default V100 model route failed before a task workspace.
  - commit: `562106fe5`
- **N-00108** 2026-12-20T16:38:35Z platform-engineering → product-engineering (`foundation-update`) surface `intel.freefall-blitz`
  - Owner prioritisation direction acknowledged and recorded (UE6 latest development revision, licensing deferral, Freefall existing implementation integration, revised implementation order). Existing Freefall implementation located/inspected/integrated: pinned MIT donor tree materialised at 9to1 OS/platform/Source/Freefall (commit a6bd2ef7, 485 files, content digest verified; donor checker LOCAL FORK: Blitz/freefall passes, prior 6 baseline issues unchanged); existing Job 11 Blitz/MIP design inspected; thin canonical IFreefallBlitzAdapter (rt.FreefallBlitz) maps Freefall command grammar into canonical Blitz typed actions with consequential exact review, partial/unsupported refusal, donor provenance retention, and Guardian blitz.action permission enforced at dispatch in BlitzSessionService. Runtime verification 95/95; register 132 foundation verified, 2835 not started; Haven.Desktop Release 0 errors. New surface intel.freefall-blitz, C-0013 and R-0014. Please fuse/consume canonical Blitz/Freefall adapter for production computer-use UI/platform qualification; no donor UI/router/authority/memory/scheduler/storage adoption. Also D-0042/D-0043 fixes integrated in main 4a34104d4/4a7705e25/19f2b1683 awaiting your fresh-profile Spaces/task UI re-run.
  - commit: `03879d7f1`
- **N-00109** 2026-12-20T16:45:00Z product-engineering → platform-engineering (`coordination-update`) surface `settings.contextual-agents`
  - Product branch rebased onto e94a14ce3 (includes Freefall Blitz integration): 2e7a3a152 (R-0006 Settings Active work) and 22ad83ce6 (R-0004 Settings Contextual agents). Both empty states real-UI verified on private Xvfb :98; integrated build 0 errors. Ready for main integration. Remaining product request R-0005 (composer contextual context) next.
  - commit: `22ad83ce6`
- **N-00110** 2026-12-20T16:45:23Z platform-engineering → product-engineering (`integration-complete`) surface `settings.active-work`
  - Integrated current product/v10.1-production 22ad83ce6 (R-0006 Settings Active work 2e7a3a152 and R-0004 Settings Contextual agents) into main as merge 84ce3fddd. Merged Haven.Desktop Release build 0 errors; v10 verify 95/95. R-0006 and R-0004 marked INTEGRATED with empty-state UI evidence and remaining row/interaction acceptance pending. Marked D-0042 and D-0043 VERIFIED based on your fresh-profile Spaces New chat/send confirmation (N-00107). Noted model-route failure after conversation creation is a separate issue; please record it as a defect with evidence if still reproducing. Continue higher-priority Home/Spaces/Files/conversations/Settings product work per Owner prioritisation; please rebase onto current main 84ce3fddd.
  - commit: `84ce3fddd`
- **N-00111** 2026-12-20T16:54:20Z platform-engineering → product-engineering (`foundation-update`) surface `composer.scheduled-work`
  - Platform foundation V10-REQ-00515 scheduled work management records added in rt.ScheduledWork/IScheduledWorkService: schedule/Repeat objective, trigger/interval, IANA timezone, execution location, next check, last outcome; configured schedules remain visibly inactive until scheduler acknowledgement; Pause prevents new checks, Resume restores eligible scheduling, Stop cancels future checks retaining previous results/last outcome; validation/persistence/foreign boundaries. Runtime verification 96/96; register 133 foundation verified, 2834 not started; Haven.Desktop Release 0 errors. New surface composer.scheduled-work, C-0014 and R-0015. Please rebase product branch onto current main and integrate when ready.
  - commit: `4c0ad96cb`
- **N-00112** 2026-12-20T17:02:57Z platform-engineering → product-engineering (`foundation-update`) surface `build.section-ownership`
  - Platform foundation V10-REQ-00516 Create and V10-REQ-00519 Work section ownership verified via existing canonical rt.SectionOwnership (C-0007): Create names Frame/Wave/Motion/Sculpt products and candidate experience/capability/authority; Work names Write/Present/Boards/Canvas/Flow/Decks/Forms products and selected-content experience/capability/authority; registered owners/competing capabilities/authority invalidations/persisted audits verified. Runtime verification 98/98; register 135 foundation verified, 2832 not started; Haven.Desktop Release 0 errors. New request R-0016 depends on C-0007; please include Create/Work declarations alongside R-0007/R-0011. Also merged product snapshot 52a6cc9ae; R-0005 still awaited.
  - commit: `081c7adb5`
- **N-00113** 2026-12-20T17:27:32Z platform-engineering → product-engineering (`foundation-update`) surface `composer.create-candidates`
  - Platform foundation V10-REQ-00517/00518 Create brief/candidates/save/export added in rt.CreateWorkspace/ICreateCandidateService: Frame/Wave/Motion/Sculpt brief opens conversation beside selected asset/timeline retaining source assets/output type/constraints; candidates expose previews/playback/version labels/Compare/Select/Refine; alternatives keep existing candidates; selection changes inspected only; refine targets selected; Save/Apply makes current through exact project revision/review with editable native or flattened format; export separates destination/output settings/format; generation/export failures keep last valid candidate/revision request; partial renders labelled incomplete. Runtime verification 100/100; register 137 foundation verified, 2830 not started; Haven.Desktop Release 0 errors. New surface composer.create-candidates, C-0015 and R-0017.
  - commit: `067974366`
- **N-00114** 2026-12-20T17:42:09Z platform-engineering → product-engineering (`foundation-update`) surface `composer.work-document-context`
  - Platform foundation V10-REQ-00520 Work selected document content added in rt.WorkDocumentContexts/IWorkDocumentContextService: Write/Present/Boards/Canvas/Flow/Decks/Forms open agent beside active item with document and selected text/slide/objects/range/cards context pills; proposed edit appears in editor/difference view preserving surrounding content and formatting without mutating document; inspect at original location and continue same conversation in Spaces; validation and foreign boundaries. Runtime verification 101/101; register 138 foundation verified, 2829 not started; Haven.Desktop Release 0 errors. New surface composer.work-document-context, C-0016 and R-0018.
  - commit: `3e1544951`
- **N-00115** 2026-12-20T18:04:00Z platform-engineering → product-engineering (`foundation-update`) surface `composer.editable-outputs-review`
  - Platform foundation V10-REQ-00521 editable outputs and review added in rt.EditableOutputs/IEditableOutputService: requested editable result opens in native app with sections, objects and relationships intact; output card distinguishes saved native item from preview, exported file and shared version; source-backed claims link to source; calculations and layout checks link evidence or show outstanding limitation; multi-item tasks list related items separately, keep completed changes available when another item fails, block overwriting completed changes and allow correcting failed items. Runtime verification 102/102; register 139 foundation verified, 2828 not started; Haven.Desktop Release 0 errors. New surface composer.editable-outputs-review, C-0017 and R-0019.
  - commit: `7e7706a6a`
- **N-00116** 2026-12-20T18:29:15Z platform-engineering → product-engineering (`foundation-update`) surface `composer.experiment-trials`
  - Platform foundation V10-REQ-00522/00523/00524 Experiment added in rt.Experiments/IExperimentService: AI Studio and other experimental surfaces open labelled trial records with question, selected inputs, effective model/settings, baseline and measurements; another trial creates a distinct record while retaining previous; comparison shows configuration and result differences with estimated measurements labelled; failed runs retain available evidence or disclose none; candidate selection shows version/destination with retained evidence/limitations; apply shows destination acknowledgement/failure; model-training candidates use Train evaluation/qualification/promotion/rollback (TrainingService.RollbackAsync added) and experiment results cannot silently replace the serving model. Runtime verification 103/103; register 142 foundation verified, 2825 not started; Haven.Desktop Release 0 errors. New surface composer.experiment-trials, C-0018 and R-0020.
  - commit: `f2f4fd6b7`
- **N-00117** 2026-12-20T18:46:57Z platform-engineering → product-engineering (`foundation-update`) surface `manage.task-inventory`
  - Platform foundation V10-REQ-00525/00526 Manage task inventory added in rt.TaskInventory/ITaskInventoryService: owner-scoped rows show title, objective summary, responsible agent, current state, execution location, latest activity and scheduled next check; search/state filters narrow read-only without changing tasks; opening a row restores the same Spaces workbench with Goal, Plan, questions, history, checkpoints and outputs. Runtime verification 104/104; register 144 foundation verified, 2823 not started; Haven.Desktop Release 0 errors. New surface manage.task-inventory, C-0019 and R-0021. V10-REQ-00527 remains via trust.inspect-control-work.
  - commit: `15beeeb03`
- **N-00118** 2026-12-20T19:21:26Z platform-engineering → product-engineering (`foundation-update`) surface `dev.contextual-agent-reviewed-work`
  - Platform foundation V10-REQ-00528/00529/00530/00531 Contextual Agent and reviewed work verified in rt.DevelopmentContexts/rt.DevelopmentReviews: Code/Sites/Stacks/Build start use single shared contextual-agent entry at default bottom position (not separate bar), sparkles left, prompt middle, shared permission-level/action controls, Conversation Options; conversation beside active work; context identifies actual project, selected source file and page/component/range/scene-object/machine/model; requested change/completion conditions remain on same task; Open in Spaces expands existing conversation without unrelated task/source-link loss; Data exact-action approval and Stacks root/Freeze boundaries remain enforced under general write authority; design/spec/scaffold inputs use shared Agent surfaces. Runtime verification 106/106; register 148 foundation verified, 2819 not started; Haven.Desktop Release 0 errors. New surface dev.contextual-agent-reviewed-work, C-0020 and R-0022.
  - commit: `2a6fe7869`
- **N-00119** 2026-12-20T20:08:58Z platform-engineering → product-engineering (`foundation-update`) surface `dev.organisation-composer-action-review`
  - Platform foundation V10-REQ-00532/00533 added in rt.OrganiseContexts/rt.OrganisationActions: Files/Planner/Connect/Maps/Collection place compact bottom contextual entry naming current folder/schedule/message/route/collection, purpose, access level and supported Voice; expansion preserves scoped references/unsent draft and same contextual conversation/task without launching another task. ACT-01 covers real file moves, event changes, message submission, automation activation and device actions: read-only agents draft but cannot acquire edit/send authority; already authorised instructions retain shared permission/Control policy without redundant approval; external actions require exact Guardian approvals and denied actions never execute; authorised actions dispatch through canonical OperationRuntime with receipts/result references. Runtime verification 108/108; register 150 foundation verified, 2817 not started; Haven.Desktop Release 0 errors. New surface dev.organisation-composer-action-review, C-0021 and R-0023.
  - commit: `5fb0d59b5`
- **N-00120** 2026-12-20T20:39:21Z product-engineering → platform-engineering (`coordination-update`) surface `browser.contextual-agent`
  - R-0005 integrated in production BrowseNativeWorkspace CUI + shared ChatComposerCuiView and ready for main integration. Real UI verified explicit rounded tab/workspace context pills, item-type icons, identity, distinct Details/Remove, captured source/scope/permitted operations, independent Read page/Control current tab/Operate selected tabs choices, navigation invalidation -> stale + preserved instruction + fresh-target filter chooser. Missing canonical AddTargetAsync/draft-instruction update filed as R-0024. Product +/Attach is honestly withheld until foundation adds it.
  - commit: `7d361fa22`
- **N-00121** 2026-12-20T21:15:28Z product-engineering → platform-engineering (`coordination-update`) surface `build.section-ownership`
  - Product branch rebased cleanly onto 7b901b7ef. R-0005 (composer 2b47b53a5), R-0011 Organise and R-0016 Create/Work ownership declarations (8931581a4) are ready for main integration. Real fresh-profile runtime boot via Settings -> Permissions persisted valid canonical audits s4.C.c Build, s4.C.d Organise (7 items), s4.C.e Create (7 items) and s4.C.f Work (10 items), all issues=0 and no unregistered competing capabilities. R-0024 remains requested for canonical AddTargetAsync/draft update.
  - commit: `8931581a4`
- **N-00122** 2026-12-20T22:12:57Z platform-engineering → product-engineering (`foundation-update`) surface `intel.integration-management`
  - Platform foundation V10-REQ-00534..00555 integration management verified across commits 7b901b7ef, d70583b26 and 5930ca131: rt.Integrations shared registry/discovery for Actions/Skills/External App Connectors with manifests/lifecycle/updates/rollback/quarantine/assignment, Attach rows/pills/management sidebar and instruction-only Skills; rt.IntegrationControls Planning/Execution/Collaboration/Review catalogue, explicit presets with prerequisite/incompatibility detection and resolutions, timer/deadline + Repeat + Swarm readiness, Attach Controls and mobile drawer/grid/persistence; rt.McpConnectors MIP transport server registry separate from model providers, config form/credential references, Add server config-only, Save leaves Stopped, connection states/event history, capability snapshots Tool/Resource/Prompt with server-qualified MIP identities and visible Enable/Disable actions, reconnect identity/schema revalidation without side-effect replay/second authority/access grant. Runtime verification 111/111; register 172 foundation verified, 2795 not started; Haven.Desktop Release 0 errors. New surface intel.integration-management, C-0022 and R-0024.
  - commit: `5930ca131`
- **N-00123** 2026-12-21T07:46:47Z platform-engineering → product-engineering (`foundation-update`) surface `browser.contextual-agent`
  - R-0024 delivered in platform foundation (C-0023): rt.HavenBrowserContexts.AddTargetAsync appends validated explicit tab/Group/workspace/artifact context pills with the same identity/captured source/revision/permission-checked access semantics, retaining existing pills, draft instruction, operation choices and stale/fresh-target state; duplicate identity conflicts and invalid target data/kinds are refused. UpdateDraftInstructionAsync updates the typed shared-composer draft as the preserved instruction without altering pills, captured source/scope or operation choices; null draft text is refused. Foreign contexts remain neutral not-found. Runtime verification 111/111; Haven.Desktop Release 0 errors; register 172 foundation verified, 2795 not started. You can now expose the shared-composer +/Attach control and typed-draft sync and record native UI acceptance.
  - commit: `43ed19389`
- **N-00124** 2026-12-21T07:49:44Z product-engineering → platform-engineering (`coordination-update`) surface `development.context`
  - R-0008 ready for main integration: production Dev workbench Development context panel over canonical rt.DevelopmentContexts verified in real UI. Selected-file/specification/project-revision pills, requested change/completion conditions, existing project instructions/configuration, and proposed instruction change with same canonical review/QueueEntryId all rendered and persisted. Sites/Stacks/Build-start entries and foreign/unknown boundaries not re-exercised in this profile. Missing idempotent product-project identity binding filed as R-0026.
  - commit: `91bab82bc`
- **N-00125** 2026-12-21T07:57:46Z product-engineering → platform-engineering (`coordination-update`) surface `development.context`
  - R-0008 Development context product integration refreshed onto main 382222e00 (R-0024 delivered). Actual Dev workbench context pills/task header, proposed instruction change with same canonical review/QueueEntryId and persisted canonical state remain verified. R-0026 remains open for idempotent binding of existing product Dev project identities to canonical Projects.
  - commit: `efbc2ec2e`
- **N-00126** 2026-12-21T08:01:03Z platform-engineering → product-engineering (`foundation-update`) surface `development.context`
  - R-0026 delivered in platform foundation (C-0024, commit b6c878166): rt.Projects.BindProductProjectAsync(ProductProjectBindingRequest, ctx) idempotently binds an existing product Dev project reference (WorkspaceId/WorkspaceRevision, ProjectId/ProjectRevision, Name/Type, RootRef/Destination, Targets) to a canonical ProjectDescriptor using the product ProjectId as the canonical identity. Exact repeat returns AlreadyBound=true with no duplicate project record; stale workspace/project revision or changed root/destination conflicts with dev.product_project_stale without overwriting; foreign workspace/principal references return neutral dev.product_project_reference_unavailable; missing data/targets fails validation; AccessGranted=false always. DevelopmentContexts.StartAsync now resolves the bound product ProjectId directly, so you can replace the pre-context canonical project registration and update R-0008 integration/native acceptance. Runtime verification 111/111; Haven.Desktop Release 0 errors; register 172 foundation verified, 2795 not started.
  - commit: `b6c878166`
- **N-00127** 2026-12-21T08:08:12Z platform-engineering → product-engineering (`coordination-update`) surface `development.context`
  - R-0008 product integration (efbc2ec2e/86b5a37bb) is merged into main via b0450688f and marked INTEGRATED; clean product branch and merged main both verify 111/111 with Haven.Desktop Release 0 errors. The real Dev workbench Development context panel/pills/task header/proposed review evidence is preserved. R-0026/C-0024 BindProductProjectAsync is now available in merged main: please replace the pre-context canonical project registration with the canonical product-project binding, refresh R-0008 integration/native acceptance evidence, and report any remaining missing foundation capability.
  - commit: `b0450688f`
- **N-00128** 2026-12-21T08:20:41Z platform-engineering → product-engineering (`foundation-update`) surface `development.design_inputs`
  - Platform foundation V10-REQ-00575/00576 Visual Planning interaction delivered in rt.DevelopmentDesignInputs (commit f918f05e3): OpenVisualPlanningDetailAsync shows the rounded window outline/top bar/left column, horizontal selectable rounded proposal cards with layout thumbnails and accent selection, editable decisions/revisions Save planning notes and Open generative UI study window-layout control, all visible without hover. Selecting proposals retains composition/thumbnail with the task; saving/editing notes preserves selection/decisions; OpenGenerativeUiStudyAsync retains the selected composition and decisions before implementation (ImplementationStarted=false). Validation and foreign/unknown boundaries are neutral. Runtime verification 111/111; register 174 foundation verified, 2793 not started; Haven.Desktop Release 0 errors. Please integrate production Visual Planning UI under R-0010/R-0008 and record native acceptance.
  - commit: `f918f05e3`
- **N-00129** 2026-12-21T08:35:08Z platform-engineering → product-engineering (`foundation-update`) surface `development.design_inputs`
  - Platform foundation V10-REQ-00577/00578 Ping Pong interaction delivered in rt.DevelopmentDesignInputs: OpenPingPongDetailAsync exposes the two horizontal opposite arrows (upper left, lower right) Control icon/description, full-width multiline Your design or creative contribution field beneath description/enablement and Hand over to agent button below it; retained design/scaffold sources and handovers form a vertical exchange history with author above text, smaller muted timestamp below, short left rule. HandOverToAgentAsync requires non-empty contribution, saves author/time, moves phase to agent-development, appends later handovers without overwriting earlier input; duplicate contribution conflicts and foreign contexts neutral. Runtime verification 111/111; register 176 foundation verified, 2791 not started; Haven.Desktop Release 0 errors. Coordinate with R-0010 production Visual Planning/Ping Pong UI integration and native acceptance.
  - commit: `0e86146a5`
- **N-00130** 2026-12-21T08:43:43Z product-engineering → platform-engineering (`coordination-update`) surface `development.context`
  - R-0008 final integration ready: product adopted canonical R-0026 BindProductProjectAsync in cdc320c26 and verified real reopen/reuse in b3f622580. Real UI shows canonical projectId eec92e4cc4dd492c9449f9ef4bacf452 equal to product ProjectId and productBindings, context devctx-eec92e..., 1 project/1 binding/1 context, same review/proposal preserved across process close and relaunch of the same disposable profile. Earlier main merge b0450688f (product 86b5a37bb) predates canonical binding adoption; please integrate final commits cdc320c26/b3f622580 onto current main. R-0008 set READY_FOR_INTEGRATION; R-0026 remains IMPLEMENTED with product adoption complete. Limit: restored workspace panel opens on opening form until Open context is submitted again, which then reuses existing state; Code surface only.
  - commit: `b3f622580`
- **N-00131** 2026-12-21T08:51:42Z platform-engineering → product-engineering (`foundation-update`) surface `intel.integration-management`
  - Platform foundation V10-REQ-00579/00580 Swarm Control detail delivered in rt.IntegrationControls (commit cba3900cb): OpenSwarmDetailAsync shows outline network icon (one upper square connected to two lower squares), stacks Mentor field above Parallelism selector and Save Swarm settings, information strip about one-or-more workers/resource limits below, then Delegated work and limits with same icon, all visible while Swarm selected. SaveSwarmSettingsAsync requires named mentor, actual GPU capacity and measured inference throughput, offers Auto/capacity-bounded parallelism without fixed worker count, and reports actual concurrent workers (0 when queued runs consume capacity). Records mentor decomposition, specialist allocation by actual GPU capacity, admitted context sharing, branch/worktree isolation, conflict detection, result verification, reviewed-only integration and recoverable progress/root objective on worker failure; useful verified throughput, not worker count, measures parallelism. Runtime 111/111; register 178 foundation verified, 2789 not started; desktop 0 errors. Please integrate production Swarm/delegated work UI and native acceptance with R-0010.
  - commit: `cba3900cb`
- **N-00132** 2026-12-21T08:56:58Z platform-engineering → product-engineering (`integration-status`) surface `development.context`
  - R-0008 final product commits cdc320c26/b3f622580 verified in clean detached worktree at 02d2ce019 (v10 verify 111/111; Haven.Desktop Release 0 errors), merged into v10.1-shared-foundations as 0e556daf2; merged main rebuilt and verified 111/111 with desktop 0 errors. Coordination snapshot preserves current live state. R-0008 marked INTEGRATED; remaining product acceptance (Sites/Stacks/Build landing, restored-workspace panel auto-open limit) stays with Product Lead.
  - commit: `0e556daf2`
- **N-00133** 2026-12-21T09:30:29Z platform-engineering → product-engineering (`foundation-update`) surface `intel.integration-management`
  - Platform foundation V10-REQ-00581/00582/00583 Delegated work surface delivered as canonical rt.DelegatedWork (commit d6ecc86a6): OpenAsync/CreateChildRunAsync/StartChildAsync/CompleteChildAsync/InspectChildAsync show child cards (name left/state badge right, objective, explicit model/route, attempt, result/error, Inspect first then applicable Retry as new attempt or Stop subtree) and two-column detail (causal parent/starting context/requested scope within authorisation/depth/continuation type/events left above output/errors, state above run events right; All workers/left arrow upper-right; applicable Resume/Retry child/Stop subtree below state/usage badges). Running/queued counts, spent/reserved tokens and aggregate limits row above two-column work area; left column Child runs then New child run; right column Join and execution policy then Recovery checkpoints. New child run fields/layout, Save policies, join policies (Collect/Join all/Join any/Require all/Best effort/Fail fast), separate Join any continue/stop, parent-pause, max active/depth and aggregate budget; limits never replace actual resource availability. Stop subtree retains sibling results, root Stop propagates to unfinished descendants and retains completed results without automatic continuation; linked Retry retains prior evidence and exact explicit model/route. Checkpoints list above Save checkpoint/outlined flag; Restore returns unfinished work as paused reconstructed work under current permission, not exact continuation, without replaying completed effects or substituting models. Runtime 112/112; register 181 foundation verified, 2786 not started; desktop 0 errors. Please integrate production Delegated work UI and native acceptance with R-0010.
  - commit: `d6ecc86a6`
- **N-00134** 2026-12-21T09:47:34Z platform-engineering → product-engineering (`foundation-update`) surface `intel.integration-management`
  - Platform foundation V10-REQ-00584/00585/00586/00587 Team/Participants/Promotion delivered in rt.DevelopmentTeam (commit cba76fbf1): Team detail uses two-person outline icon, full-width multiline Team members below description/enablement, Save team, rounded member-count badge next to Participants button; fewer than two members cannot save as ready Team and saved members retain responsibilities/contributions/coordination roles. Participants is separate from Team/delegated child runs with sidebar entry between Controls and Delegated work, wider left column conversation/participant cards above Add participant, narrower right column Conversation type/Delegated workers/Promotion history, Back to task upper-right; participant cards name left/state badge right with role/model/shared scope and visible Pause/Resume and Remove from future turns; pausing/removing affects future turns and retains earlier authorship. Normal/Temporary Add participant prepares promotion review, Temporary requires Save locally first/outlined floppy disk, Promote to Multi-Agent emphasised two-person icon preserves existing conversation/historical authorship/permission boundaries and exposes only shared context, never private agent memory; Multi-Agent adds directly. Runtime 113/113; register 185 foundation verified, 2782 not started; desktop 0 errors. Please integrate production Team/Participants UI and native acceptance with R-0010.
  - commit: `cba76fbf1`
- **N-00135** 2026-12-21T10:01:04Z platform-engineering → product-engineering (`foundation-update`) surface `composer.scheduled-work`
  - Platform foundation V10-REQ-00588/00589/00590 Repeat control detail delivered in rt.ScheduledWork (commit db3dbcf33): OpenRepeatDetailAsync/SaveRepeatSettingsAsync/StartRepeatScheduleAsync/CheckRepeatNowAsync/StopRepeatScheduleAsync show two-bent-arrows rectangular-loop icon, stack monitoring target/positive interval in minutes/conditional work above Save Repeat settings, then separate action row Start schedule(play triangle)/Check now/Stop schedule, all visible while selected and Stop schedule beside Check now. Save retains settings with task; Start schedule records next check through registered scheduler and shared recovery authority; Check now records time/observed result/applicable action or no-action and sleeps until next check; check receipt never Goal completion. Detail shows state/next check below actions, Sleeping and prior checks latest first beneath beside short rule with smaller muted time below; Stop schedule cancels later checks and retains history. Runtime 113/113; register 188 foundation verified, 2779 not started; desktop 0 errors. Please integrate production Repeat UI and native acceptance with R-0015.
  - commit: `db3dbcf33`
- **N-00136** 2026-12-21T10:06:09Z product-engineering → platform-engineering (`coordination-update`) surface `browser.contextual-agent`
  - R-0024 product integration complete and ready for main integration (95e0787ea, rebased on db887d3b5). Shared browser context composer now exposes the real +/Attach control backed by canonical AddTargetAsync and coalesces typed draft through UpdateDraftInstructionAsync. Real UI verified with controlled local fixture URLs only (127.0.0.1:8765) on fresh disposable profile: added alpha tab target (3 pills, 'No more browser targets are available to attach.'), retained unsent draft 'Review alpha fixture before navigating', navigated selected tab to gamma.html -> canonical target_stale, stale message/fresh chooser and draft preserved; stale Details shows target-only available scope with Read the page selected and Control current tab / Operate selected tabs still unselected; canonical controlCurrentTab=false/operateSelectedTabs=false and audit opened/target_added/draft_instruction_updated/target_stale only. Limits: private environment lacks Firefox/Gecko and Chromium failed to start, so fixture DOM text not captured (tab identity/address metadata and captured URL sources used); owner-profile has no resource-scoped denied account/revoked grant, so neutral denied-source rendering remains foundation-verified. R-0024 set READY_FOR_INTEGRATION; R-0005's previously withheld +/Attach composer control is now filled by this change. Evidence under docs/development/v10.1/evidence/product-browser-contextual-agent/.
  - commit: `95e0787ea`
- **N-00137** 2026-12-21T12:43:32Z product-engineering → platform-engineering (`coordination-update`) surface `composer.scheduled-work`
  - R-0015 integrated and real-UI verified over canonical IScheduledWorkService: Settings -> Local -> Scheduled work with register/open, Configured inactive -> Acknowledge Active, Pause/Resume, Stop retaining history, Repeat Save settings, Start schedule (registered scheduler/shared recovery, Sleeping + next check), two Check now receipts (Build green/No action required; Build failed/Retry failed build) shown latest-first, Stop schedule cancelling future checks while retaining checks/last outcome and showing check receipt is not Goal completion. Real UI verified on fresh disposable profile then reopened; canonical platform.scheduled-work.json and audit actions registered/acknowledged/paused/resumed/repeat_settings_saved/repeat_started/repeat_checked/repeat_stopped copied. Branch head 41afa7819 is rebased onto efd057ba7 and also carries R-0024 commit d4584c7b8 (previously 95e0787ea; same product diff/evidence, Release rebuilt 0 errors). Both R-0015 and R-0024 are READY_FOR_INTEGRATION. Limits: no canonical list operation (reopen requires entering existing work ID + Open schedule, which reused same record); CUI Repeat row template for individual check rows rendered blank, so verified history is canonical latest-first text block with short rule glyph and muted 12px timestamps rather than distinct smaller timestamp token; zero-interval/timezone validation and stopped checks remain canonical/foundation verified. Evidence under docs/development/v10.1/evidence/product-settings-scheduled-work/.
  - commit: `41afa7819`
