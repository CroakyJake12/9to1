# 9to1 feature inventory

The original 18 November handoff identified this register as HANDOFF-007. Record the current production route, its existing behaviour and the required change before editing a surface. Use the following classifications.
**Conforming** · **Adaptation** (keep behaviour, change presentation/placement) · **Conflict** (cite the specific requirement being violated) · **Additional compatible feature** (preserve) · **Incomplete** (specified, not implemented).
Evidence levels: `code` (source inspected) · `test` (focused check passes) · `native` (running dev copy observed) · `not observed`.

## Games Contents on the shared Files browser foundation · 3 December 2026

**Adaptation / incomplete wrapper reuse** — V7 s6.B.a.i.1.a and s5.B.f.i.1–5.
`HavenOS.Files.Browsing.ScopedFileBrowser` now supplies the reusable,
storage-agnostic navigation, search, sort, folder, selection, breadcrumb and
contextual-command contracts in the Files CUI project. Games Manage Game /
Contents, the Scene drawer and the scene asset picker bind that one model
instead of duplicating query/kind/folder/selection state. The wrapper supplies
its own app identity, authorised project root, kind presentation, creation
actions and generated-file visibility; every mutation still runs through Games'
owning project operations. Scope normalisation refuses absolute, escaping and
duplicate identities. Evidence: `code` and 8 foundation tests plus the 34-case
Games Contents cohort; no native visual comparison of this slice yet, and the
actual Files browser surface/Details/preview contracts are not yet embedded.

The owner-provided 26 November v5 Specification and Atlas govern the current native migration; their exact identities are recorded in the [migration assessment](../native-migration-20261126.md). The [22 November source register](../../specification/owner-references/2026-11-22-atlas-v4/README.md) and earlier entries retain their original dated scope.

## GPU connections and Volta Forever · 28 November 2026

**Additional compatible feature / incomplete runtime qualification** — owner
request and V6 s2.B.c.iv.7–11. Inference Settings gains multiple physical GPU
selection with Modern Generation and VM-isolated Tesla V100 modes. The VF fork,
complete source pin, notices and hash manifests are maintained beside explicit
requirements. Desktop interactions and production ALORA kernel parity pass.
A bounded native Flash base-model fixture matches all eight greedy token IDs on
V100 and RTX; a fixed Inkling CUDA/RPC comparison completes the same final answer
and releases both GPUs with and without VF. The latter is admitted as an
experimental exact recipe. Broad context/adapter/lifecycle qualification remains
open, and native Thunder transport across the VM is not implemented. See
[implementation and evidence](../gpu-connections-20261128.md) and the
[native transport feasibility record](../native-thunder-vm-transport-20261128.md).

## Local Agent RAG · 28 November 2026

**Additional compatible feature** — v6 Agent local execution, owner request.
Dulche generation accepts an explicitly scoped, source-pinned local retrieval
corpus, with bounded BM25 excerpts and citation receipts. Existing desktop
retrieval/UCML owners remain intact. Focused backend tests and real source
queries pass; native controls, live deployment and real-model evaluation remain
open. See [local RAG checkpoint](../local-rag-20261128.md).

## Atlas takeover · 27 November 2026

Owner-supplied Atlas v5 SHA-256 `9ce46ba954c95ccc025d17f2a5564c9e3b8adf53b4c752650dc725305c1841e6` is the design reference for this pass. The owner requested ordinary Spaces conversation entry, lower latency, replacement of legacy presentation and readiness for independent work. See [the takeover ledger](../atlas-takeover-20261127.md).

| Capability and route | Classification | Current evidence and remaining gate |
| --- | --- | --- |
| Spaces ordinary entry, Atlas045 / IX-SPACES-011/014 | Adaptation | Initial entry opens a purposeful unsaved conversation; repeated rail entry must restore the exact eligible retained conversation/draft. A confirmed write-only cache regression is under correction. Saved, Study, Assistant and Task route admission remains authoritative. Earlier owning route/history cohort58/58; new restoration checks and native successor pending. |
| Spaces management, Atlas045 | Adaptation | Explicit Manage Spaces preserves the workspace. Context, parent, archive and creation remain available. Rendered scene13/13 and responsive sidebar4/4 owning cohorts pass separately. Sidebar232/210 with auto-collapse below750 preserves manual intent and close reconciliation. Native comparison pending. |
| Chat typography and width, Atlas045–046 | Adaptation | Rail 60, sidebar 232, header 66, transcript/composer maximum 820, stronger readable text and numeric font weights. Generated Markdown inherits body typography; the unsupported blockquote border length is repaired. Six owning typography cases pass. Exact native comparison pending. |
| Assistants catalogue/work, Atlas050–053 | Adaptation | Portrait cards, compact identity, finite transcript/composer and default-closed optional Workspace. Rendered first-use/Task/history/draft cohort3/3 passes at863b6d2bd. Unit viewport/routing9/10: long Task draft plus attachments at360x640 still exhausts transcript height; correction required. Canonical retained left navigation is assigned separately. |
| Attach, Formatting and Options, Atlas043/047/293 | Adaptation | Actual Attach/formatting exclusion, current-owner focus restoration, one Options entry and explicit permission Save. Selection-only formatting preserves whole drafts. Options15/15 keyboard and15/15 Skia pointer cohorts pass at86d442822 with actual dismissal/focus/staged-state checks; native PC qualification remains pending. |
| UI lifetime, sidebar and scrolling | Conflict corrected in source | Live repeated rows subscribe only for their owned lifetime; 17 focused cases pass. Global Browser layout scanning is removed. Scroll layout/paint classification passes 39 owning cases. Sidebar toggle avoids repeated history/extensions reads; transcript slot ordering no longer copies the full message list. Native latency remains to be measured. |
| Dulche status and capability projection | Conflict corrected | Descending run index preserves2,586 records;65 service cases pass. Follow-up five-sample medians during guarded build: status3.276ms and capabilities17.003ms, all HTTP200. No model restart. Endpoint observations do not establish whole-app latency. |
| Build programme selection | Conflict corrected | Traverses eligible records beyond the first 200-row preview, preserving eligibility and order. Five owning catalogue cases pass at 5c2f5c1b5. This does not establish actual model coding quality. |
| Restored Files preview and app retirement | Conflict corrected in source | Expected empty local-source previews remain visible refusals after actual authority checks; genuine I/O/cleanup failures remain retained. Three owning Files cases pass. Old runtime still has a retained failed normal close; persisted profile backed up, explicit Force quit choice and reviewed recovery not yet performed. |
| Ordinary Chat branch/input ownership | Conflict corrected | Same actual user transaction captures branch/input/turn; response validates that exact input and unanswered turn, with create-only rollback on refusal. Owning SQLite22/22 and ordinary-service Stop/regeneration/concurrency23/23 pass at863b6d2bd. Prompt history remains live on the pinned branch; stopped partial durability and RT026 watermarking are separate open gates. |
| Independent Build and interrupted responses | Incomplete acceptance | Real mission, tool, guarded verification, review and integration sources exist. Native real-model task acceptance, complete RT026 modes/journal and stopped partial-response durability remain open. Current available memory is below the existing 12,000 MiB Build admission floor; neither that guard nor inference configuration has been changed. Existing scripted CPU results do not close these gates. |

## Native migration and usability · 26 November 2026

The owner requested direct native use of Spaces, Build and Dulche, then identified the live Models page as unusable. The current acceptance path is: select the exact installed model, send without a separate load step, cancel the same response, reach performance/adapter controls, and preserve draft/history/profile state. Reference: RUN106, PICK001–009, IXSPACES025; Atlas `home-models`, `home-models-installed`, `home-model-details`; the direct optimiser and LoRA controls are also explicit owner requirements.

| Surface | Classification | Current source change and evidence boundary |
| --- | --- | --- |
| Compact model picker → Spaces Send | Conflict corrected in source | Compact **Use model** performs the guarded canonical save and awaits the originating chat bridge. It disables other retained candidates so the selected model cannot silently resolve to a different one. Explicit missing selections remain unavailable. The first live test exposed the old unsaved-draft bug; it is retained as failed evidence, not ALORA acceptance. |
| Home → Models | Adaptation | One full-width model panel, readable selected identity and runtime state, four sections (Chat, Performance, Adapters, Advanced), one page scroll area. Catalogue/import discovery is deliberate; opening and hiding it must preserve installations and current response ownership. Exact native viewport acceptance remains required. |
| Dulche → direct Send and Cancel | Adaptation / reliability correction | Send owns one response and its exact stop receipt; bounded stalled-stream handling preserves partial output and newer drafts. Mode changes preserve the composer. |
| Performance and adapters | Additional compatible features | Strata tuning remains backend-qualified and context-preserving. Durable operation/rollback discovery survives reopening. Adapter bindings use exact model identity and actual Specialist IDs; unsupported fixed ALORA edits stay explicit. |
| Dual GPU and crash recovery | Partial capability | The existing pooled Inkling backend serves one model across RTX 5080 + V100; the ALORA profile remains a distinct RTX route. Central recovery and settled stop contracts are source/test evidence until the exact live workload and guards are observed. |

See the [full assessment and evidence ledger](../native-migration-20261126.md) for source/tests, deployment receipts and remaining v5 parity requirements. This entry does not certify complete v5 parity, ALORA multi-GPU qualification, ALORA tuning or the complete RT026 compaction journal.

## Dulche integration · 23 November 2026

At `b10098944`, Home's published model picker and Discover route exist. The checked-in runtime has agent execution, a canonical model registry and a GGUF Unix-socket worker broker. The development profile stores a Boolean residency preference. **Incomplete** (RT-001–005, ARC-001, MODEL-001–006 and the owner's 23 November brief). A user must be able to open the existing Dulche route, connect to the independently supervised service, select an installed model and stream a verified reply. The model picker must resolve actual lifecycle state, support manual suspension and connect to the same import, download and job owners as the service. The four-mode close policy and the independent emergency stop need native and resource-reclamation evidence. Initial classification is source inspection only.

### Spaces current-chat model selection · 26 November

**Partial adaptation** (PICK-004/008, SPC-002/017/020; `host-model-picker`, `spaces-chat`). An authorized saved Home route can update the originating selected Spaces Chat without starting a request or changing an in-flight model. Stale tab, conversation, actor, selection and catalogue observations refuse; a missing model does not fall back. `code` + focused headless `test`; native picker-to-provider validation and independent review are pending. The per-conversation restoration boundary, ordinary Stop/close recovery and branch-bound regeneration remain open; see the receiving coordinator's `terra-spaces-independence-20261126.md` handoff.

## Current pass · 22 November 2026

The owner’s 22 November v4 Atlas and bundled four-volume specification govern current product work. The 18 November map and dated observations below describe their original revisions.

| Surface | Classification at 8da96dbb3 | Required user flow |
| --- | --- | --- |
| Browse native application tabs | Adaptation (UI-006, HAV-TAB-002). Clean left-aligned titles and joined close controls already work. Icons are missing and 200-unit tabs overflow early. | Open Home, select an app tab by title or icon, close a closable tab, and use horizontal overflow or the keyboard to reach remaining tabs. Preserve the same tab and drag targets. |
| Home Settings / Appearance | Adaptation (UI-001–017). The shared Home fragment has functioning theme and accessibility writes. Its current “Brightness” row selects legacy appearance modes. Independent continuous adjustments are incomplete. | Open the Home gear, identify the selected theme, choose an available theme and see the real response from the preference owner. Preserve saved values and failure/refresh states. |

### First native checkpoint

On 22 November the shared strip gained app artwork and heavier text (`8185046f4`). The Home Appearance gallery, independent brightness and colour contrast controls, keyboard-adjustable pill sliders and material fixes landed through `9235cca81`. Native checks included theme switching, persistence and restoring the development profile to Glow, SuperDark and 50/50. The local report records 76 focused CUI and 12 desktop test passes. Its existing Home failures, the separate Windows build errors and the Write close refusal remain recorded under their original checks. [22 November checkpoint](../../../work/coordination/atlas-20261122/pass-state.json)

### Cloud continuation

| Surface | Classification | Current user flow |
| --- | --- | --- |
| Home gear → Settings → Appearance | Adaptation and partial coverage (SET-001–006, UI-001–017, IX-BASE-008) | The gear opens Global → Appearance. The searchable, keyboard-navigable rail includes all 73 Atlas directory destinations under Global, Local, 9to1 Haven and Apps. Available actions open the original owner. Categories with unavailable services state the prerequisite. Appearance and Theme Options open the material editor. Explicit Save activates the authored theme, and Escape discards a draft. The dedicated Accent palette edits the same global and per-app preferences and returns focus to Theme. Layout opens the separate Dashboard and New Tab owners, links to Accessibility, and offers recovery of saved appearance. The gallery renders saved materials. |
| Dashboard and New Tab | Adaptation (HOME-001–005, IX-HOME-006–012, SHELL-005) | Dashboard has its own route, tab identity and saved layout. New Tab has profile-scoped layout presets, clock, backgrounds, shortcuts and widget placements. Ask AI opens the exact unsent text in a separate Spaces conversation while retaining the source tab. Add shortcuts opens a centered, searchable catalogue of available Home destinations and enabled native apps. Existing pins appear checked. Custom address accepts a validated HTTP(S) address. Customise edits, removes or reorders shortcuts through visible buttons or Alt+Arrow. Pinned destinations and Shortcut order in Settings open that same editor and retain the Settings tab. The six widget types use their owning local data where available. |
| Native Browse tab focus and toolbar | Adaptation (UI-006, IX-HOST-001–002, SHELL-005) | At desktop widths the shared Home rail groups its working routes and exposes the Account and Assistants owners. Its footer keeps Settings reachable at narrow widths. The leading 9to1 mark, neutral selected tab, adjacent New Tab control and model disclosure follow the shared shell. Directional keys move focus through full tab titles. Enter selects, Close remains separately reachable and successful close or reopen transfers focus through the workspace owner. Ctrl+L from nested Settings selects the editable address or its retained draft. Focused popups and child controls that claim the shortcut keep it. The selected theme editor contributes Save theme to the Browse toolbar at widths of 800 device-independent pixels and above, or to overflow below 800. |
| Home rail and compact Settings | Adaptation (HOME-001–005, SET-001/005) | Desktop rows show readable labels on the existing rail. Compact New Tab keeps Search, Go and its quick actions within the view. Back stays visible as Settings categories scroll. |
| Main model picker | Adaptation and partial coverage (PICK-001–009) | The model button opens a compact view backed by the Home model source. More settings and Back share the same route editor and draft. The existing Save and new explicit Discard operate through the same owner. Runtime role switching and context Apply remain open. |
| Spaces Chat Options | Adaptation (APP-SPACES-002, SPC-010, NCONV-010/012) | The conversation viewport keeps the popup below the shared chrome. Narrow mode scrolls to permitted actions and their Save and Cancel controls. Escape returns focus and preserves the draft. |

The shortcut owner is the `UnifiedHomePage.Shortcuts.cs` family with data in `NewTabLayoutPreferences.cs`. Legacy layouts without a shortcut field receive Apps, Library and Dashboard. An explicitly empty list stays empty. Reset restores shortcut order while keeping destinations and labels. A native app pin stores the exact registered mode ID and canonical address. For example, Boards kept mode ID `a0000000-0000-0000-0000-000000000023` and opened `9to1://boards` after restart. A revoked or disabled app stays in the layout as an unavailable pin. The centered picker uses three columns at 1440 × 900 and two at 720 × 520. Cancel from Custom address restores its query and focus. In edit mode, dragging a shortcut or using Alt+Arrow on its grip reorders the saved references. Escape and dropping outside a card preserve the order. Pointer and keyboard checks passed at 1440 × 900 and 720 × 640. Cross-app artifact selection, dropping external artifacts on Add shortcut, and shortcut icon editing are still open. [Native shortcut journey](../evidence/atlas-20261123-shell-completion/journeys/registered-shortcut-journey.json) · [Shortcut tests](<../../../9to1 Workspace/shared/tests/Haven.Desktop.Tests/UnifiedHomeContentTests.NewTabShortcuts.cs>)

The Dashboard briefing uses the Dashboard snapshot’s task agenda, events from visible Planner calendars and recorded time from active Study subjects. The Library, Tasks and Study actions open their owning destinations when available. The briefing default is selected only when the current layout is absent and the legacy layout lookup succeeds with no placements. Existing current and legacy widget layouts retain their own arrangement. All 20 Dashboard cases passed on the integrated Linux build, including preservation of existing arrangements. [Dashboard source](<../../../9to1 Workspace/shared/src/Haven.Desktop/Views/Pages/Home/NewDashboardPage/NewDashboardPage.Briefing.cs>) · [Dashboard tests](<../../../9to1 Workspace/shared/tests/Haven.Desktop.Tests/HomeDashboardCuiRenderTests.cs>)

The theme toolbar and overflow invoke the same Save command from the selected editor. The focused tests used two live editor tabs at 1440 × 900 and 720 × 520. An admitted save finished in its originating tab after selection moved. The second tab kept its draft, address text and focus, and stale commands could not save either draft. At that checkpoint, global chat-bar placement and interface scale still needed native integration. The Settings catalogue identifies unavailable operations such as account-wide permission and privacy editing, billing, host sandbox policy, app package management and keyboard remapping. The Atlas onboarding choices for Local and Local + Cloud still need a native provider and routing owner. [Theme toolbar tests](<../../../9to1 Workspace/shared/tests/Haven.Desktop.Tests/NativeThemeToolbarTests.cs>)

[Cloud checks and captures](../evidence/atlas-20261122-cloud/README.md) · [Atlas and native visual comparison](../evidence/atlas-20261123-visual-review/README.md) · [Settings, appearance and New Tab continuation](../evidence/atlas-20261123-shell-completion/README.md)

## 23 November continuation

Layout now opens the dedicated Accessibility page. The shared shell, Home, New Tab, Dashboard and Settings use the profile scale. Compact Settings keeps the scale preview and its actions reachable at 175%. New Tab shortcuts have a native secondary menu and editable icons. Icon changes preserve the destination, registered app identity and other layout fields. The global contextual chat composer and its placement control remain unmounted. [Accessibility, Dashboard and shortcut evidence](../evidence/atlas-20261123-accessibility/README.md)

The three Haven keyboard routes show the current commands for moving focus, dismissing a popover and activating a control. Searching for each category and pressing Enter opens its map. The two tested window sizes were 1440 × 900 and 720 × 520. The current host has no shortcut reassignment store. [Keyboard comparisons and native receipts](../evidence/atlas-20261123-accessibility/README.md)

## 24 November · Files change-feed continuation

| Surface | Classification | Acceptance and evidence |
| --- | --- | --- |
| Files API → connected Drive → resume changes | Conflict corrected (Files requirement: resumable typed change feed with stable event IDs/cursors) | The existing `GET /api/files/v1/changes` checks for one more SQLite row before returning a continuation, without dropping that row. Resume from the last delivered event and omit the continuation on a full but terminal page. Malformed or repeated query values get a typed pre-operation error instead of a coerced cursor. Authenticated route and SQLite regression tests verified this with a fake provider. No production deployment or live Google Drive test. This does not add Drive live subscriptions. |
| Files API → connected Drive → upload and resume changes | Implemented backend slice (APP-FILES-001, IX-FILES-003) | Verified Drive upload receipt commits canonical metadata, the completed transfer and one `FileContentCommitted` event atomically. A failed local journal recovers by checking the same upload without a second media PUT. Workerd exercised owner-only HTTP, upload, change read and reopen against a controlled provider; live Google and browser rollout remain untested. |
| Files API → connected Drive → rename / move | Backend collision preflight (APP-FILES-001, IX-FILES-003) | Bounded, metered Google Drive exact-name lookups refuse observed collisions before any write. A failed or incomplete lookup cannot authorise a write. Local Workerd verified the owner-authenticated typed NameConflict and absence of a write or change receipt; provider simulation verified retry with original item identity after the collision is resolved. This is preflight, not atomic provider-side uniqueness against another Google client. Replace and copy, browser collision UI and live-provider rollout remain unverified/outside this increment. |
| Files API → connected Drive → reconcile confirmed edits | Implemented backend slice (APP-FILES-001, IX-FILES-003) | A provider-confirmed edit atomically commits the canonical revision, resumable event and immutable receipt, waiting for SQLite durability before acknowledgement. An injected journal fault left the prior local revision intact; status reconciliation emitted exactly one event and reused the receipt without a second remote PATCH. No live provider rollout. |

## Actual implementation map (code-observed 18 Nov)

| Area | Real location | Notes |
| --- | --- | --- |
| Haven desktop shell (running app) | `9to1 Workspace/shared/src/Haven.Desktop/` (Views/Pages, Views/Shell/TopRail), `Haven.Application`, `Haven.Browser`, `Haven.Infrastructure` (BrowserTabHostManager), `Haven.UI`, `Haven.SharedHeader`, `Haven.Core` | AXAML-based host; solution `9to1 Workspace/shared/Haven.sln` |
| CUI framework | `framework/CUI/`, plus per-app CUI projects (e.g. `9to1 Workspace/Cards/CUI`, `Data/Cui`) | eng/9to1.ps1 `-Component cui` check lane; `eng/development/ci_cui_owned.py` |
| Home | `9to1 Workspace/Home/` (Source, UI, NativeUI, extensive Tests) | model picker tests exist (HomeModelPicker*) |
| Spaces / composer | `9to1 Workspace/Spaces/` | — |
| Boards | `9to1 Workspace/Boards/` (app, hui, Host, contract + tests); `Haven.Desktop/Views/Pages/Boards/BoardsPage*.cs` | appflowy donor packaging: `9to1 OS/packaging/boards-appflowy/` |
| Write / Present / Canvas / Cards / Data / Forms / Files / Planner / Studio / Sites / Stacks / Terminal / Wave / Picture / Motion / Connect / Mail / Assistants / Accounts / Browse / Build / Dev / MiniComputer / Root | matching `9to1 Workspace/<Family>/` folders | each has its own projects/tests |
| Web line | `apps/Web/` (Blazor WASM, needs `wasm-tools` workload — not installed locally; built in cloud/CI lanes) | separate host composition |
| Avalonia Home app | `apps/Home/src/AvaloniaHome/` | separate host |
| Android / 9to1OS | `9-1 OS (Android)/`, `9to1 OS/` (packaging recipes incl. Dulche llamacpp, shell, welcome) | delivery lane |
| Cloud services | `cloud/` (files-drive Node service, accounts, billing, cake-id-auth, public-sites) | owner's Drive work merged 17 Nov |
| Donor engines | `9to1 Workspace/Browse/Source/FirefoxGecko/`, Boards appflowy, Canvas rnote etc. | boundary: adapt behind contracts, never opportunistically refactor |

Build/check entry points: `eng/9to1.ps1 restore|build|test|verify|package-linux|package-windows -Component core|cui|home|spaces|shared`; guarded heavy builds via `eng/development/guarded_lowmem_build.py` (memory floor for the resident model host); owned-surface checks in `eng/development/checks.json`.

## Slice status

| Slice | Requirement IDs | Status | Evidence |
| --- | --- | --- | --- |
| S0 authority ingest + baseline | HANDOFF-001/002 | **done this session** (package verified 518/518; AGENTS.md + provenance.json + open-decisions.json updated; Haven.sln Release build running under memory guard — result recorded in build-baseline.md) | command output |
| S1 Haven shell tabs | HAV-SHELL-001, HAV-TAB-001–004, CTX-01, QA-01, THEME-004 | **implemented (this commit)** — visible X with accessible name on every closeable tab in both the CUI scene strip (shared TabStrip) and the AXAML twin; icon + left-aligned bold title; close selects right→left; closing the last tab opens the New tab surface; focus moves to the resulting tab; CTX-01 items added (New tab, Reload enabled per tab kind, Pin/Unpin, Mute disabled, Reopen closed disabled) | `code`+`test`: Haven.Desktop net10.0 Release 0 errors; Haven.UI.Tests 176/177 with new close-control test passing; sole failure proven pre-existing at pristine 7d6972325 (stash-and-rerun). Native on-screen retest NOT RUN — owner's running copy is the gate |
| S2 design system (accent treatments, Professional controls, scrollbars, typography) | THEME-001–005, CUI-001–004 | **investigated; no conflict found on the checked items** — THEME-001: user accent flows through `AccentColourCatalog.Resolve` whose anchor families are single-hue by construction (Blue dark `#4E86FF/#74A1FF/#2F62CC`; per-surface `Hues(...)` likewise), and `HavenAccentScope` maps AccentSecondary/Tertiary from the same palette, so selecting blue cannot switch secondary navigation to purple. THEME-004 shipped with S1 (left-aligned tabs; only the picker segments centre in S4). THEME-005: CUI owns the scrollbar template (`CuiControlTemplates.ScrollBar`/`ScrollThumbFace`) — transparent full-drag-track, theme-scoped `CuiScrollBarSize`/`CuiScrollThumbThickness`, high-contrast widens the thumb to full rail, rail buttons and face painted from theme tokens via `CuiPropertyPresentation` (Theme level), so scrollbars follow surface/theme without hiding overflow. Not yet examined: THEME-002 hover/focus/selected parity across the full component matrix and THEME-003 accent-preview screen (belongs to S5 Appearance). | `code` evidence (files + hashes below); no native retest |
| S3 Home/New tab start surface | HOME-001–006, HAV-TAB-001, CTX-02 | **first increment done** — the retired AXAML tile dashboard is no longer reachable as the New-tab fallback or as a restored “home” session tab; both now open the canonical CUI unified start surface (`NewDashboardPage`), saved titles/identity preserved (HOME-001 “older home-dashboard references resolve to the same surface”). Classification recorded below for the remaining HOME rows. | `code`+`compile`: Haven.Desktop net10.0 Release 0 errors (guarded, 117s); Haven.UI.Tests 177/177. Native on-screen retest NOT RUN — the owner's running copy is the gate. Rest of HOME-002/003/006 NOT RUN |
| S4 model picker | MODEL-001–006, CTX-10 | not started (HomeModelPicker* CUI controller/projection tests exist — prior slice work; verify vs new contracts) | not observed |
| S5 Settings three-tier taxonomy | SET-001–005, SET-ROW-001–004, 5.1.1 map, CTX-09 | not started | not observed |
| S6 contextual AI bar + per-app entry points | AI-BAR-001–004, CANVAS-002, APP-DATA-003 | not started | not observed |
| S7 Boards chrome + save/recovery | BOARD-001–003, BOARD-UI/MODE/SEL/CTX/SAVE | not started (BoardsPage + appflowy host; .9to1board codec + prior reopen tests) | not observed |
| S8 Spaces composer/run states | SPACE-UI-001–014, ASSIST-001–005, AUTOSAVE-001, SPACE-001–015 | not started | not observed |
| S9 browser tools/manage/inspectors | BROWSE-001–005, CTX-11/12 | not started | not observed |
| S10+ app-family sweep | 8.1–8.13 (WRITE, PRESENT, CANVAS, LEARN/Cards, DATA/FORMS, FILES/LINK, PLANNER/AUTO, MEDIA, BUILD/AI-STUDIO/GAMES, CONNECT/LIVE/MAPS/SHELF/PLAY, PROTOTYPE/PATHS/REPLAY, TERMINAL/VM/ADMIN/OS/LAUNCHER) | per-app status pending investigation; families exist as projects above | not observed |

## Capability register (per surface, filled before touching)

(Completed slice by slice; each row gets requirement IDs, Screen IDs, classification and evidence.)

### S1 shell tabs — code observations (18 Nov, `code` evidence, behaviour not observed)
- Shell tab strip: `Haven.Desktop/Views/Shell/TopRail/TopRail.axaml(.cs)` — TabStrip StackPanel inside a horizontal ScrollViewer with chevron scroll buttons; `BuildTab` renders centred bold title + length-heuristic underline, **no icon and no visible close X** (close only via right-click menu items: Rename tab / Close tab, `TabCloseRequested` → `MainView.axaml.cs:3321`). Conflicts HAV-TAB-002 (icon, left-aligned bold title, separately-focusable named X) and QA-01; THEME-004 (left align). `TopRailTab` record already carries `IconKey`/`IsCloseable` — presentation adaptation, data exists.
- Parallel implementations to reconcile: `TopRailFinalScene.cs` (popup menu incl. Close tab destructive-separated) and `TopRail.HavenScene.cs` (forwards `_havenOwnedScene.TabCloseRequested`) — one shell tab implementation must win (one-implementation-per-app rule).
- Browser web-tab strip (web content tabs): `Views/Pages/Browser/BrowserHavenScene.cs` DynamicUI "BrowserTab" template — routed Select + close "x" per tab; `BrowserPage.CloseTabAsync` selects right-then-left (index clamp) and creates a New tab surface when the last tab closes ≈ HAV-TAB-003, but focus movement to the resulting active tab and the recently-closed reopen extension are not implemented; tab context menu CTX-01 (Duplicate/Pin/Mute/Move/Close others/Close to right/Reopen) absent.
- Closest spec text: HAV-SHELL-001, HAV-TAB-001–004, HOME-001, CTX-01, INPUT-001–008, THEME-004. Screens: host-newtab, home-apps/models/assistants.
- Pre-existing failure RESOLVED (S2 first item): `HavenUiFoundationTests.Button_hover_tint_uses_its_effective_background_and_skips_transparent_buttons` lacked the layout pass its bounds-identity assertions depend on (renderer paints whatever layout produced; with no layout every bounds is the zero rect, so the transparent button "matched" the custom tint). Fixed by running `HavenLayoutEngine().Layout(root, 300×200, …)` before `Render`, strengthening rather than weakening the test. Haven.UI.Tests now **177/177** (guarded lane).

### S2 design system — code observations (18 Nov, `code` evidence)
- Accent pipeline: `Haven.Desktop/HavenUI/Tokens/AccentColourCatalog.cs` (thirteen single-hue anchor families; default Blue index 7), `SurfacePaletteCatalog.For` (per-surface hue anchors; personalisation override threads `OverrideAccent` through; Glow theme vs `Express()` Professional branch documented at source), `HavenAccentScope.ApplyScope` (accent resource family from one palette), `HavenAvaloniaThemeResolver` (CUI token `Accent/AccentSecondary/AccentMuted→HavenAccentTertiaryBrush/...` single-family mapping). Classification: **Conforming** to THEME-001/002 for the accent-derivation question.
- Scrollbars: `framework/CUI/Runtime/CuiControlTemplates.cs` `ScrollBar`/`ScrollThumbFace` + `CuiPropertyPresentation` Theme-level parts + `CuiComponentStyles` registered by `CuiNativeHost.InitialisePrimitiveTheme` (App.Initialize loads no donor Fluent). Classification: **Conforming** to THEME-005 (visible themed thumb, transparent track, HC full-rail, no overflow-hiding). High-contrast and Bright variants exist; rendered appearance not observed.
- Glow vs Professional: matches the 25 October owner clarification reference (per-app accent overrides under Professional fallback rules — surfaces here carry their own Hue; user override wins). Home global controls shared — S1 done.
- Outstanding S2 work: component hover/focus/selected parity matrix (CUI-002) and the Appearance preview screens arrive with S5; strong-text sweep (THEME-004) audited during each surface slice.

### S3 Home / New tab — capability register (18 Nov, `code` evidence; runtime NOT observed)
Parallel start surfaces found in `Haven.Desktop/Views/Pages/Home/` (one-implementation-per-app gap):
- `NewDashboardPage/*` (CUI: widgets, custom widgets, DashboardWidgetCanvas, assistant/DashboardEditPlanner, lifecycle) — **Canonical start surface**; wired as the shell's initial Home tab (MainView 447), `OpenDashboardAsync` and the unified workspace host. Classification: conforming family; per-HOME-item verification pending.
- `HomePage.axaml.cs` (AXAML tiles, `_isCustomizing`, DispatcherTimer clock) — legacy tile dashboard. `HavenShellEdition.cs` (read 18 Nov): enum doc states **“Startup always selects New; Classic remains only until migration parity permits deletion.”** So `MainView:883` `_homePage ??= CreateHomePage()` sits in the *Classic* branch of `OpenHomeAsync` and is a documented temporary compatibility path, not the active surface; the New branch routes to `OpenDashboardAsync()` → `NewDashboardPage`. Field default is `_edition = HavenShellEdition.Classic` (MainView:153) with `SetEdition` at :428. Classification: **adaptation pending owner migration-parity sign-off**, cited to HOME-001 — do NOT delete the Classic branch (user capability/data); the two non-edition-gated callers (New-tab fallback, home session restore) were routed to `NewDashboardPage` in 64b48baa7.
- HOME-002 (visual Customise mode): **adaptation, not deletion** — `NewDashboardPage` owns a real customise state machine: `NewDashboardPage.Cui.cs:33-34` (`IsCustomizing`/`CustomiseLabel` bindings), `DashboardWidgetCanvas.cs` (`SetCustomizing`, per-widget drag handles gated on customise at :385/:454), `NewDashboardPage.Widgets.cs` (`_widgetCustomizing`), `NewDashboardPage.CustomWidgets.cs` (Add/Delete widget with two-step “Confirm delete” arming, layout rows removed alongside widget rows). Whether the mode *previews layouts/backgrounds/widgets* (HOME-002's “previews instead of text toggles”) needs the CUI document read + native view — NOT RUN.
- HOME-003 (layout metadata, source preserved): **conforming by construction** — `DashboardWidgetCanvas.Move` operates on `DashboardWidgetPlacement` list entries (layout metadata separate from widget bodies; CustomWidgets edits content and layout collections independently; delete is explicit and confirm-gated). Undo/Reset-layout path not verified — open item.
- HOME-004 (Search and Ask AI separate): the dashboard carries an assistant (Assistant.cs) with honest “changes preserved, ask again” failure copy (UX-004 ✓); a start-surface Search field was **not found in NewDashboardPage** — HAV-SHELL-001 places universal search in the persistent top rail (`TopRailFinalScene.SearchButton` → `ShowUniversalSearchAsync`) and Ask-AI lives in Go/dashboard assistant: one search box, one AI entry point, no conflated action observed. Provisional classification: **conforming via shell split**; verify no page-level box appears when Customise adds widgets — NOT RUN.
- HOME-005 (scroll/overflow): dashboard page is CUI-drawn (scene overflow rules + S2 scrollbar finding); the only ScrollViewer in NewDashboardPage is the assistant panel (vertical Auto, horizontal Disabled — no sideways page overflow). Bright-side-line/visual aspect needs rendered view — NOT RUN.
- HOME-001/HAV-TAB-001: shipped in 64b48baa7 (fallback + restore on canonical surface). HOME-006 (draft shortcut/widget menus) — Draft-status in spec; customise handles exist; shortcut Edit/widget Configure are *proposed flows the spec itself marks not yet demonstrated* — hold as specified (the parallel-surfaces and edition analysis is in the HomePage.axaml.cs bullet above).
- `UnifiedHomePage.cs` + `UnifiedHomeContentFactory.cs:129` (CUI) — **Additional twin** created by a factory consumer not yet identified; classify after callers audited; no deletion authority from a mockup omission.
- `9to1 Workspace/Home` (`HavenOS.Home`, its own Linux test lane) — the Home service/app library behind these surfaces (model picker metadata, dashboard stores, theme prefs per its tests); **retained foundation**, not a competing shell page.
Remaining HOME rows: 002 visual Customise mode parity, 003 widget layout metadata incl. compact/wide + Reset undo, 004 Search vs Ask AI resolution honesty, 005 scroll/overflow no bright side line, 006 shortcut/widget context menus (CTX-02) — each to be verified against `NewDashboardPage` next; "New tab appears below Explore in the Home sidebar" (HAV-TAB-001) to check with the rail work.

## Native retest — 20 November 2026 (ATLAS window, coordinator, build atlas-g01sc-010be319d)

Actual self-contained dev copy started via live-preview custody at `010be319d` (profile `~/.local/share/9to1-development/profile`, guarded receipt retained). Observed on screen (evidence `docs/development/evidence/atlas-20261120/`, captures g01-01..g01-08):

* Start, render and **session restore are real**: seven tabs including previous Boards document and Files, reddit/Mesh pages, and restored titles **New tab** and **Home** (the S3 route commit's restore path exercised on actual user data). Files lists the user's eight actual Drive folders — preserved.
* **Tab alignment — RESOLVED (Sat, g01b-21-tabstrip-clean.png + BrowseWorkspace.cui source):** the visible tab strip is the Browse-native workspace row (`BrowseTabButton HorizontalContentAlignment="Left"` + trailing `×` + `+`), which matches THEME-004/HAV-TAB-002's left-aligned/trailing-close requirement; `TopRail.BuildTab` is likewise conformant. Last night's "centred" reading came from the broken pre-restart X session (input-dead, placement-negated — GitHub issue #40) and the app-INNER tabber row. Label casing "New Tab" is correct: the Atlas mockup's own UI copy uses "New Tab" throughout.
* **Remaining tab gap (confirmed Sat):** no tab icons. The visible strip has no icon slot and no per-tab icon/favicon plumbing exists; `TopRail.BuildTab` supports an `IconKey` but nothing populates meaningful values. The mockup shows tab icons/favicons.
* **Interactive activation — UNBLOCKED and PASSING (Sat):** after the owner restarted the session (issue #40), `eng/development/native_battery_g01.py` drives the real window: plus-button opens the canonical New tab start surface, Ctrl+T new tab, tab selection with truthful tooltips, user Drive folders intact (evidence g01b-13/-17). The earlier "cannot drive input" blockage was this session defect, not the app or the tooling.
* Tooling added this window: reviewed `reconcile-lost-guardian` custody lane in `eng/development/live_preview.py` (34/34 tests, commits 76259b2c1/010be319d) after the 18-Nov X-teardown left a lost-guardian state with no documented recovery; native capture helper `eng/development/native_capture.py`.

## Present selected-slide playback candidate · 24 November 2026

- **Conflict / partial adaptation:** `ED-PRESENT-004`, Atlas `present-editor`. The existing `PresentPage` passed the authoring index to a playback list that excludes hidden slides, so a preceding hidden slide could start a different slide. The candidate routes the selected visible SlideID to `PresentPlaybackSession` instead.
- `code` + `test`: guarded offline Core and headless desktop tests each pass one focused test. They verify visible IDs, keyboard selection and the Present control, and reject hidden or unknown IDs without changing playback selection. Starting from a hidden editor slide still falls back to the first visible slide.
- Native acceptance and the seven UI/UX tests are **not observed**. The managed preview reports a failed exit requiring reviewed recovery. This isolated candidate is not integrated and does not complete the broader `ED-PRESENT-004` requirement.


## Independence qualification — 26 November 2026

Build missions now bind verification reuse to the exact source diff and build/test recipe, retain server-issued run custody through interruption, reject unloaded explicitly selected models, and use bounded exact-token context projections. Full patches reach supervisor review. Integration uses a durable immutable commit intent and compare-and-swap of the expected parent; shared SDK flock, memory and disk admission preserve other workloads. CPU-only owning qualification: 38 tests passed, including two sequential implemented/tested/reviewed/integrated tasks and failure recovery. This does not establish the newly trained model's coding quality.

Atlas v4 `host-model-picker` / PICK-001–009: compact role/disclosure navigation uses the existing scoped catalogue and route editor. Model preferences preserve fallback candidates and explicit Save. Reasoning changes refresh the same route revision. 67 owning picker tests passed. Vision remains advertised-capability discovery only; the current picker contract has no live participant selection or context-apply transaction.

Native Build project-open status is positioned beside its action; existing mission rehydration, scroll/layout, CUI action diagnostics and transient failure display repairs are retained. Write now joins its pending statistics update after saving before acknowledging close preparation. Owning remaining-failure checks passed 19 tests. The complete desktop test selection was verified incrementally after enabling its required Skia capture mode and correcting stale fixture assumptions. Native runtime reload and the repository-open/inference workflow remain pending at this checkpoint.


## Native independence continuation — 26 November 2026

The native Build CPU qualification now completed a real 9to1 source edit, an intended failing regression followed by a passing result, full-diff review-receipt exchange, and a guarded Git commit (`77a77ec7c8`). The produced repair reconciles partial edit-batch progress against the actual source diff, restoring fresh reads and edit checkpoints after a later item fails. The SDK runner now reports lock-wait exhaustion as transient verification exit124 without starting a command; it preserves serial access, bounded waits and cancellation. Focused owning checks accompany both repairs. This establishes the native workflow with a scripted CPU backend; real model coding quality and the broader independence acceptance remain separate.


### Chat continuation — native independence controls (2026-11-26)

- Build: native CPU-scripted fail/repair/test/review/commit cycle completed at77a77ec7c8, integrated94c62c08c; SDK admission124 remains recoverable, and read-only retry does not poison dedup or reset idle progress. Historical failed requirement retained.
- Spaces: acknowledged ordinary Stop joins exact source cleanup; Home model route remains bound to originating conversation. Regenerate uses existing branch-bound input and preserves branch drafts/attachments; queued messages prevent branch-changing regeneration before side effects.
- Dulche: owned stop requires exact ID, terminal state and explicit settlement. Source daemon contract captures the worker's real finished event and bounds its wait outside locks. Production daemon deployment and real-model qualification remain pending; no training/GPU/service mutation.
- Build CUI: independently reviewed Antigravity grouping/promoted mission controls; all existing actions, bindings and IDs preserved; bounded header Wrap rows and earlier manual-project access. Full Atlas pane layout remains unimplemented.
- Focused guarded checks: recovery25; Stop/modelroute15; retrycache4; regeneration7; provider26; CUI41. Separate runs, with overlapping scope; full evidence in `.goal/handoffs/2026-11-26-chat-independence-continuation.md`. Native rendering/actual successor run must be recorded separately after publish.

### Native review-flow blocker found at 10:10 GMT

The9d2a41cffe candidate published and launched under managed custody. Actual Home Settings Permissions navigation then crashed during first layout because embedded SettingsHavenScene supplied a unitless zero column. The focused correction uses0px and an owning native-scene measure/arrange regression. Runtime exit1 and profile evidence remain retained; the failed run is not acceptance of model selection/Stop/Regenerate. Replacement validation remains pending at this checkpoint.


### Space-scoped native Send boundary — 26 November 2026

Settings Permissions layout repair passed its owning Measure/Arrange check and its native route-review path. Live Send then exposed an earlier guard that rejected ordinary Space generation preferences before the actual original Space policy could derive routing restrictions. Fix `1ed75d244d` captures and intersects that real policy first, keeps existing restrictions and source/dispatch guards, and limits explicit materialization to ordinary producer calls. Canonical and continuation binder behavior is preserved.

Focused source reproduction retained the exact native failure (6 failed / 1 passed before correction); 35 owning Space policy/context cases passed afterward. The normal Application suite remains blocked by five unrelated existing xUnit1051 diagnostics, with no suppression or unrelated edits. A full dependency Desktop build then passed 25 focused cases, including actual compiled Space Send controls, route changes, Stop, regeneration and draft preservation. Native successor acceptance is still pending at this source checkpoint; headless controls and the CPU fixture do not establish real-model quality or visual Atlas parity.


### Existing Spaces store admission and draft recovery — 26 November 2026

Actual native Send reached the real ownership boundary and correctly refused the unbound existing store; its aggregate error exposed a lost uncommitted draft. The revision-aware draft fix passed the full focused 29-case compiled-control selection. The candidate now supplies the missing same-instance Spaces evidence provider and genuine Home Settings import/review/completion flow. Strict primary inspection performs no identity initialization, backup restoration or ownership binding. Approval alone does not import.

Twelve owning Spaces cases plus the existing embedded Permissions layout regression passed 13/13 with full production references. Tests cover the actual App/DI registration, compiled review controls, stale evidence, canonical audit-only recovery and the mixed independent-failure refusal. The earlier 9/11 audit failures remain retained. Native publication and the real Home ownership/Send/model/Regenerate/Stop sequence are still pending; see the continuation handoff for exact evidence hashes.


### Registered native model-route delivery — 26 November 2026

Native10fb verified genuine existing Spaces ownership review/import, actual Send, Regenerate with preserved draft/user rows, exact settled Stop and Send afterwards. The real model-switch gate failed despite a correct saved Home route and header: the picker expected an inner Spaces session while production Browse exposes its registered native wrapper.

The reviewed repair retains an issuer-owned wrapper/inner/chat target and preserves all original owner, tab, actor, conversation and revision checks. Nine focused component cases passed, including the actual wrapped Spaces/compiled Send and real page/tab retirement. A replacement native run must still prove the actual saved route reaches both the next provider request and persisted assistant model. CPU fixture, visual and stopped-partial-persistence limits are recorded in the continuation handoff.


### Native model acceptance and Stop retirement — 26 November 2026

**Native:** 529 completed actual same-conversation reviewer → worker routing through the native picker, exact Home Accept once and same-editor Save. Both provider requests and saved assistant models agree with their selected routes. Prior messages, next draft, policy and grants were preserved. Six primary captures and actual action/fixture logs were independently verified.

**Conflict found:** 10fb's exact backend Stop and next Send had passed, but genuine normal close later refused its retained aggregate cancellation. The ordinary router now normalizes only exact owned canceled MoveNext/write tasks after successful original joins. Faulted/foreign cancellation, cleanup/callback failures, unconfirmed settlement, canonical frames and early abandonment retain failures. A stronger close-while-Stop-is-pending test also exposed publication scope being used to acquire iterator cleanup. Ordinary Send now captures the same admitted original and uses its existing source callback, preserving all publication and owner guards.

**Test:** 15/15 focused cases passed with stable source, full production references/analyzers,72s/minimum60,297MiB/floor12,288MiB. Includes compiled Stop/Close with held exact ACK, next-Send recovery, separately retained callback failure, unset settlement, strict raw-task controls and exact router backpressure/cleanup. Three earlier failed test attempts are retained. Exact hashes and limits are in the continuation handoff.

**Native gate pending for this source checkpoint:** guarded successor publication, actual regeneration/draft and Stop/recovery, then genuine normal managed close/reload. Model acceptance on529 is not a Stop-close pass. Production daemon deployment, real-model quality and full visual Atlas parity remain separate.


### Native CPU acceptance completed — 26 November 2026, 12:59 GMT

**Native verified:** source f7cc0c84098f6d5b91b2140ea5f70a72aac26b2d completed actual Send, Re-generate Here with retained native/database draft and unchanged user row, exact settled Stop with retained next draft, and a successful next Send. Its real managed normal close then exited0 and reopened the same immutable candidate/profile. Saved message/branch/draft rows match exactly after reopening, all three tagged user messages are present in the native tree, and no request replay occurred during the check. Model switching was independently accepted on ancestor529 through actual Home review/save and actual provider/persisted-assistant identities.

Current native run14940e96-304b-4bc7-b895-982085bd9d79/PID2036425 remains minimized on the dedicated development profile. Final manifest `work/chat-native-acceptance-f7cc0c8409/final-native-verification.json` SHA256301e202b6e772175217c3499edf021cd543b1874f07521b66474996a427efa60. Fifteen focused source cases passed; full publish passed182.5s/minimum63,663MiB. Both final normal reloads succeeded; all331 files in the last consistent backup were hash verified. The continuation handoff carries exact source/test/runtime/evidence identities and earlier failed attempts.

**Limits retained:** private scripted CPU qualification, no production daemon deployment or trained-model coding-quality claim, no full visual Atlas acceptance or full-suite claim, no full outbound regeneration history capture. Interrupted partial response text has no persisted assistant row. This completion update changes documentation only; the running binary remains the tested f7cc candidate.


## Atlas takeover checkpoint — 27 November 2026, 14:57 GMT

**Partial adaptation, verified source and prepared successor; native activation pending.** Source `a163b7c6d15720a071077080adfae72501741bed` preserves Qwen's work and adds effective Atlas v5 Spaces geometry, exact retained rail-return semantics, explicit management, unified Options, actual Attach/formatting dismissal, Assistant identity/navigation/optional Workspace and compact transcript preservation. The canonical Assistant navigation owns its lanes before template creation and joins before child disposal. Retained saved-agent migration and existing capabilities are not deleted as legacy UI.

App-specific performance repairs remove repeated subscriptions, global layout scans, redundant source refreshes and transcript copies, unconditional pointer invalidation and full Assistant projections on each prompt edit. Five Skia pointer cases and 18 projection cases exercise the relevant work; endpoint improvements are measured separately. Model residency, inference configuration and services remain unchanged. Whole-app latency on the successor is not yet measured.

At this exact source: Assistant navigation/prompt 28/28, Desktop pointer/Assistant/rendered appearance 13/13 and Spaces routes 41/41 passed, with 32 real headless frames in four appearances. Immutable `atlas-a163b7c6d1-20261127-145503` was guarded-published, frozen and prepared, but not launched. Final 14:59 inspection found the old `5dd1054360` run had exited at 14:50:08 with code -15; its process and guardian are absent. This coordinator did not terminate it. The termination source is unestablished, so truthful failed-run review remains pending; Force quit is no longer needed. The saved profile is backed up. Actual same-profile native inspection and a genuine normal close/reload remain acceptance gates.

**Remaining:** shared Assistant composer/permission integration, specialist creation/configuration, full Atlas presentation-style coverage, formatting/Temporary gaps and automatic check-ins; stopped partial Chat durability; full RT-026; and real-model independent Build qualification. Atlas presentation styles must not be conflated with execution modes. The existing scripted CPU cycle is not real-model independence. No full Atlas parity or complete legacy removal is claimed. Exact receipts, source identities, failures, recovery constraints and next work are in [the takeover ledger](../atlas-takeover-20261127.md).

### 2026-12-08 — Shared CUI Canvas authoring in Build and Games

- **Applicable requirement:** current root AGENTS.md revision c60d8b75e and owner’s CUI Canvas and shared-editor directions (8 Dec). This is a scoped editor/entry-point check, not full Atlas or release acceptance.
- **Canonical source and owners:** CUI Runtime owns Canvas coordinates, overlap and spacing; the Haven development workbench and Developer CUI property editor own the shared draft, Visual, Code and undo. Games hands the registered CUI document to that same editor from Contents and the scene asset drawer. Games scene tools retain ownership of native scene state.
- **Verified revision:** `a6f057fc1` added percentage Canvas, nested groups, overlap and spacing. Guarded runtime 19/19, desktop 6/6; actual Linux Visual drag wrote `Position`, Undo restored it and native close exited normally. This is not native Windows evidence.
- **Verified candidate:** `84fcb6cccb63b95096285b8f92b384f36c716a83`, Linux x64, guarded desktop 16/16. In the isolated native profile, the Games scene drawer opened a CUI layout with no `Position`, Visual dragged the whole Stack, Code gained `Position="74.375, 31.875"`, Undo removed it, Redo restored it, and Contents reopened the same tab without replacing the scene. An existing literal also moved, and Undo left both original fixture files unchanged. Normal exit 0; candidate staged for next launch, not merged or deployed. Evidence: `canvas-pass-default-{before,after,code,undo,redo}.png`, `canvas-pass-reopen.png`, `canvas-pass-existing-code.png`, `canvas-pass-close.txt`, guarded publish receipt.
- **Open:** Games Play does not render the authored CUI HUD; editor currently applies position on drop, not a moving preview. First-use registration in the preceding candidate required opening again; onboarding improvement and native Windows ARM64 remain unverified. No claim of a complete Canvas save/reopen workflow in this scoped pass.

#### 8 December — Compact component rail and direct Canvas Text creation

- **Canonical implementation:** same shared workbench and property editor. At narrow sizes the inspector shows either the component tree or properties, instead of allocating both a few rows; wide keeps both. Visual Undo and Redo dispatch the existing per-document history.
- **Native-verified preview:** `3686d4196f3cd396f83c5ab6b3c946816d9fcee7` (Linux x64; guarded publish exit 0, minimum 79,652 MiB; rollback `84fcb6cc`). At 870×720 the compact tree showed both source nodes after selection, Properties showed the selected Canvas, and returning to Tree preserved context. Keyboard-focused Add Text created a centred visible Text item; Visual Undo removed it and Redo restored it without leaving Visual. Resizing to 1440×920 restored simultaneous tree and properties. The disposable source hash was unchanged after the final Undo and normal exit 0.
- **Adjacent functional evidence:** preceding exact build `bf3d76629` opened the same synthetic CUI from Games, added Text to a Canvas, dragged it and showed literal `Position="95.625, 25.769"` in Code; one Undo removed the position and a second restored the original self-closing Canvas. No save to owner project. Evidence: `editor-compact-{tree,properties,visual-add,visual-undo,visual-redo,wide}.png`, `editor-compact-close.txt`, `editor-compact-publish.log.guard.json`, and `editor-first-use-{drag-code,undo-position,undo-add}.png`. Scoped native result, not a full formal UI/accessibility or cross-platform audit.

#### 8 December — Games C# Play and ordinary scene authoring

- **Verified on Linux x64 `84fcb6cc` in disposable separate profile:** baseline Play/Stop; drawer opens project C# in Build and reviewed source save is exact; select Main, drag script to the scene, Save, close and reopen retains association. Actual embedded Play turned purple from the attached C# script; after editing and saving to green, a real second Play turned green. Scene Tree opened after Stop on the fresh profile. Existing attachment route is too hard to discover; contextual code fallback outside an admitted Build project is intentional.
- **Separate native authoring pass:** create scene, import a synthetic PNG, drag to create a Sprite child, save and reopen with rendered child retained. The creation form still suggested `new_level.tscn`, and retained Manage Contents did not immediately reflect other-tab file updates. No CUI HUD Play/export, 9# or Windows native claim.

#### 8 December — Code + Visual and contextual Games script attachment

- **Canonical ownership:** the one Build source editor and the one CUI designer stay attached to the same document, render revision and draft history in Code + Visual. Code + Test retains the genuine isolated Test destination and does not present a static preview as execution. Games object Properties uses the existing exact scene draft resource assignment alongside the drawer path. Existing project scope and reviewed write checks remain.
- **Staged native-verified Linux x64:** `d6259e7fd4cb1529e20e51ad311493068de1ddad`, rollback `3686d419`. In the corrected 870×720 split, a Canvas group and source were simultaneously visible, selection stayed in split, and Open components in Visual exposed the selected `Text #score` in the full inspector. Returning to split and dragging authored `Position="68.258, 23.825"` in the source pane and moved the group in Visual; Undo restored the fixture. Wide view, fixture hashes and normal exit 0 were checked. On predecessor `64b4831a` equivalent wide real editing, distinct Code + Test, generated Godot folder reveal and CUI-only mode exclusion for C# were also verified. The initial compile failure and clipped compact inspector were not staged.
- **Games:** predecessor `64b4831a` ran genuine Properties picker attach/replace, Undo/Redo, Save scene/reopen, and retained drawer drag. New Scene suggests `new_scene.tscn`. On corrected exact `d6259e7f`, linked objects showed Replace C# script and unlinked Attach C# script; both required a choice, fixture hashes unchanged and normal exit 0. Evidence: `authoring-polish-compact-*.png`, `authoring-polish-wide.png`, `authoring-polish-close.txt`, `shared-authoring-polish-publish.log.guard.json`, and independent isolated Games linked/unlinked captures.
- **Not verified as part of this staging:** native Windows, general dynamic CUI/9# Test, playable CUI HUD/export, full style/accessibility audit, or standalone production activation.

#### 8 December — Canvas construction and editor reopening reliability

- **Staged native-verified Linux x64:** `0b4d3e68af2ea738bab1a8c18ff4613f7843e4d9`, rollback `d6259e7f`. The actual shared editor adds a real bordered, sized Canvas and a nested Vertical Stack with one visible Text child. The exact corrected predecessor `c5ac5e24` passed 34 focused property tests and the native nested-add / group-drag / three-Undo sequence; only the group got `Position="76.415, 71.717"`. The synthetic source remained byte-identical and the app exited normally. Final exact package confirmed adjacent Canvas creation/Undo; it adds no editing capability outside the bounded preview subset. Evidence: `canvas-construction-fixed-{added,stack,nested-code,undo}.png`.
- **Build file-tree retirement:** the genuine held Home READ duplicate regression passed, and native repeated file-row activation followed by normal close completed after the original operation settled. The early close while work was pending still vetoed as intended. This fix does not suppress failures from an admitted read/write or bypass dirty-draft protection. Evidence: `authoring-reliability-{double-open,same-file-repeat,canvas}.png`, `authoring-reliability-close.txt`, and exact guarded receipts. The separately reproduced Find File variant is not part of this staging.
- **Games Scene Tree:** same-scene reopen showed the saved right-pinned tree and selected sprite without a further click, with the embedded authoring renderer running. The exact synthetic scene bytes remained unchanged and native close exited 0. Evidence: actual before-close and first settled reopen frames from the isolated Games acceptance profile. No production activation, Windows runtime, or full interface audit claimed.
- **Separate non-release Games Play qualification:** in a disposable saved project, an engine-owned CUI HUD loaded a separate authored document and a typed game action through the actual Games Play button; a HUD click changed a game marker and an outside click reached gameplay. Stop retired the exact embedded engine and saved fixture hashes stayed unchanged. This qualifies the prepared test project and canonical adapter, not automatic HUD setup for new/existing projects, standalone export, or runtime support on Windows.
