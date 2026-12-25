# 9to1 Games — Requirements coverage register

Maintained by `games-unreal` for the Games/Scene Graph assignment. Status values:
**Verified** (exercised in a real graphical/runtime session with saved evidence),
**Implemented, awaiting lead verification** (code/store/CLI present and tested at the store or
protocol level, not yet observed end-to-end in the product UI), **Partial** (part of the
requirement works; the remaining part is listed), **Blocked** (needs an external owner or
capability, with the coordination reference), **Not started**.

Last updated: 25 December 2026.

## A. Shared Scene Graph foundation

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| A1 | Scene Graph is a shared 9to1 foundation (Build + Games share contracts, entity/component contracts, prefab semantics, reflection, event bindings, serialisation, authoring tools); Build must not require UE | Implemented, awaiting lead verification | `9to1 Workspace/shared/src/Haven.SceneGraph`; R-0035 / C-0025; `evidence/scene-graph-foundation-acceptance-20261224.txt` | Foundations agreement on ownership/namespace (`platform-engineering`); wire Build CUI editor to the same assembly; Build has not been changed here |
| A2 | No Games-exclusive foundational registry, reflection system, event dispatcher or serialisation model | Implemented, awaiting lead verification | Shared assembly contains registry/definitions/bindings/validator/planner/serialization/runtime; Games product and CLI reference it; native UE6 provider only extends the shared registry | Foundations review of C-0025 |
| A3 | Built-in components are registered, reusable, versioned capabilities with canonical implementations and language bindings, not copied generated C# source per project | Partial | 50 component definitions with versions, methods, events, properties, dependencies, environments, docs, examples and language-binding metadata; `.scene` stores `type: "component"` reference + version + event bindings; no source copies; CLI `attach-builtin`, runtime check 59 checks | Real execution of built-in component canonical behaviours in UE6 PIE (currently executed by the shared canonical runtime; UE6 native mapping for a subset exists as metadata) |
| A4 | Separation between shared component contracts, shared UI components, Games-specific components and engine runtime implementations | Verified (structure) | Shared contracts in `Haven.SceneGraph`; native UE6 provider in `Haven.Infrastructure/Games/Unreal`; Games CUI in `Haven.Desktop/Views/Pages/Games`; shared CUI components in the CUI framework | Keep the boundary when adding further native/runtime pieces |

## B. Content Browser creation gallery

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| B1 | Exactly two primary headings `Scene Graph` and `Assets`, with specified tiles/categories/children; no cascading context menus; secondary tile gallery with Back | Verified | `evidence/sg-creation-gallery-20261224.png`; `GamesWorkspacePage.CreationGallery.cs`; real UI session `:91` | Re-verify every category/tile after later UI changes |
| B2 | Every tile functional with meaningful imagery/iconography/title/description; uniform searchable responsive gallery | Verified | Real PNG (`assets/textures/new-2d-texture.png`), WAV/OBJ/JSON/scripts/templates and canonical resources created; screenshots | Native UE6 `AssetTools` package creation through the bridge for asset tiles (currently canonical resources; UE6 materialisation pending). Audit every tile at runtime |
| B3 | Back navigation; import/marketplace/folder management remain separate actions | Verified | Gallery Back button; import and folder actions remain in Contents/Project tree | None observed |
| B4 | Audit upstream UE6 asset creation registry; keep useful native asset types accessible through categories / `Other Asset Types`; reuse Epic Entity Framework/native vehicle/physics/rendering/animation/Niagara/MetaSound/material/factories; implement missing upstream functionality modularly | Partial | Creation gallery includes Material, Sound (MetaSound), Niagara, Mesh, Animation/Sequence, Data, 2D Texture, Other Asset Types (Video, Font, Data Asset, Physical Material); scaffold enables UE6 EntityFramework/Python/EditorScripting | Formal audit document of the upstream UE6 asset factory registry; bridge `asset.create` using real `AssetTools` + UE6 factories |

## C. Entity / Entity Prefab template chooser

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| C1 | Split-panel chooser, large bold `Create Entity` / `Create Entity Prefab`, searchable responsive illustrated grid, visible Main/Systems/Inventory/Utilities headings, distinct high-quality consistent 3D illustrations | Verified | `evidence/sg-template-chooser-20261224.png`, `sg-template-hitscan-selected-20261224.png`; real Xvfb session | Entity Prefab variant visual pass |
| C2 | Right preview with illustration, name, description, real component breakdown, typed bindings and capabilities; selected/hover/focus/pressed states; Professional+Glow support | Verified (Professional); Partial (Glow) | Preview resolves from shared registry; `sg-template-hitscan-selected-20261224.png` | Glow/custom theme visual verification |
| C3 | Name/destination, Cancel/Create, double-click advances, Blank default, Fort Character completely hidden | Verified (default/hidden/Create); Partial (double-click) | Real `Rifle` entity creation persisted with 12 components/17 bindings; Fort Character rejected by CLI/chooser | Exercise double-click advance in the product session |
| C4 | Templates are ordinary inspectable/editable Scene Graph entities + components, reproducible manually, extendable with scripts, component breakdown reflects implementation | Verified (canonical/Shared runtime) | `apply-template` creates ordinary components+typed bindings; runtime 59 checks; canonical scene reopens | Materialisation of the same components onto real UE6 Entity Framework entities in PIE |

## D. Component and Feature Directory

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| D1 | Replaces Plugin Directory; Components/Features sections, illustrated tiles, search/category filtering, descriptions, API docs, Available/Installed/Enabled states, project-level capability management, dependency resolution, compatibility info, providers Native Epic / first-party 9to1 / third-party / user-authored, CUI/9UI/Atlas themes | Verified (first-party, native Epic, user-authored); Partial (third-party) | `evidence/sg-component-directory-20261224.png`, `sg-component-directory-native-20261224.png`; 50 built-in + 36 native + user C# scripts; enabling persisted capability metadata; dependency refusal verified | Third-party provider installation (registry API exists, none installed); theme pass |
| D2 | Enabling a component is separate from attaching it | Verified | Enable/disable only edits project capability metadata; attach from canonical Inspector / template creation / Directory tile attach action are distinct | Verify Directory attach flow in product UI (see F1) |
| D3 | Extensive built-in library across Core, Rendering, Character, Fort Character (hidden, no fabricated APIs), Vehicle, Inventory, Combat, Physics, AI, Navigation, Input, Animation, Sound, VFX, UI, Camera, Networking, Utilities, Environment, Gameplay Systems; composition over inheritance; public methods/typed events/config+runtime properties/defaults/validation/dependencies/execution environments/docs/examples | Verified (definitions/validation/runtime); Partial (depth audit) | `scene-graph-foundation check`: 50 components / 19 visible categories / 19 features; runtime 59 checks; Fort Character category hidden and empty | Independent audit that every category/list from the brief has the expected breadth and that strict separation holds for every component (e.g. Hitscan owns no animation/sound/VFX/input/camera/reticle) |
| D4 | Declarative event binding through Inspector and shared Automations Graph integration; shared metadata powers Freefall/AI/autocomplete | Partial | Typed binding model, planner, validator and canonical store `bind-event`; Inspector binding section built (backend verified); runtime event dispatch verified | Interactive Inspector add/remove verification; Automations Graph exposing component bindings; shared metadata consumed by Freefall/AI/autocomplete (not present in this worktree) |

## E. Scripts, languages and authoring

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| E1 | Scripts in 9#, Verse, C++, Rust, Python, Visual; Visual uses shared Automations Graph foundations, not Unreal Blueprints; input actions/config are Scene Graph components; no Blueprint/Actor creation in standard authoring; keep specialised graphical asset editors where legitimate | Partial | `create-script` writes real files for 9#, Verse, C++, Rust, Python, Visual, C#; `evidence/sg-script-created-20261224.png`; input actions/configuration are shared components; no Blueprint/Actor authoring in the gallery | Executable runtime/compiler integration for 9#/Verse/C++/Rust/Python/Visual beyond file/script resources and the existing C# host; Visual automations graph authoring surface |

## F. Product CUI and real UE6 integration

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| F1 | Real Unreal Engine 6 editor/game vertical slice embedded in the Games CUI; launch, PID-scoped window adoption, real Scene Graph tree/inspector, transforms, components, properties, selection, undo/redo, save, level create, PIE play/pause/resume/stop, close session | Partial | Real UE6 6.0 editor launched by the product, handshake authenticated, X11 window embedded in the 9to1 workspace over private Xvfb `:91` (25 Dec: editor 6.0.0-0+UE6, level `/OrbitForgeGame/Maps/Main`, embedded screenshot `ue6-embedded-editor-20261225.png`); PIE + bridge commands verified earlier on the sandbox editor | Interactive checks of tree/inspector/transform/component/property/undo/redo/save/PIE on the embedded session; fix defects; evidence |
| F2 | Native UE6 asset factory commands via bridge (`AssetTools`) and wiring asset gallery tiles when an editor session is connected | Not started | Adapter capability list has no `asset.*` commands | Implement bridge `asset.create`/`asset.listFactories` using real UE6 `AssetTools` + factories; wire gallery tiles; verify created assets reopen |
| F3 | Materialise canonical `.scene`/templates/prefabs into real UE6 Entity Framework entities/components (native-mapped transform/mesh/light/physics/vehicle/replication + modular extension runtime for 9to1 built-ins); verify in real UE6 PIE; preserve authored state on Stop | Partial | `entity.create`/`component.add`/`property.set` bridge verified; native class mappings declared in registry (36 native components); real level + scene graph entity operations | Materialisation planner/command, extension runtime, PIE verification of templates/components, state preservation |
| F4 | Original vertical slice: C# runtime host against UE6 state, CUI HUD events in Play, save/reopen persistence, embedded editor polish | Verified (canonical C# host + HUD + persistence) / Partial (against live UE6 state in Play) | Handoff §14–§28, `CUI-HUD-AND-CSHARP-HOST.md`, real UI HUD click in persistent C# host; app relaunch restored project/entity/resources | Live UE6 PIE bridge between C# host/Gameplay and UE6 entities; polish |

## G. Acceptance, verification and coordination

| ID | Requirement | Status | Evidence | Remaining |
| --- | --- | --- | --- | --- |
| G1 | Interaction-first acceptance via real graphical editor/runtime sessions; every creation tile functional; templates working/editable; resources persist/reopen/function; source resources accessible via Content Browser; no placeholders/fake/disconnected backends; visually polished | Partial | Real Xvfb product sessions and screenshots; canonical store acceptance; embedded UE6 editor session | Finish F1–F4; systematically exercise each gallery/directory/Inspector/prefab/script/resource path and record evidence; visual polish |
| G2 | Coordinate missing shared capabilities with responsible workers via register | Verified (filed); awaiting response | R-0035 / C-0025, notifications N-00233/N-00262 | Follow up on Foundations review; use results |
| G3 | Preserve unrelated work, never touch user's own UE6 editor session, no publishing, private UE6 checkout | Verified | All editor launches use project-scoped disposable directories and PID-scoped attachment; sandbox editor started by us under `/tmp/opencode/ue6-games-sandbox` is stopped when no longer needed; pre-existing `jemalloc/build.sh` and Avalonia vendor symlink changes preserved | Continue |

## H. Known fixed defects (interaction log)

| Defect | Fix |
| --- | --- |
| Editor handshake wait was 180 s and failed on a cold derived data cache (shader compile exceeds 3 min) and status line stayed "Starting editor" after failure | Wait extended to 600 s with elapsed/progress notice and explicit failure state + **Start editor again** button; shader-compile explanation |
| Editor started before its main window existed; embedding was attempted only once for 25 s, then never retried; UE window stayed top-level | Retry window adoption on the 1.5 s bridge status poll; launch with `-nohighdpi`; target-size fallback so a hidden native host can still be adopted |
| Scene Tree panel was covered by the viewport (viewport added to column 0) | Viewport assigned to column 1 in the editor body grid |
| Bridge `entity.create` without `classPath` always reported "No Scene Graph entity class is available" (read struct fields with `_object_path` instead of the class-entry mapper) | Uses `_class_entry_data` and loads the class path; also documented that a new Scene Graph level gets its level entity on first entity creation |
| Reopening the embedded editor session after **Close session** threw "UnrealEmbeddedEditorHost already has a visual parent Grid" (unobserved task exception; stale `Games.Ue6Editor=true` with an empty overlay blanked the page on the next tab click) | Detach the reused native host from its previous parent before re-adding; setup wrapped with failure rollback |
| Status line stayed "Editor connected" after the editor process crashed | Bridge poll now detects `editor_closed`/connection loss and transitions to a closed session state with **Start editor again** |
