# 9to1 V10.1 — Atlas Interface Remediation Register

**Owner:** `interface-engineering` (Interface Engineering & Atlas Fidelity Lead)  
**Worktree:** `/home/jacob/Documents/GitHub/9to1-worktrees/interface-atlas-v10.1`  
**Branch:** `interface/v10.1-atlas-fidelity`  
**Base:** `a43d8ee7b` (merge of `product/v10.1-production` `aefffc65e` + `v10.1-shared-foundations` `64cf37dce`)  
**Authoritative visual references:**
- Atlas R2 (`9to1-Atlas-V10.1-r2.html`, SHA-256 `fee51de6a3200e88b96a5f362339dce322dddd85b356f4db53e27274ea9f8351`)
- V10.1 Specification (`9to1-V10.1-Platform-Specification.md`, `9to1-V10.1-Atlas-Contract.json`)
- Theme references: `/home/jacob/Downloads/ThemeRefs/Professional/`, `/home/jacob/Downloads/ThemeRefs/Glow/`
- Owner exceptions: `OWNER-DIRECTION-FILES-LAYOUT-20261220.md` (Files follows donor layout in CUI), `OWNER-DIRECTION-20261220-PRIORITISATION.md`

**Hard constraints:**
- Canonical CUI / 9UI / `Haven.UI` controls only; no parallel UI frameworks, APIs, services, or duplicate state stores.
- Preserve all canonical `NineToOne.V10` backend functionality and existing architectural decisions.
- Never overwrite files actively owned by other workers (`product-engineering` uncommitted files: `HomeApprovalCuiSurface.cs`, `HomeNativeApprovalWindowOwner.Inline.cs`, `HomeDeveloperProjectReadAdmissionSource.cs`, `BuildBrowseAppContentSession.cs`, `DesktopOriginalWorkLifetime.cs`, `DeveloperProjectWorkbenchPage.cs`, `DeveloperSavedProjectsPage.cs`; `games-unreal` work under `Games/`).
- Every remediation requires real native X11 visual/interaction verification on private display `:77` (disposable mode-700 profile) and independent handoff to `qa-engineering`.

---

## Prioritised Remediation Queue

### Wave 1 — Haven Shared Shell & Top Navigation Chrome (`P0`)

| ID | Surface | Severity | Spec / Defect | Finding | Target Files | Status |
|---|---|---|---|---|---|---|
| `IF-001` | Haven Shell Address Bar (`BrowseNavigationBar`) | **Critical** | `LAY-GLOBAL-01/02`, `RESP-01`, `D-0067`, Atlas R2 `01-default-home.png` | 12 intermediate developer/synthetic toggle buttons (`Context agent`, `Organise`, `Task effects`, `Blitz`, `Create`, `Work`, `Outputs`, `Experiments`, `Manage`, `Dev Agent`, `Actions`, `Integrations`) are jammed into `HavenSharedCluster`, pushing `Choose model` off the right edge at `1280×800` and colliding with breadcrumbs at 125% interface scale (`D-0067`). | `9to1 Workspace/Browse/NativeUI/UI/BrowseWorkspace.cui`, `BrowseNativeWorkspace.cs`, `BrowseNativeSurface.cs` | Open |
| `IF-002` | Haven Shell Navigation & Overflow | High | `RESP-01/02`, `INT-NAV`, `D-0067` | Remove synthetic-panel toggles from the main navigation bar. Keep only canonical Atlas chrome (`Back/Forward/Reload`, `Omnibox`, `PrimaryPageCommand`, `Contextual AI` icon/pill where supported, `Model` pill, `Notifications`, `Bookmark`, `Profile`/`More`). Move global operational tools (Activity/Task effects, Integrations) into the profile/tools overflow menu or owning app surfaces without losing canonical bindings. | `BrowseWorkspace.cui`, `BrowseNativeWorkspace.cs` | Open |

### Wave 2 — R-0018 Work Document Context → Editor-Integrated Companion (`P0`)

| ID | Surface | Severity | Spec / Request | Finding | Target Files | Status |
|---|---|---|---|---|---|---|
| `IF-003` | Work Document Context (`composer.work-document-context`) | **Critical** | `V10-REQ-00520`, `R-0018`, `C-0016`, `SCR-WRITE-001/002/003` | `WorkDocumentContext.cui` / `WorkDocumentContextCuiView.cs` ships raw developer inputs (`work-context-id`, `work-app`, `work-document-id`, `work-document-revision`, `work-document-format`, `work-document-content`, `work-selection-*`) and "(synthetic only)" copy. Replace with a genuine, editor-integrated **Document Assistant / Review** companion backed by `V10WorkDocumentContextService` (`IWorkDocumentContextService`), auto-populated from the active document/editor (Write, Present, Boards, Canvas, Flow, Decks, Forms) with context pills (document + selection), natural edit proposal & inline diff card, original-location inspection, and Continue in Spaces. No exposed ID/test inputs. | `Views/Pages/Work/WorkDocumentContext.cui`, `WorkDocumentContextCuiView.cs`, `Services/WorkDocumentContextBinding.cs` (or active-tab adapter), `Write/`/`Present/`/`Boards/`/`Canvas/` integration | Open |

### Wave 3 — Remaining 10 Synthetic Intermediate Integration Panels (`P0` / `P1`)

All 10 right-hand `380px` developer form dumps introduced in R-0012..R-0025 contain raw identity fields, pipe-delimited inputs, and/or `(synthetic only)` prose. Each must be transformed into a clean customer-facing CUI experience backed by its exact existing canonical `V10*Service`:

| ID | Panel / Request | Severity | Canonical Service | Key Synthetic Elements to Replace | Status |
|---|---|---|---|---|---|
| `IF-004` | `OrganiseConversation.cui` (`R-0012`, `V10-REQ-00513`) | High | `V10OrganiseContextService` | Raw start conversation/account ID inputs; present clean active-folder/item context pills + embedded chat flow integrated into Organise apps. | Open |
| `IF-005` | `TaskEffectActivity.cui` (`R-0013`, `V10-REQ-00514`) | High | `V10TaskEffectActivityService` | Raw task/effect/owning-service/item form inputs; present clean Activity feed & reconciliation cards grouped by status (Awaiting / Completed / Failed). | Open |
| `IF-006` | `BlitzWorkspace.cui` (`V10-REQ-02800..02811`) | High | `V10FreefallBlitzService` | "Pinned Freefall donor (MIT, a6bd2ef7)" & "Open synthetic Blitz session"; present clean Computer-Use session review, actions & receipts UI. | Open |
| `IF-007` | `CreateWorkspace.cui` (`R-0017`, `V10-REQ-00517/00518`) | High | `V10CreateCandidateService` | "(synthetic only)" & raw workspace/target/source-asset ID inputs; present clean Creative Brief & Candidate comparison drawer for Frame/Wave/Motion/Sculpt. | Open |
| `IF-008` | `EditableOutputs.cui` (`R-0019`, `V10-REQ-00521`) | High | `V10EditableOutputService` | "(synthetic only)" & raw output/task/native-app IDs; present clean Editable Output review cards with evidence links & Open in app / Apply changes. | Open |
| `IF-009` | `Experiments.cui` (`R-0020`, `V10-REQ-00522..00524`) | High | `V10ExperimentService` | "(synthetic only)" & raw trial/surface IDs; present clean Experiment comparison cards, metrics, selection & Train qualification handoff. | Open |
| `IF-010` | `TaskInventory.cui` (`R-0021`, `V10-REQ-00525/00526`) | High | `V10TaskInventoryService` | Raw task-ID open/register inputs; present clean searchable Task list with filter chips (`All`, `In progress`, `Scheduled`, `Completed`) and one-click Open in Spaces. | Open |
| `IF-011` | `DevelopmentAgent.cui` (`R-0022`, `V10-REQ-00528..00531`) | High | `V10DevelopmentAgentService` | "(synthetic only)" & raw context/project/entry inputs; present clean Development Agent companion with target pills, design inputs & write-boundary toggles. | Open |
| `IF-012` | `ActionsReview.cui` (`R-0023`, `V10-REQ-00532/00533`) | High | `V10OrganisationActionService` | "(synthetic only)" & pipe-delimited `itemId|kind|title|...` input; present structured ACT-01 action review cards, approval status & receipts. | Open |
| `IF-013` | `Integrations.cui` (`R-0025`, `V10-REQ-00534..00555`) | High | `V10IntegrationService` | "(synthetic only)" & raw package/version/type inputs; present clean Actions, Skills, Controls & External App Connectors management cards with lifecycle actions. | Open |

### Wave 4 — Home, Apps Hub, Spaces & Files (`P1`)

| ID | Surface | Severity | Spec / Defect | Finding | Status |
|---|---|---|---|---|---|
| `IF-014` | Home / Apps Hub (`UnifiedHome.cui`, `UnifiedHomeApps.cui`) | High | Atlas R2 `01-default-home.png`, `RESP-01` | `Build` card clips right edge at `1280×800`; huge pin button boxes; missing category filter pill bar (`All apps`, `Installed`, `Pinned`, category pills); sidebar alignment/labels vs Atlas R2 (`Explore`, `Briefing`, `Dashboard`, `Apps`, `Your Devices`, `Settings`, `Account`, `Customise New Tab`). Preserve `D-0028` honesty (only implemented apps under `Installed`). | Open |
| `IF-015` | Files (`FilesBrowser.cui`) | High | `OWNER-DIRECTION-FILES-LAYOUT-20261220.md`, `D-0049`, `D-0055`, `D-0057`, `D-0068` | Details shows developer string `V10 access grants: no active direct grants on this item.` with raw sharing block. Polish Details sharing section into clean customer copy (`Access & sharing`), tighten toolbar chrome, preserve selection/Details across theme switches (`D-0068`), refresh legal-hold gate (`D-0049`). | Open |
| `IF-016` | Spaces & Composer (`SpacesHome.cui`, `ChatComposer.cui`) | High | Atlas R2 `03-conversation-split-view.png`, `ThemeRefs/Professional/Pasted image (3).png`, `D-0069`, `D-0070` | Align sidebar/rail spacing, recent chats active pill, message card hierarchy, floating composer pill & context chips; restore failure recovery card (`Retry` / `Change model`) after relaunch (`D-0069`); avoid indefinite `Working` hang on unresolved default route (`D-0070`). | Open |

### Wave 5 — Settings, Appearance & Permissions (`P1`)

| ID | Surface | Severity | Spec / Defect | Finding | Status |
|---|---|---|---|---|---|
| `IF-017` | Settings > Security & Privacy > Sandbox | High | `V10-REQ-00617`, `D-0051`, `D-0063` | Selector offers `Ask / AutoSafe / FullAccess` (missing `Deny`; help text contradicts options); add required direct links to Agent test permissions, command review, Virtual Device, and shared permission registry. | Open |
| `IF-018` | Settings > Security & Privacy > Permissions | High | `V10-REQ-00603..00608`, `D-0055`, `D-0056` | `Review history` & `Permission activity Open` appear inert (`D-0056`); stale grant state after narrow/revoke/re-grant across Settings & Files (`D-0055`). Wire `HomeSettings.cui` cleanly to `V10GuardianService` review history & live invalidation. | Open |
| `IF-019` | Settings > Appearance > Layout & Create Theme | Medium | `V10-REQ-00168/02465/02514`, `D-0064`, `D-0066` | Layout page is only a hub (lacks visual editor controls for toolbar, bookmark bar, launcher tiles, shell positioning); Create theme stacks full-width instead of desktop settings-left / live-preview-right with header theme name, `Unsaved preview`, and `Cancel`. | Open |

### Wave 6 — Work, Build, Games & Secondary Applications (`P2`)

| ID | Surface | Severity | Spec / Defect | Finding | Status |
|---|---|---|---|---|---|
| `IF-020` | Write (`WordWriteHavenScene.*`, `WritePage.*`) | High | `V10-REQ-00362`, `SCR-WRITE-001`, `D-0044`, `D-0052` | Start surface lacks search recent, owning location, availability, Templates, separated Open/Import; editor lacks white paper page, right Properties inspector, and integrated R-0018 Document Companion. | Open |
| `IF-021` | Data, Present, Boards, Canvas, Flow, Decks, Forms | Medium | Atlas R2 `SCR-DATA/PRESENT/BOARDS/CANVAS/FLOW/DECKS/FORMS` | Audit every app after Wave 2–5; unify shared toolbar/inspector/status primitives, integrate R-0018 Document Companion, verify theme & responsive parity. | Open |
| `IF-022` | Build / Sites / Stacks / Terminal / Virtual Device | Medium | Atlas R2 `SCR-BUILD/SITES/STACKS` | Coordinate with `product-engineering` on dirty Dev workbench files before editing; audit Build start, workspace, diagnostics, AI bar. | Open |
| `IF-023` | Games / Play (`D-0050`, `D-0053`) | Medium | Atlas R2 `SCR-GAMES-001`, `D-0050`, `D-0053` | Coordinate with `games-unreal` before editing `Games/`; track Games Home parity & Scene Editor Stop-engine docked panel restoration. | Open |
| `IF-024` | Remaining Apps (Automations, Connect, Planner, Maps, Picture, Wave, Motion, Sculpt, Studio, Train, AI Studio, Story, Voice & Vision, Mesh, Model Hub, Assistants, Notifications, Search, Replay) | Medium | Atlas R2 48-app inventory | Systematic audit and remediation pass verifying layout, states, shared CUI/9UI primitives, theming, clipping, and accessibility. | Open |

### Wave 7 — Professional & Glow Theme Fidelity (`P1`)

| ID | Theme | Severity | Reference | Audit Scope | Status |
|---|---|---|---|---|---|
| `IF-025` | Professional (Dark & Light) | High | `/home/jacob/Downloads/ThemeRefs/Professional/*.png`, Atlas R2 | Check `Primary`/`Secondary`/`Tertiary`/`Negative` pill button hierarchy, input focus border, slider/switch states, slate surfaces (`#151619`/`#202125`/`#2A2C32`), geometric sans typography, active tab/sidebar pill contrast. | Open |
| `IF-026` | Glow (Dark & Light) | High | `/home/jacob/Downloads/ThemeRefs/Glow/*.png`, `CuiAtlasGlowMaterial.cs` | Verify warm radial ambient field, glowing coral-orange hover pills, subdued dark-amber `Tertiary` button with bright hover glow, orange focus outlines, sliders/switches, contrast ratios >= 4.5:1; preserve Glow identity. | Open |

### Wave 8 — Responsive, Accessibility & QA Handoff (`P1`)

- Native X11 verification at `1440×900`, `1280×800`, `1024×768`, and `125%` scale across Professional Dark/Light & Glow Dark/Light.
- Full keyboard traversal, accessible names, empty/loading/error/recovery states.
- Independent QA handoff via `worker_coordination.py` with exact commit SHA, binary SHA, commands, and screenshots.
