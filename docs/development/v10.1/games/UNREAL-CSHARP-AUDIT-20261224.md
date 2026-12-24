# Read-only audit: `/home/jacob/UnrealCSharp` (UE 5.8 + UnrealSharp + SceneGraphUI)

**Recorded:** 2026-12-24  
**Auditor:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Scope:** read-only inspection for reusable engine-level modifications; the original installation
and coursework/demo projects were **not modified** and no coursework gameplay, assets or assessed
deliverables were copied. This is an audit of the separate Toy Store Troubles / UnrealCSharp
work, not UE6 verification.

## 1. What the tree actually is

| Part | Observed |
| --- | --- |
| Location | `/home/jacob/UnrealCSharp` |
| Project repo | branch `ember-entity-csharp-component`, HEAD `7adf9f1`; project/API/docs/scripts under MIT; remote `origin https://github.com/CroakyJake12/UnrealCSharp.git` (private) |
| Engine checkout | `/home/jacob/UnrealCSharp/engine` separate git repo on branch `ember-entity-csharp-component`, HEAD `501631b6650f`; remote `origin` = Epic `UnrealEngine` (UE **5.8**), `jacob` = `https://github.com/CroakyJake12/UnrealEngine.git`; engine source under Epic EULA |
| Dirty state | project repo `templates/CSharpGame/README.md` modified; engine `jemalloc/build/build.sh` modified (same line-ending kind of diff) and untracked `DefaultEngine.ini` — left untouched |
| UnrealSharp plugin | `projects/SceneGraphDemo/Plugins/UnrealSharp` at `c876d22a0911a7390452cdfb2467846a8666d095`, MIT; 371 C++/header source files; targets UE 5.6–5.8, .NET 10, Actor/UClass/`UProperty` reflection |
| SceneGraphUI plugin | `engine/Engine/Plugins/SceneGraphUI`, MIT (`Copyright UnrealCSharp contributors`); 36 source files, ~15,110 lines C++; runtime module `SceneGraphUI` + editor module `SceneGraphUIEditor` |
| Engine-side Scene Graph in 5.8 | `/Script/SceneGraph.Entity` derives from `AActor`; `USGUIInterfaceAsset` treats Scene Graph entities as Actor templates (`FSGUIEntityNode.EntityTemplate`), with `USGWidgetComponent` subclasses attached as `UActorComponent`s |

`docs/INVESTIGATION.md` in that tree records why Jacob's previous effort chose UE 5.8: UE6 removes
the Actor gameplay framework and is Verse + natively-implemented Scene Graph; UnrealSharp has no
UE6 binding. That assessment is still accurate for the 5.8 installation and is why it is **not** a
substitute for building the designated UE6 checkout.

## 2. SceneGraphUI architecture (what it does)

- `USGUIInterfaceAsset` ("UI Scene (Scene Graph)") is a first-class UObject asset storing an
  authoritative hierarchy of `FSGUIEntityNode` records. Each node owns a transactional
  (`RF_ArchetypeObject | RF_Transactional | RF_Public`) `AActor` template (`EntityTemplate`,
  defaulting to `/Script/SceneGraph.Entity`), with stable `FGuid` identity, parent/children,
  name, and components. It is distinct from `.uasset` Widget Blueprints; Widget Blueprints are
  migrated non-destructively via `USGUIWidgetBlueprintMigrator`.
- `USGWidgetComponent` (plus ~40 typed subclasses) attaches a UMG `UWidget` to an entity actor as
  a component. `WidgetTemplate` holds authored widget properties; `SlotTemplate` holds slot
  layout; panel children are cleared from templates so there is no dual hierarchy.
- `USGUIRuntimeInstance` clones templates at runtime/editor-preview, remaps internal object
  references, spawns real entities, synthesizes an internal transient `USGUIRootUserWidget` with
  the UMG widget tree, binds `USGUIEventEndpoint` event bindings (literal/payload/entity
  arguments, lifecycle/focus synthetic events) and `USGUIPropertyBindingRelay` data bindings
  (field-notify subscription plus opt-in polling fallback). Runtime state does not write back to
  the authored asset.
- Nested reusable UI Scenes: `NestedInterfaceAsset` with per-instance overrides and cycle
  rejection; dynamic `AddChildInterface`/`RemoveChildInterface`.
- Editor: `SceneGraphUIEditor` provides an asset factory/asset definition, custom Slate designer
  (`SSGUIDesignerView`), Scene Tree (`SSGUISceneTreeView`), Palette (`SSGUIPaletteView`), flattened
  entity Details (`SSGUIEntityDetailsView`), validation/animation views, drag/drop, canvas
  anchors, align/distribute, snap guides, undo/redo (`FScopedTransaction`) and console commands
  (`SceneGraphUI.CreateInterface`, `OpenEditor`, `ValidateInterface`, `DumpHierarchy`,
  `MigrateWidgetBlueprint`).
- C# API in the demo project (`Script/SceneGraph/Widget.cs`, `UI`, `Unreal.cs`, `Entity.cs`,
  `Behaviour.cs`, `Prefabs.cs`, `Facades.cs`, `SceneGraphUI.cs`) is a managed layer over
  UnrealSharp + generated bindings. `Widget`/`UI.Find`/`Unreal.Path` are object-oriented
  wrappers, not an engine contract; UI/asset API docs were verified only against that built 5.8
  assembly.
- Engine-fork commits beyond the plugin: UE 5.8 engine commits add `Scene Graph entities/components
  in + Add`, `JSON UTF-16 BOM decoding` (`JsonObject.cs`), editor/UMG/slate changes and the
  SceneGraphUI integration; `docs/BUILD_LOG.md` records build/verification history on that 5.8
  fork (guarded builds, Xephyr sandbox, etc.).

## 3. Reuse assessment for UE6 + 9to1 Foundations

| Area | Reuse classification | Reasoning / action |
| --- | --- | --- |
| UI asset format (`USGUIInterfaceAsset`, `FSGUIEntityNode`, templates) | **Replace with 9to1 Foundations / UE6 native** | Parallel asset hierarchy would compete with canonical `.9to1game`/`.scene`, 9to1 CUI/9UI and UE6 Scene Graph. Do not port the asset model or UMG designer plugin wholesale. |
| Stable entity/node GUIDs, parent/child + slot metadata, event/data binding model, validation cycle checks | **Reusable pattern / adapt to UE6 + 9to1 CUI bridge** | Keep generic concepts only (stable IDs, explicit payload forwarding, declarative binding definitions, cycle checks, runtime isolation from authored data); implement against UE6 `SceneGraphEditorSubsystem` entities/components and 9to1 CUI controls per Foundations contract. No copy of 5.8 Actor templates. |
| UMG widget catalogue + `USGWidgetComponent`/runtime synthesis | **Reference only; adapt or replace** | Depends on UE 5.8 Actor/`UActorComponent` and UMG internals; UE6 Scene Graph entity/component and Verse/SceneGraphUI rules differ. Validate actual UE6 UMG/CUI capability against the built editor before porting any adapter. 9to1 CUI remains the authoring UI. |
| UnrealSharp C# plugin + C# `Behaviour`/`Entity` API | **Not directly reusable on UE6; concept reference only** | UnrealSharp targets Actor/UClass reflection removed by UE6; no UE6 binding exists. Reuse only the API ergonomics/lifecycle concepts (`OnStart/OnUpdate/FixedUpdate/OnDestroy`, exposed property attributes, `Prefab.Instantiate`) inside 9to1's own C# host design; keep TIB-01..06 fail-closed and isolate untrusted scripts (AssemblyLoadContext is not a security boundary). |
| Scene Graph editor UX (Scene Tree, Details, +Add, validation, prefab/UI designer, align/distribute/undo) | **Reusable UX requirements; reimplement on UE6 native APIs** | UE6 already ships `EntityEditor` + `USceneGraphEditorSubsystem` with `PythonCallable`/AI-callable `DescribeWorld`, `ListEntities`, `ListEntityClasses`, `ListComponentClasses`, `CreateEntity`, `AddComponent`, `RemoveComponent`, `SetEntityTransform`, `ReparentEntity`, `RenameEntity`, `DuplicateEntity`, `DeleteEntity`, `Get/SetSelectedEntities`/`SelectEntities`, prefab APIs and Transaction/Undo through native editors. Prefer those + 9to1 CUI/editor bridge over porting UE5 SceneGraphUI Slate editor. |
| Prefab composition + nested interfaces/overrides | **Adapt concept to UE6 `UEntityPrefab`** | UE6 has native entity prefabs (`CreatePrefab`, `CreatePrefabFromEntities`, `DescribePrefab`, `ApplyPrefabEdits`, overrides); 9to1 only needs canonical identity mapping and CUI composition rules, not 5.8 Actor-Blueprint prefabs. |
| Resource reference remapping / runtime clones / serialization | **Pattern reusable on UE6** | UE6 owns entity/component serialization. 9to1 canonical↔UE6 staging needs stable IDs and a mapping receipt; don't duplicate serialization via UMG templates. |
| `JsonObject.cs` UTF-16 BOM fix (5.8 engine commit 4d81e35) | **Check UE6 applicability** | Small generic parser fix; verify whether pinned UE6 `JsonObject` is affected before porting. Do not port unrelated 5.8 engine edits. |
| Slate visual styling / UMG guide experiments | **Do not port** | 9to1 Atlas R2/CUI/theme design tokens are authoritative; 5.8 fork styling is not a shared Foundation and is UE-version-specific. |
| Demo/coursework scripts (`SceneGraphDemo/Script`, templates, tool scripts, project assets, `projects/` logic) | **Do not copy** | Coursework/demo gameplay and assessed deliverables; also Actor/UnrealSharp-specific. |
| UnrealSharp plugin source (`projects/SceneGraphDemo/Plugins/UnrealSharp`) | **Do not vendor into UE6** | MIT license is compatible but the code binds UE 5.6–5.8 reflection/actor APIs and includes native/managed binaries for 5.8; a separate qualification would be required. |

## 4. Concrete next steps in UE6 (after baseline build)

1. Build and launch the pinned UE6 editor (P0) and verify `GamesEditorBridge` status/play/stop (P1).
2. Extend the UE6 editor bridge with real UE6 Scene Graph operations over
   `USceneGraphEditorSubsystem` (prefer `ToolsetRegistry`/PythonCallable APIs, not raw 5.8-style
   Actor templates) and canonical `.scene` mapping (P2).
3. Use 9to1 CUI/9UI and shared Foundations for HUD/UI authoring; map CUI widgets/events to UE6
   engine state/events through the editor bridge instead of introducing `USGUIInterfaceAsset`.
4. Keep C# on 9to1's isolated host/TIB boundary; qualify only real UE6 scene-graph/ Verse
   integration before claiming execution. No UnrealSharp port is proposed.

## 5. Provenance / licensing notes

- UnrealCSharp project code and SceneGraphUI plugin carry MIT notices (`Copyright UnrealCSharp
  contributors`); UnrealSharp is MIT with `LICENSE` retained in the plugin directory. The 5.8
  engine checkout is under the Epic Unreal Engine EULA; UE 5.8 source and assets remain on that
  installation and were only read.
- UE6 engine source is under the Epic EULA in `/home/jacob/Documents/GitHub/9to1-games-unreal`;
  do not publish or push it. Any port of generic code from UnrealCSharp into the 9to1 UE6 fork
  must preserve MIT provenance and be reviewed against the UE6 API; none was copied in this
  audit.
