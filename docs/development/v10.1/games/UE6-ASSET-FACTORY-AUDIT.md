# Unreal Engine 6 asset creation registry audit (25 December 2026)

This audit records how the Games Content Browser creation gallery maps onto the real asset
creation surface of the pinned Unreal Engine 6 editor (`6.0.0-0+UE6`,
`/home/jacob/Documents/GitHub/9to1-games-unreal`) and what was implemented for the gaps.

## Method

- Live introspection through the authenticated editor bridge: the new `asset.factories` command
  enumerates the `*Factory` classes exposed to UE6 Python by the actual editor process and checks
  which asset classes (`Material`, `MaterialInstanceConstant`, `SoundWave`, `SoundCue`,
  `MetaSoundSource`, `NiagaraSystem`, `StaticMesh`, `AnimSequence`, `AnimComposite`,
  `LevelSequence`, `DataAsset`, `DataTable`, `Texture2D`, `FileMediaSource`, `Font`, `FontFace`,
  `PhysicalMaterial`) are available, plus `AssetToolsHelpers` and `EditorAssetLibrary`.
- Observed factory families relevant to Games (all present in the live session):
  - Materials: `MaterialFactoryNew`, `MaterialInstanceConstantFactoryNew`,
    `MaterialFunctionFactoryNew`, `MaterialFunctionInstanceFactory`,
    `MaterialParameterCollectionFactoryNew`, `MaterialAggregateFactoryNew`, `UIMaterialFactoryNew`.
  - Audio: `SoundFactory`, `SoundCueFactoryNew`, `MetaSoundSourceFactory`, `MetaSoundFactory`,
    `SoundAttenuationFactory`, `SoundClassFactory`, `SoundMixFactory`, `SoundSubmixFactory`,
    `SoundConcurrencyFactory`, `ReimportSoundFactory`.
  - VFX: `NiagaraSystemFactoryNew`, `NiagaraEmitterFactoryNew`, `NiagaraScriptFactoryNew`,
    `NiagaraParameterCollectionFactoryNew`, `NiagaraParameterDefinitionsFactory`.
  - Mesh / interchange: `InterchangeStaticMeshFactory` (auto-selected by `AssetImportTask` for
    OBJ), `InterchangeSkeletalMeshFactory`, `SkeletalMeshFromStaticMeshFactory`,
    `ReimportFbxStaticMeshFactory`, `SkeletalMesh` import via Interchange.
  - Animation and sequences: `AnimSequenceFactory`, `AnimCompositeFactory`, `AnimMontageFactory`,
    `AnimBlueprintFactory`, `BlendSpaceFactoryNew`, `AimOffsetBlendSpaceFactoryNew`,
    `AnimNextAnimationGraphFactory`, `LevelSequenceFactoryNew`, `InterchangeAnimSequenceFactory`.
  - Data: `DataAssetFactory`, `DataTableFactory`, `CurveFactory`, `CurveTableFactory`,
    `CurveFloatFactory`, `CurveVectorFactory`, `CurveLinearColorFactory`.
  - Textures: `TextureFactory` / `InterchangeTextureFactory` (import), `Texture2DFactoryNew`,
    `TextureRenderTargetFactoryNew`, `RuntimeVirtualTextureFactory`.
  - Media / fonts: `FileMediaSourceFactoryNew`, `StreamMediaSourceFactoryNew`,
    `ImgMediaSourceFactoryNew`, `MediaPlayerFactoryNew`, `MediaPlaylistFactoryNew`,
    `MediaTextureFactoryNew`, `FontFileImportFactory`, `TrueTypeFontFactory`, `FontFactory`.
  - Physics / other: `PhysicalMaterialFactoryNew`, `PhysicalMaterialMaskFactory`,
    `ReimportDataTableFactory`, `ReimportTextureFactory`.
  - Blueprint-family factories (`BlueprintFactory`, etc.) exist in the engine but standard
    authoring does not create Blueprint/Actor assets (C# scripts, Scene Graph components and shared
    Automations Graph replace them); they remain available in UE6's own editor if a project
    explicitly opens them.
- The adapter maps a gallery tile `kind` to the engine factory:
  `Games/Source/Unreal/GamesEditorBridge/Content/Python/ninetoone_ue6_bridge/editor_adapter.py`
  (`_asset_create`). Product wiring lives in
  `GamesWorkspacePage.CreationGallery.cs` and `GamesWorkspacePage.Ue6Editor.cs`
  (`TryCreateUe6NativeAssetAsync`, `Ue6AssetFolders`).

## Gallery tile → engine creation result

| Gallery tile | Engine class / factory used | Result in the live editor |
| --- | --- | --- |
| Material → Base Material | `Material` / `MaterialFactoryNew` | Verified: `.uasset` written; also verified through the product UI for `SteelPlate` |
| Material → Object of Material | `MaterialInstanceConstant` / `MaterialInstanceConstantFactoryNew`, parent set from existing or auto-created base material | Verified with auto-created `M_<name>_Base` support asset |
| Sound → Sound Effect | `SoundWave` via `SoundFactory` import of a WAV (chosen file or generated/canonical starter) | Verified (real `.uasset`) |
| Sound → Looping Audio | `SoundWave` via `SoundFactory` import | Verified |
| Sound → PGC Audio (MetaSound) | `MetaSoundSource` / `MetaSoundSourceFactory` | Verified |
| Visual Effect (Niagara) | `NiagaraSystem` / `NiagaraSystemFactoryNew` | Verified |
| Mesh → Modelled Mesh | `StaticMesh` via Interchange `AssetImportTask` from the canonical OBJ cube (now with `vt` UVs) | Verified (real `.uasset` built by Interchange) |
| Mesh → Imported Mesh | `StaticMesh` via Interchange import of a chosen mesh file | Same path as modelled mesh for OBJ; `.fbx/.glb/.gltf/.usd` not individually exercised in this pass |
| Animation → Skeletal Animation | `AnimSequence` needs a target skeleton; `AnimSequenceFactory` refuses without one; source `.fbx` import via Interchange not exercised | Truthful `source_required` refusal without a source; canonical `.9animation.json` resource still created |
| Animation → Object Animation | No generic UE6 object animation asset class without a skeleton | `canonical_only`: canonical `.9animation.json` (transform channels are consumed by the shared Scene Graph runtime) |
| Animation → Animation Graph | `UDataAsset` is abstract in UE6 (requires a concrete C++ or Blueprint subclass) | `canonical_only`: canonical `.9animation-graph.json` parameter/state graph |
| Animation → Sequence | `LevelSequence` / `LevelSequenceFactoryNew` | Verified |
| Data (table) | `DataTable` needs a concrete row struct (`DataTableFactory` returns no asset for an abstract base row) | `canonical_only`: canonical `.9data.json` with typed columns/rows |
| 2D Texture | `Texture2D` via `TextureFactory` import of chosen PNG or the canonical 32×32 starter PNG | Verified |
| Other Asset Types → Video | `FileMediaSource` / `FileMediaSourceFactoryNew` with `file_path` set to the chosen video file | Verified (asset created and saved) |
| Other Asset Types → Font | `FontFace` via `FontFileImportFactory` import of chosen TTF/OTF | Verified |
| Other Asset Types → Data Asset | `UDataAsset`/`UPrimaryDataAsset` are abstract | `canonical_only`: canonical `.9data-asset.json` property payload |
| Other Asset Types → Physical Material | `PhysicalMaterial` / `PhysicalMaterialFactoryNew` | Verified |

All native creations save the package through `EditorAssetLibrary.save_asset` under the project's
content plugin mount (`/<ContentPlugin>/9to1/<Folder>/`), so the assets appear in the Unreal
Content Browser and persist with the project. The canonical project resource is written first and
remains the authored source; the notice reports both results.

## Upstream types available beyond the gallery

The live factory registry exposes many additional native types (Material Function, Material
Parameter Collection, SoundCue / SoundClass / SoundAttenuation / Submix, Niagara Emitter / Script,
Anim Montage / BlendSpace / AimOffset, Curve / CurveTable, Texture Render Target, MediaPlayer /
Playlist / StreamMediaSource, Skeleton / SkeletalMesh imports, PhysicsAsset, DataLayer, etc.).
They remain fully accessible through UE6's embedded editor and its own content browser; the
gallery keeps the assigned tile set and "Other Asset Types" category. Adding one to the gallery
only requires a new leaf in `BuildStudioLeaves`, a folder entry in `Ue6AssetFolders`, a branch in
the adapter's `_asset_create`, and (when import-backed) a canonical store resource rule.

## Missing upstream functionality implemented for Games

- **Factory bridge**: `asset.factories` discovery and `asset.create` dispatch for the tiles above
  (no fake success: missing factories or refused creation are returned as correlated errors).
- **Import handling**: destination-verified import fallback because UE6 import factories leave
  `imported_asset_paths` empty; starter PNG/WAV generation for tiles without a source file;
  canonical cube OBJ emits UVs to satisfy Interchange's mesh translator.
- **Canonical-only honesty**: tiles whose concept has no generic UE6 asset class report
  `canonical_only` / `source_required` with the reason and keep the canonical resource as the
  authored source of truth rather than creating abstract or fake packages.
- **Gallery integration**: native creation runs whenever a UE6 editor session is live (including
  a session hidden with Back to project); without a session the canonical resource is created and
  the notice states that no engine asset was made.

## Remaining gaps

- Third-party/imported mesh formats (`.fbx/.glb/.gltf/.usd`) and skeletal animation import were not
  exercised in the live editor.
- A native DataAsset/DataTable/AnimationGraph/resource needs a project or engine C++/Blueprint
  subclass or row struct; no Games UE6 project module exists yet, so these stay canonical.
- The full engine factory list returned by `asset.factories` is large and version-specific; the
  audit covers the families relevant to the Games creation gallery.
