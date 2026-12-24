using System.Text.Json;
using Haven.SceneGraph;
using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.Infrastructure.Games.Unreal;

/// <summary>Native Epic Unreal Engine 6 Entity Framework components reflected from a
/// live UE6 editor descriptor (24 December 2026) and registered into the shared Scene
/// Graph registry as a native provider. Properties are real engine-reflected names;
/// complex native value types remain text references until a dedicated bridge binding
/// is added. The native Verse API and runtime live in UE6 itself.</summary>
public static class GamesUe6NativeCapabilities
{
    public const string ProviderId = "unreal-ue6";
    public const string NativeFeatureId = "unreal-ue6.entity-framework";
    public static IReadOnlyList<string> NativeDefinitionIds { get; } =
    [
        "unreal-ue6.occupancy_component",
        "unreal-ue6.KeyframedMovement_keyframed_movement_component",
        "unreal-ue6.player_primitive_data_component",
        "unreal-ue6.damageable_component",
        "unreal-ue6.content_scope_component",
        "unreal-ue6.level_subsim_component",
        "unreal-ue6.style_scope_component",
        "unreal-ue6.transform_component",
        "unreal-ue6.icon_component",
        "unreal-ue6.rarity_component",
        "unreal-ue6.team_collection_component",
        "unreal-ue6.team_ownership_component",
        "unreal-ue6.basic_stackable_component",
        "unreal-ue6.replication_component",
        "unreal-ue6.network_physics_settings_component",
        "unreal-ue6.physics_component",
        "unreal-ue6.physics_scene_component",
        "unreal-ue6.capsule_light_component",
        "unreal-ue6.capsule_mesh_component",
        "unreal-ue6.decal_component",
        "unreal-ue6.directional_light_component",
        "unreal-ue6.mesh_component",
        "unreal-ue6.RenderSettings_post_fx_settings_component",
        "unreal-ue6.rect_light_component",
        "unreal-ue6.RenderSettings_render_settings_volume_component",
        "unreal-ue6.sphere_light_component",
        "unreal-ue6.spot_light_component",
        "unreal-ue6.presentation_component",
        "unreal-ue6.text_display_component",
        "unreal-ue6.data_layer_runtime_component",
        "unreal-ue6.map_ready_component",
        "unreal-ue6.streaming_component",
        "unreal-ue6.Vehicles_vehicle_component",
        "unreal-ue6.Vehicles_driving_vehicle_component",
        "unreal-ue6.Vehicles_vehicle_suspension_component",
        "unreal-ue6.particle_system_component",
    ];

    public static SceneGraphComponentRegistry CreateRegistry(bool includeHidden = false)
    {
        var registry = SceneGraphBuiltInCatalog.CreateRegistry(includeHidden);
        Register(registry);
        return registry;
    }

    public static void Register(SceneGraphComponentRegistry registry)
    {
        registry.RegisterProvider(new SceneGraphProviderInfo(ProviderId, "Unreal Engine 6 Entity Framework",
            SceneGraphSourceKind.Native, "EntityFramework", true, true));
        foreach (var definition in Definitions) registry.Register(definition);
        registry.Register(new SceneGraphFeatureDefinition(NativeFeatureId, "Unreal Engine 6 Entity Framework",
            "Native engine", "6.0.0", "Native Epic Scene Graph components exposed by Unreal Engine 6 Entity Framework.",
            "The native Entity Framework supplies transform, mesh, lighting, physics, vehicle, damageable, replication and other components inside the real engine. This feature lists the components reflected from the live pinned UE6 revision; enabling it in the project makes their capability entries available. Games adapts these native capabilities through the UE6 editor bridge and the shared Scene Graph frontier.",
            SceneGraphSourceKind.Native, ProviderId, NativeDefinitionIds.ToArray(), [], ["EntityFramework"], true, "layers")
        {
            Tags = ["native", "epic", "unreal", "entity-framework"],
            Examples = ["Components with native mappings in the 9to1 built-in catalog execute through this native framework in UE6."],
            NativeFeatureName = "EntityFramework"
        });
    }

    public static IReadOnlyList<SceneGraphComponentDefinition> Definitions { get; } =
    [
        Native(
            "occupancy_component", "Occupancy", "ai", "assistant-bot", "/EntityFramework/_Verse/VNI/Component.occupancy_component",
            "occupancy_component native Entity Framework component.",
            [
                Str("enabledChangedEvent", "", "Native UE6 UObject* property 'enabledChangedEvent' (reflected __verse_0xCE85BCC1_EnabledChangedEvent).", "Native properties", 256),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Str("occupant", "", "Native UE6 TOptional property 'occupant' (reflected __verse_0xF31B0147_Occupant).", "Native properties", 256),
                Str("occupiedEvent", "", "Native UE6 UObject* property 'occupiedEvent' (reflected __verse_0x23523ABF_OccupiedEvent).", "Native properties", 256),
                Str("vacatedEvent", "", "Native UE6 UObject* property 'vacatedEvent' (reflected __verse_0x6E737194_VacatedEvent).", "Native properties", 256),
                Str("agent", "", "Native UE6 TOptional property 'agent' (reflected __verse_0x75EB3F0A_Agent).", "Native properties", 256),
                Str("lastReplicatedAgent", "", "Native UE6 TOptional property 'lastReplicatedAgent' (reflected __verse_0xE5F80F0B_LastReplicatedAgent).", "Native properties", 256),
                Str("agentChangeEvent", "", "Native UE6 UObject* property 'agentChangeEvent' (reflected __verse_0x703FDEA3_AgentChangeEvent).", "Native properties", 256),
            ]),
        Native(
            "KeyframedMovement_keyframed_movement_component", "Keyframed Movement", "animation", "play", "/EntityFramework/_Verse/VNI/Component.KeyframedMovement_keyframed_movement_component",
            "KeyframedMovement_keyframed_movement_component native Entity Framework component.",
            [
                Str("stoppedEvent", "", "Native UE6 UObject* property 'stoppedEvent' (reflected __verse_0x0817D6BD_StoppedEvent).", "Native properties", 256),
                Str("playedEvent", "", "Native UE6 UObject* property 'playedEvent' (reflected __verse_0x5EFC652A_PlayedEvent).", "Native properties", 256),
                Str("pausedEvent", "", "Native UE6 UObject* property 'pausedEvent' (reflected __verse_0xB3AF132D_PausedEvent).", "Native properties", 256),
                Str("duration", "", "Native UE6 TOptional property 'duration' (reflected __verse_0xFC2FBF02_Duration).", "Native properties", 256),
                Str("finishedEvent", "", "Native UE6 UObject* property 'finishedEvent' (reflected __verse_0xEC5879A0_FinishedEvent).", "Native properties", 256),
                Str("keyframeReachedEvent", "", "Native UE6 UObject* property 'keyframeReachedEvent' (reflected __verse_0x1A3A2D49_KeyframeReachedEvent).", "Native properties", 256),
                Str("_PendingCommand", "", "Native UE6 FKeyframedMovement_keyframed_movement_command_data property '_PendingCommand' (reflected __verse_0x2A678DDA__PendingCommand).", "Native properties", 256),
            ]),
        Native(
            "player_primitive_data_component", "Player Primitive Data", "character", "user-check", "/EntityFramework/_Verse/VNI/Component.player_primitive_data_component",
            "player_primitive_data_component native Entity Framework component.",
            [
                Str("prevTransportEventSubscription", "", "Native UE6 TOptional property 'prevTransportEventSubscription' (reflected __verse_0xB2F16C50_PrevTransportEventSubscription).", "Native properties", 256),
            ]),
        Native(
            "damageable_component", "Damageable", "combat", "shield", "/EntityFramework/_Verse/VNI/Component.damageable_component",
            "damageable_component native Entity Framework component.",
            [
                Str("damagedEvent", "", "Native UE6 UObject* property 'damagedEvent' (reflected __verse_0x2DEDA279_DamagedEvent).", "Native properties", 256),
            ]),
        Native(
            "content_scope_component", "Content Scope", "core", "layers", "/EntityFramework/_Verse/VNI/Entity.content_scope_component",
            "content_scope_component native Entity Framework component.",
            [
            ]),
        Native(
            "level_subsim_component", "Level Subsim", "core", "layers", "/EntityFramework/_Verse/VNI/EntityLevel.level_subsim_component",
            "level_subsim_component native Entity Framework component.",
            [
                Str("simulationEntityPrefab", "", "Native UE6 UClass* property 'simulationEntityPrefab' (reflected __verse_0x1EF4FDDD_SimulationEntityPrefab).", "Native properties", 256),
            ]),
        Native(
            "style_scope_component", "Style Scope", "core", "layers", "/EntityFramework/_Verse/VNI/Component.style_scope_component",
            "style_scope_component native Entity Framework component.",
            [
                Str("escapeStyleTypes", "", "Native UE6 TArray property 'escapeStyleTypes' (reflected __verse_0x20299B67_EscapeStyleTypes).", "Native properties", 256),
            ]),
        Native(
            "transform_component", "Transform (UE6)", "core", "layers", "/EntityFramework/_Verse/VNI/Entity.transform_component",
            "transform_component native Entity Framework component.",
            [
                Str("localTransform", "", "Native UE6 FSpatialMath_transform property 'localTransform' (reflected __verse_0x272F15E7_LocalTransformInternal).", "Native properties", 256),
                Str("origin", "", "Native UE6 TOptional property 'origin' (reflected __verse_0x1152EDDD_OriginInternal).", "Native properties", 256),
            ]),
        Native(
            "icon_component", "Icon", "gameplay-systems", "dashboard", "/EntityFramework/_Verse/VNI/Entity.icon_component",
            "icon_component native Entity Framework component.",
            [
                Str("icon", "", "Native UE6 Assets_texture* property 'icon' (reflected __verse_0x7AD849F3_IconPrivate).", "Native properties", 256),
                Bool("hasChangedFields", false, "Native UE6 bool property 'hasChangedFields' (reflected __verse_0x9F324492_HasChangedFields).", "Native properties"),
            ]),
        Native(
            "rarity_component", "Rarity", "gameplay-systems", "dashboard", "/EntityFramework/_Verse/VNI/Entity.rarity_component",
            "rarity_component native Entity Framework component.",
            [
                Str("rarity", "", "Native UE6 rarity* property 'rarity' (reflected __verse_0x4FECCAB7_RarityPrivate).", "Native properties", 256),
                Bool("hasChangedFields", false, "Native UE6 bool property 'hasChangedFields' (reflected __verse_0x9F324492_HasChangedFields).", "Native properties"),
                Num("rarityValue", 0, "Native UE6 int64 property 'rarityValue' (reflected __verse_0x9238B8BC_RarityValue).", "Native properties"),
                Color("rarityColor", "#FFFFFFFF", "Native UE6 FColors_color property 'rarityColor' (reflected __verse_0xC6F7C377_RarityColor).", "Native properties"),
                Bool("isCustomRarity", false, "Native UE6 bool property 'isCustomRarity' (reflected __verse_0x572647C9_IsCustomRarity).", "Native properties"),
            ]),
        Native(
            "team_collection_component", "Team Collection", "gameplay-systems", "dashboard", "/EntityFramework/_Verse/VNI/AgentGroup.team_collection_component",
            "team_collection_component native Entity Framework component.",
            [
                Str("teams", "", "Native UE6 TArray property 'teams' (reflected __verse_0x09B18D56_Teams).", "Native properties", 256),
                Str("signalableAddTeamEvent", "", "Native UE6 Verse_event* property 'signalableAddTeamEvent' (reflected __verse_0x8D0C8024_SignalableAddTeamEvent).", "Native properties", 256),
                Str("signalableRemoveTeamEvent", "", "Native UE6 Verse_event* property 'signalableRemoveTeamEvent' (reflected __verse_0xF141EDD6_SignalableRemoveTeamEvent).", "Native properties", 256),
                Str("addTeamEvent", "", "Native UE6 UObject* property 'addTeamEvent' (reflected __verse_0x8CF4C3DD_AddTeamEvent).", "Native properties", 256),
                Str("removeTeamEvent", "", "Native UE6 UObject* property 'removeTeamEvent' (reflected __verse_0xD5429031_RemoveTeamEvent).", "Native properties", 256),
            ]),
        Native(
            "team_ownership_component", "Team Ownership", "gameplay-systems", "dashboard", "/EntityFramework/_Verse/VNI/AgentGroup.team_ownership_component",
            "team_ownership_component native Entity Framework component.",
            [
                Str("teams", "", "Native UE6 TArray property 'teams' (reflected __verse_0x09B18D56_Teams).", "Native properties", 256),
            ]),
        Native(
            "basic_stackable_component", "Basic Stackable", "inventory", "box", "/EntityFramework/_Verse/VNI/Entity.basic_stackable_component",
            "basic_stackable_component native Entity Framework component.",
            [
                Str("split_prefab_type", "", "Native UE6 UClass* property 'split_prefab_type' (reflected __verse_0xBBF580B4_split_prefab_type).", "Native properties", 256),
                Num("stackSize", 0, "Native UE6 int64 property 'stackSize' (reflected __verse_0x2943E15D_StackSize).", "Native properties"),
                Str("maxStackSize", "", "Native UE6 TOptional property 'maxStackSize' (reflected __verse_0x00E65868_MaxStackSize).", "Native properties", 256),
                Bool("hasChangedFields", false, "Native UE6 bool property 'hasChangedFields' (reflected __verse_0x9F324492_HasChangedFields).", "Native properties"),
                Str("changeStackSizeEvent", "", "Native UE6 UObject* property 'changeStackSizeEvent' (reflected __verse_0x47C04884_ChangeStackSizeEvent).", "Native properties", 256),
                Str("changeMaxStackSizeEvent", "", "Native UE6 UObject* property 'changeMaxStackSizeEvent' (reflected __verse_0xA40EE150_ChangeMaxStackSizeEvent).", "Native properties", 256),
            ]),
        Native(
            "replication_component", "Replication", "networking", "devices-network", "/EntityFramework/_Verse/VNI/Entity.replication_component",
            "replication_component native Entity Framework component.",
            [
                Bool("enableReplication", false, "Native UE6 bool property 'enableReplication' (reflected __verse_0x73E282A0_EnableReplication).", "Native properties"),
                Bool("alwaysRelevant", false, "Native UE6 bool property 'alwaysRelevant' (reflected __verse_0xC6DF029C_AlwaysRelevant).", "Native properties"),
                Num("netCullDistance", 0, "Native UE6 double property 'netCullDistance' (reflected __verse_0xEA18DD17_NetCullDistanceInternal).", "Native properties"),
            ]),
        Native(
            "network_physics_settings_component", "Network Physics Settings", "physics", "cpu", "/EntityFramework/_Verse/VNI/Component.network_physics_settings_component",
            "network_physics_settings_component native Entity Framework component.",
            [
                Str("networkedPhysicsSettingsData", "", "Native UE6 Assets_network_physics_settings_data* property 'networkedPhysicsSettingsData' (reflected __verse_0x4A1C1E7B_NetworkedPhysicsSettingsData).", "Native properties", 256),
            ]),
        Native(
            "physics_component", "Physics", "physics", "cpu", "/EntityFramework/_Verse/VNI/Component.physics_component",
            "physics_component native Entity Framework component.",
            [
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Str("hitEvent", "", "Native UE6 UObject* property 'hitEvent' (reflected __verse_0x4BFA8E15_HitEvent).", "Native properties", 256),
            ]),
        Native(
            "physics_scene_component", "Physics Scene", "physics", "cpu", "/EntityFramework/_Verse/VNI/Component.physics_scene_component",
            "physics_scene_component native Entity Framework component.",
            [
                Str("dummyVolume", "", "Native UE6 collision_volume_internal* property 'dummyVolume' (reflected __verse_0x6F32C835_DummyVolume).", "Native properties", 256),
                Str("meshPartCache", "", "Native UE6 mesh_part_cache* property 'meshPartCache' (reflected __verse_0x3B73961B_MeshPartCache).", "Native properties", 256),
            ]),
        Native(
            "capsule_light_component", "Capsule Light", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.capsule_light_component",
            "capsule_light_component native Entity Framework component.",
            [
                Num("intensity", 0, "Native UE6 double property 'intensity' (reflected __verse_0x4E4E65F6__Intensity).", "Native properties"),
                Str("attenuationRadius", "", "Native UE6 TOptional property 'attenuationRadius' (reflected __verse_0x3835D83E__AttenuationRadius).", "Native properties", 256),
                Num("sourceRadius", 0, "Native UE6 double property 'sourceRadius' (reflected __verse_0x7E578E96__SourceRadius).", "Native properties"),
                Num("sourceLength", 0, "Native UE6 double property 'sourceLength' (reflected __verse_0xC6140893__SourceLength).", "Native properties"),
                Bool("useInverseSquaredFalloff", false, "Native UE6 bool property 'useInverseSquaredFalloff' (reflected __verse_0x0F962885_UseInverseSquaredFalloff).", "Native properties"),
                Num("lightFalloffExponent", 0, "Native UE6 double property 'lightFalloffExponent' (reflected __verse_0x2999BD8A_LightFalloffExponent).", "Native properties"),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("castShadows", false, "Native UE6 bool property 'castShadows' (reflected __verse_0x00FBC2A9__CastShadows).", "Native properties"),
                Color("colorFilter", "#FFFFFFFF", "Native UE6 FColors_color property 'colorFilter' (reflected __verse_0xE32647C2__ColorFilter).", "Native properties"),
                Num("specularScale", 0, "Native UE6 double property 'specularScale' (reflected __verse_0x279B2B7B__SpecularScale).", "Native properties"),
                Num("diffuseScale", 0, "Native UE6 double property 'diffuseScale' (reflected __verse_0xCB390A97__DiffuseScale).", "Native properties"),
                Bool("enableLightingChannel0", false, "Native UE6 bool property 'enableLightingChannel0' (reflected __verse_0x1D90928B_EnableLightingChannel0).", "Native properties"),
                Bool("enableLightingChannel1", false, "Native UE6 bool property 'enableLightingChannel1' (reflected __verse_0x78F72E33_EnableLightingChannel1).", "Native properties"),
                Bool("enableLightingChannel2", false, "Native UE6 bool property 'enableLightingChannel2' (reflected __verse_0x96589B21_EnableLightingChannel2).", "Native properties"),
                Bool("affectGlobalIllumination", false, "Native UE6 bool property 'affectGlobalIllumination' (reflected __verse_0xF603D50E_AffectGlobalIllumination).", "Native properties"),
                Num("indirectLightingIntensity", 0, "Native UE6 double property 'indirectLightingIntensity' (reflected __verse_0x8B995E90_IndirectLightingIntensity).", "Native properties"),
                Num("volumetricScatteringIntensity", 0, "Native UE6 double property 'volumetricScatteringIntensity' (reflected __verse_0xB5806F9F_VolumetricScatteringIntensity).", "Native properties"),
                Bool("castVolumetricShadow", false, "Native UE6 bool property 'castVolumetricShadow' (reflected __verse_0x8E6057EF_CastVolumetricShadow).", "Native properties"),
                Bool("enableLightShaftBloom", false, "Native UE6 bool property 'enableLightShaftBloom' (reflected __verse_0x98FE1A2F_EnableLightShaftBloom).", "Native properties"),
                Num("bloomScale", 0, "Native UE6 double property 'bloomScale' (reflected __verse_0x7D23CF9D_BloomScale).", "Native properties"),
                Num("bloomThreshold", 0, "Native UE6 double property 'bloomThreshold' (reflected __verse_0xA933531F_BloomThreshold).", "Native properties"),
                Num("bloomMaxBrightness", 0, "Native UE6 double property 'bloomMaxBrightness' (reflected __verse_0xEB74F9DB_BloomMaxBrightness).", "Native properties"),
                Color("bloomTint", "#FFFFFFFF", "Native UE6 FColors_color property 'bloomTint' (reflected __verse_0x91810B0D_BloomTint).", "Native properties"),
                Str("lightFunctionMaterial", "", "Native UE6 TOptional property 'lightFunctionMaterial' (reflected __verse_0xE3938718_LightFunctionMaterial).", "Native properties", 256),
                Vector("lightFunctionScale", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'lightFunctionScale' (reflected __verse_0x277113B9_LightFunctionScale).", "Native properties"),
                Num("lightFunctionFadeDistance", 0, "Native UE6 double property 'lightFunctionFadeDistance' (reflected __verse_0x3F951986_LightFunctionFadeDistance).", "Native properties"),
                Num("lightFunctionDisabledBrightness", 0, "Native UE6 double property 'lightFunctionDisabledBrightness' (reflected __verse_0x1FF6CEF0_LightFunctionDisabledBrightness).", "Native properties"),
                Str("iES Profile Texture", "", "Native UE6 TOptional property 'iES Profile Texture' (reflected __verse_0x44A5EF94_IESProfileTexture).", "Native properties", 256),
                Bool("use IES Intensity", false, "Native UE6 bool property 'use IES Intensity' (reflected __verse_0x0927903E_UseIESIntensity).", "Native properties"),
                Num("iES Intensity Scale", 0, "Native UE6 double property 'iES Intensity Scale' (reflected __verse_0x7DA1B5A8_IESIntensityScale).", "Native properties"),
                Bool("useTemperature", false, "Native UE6 bool property 'useTemperature' (reflected __verse_0xA11033FE_UseTemperature).", "Native properties"),
                Num("temperature", 0, "Native UE6 double property 'temperature' (reflected __verse_0x179C82DE_Temperature).", "Native properties"),
            ]),
        Native(
            "capsule_mesh_component", "Capsule Mesh", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.capsule_mesh_component",
            "capsule_mesh_component native Entity Framework component.",
            [
                Num("radius", 0, "Native UE6 double property 'radius' (reflected __verse_0x017FA8F0__Radius).", "Native properties"),
                Num("height", 0, "Native UE6 double property 'height' (reflected __verse_0xD0960A50__Height).", "Native properties"),
                Vector("offset", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'offset' (reflected __verse_0x05484AD4__Offset).", "Native properties"),
                Str("mesh", "", "Native UE6 Assets_mesh* property 'mesh' (reflected __verse_0x71AD33A7_Mesh).", "Native properties", 256),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("collidable", false, "Native UE6 bool property 'collidable' (reflected __verse_0xE8AE5967_CollidableInternal).", "Native properties"),
                Bool("queryable", false, "Native UE6 bool property 'queryable' (reflected __verse_0x4229F11F_QueryableInternal).", "Native properties"),
                Bool("visible", false, "Native UE6 bool property 'visible' (reflected __verse_0x59E31E67_VisibleInternal).", "Native properties"),
                Bool("canAffectNavigation", false, "Native UE6 bool property 'canAffectNavigation' (reflected __verse_0xF7F2B9AC_CanAffectNavigationInternal).", "Native properties"),
                Bool("hiddenInGame", false, "Native UE6 bool property 'hiddenInGame' (reflected __verse_0x16AC22AA_HiddenInGame).", "Native properties"),
                Bool("castShadow", false, "Native UE6 bool property 'castShadow' (reflected __verse_0xE5B7BB34_CastShadow).", "Native properties"),
                Bool("castShadowAsTwoSided", false, "Native UE6 bool property 'castShadowAsTwoSided' (reflected __verse_0xD5143B2B_CastShadowAsTwoSided).", "Native properties"),
                Bool("castHiddenShadow", false, "Native UE6 bool property 'castHiddenShadow' (reflected __verse_0x202A01F4_CastHiddenShadow).", "Native properties"),
                Bool("affectDynamicIndirectLighting", false, "Native UE6 bool property 'affectDynamicIndirectLighting' (reflected __verse_0xA63B25CB_AffectDynamicIndirectLighting).", "Native properties"),
                Bool("affectIndirectLightingWhileHidden", false, "Native UE6 bool property 'affectIndirectLightingWhileHidden' (reflected __verse_0x39A5D6B4_AffectIndirectLightingWhileHidden).", "Native properties"),
                Bool("receivesDecals", false, "Native UE6 bool property 'receivesDecals' (reflected __verse_0x97BC42AD_ReceivesDecals).", "Native properties"),
                Bool("renderCustomDepth", false, "Native UE6 bool property 'renderCustomDepth' (reflected __verse_0x32331CB5_RenderCustomDepth).", "Native properties"),
                Num("customDepthStencilValue", 0, "Native UE6 int64 property 'customDepthStencilValue' (reflected __verse_0x50BB1CDF_CustomDepthStencilValue).", "Native properties"),
                Num("translucencySortPriority", 0, "Native UE6 int64 property 'translucencySortPriority' (reflected __verse_0x4B224EC0_TranslucencySortPriority).", "Native properties"),
                Bool("neverDistanceCull", false, "Native UE6 bool property 'neverDistanceCull' (reflected __verse_0xD810755E_NeverDistanceCull).", "Native properties"),
                Num("maxDrawDistance", 0, "Native UE6 double property 'maxDrawDistance' (reflected __verse_0xF8AA5969_MaxDrawDistance).", "Native properties"),
                Bool("castFarShadow", false, "Native UE6 bool property 'castFarShadow' (reflected __verse_0x4C0B96AF_CastFarShadow).", "Native properties"),
                Bool("castInsetShadow", false, "Native UE6 bool property 'castInsetShadow' (reflected __verse_0x14919D38_CastInsetShadow).", "Native properties"),
                Bool("castContactShadow", false, "Native UE6 bool property 'castContactShadow' (reflected __verse_0x3891593A_CastContactShadow).", "Native properties"),
                Bool("affectedByLightingChannel0", false, "Native UE6 bool property 'affectedByLightingChannel0' (reflected __verse_0xC19C684D_AffectedByLightingChannel0).", "Native properties"),
                Bool("affectedByLightingChannel1", false, "Native UE6 bool property 'affectedByLightingChannel1' (reflected __verse_0xA4FBD4F5_AffectedByLightingChannel1).", "Native properties"),
                Bool("affectedByLightingChannel2", false, "Native UE6 bool property 'affectedByLightingChannel2' (reflected __verse_0x4A5461E7_AffectedByLightingChannel2).", "Native properties"),
                Bool("visibleInReflections", false, "Native UE6 bool property 'visibleInReflections' (reflected __verse_0x49E7EB2A_VisibleInReflections).", "Native properties"),
                Bool("visibleInRayTracing", false, "Native UE6 bool property 'visibleInRayTracing' (reflected __verse_0x30418B3B_VisibleInRayTracing).", "Native properties"),
                Bool("evaluateWorldPositionOffset", false, "Native UE6 bool property 'evaluateWorldPositionOffset' (reflected __verse_0xFBD254B1_EvaluateWorldPositionOffset).", "Native properties"),
                Num("worldPositionOffsetDisableDistance", 0, "Native UE6 int64 property 'worldPositionOffsetDisableDistance' (reflected __verse_0x133FC860_WorldPositionOffsetDisableDistanceInternal).", "Native properties"),
                Str("detailMode", "", "Native UE6 detail_mode property 'detailMode' (reflected __verse_0x5FC3EDF0_DetailMode).", "Native properties", 256),
                Str("cachedLocalBounds", "", "Native UE6 Fbounded_box property 'cachedLocalBounds' (reflected __verse_0x2A240A4D_CachedLocalBounds).", "Native properties", 256),
            ]),
        Native(
            "decal_component", "Decal", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.decal_component",
            "decal_component native Entity Framework component.",
            [
                Str("material", "", "Native UE6 Assets_material* property 'material' (reflected __verse_0xF2313B1F_Material).", "Native properties", 256),
            ]),
        Native(
            "directional_light_component", "Directional Light", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.directional_light_component",
            "directional_light_component native Entity Framework component.",
            [
                Num("illuminance", 0, "Native UE6 double property 'illuminance' (reflected __verse_0x78CCA9FA__Illuminance).", "Native properties"),
                Num("source Angle Degrees", 0, "Native UE6 double property 'source Angle Degrees' (reflected __verse_0xC7A1912C__SourceAngleDegrees).", "Native properties"),
                Num("dynamicShadowDistance", 0, "Native UE6 double property 'dynamicShadowDistance' (reflected __verse_0xF830C08A_DynamicShadowDistance).", "Native properties"),
                Num("numDynamicShadowCascades", 0, "Native UE6 int64 property 'numDynamicShadowCascades' (reflected __verse_0x3A164FBB_NumDynamicShadowCascades).", "Native properties"),
                Num("cascadeDistributionExponent", 0, "Native UE6 double property 'cascadeDistributionExponent' (reflected __verse_0x072029A0_CascadeDistributionExponent).", "Native properties"),
                Num("cascadeTransitionFraction", 0, "Native UE6 double property 'cascadeTransitionFraction' (reflected __verse_0xD4FB8E51_CascadeTransitionFraction).", "Native properties"),
                Num("cascadeDistanceFadeoutFraction", 0, "Native UE6 double property 'cascadeDistanceFadeoutFraction' (reflected __verse_0x620CE882_CascadeDistanceFadeoutFraction).", "Native properties"),
                Num("farShadowCascadeCount", 0, "Native UE6 int64 property 'farShadowCascadeCount' (reflected __verse_0xF6172538_FarShadowCascadeCount).", "Native properties"),
                Num("farShadowDistance", 0, "Native UE6 double property 'farShadowDistance' (reflected __verse_0x81563668_FarShadowDistance).", "Native properties"),
                Bool("enableLightShaftOcclusion", false, "Native UE6 bool property 'enableLightShaftOcclusion' (reflected __verse_0xBEFD4C99_EnableLightShaftOcclusion).", "Native properties"),
                Num("occlusionMaskDarkness", 0, "Native UE6 double property 'occlusionMaskDarkness' (reflected __verse_0x94DDCEF7_OcclusionMaskDarkness).", "Native properties"),
                Num("occlusionDepthRange", 0, "Native UE6 double property 'occlusionDepthRange' (reflected __verse_0x95A1E4ED_OcclusionDepthRange).", "Native properties"),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("castShadows", false, "Native UE6 bool property 'castShadows' (reflected __verse_0x00FBC2A9__CastShadows).", "Native properties"),
                Color("colorFilter", "#FFFFFFFF", "Native UE6 FColors_color property 'colorFilter' (reflected __verse_0xE32647C2__ColorFilter).", "Native properties"),
                Num("specularScale", 0, "Native UE6 double property 'specularScale' (reflected __verse_0x279B2B7B__SpecularScale).", "Native properties"),
                Num("diffuseScale", 0, "Native UE6 double property 'diffuseScale' (reflected __verse_0xCB390A97__DiffuseScale).", "Native properties"),
                Bool("enableLightingChannel0", false, "Native UE6 bool property 'enableLightingChannel0' (reflected __verse_0x1D90928B_EnableLightingChannel0).", "Native properties"),
                Bool("enableLightingChannel1", false, "Native UE6 bool property 'enableLightingChannel1' (reflected __verse_0x78F72E33_EnableLightingChannel1).", "Native properties"),
                Bool("enableLightingChannel2", false, "Native UE6 bool property 'enableLightingChannel2' (reflected __verse_0x96589B21_EnableLightingChannel2).", "Native properties"),
                Bool("affectGlobalIllumination", false, "Native UE6 bool property 'affectGlobalIllumination' (reflected __verse_0xF603D50E_AffectGlobalIllumination).", "Native properties"),
                Num("indirectLightingIntensity", 0, "Native UE6 double property 'indirectLightingIntensity' (reflected __verse_0x8B995E90_IndirectLightingIntensity).", "Native properties"),
                Num("volumetricScatteringIntensity", 0, "Native UE6 double property 'volumetricScatteringIntensity' (reflected __verse_0xB5806F9F_VolumetricScatteringIntensity).", "Native properties"),
                Bool("castVolumetricShadow", false, "Native UE6 bool property 'castVolumetricShadow' (reflected __verse_0x8E6057EF_CastVolumetricShadow).", "Native properties"),
                Bool("enableLightShaftBloom", false, "Native UE6 bool property 'enableLightShaftBloom' (reflected __verse_0x98FE1A2F_EnableLightShaftBloom).", "Native properties"),
                Num("bloomScale", 0, "Native UE6 double property 'bloomScale' (reflected __verse_0x7D23CF9D_BloomScale).", "Native properties"),
                Num("bloomThreshold", 0, "Native UE6 double property 'bloomThreshold' (reflected __verse_0xA933531F_BloomThreshold).", "Native properties"),
                Num("bloomMaxBrightness", 0, "Native UE6 double property 'bloomMaxBrightness' (reflected __verse_0xEB74F9DB_BloomMaxBrightness).", "Native properties"),
                Color("bloomTint", "#FFFFFFFF", "Native UE6 FColors_color property 'bloomTint' (reflected __verse_0x91810B0D_BloomTint).", "Native properties"),
                Str("lightFunctionMaterial", "", "Native UE6 TOptional property 'lightFunctionMaterial' (reflected __verse_0xE3938718_LightFunctionMaterial).", "Native properties", 256),
                Vector("lightFunctionScale", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'lightFunctionScale' (reflected __verse_0x277113B9_LightFunctionScale).", "Native properties"),
                Num("lightFunctionFadeDistance", 0, "Native UE6 double property 'lightFunctionFadeDistance' (reflected __verse_0x3F951986_LightFunctionFadeDistance).", "Native properties"),
                Num("lightFunctionDisabledBrightness", 0, "Native UE6 double property 'lightFunctionDisabledBrightness' (reflected __verse_0x1FF6CEF0_LightFunctionDisabledBrightness).", "Native properties"),
                Str("iES Profile Texture", "", "Native UE6 TOptional property 'iES Profile Texture' (reflected __verse_0x44A5EF94_IESProfileTexture).", "Native properties", 256),
                Bool("use IES Intensity", false, "Native UE6 bool property 'use IES Intensity' (reflected __verse_0x0927903E_UseIESIntensity).", "Native properties"),
                Num("iES Intensity Scale", 0, "Native UE6 double property 'iES Intensity Scale' (reflected __verse_0x7DA1B5A8_IESIntensityScale).", "Native properties"),
                Bool("useTemperature", false, "Native UE6 bool property 'useTemperature' (reflected __verse_0xA11033FE_UseTemperature).", "Native properties"),
                Num("temperature", 0, "Native UE6 double property 'temperature' (reflected __verse_0x179C82DE_Temperature).", "Native properties"),
            ]),
        Native(
            "mesh_component", "Mesh (UE6)", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.mesh_component",
            "mesh_component native Entity Framework component.",
            [
                Str("mesh", "", "Native UE6 Assets_mesh* property 'mesh' (reflected __verse_0x71AD33A7_Mesh).", "Native properties", 256),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("collidable", false, "Native UE6 bool property 'collidable' (reflected __verse_0xE8AE5967_CollidableInternal).", "Native properties"),
                Bool("queryable", false, "Native UE6 bool property 'queryable' (reflected __verse_0x4229F11F_QueryableInternal).", "Native properties"),
                Bool("visible", false, "Native UE6 bool property 'visible' (reflected __verse_0x59E31E67_VisibleInternal).", "Native properties"),
                Bool("canAffectNavigation", false, "Native UE6 bool property 'canAffectNavigation' (reflected __verse_0xF7F2B9AC_CanAffectNavigationInternal).", "Native properties"),
                Bool("hiddenInGame", false, "Native UE6 bool property 'hiddenInGame' (reflected __verse_0x16AC22AA_HiddenInGame).", "Native properties"),
                Bool("castShadow", false, "Native UE6 bool property 'castShadow' (reflected __verse_0xE5B7BB34_CastShadow).", "Native properties"),
                Bool("castShadowAsTwoSided", false, "Native UE6 bool property 'castShadowAsTwoSided' (reflected __verse_0xD5143B2B_CastShadowAsTwoSided).", "Native properties"),
                Bool("castHiddenShadow", false, "Native UE6 bool property 'castHiddenShadow' (reflected __verse_0x202A01F4_CastHiddenShadow).", "Native properties"),
                Bool("affectDynamicIndirectLighting", false, "Native UE6 bool property 'affectDynamicIndirectLighting' (reflected __verse_0xA63B25CB_AffectDynamicIndirectLighting).", "Native properties"),
                Bool("affectIndirectLightingWhileHidden", false, "Native UE6 bool property 'affectIndirectLightingWhileHidden' (reflected __verse_0x39A5D6B4_AffectIndirectLightingWhileHidden).", "Native properties"),
                Bool("receivesDecals", false, "Native UE6 bool property 'receivesDecals' (reflected __verse_0x97BC42AD_ReceivesDecals).", "Native properties"),
                Bool("renderCustomDepth", false, "Native UE6 bool property 'renderCustomDepth' (reflected __verse_0x32331CB5_RenderCustomDepth).", "Native properties"),
                Num("customDepthStencilValue", 0, "Native UE6 int64 property 'customDepthStencilValue' (reflected __verse_0x50BB1CDF_CustomDepthStencilValue).", "Native properties"),
                Num("translucencySortPriority", 0, "Native UE6 int64 property 'translucencySortPriority' (reflected __verse_0x4B224EC0_TranslucencySortPriority).", "Native properties"),
                Bool("neverDistanceCull", false, "Native UE6 bool property 'neverDistanceCull' (reflected __verse_0xD810755E_NeverDistanceCull).", "Native properties"),
                Num("maxDrawDistance", 0, "Native UE6 double property 'maxDrawDistance' (reflected __verse_0xF8AA5969_MaxDrawDistance).", "Native properties"),
                Bool("castFarShadow", false, "Native UE6 bool property 'castFarShadow' (reflected __verse_0x4C0B96AF_CastFarShadow).", "Native properties"),
                Bool("castInsetShadow", false, "Native UE6 bool property 'castInsetShadow' (reflected __verse_0x14919D38_CastInsetShadow).", "Native properties"),
                Bool("castContactShadow", false, "Native UE6 bool property 'castContactShadow' (reflected __verse_0x3891593A_CastContactShadow).", "Native properties"),
                Bool("affectedByLightingChannel0", false, "Native UE6 bool property 'affectedByLightingChannel0' (reflected __verse_0xC19C684D_AffectedByLightingChannel0).", "Native properties"),
                Bool("affectedByLightingChannel1", false, "Native UE6 bool property 'affectedByLightingChannel1' (reflected __verse_0xA4FBD4F5_AffectedByLightingChannel1).", "Native properties"),
                Bool("affectedByLightingChannel2", false, "Native UE6 bool property 'affectedByLightingChannel2' (reflected __verse_0x4A5461E7_AffectedByLightingChannel2).", "Native properties"),
                Bool("visibleInReflections", false, "Native UE6 bool property 'visibleInReflections' (reflected __verse_0x49E7EB2A_VisibleInReflections).", "Native properties"),
                Bool("visibleInRayTracing", false, "Native UE6 bool property 'visibleInRayTracing' (reflected __verse_0x30418B3B_VisibleInRayTracing).", "Native properties"),
                Bool("evaluateWorldPositionOffset", false, "Native UE6 bool property 'evaluateWorldPositionOffset' (reflected __verse_0xFBD254B1_EvaluateWorldPositionOffset).", "Native properties"),
                Num("worldPositionOffsetDisableDistance", 0, "Native UE6 int64 property 'worldPositionOffsetDisableDistance' (reflected __verse_0x133FC860_WorldPositionOffsetDisableDistanceInternal).", "Native properties"),
                Str("detailMode", "", "Native UE6 detail_mode property 'detailMode' (reflected __verse_0x5FC3EDF0_DetailMode).", "Native properties", 256),
                Str("cachedLocalBounds", "", "Native UE6 Fbounded_box property 'cachedLocalBounds' (reflected __verse_0x2A240A4D_CachedLocalBounds).", "Native properties", 256),
            ]),
        Native(
            "RenderSettings_post_fx_settings_component", "Post Process Settings", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.RenderSettings_post_fx_settings_component",
            "RenderSettings_post_fx_settings_component native Entity Framework component.",
            [
                Bool("is Enabled", false, "Native UE6 bool property 'is Enabled' (reflected __verse_0x41072F90__IsEnabled).", "Native properties"),
                Str("intensity", "", "Native UE6 TOptional property 'intensity' (reflected __verse_0xC38A901A__FilmGrainIntensity).", "Native properties", 256),
                Vector("scale", 0, 0, 0, "Native UE6 TOptional property 'scale' (reflected __verse_0xDA85A3B7__FilmGrainScale).", "Native properties"),
                Str("texture", "", "Native UE6 TOptional property 'texture' (reflected __verse_0x8FFD51C2__FilmGrainTexture).", "Native properties", 256),
                Str("enabled", "", "Native UE6 TOptional property 'enabled' (reflected __verse_0x321AF565__DepthOfFieldEnabled).", "Native properties", 256),
                Color("color", "#FFFFFFFF", "Native UE6 TOptional property 'color' (reflected __verse_0x1745B88E__VignetteColor).", "Native properties"),
                Str("sharpen Intensity", "", "Native UE6 TOptional property 'sharpen Intensity' (reflected __verse_0x87696A27__SharpenIntensity).", "Native properties", 256),
            ]),
        Native(
            "rect_light_component", "Rect Light", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.rect_light_component",
            "rect_light_component native Entity Framework component.",
            [
                Num("intensity", 0, "Native UE6 double property 'intensity' (reflected __verse_0x4E4E65F6__Intensity).", "Native properties"),
                Str("attenuationRadius", "", "Native UE6 TOptional property 'attenuationRadius' (reflected __verse_0x3835D83E__AttenuationRadius).", "Native properties", 256),
                Num("sourceWidth", 0, "Native UE6 double property 'sourceWidth' (reflected __verse_0xA895CFD1__SourceWidth).", "Native properties"),
                Num("sourceHeight", 0, "Native UE6 double property 'sourceHeight' (reflected __verse_0xAFBE2C36__SourceHeight).", "Native properties"),
                Num("barnDoorAngleDegrees", 0, "Native UE6 double property 'barnDoorAngleDegrees' (reflected __verse_0x838CC3CE__BarnDoorAngleDegrees).", "Native properties"),
                Num("barnDoorLength", 0, "Native UE6 double property 'barnDoorLength' (reflected __verse_0x191613DB__BarnDoorLength).", "Native properties"),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("castShadows", false, "Native UE6 bool property 'castShadows' (reflected __verse_0x00FBC2A9__CastShadows).", "Native properties"),
                Color("colorFilter", "#FFFFFFFF", "Native UE6 FColors_color property 'colorFilter' (reflected __verse_0xE32647C2__ColorFilter).", "Native properties"),
                Num("specularScale", 0, "Native UE6 double property 'specularScale' (reflected __verse_0x279B2B7B__SpecularScale).", "Native properties"),
                Num("diffuseScale", 0, "Native UE6 double property 'diffuseScale' (reflected __verse_0xCB390A97__DiffuseScale).", "Native properties"),
                Bool("enableLightingChannel0", false, "Native UE6 bool property 'enableLightingChannel0' (reflected __verse_0x1D90928B_EnableLightingChannel0).", "Native properties"),
                Bool("enableLightingChannel1", false, "Native UE6 bool property 'enableLightingChannel1' (reflected __verse_0x78F72E33_EnableLightingChannel1).", "Native properties"),
                Bool("enableLightingChannel2", false, "Native UE6 bool property 'enableLightingChannel2' (reflected __verse_0x96589B21_EnableLightingChannel2).", "Native properties"),
                Bool("affectGlobalIllumination", false, "Native UE6 bool property 'affectGlobalIllumination' (reflected __verse_0xF603D50E_AffectGlobalIllumination).", "Native properties"),
                Num("indirectLightingIntensity", 0, "Native UE6 double property 'indirectLightingIntensity' (reflected __verse_0x8B995E90_IndirectLightingIntensity).", "Native properties"),
                Num("volumetricScatteringIntensity", 0, "Native UE6 double property 'volumetricScatteringIntensity' (reflected __verse_0xB5806F9F_VolumetricScatteringIntensity).", "Native properties"),
                Bool("castVolumetricShadow", false, "Native UE6 bool property 'castVolumetricShadow' (reflected __verse_0x8E6057EF_CastVolumetricShadow).", "Native properties"),
                Bool("enableLightShaftBloom", false, "Native UE6 bool property 'enableLightShaftBloom' (reflected __verse_0x98FE1A2F_EnableLightShaftBloom).", "Native properties"),
                Num("bloomScale", 0, "Native UE6 double property 'bloomScale' (reflected __verse_0x7D23CF9D_BloomScale).", "Native properties"),
                Num("bloomThreshold", 0, "Native UE6 double property 'bloomThreshold' (reflected __verse_0xA933531F_BloomThreshold).", "Native properties"),
                Num("bloomMaxBrightness", 0, "Native UE6 double property 'bloomMaxBrightness' (reflected __verse_0xEB74F9DB_BloomMaxBrightness).", "Native properties"),
                Color("bloomTint", "#FFFFFFFF", "Native UE6 FColors_color property 'bloomTint' (reflected __verse_0x91810B0D_BloomTint).", "Native properties"),
                Str("lightFunctionMaterial", "", "Native UE6 TOptional property 'lightFunctionMaterial' (reflected __verse_0xE3938718_LightFunctionMaterial).", "Native properties", 256),
                Vector("lightFunctionScale", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'lightFunctionScale' (reflected __verse_0x277113B9_LightFunctionScale).", "Native properties"),
                Num("lightFunctionFadeDistance", 0, "Native UE6 double property 'lightFunctionFadeDistance' (reflected __verse_0x3F951986_LightFunctionFadeDistance).", "Native properties"),
                Num("lightFunctionDisabledBrightness", 0, "Native UE6 double property 'lightFunctionDisabledBrightness' (reflected __verse_0x1FF6CEF0_LightFunctionDisabledBrightness).", "Native properties"),
                Str("iES Profile Texture", "", "Native UE6 TOptional property 'iES Profile Texture' (reflected __verse_0x44A5EF94_IESProfileTexture).", "Native properties", 256),
                Bool("use IES Intensity", false, "Native UE6 bool property 'use IES Intensity' (reflected __verse_0x0927903E_UseIESIntensity).", "Native properties"),
                Num("iES Intensity Scale", 0, "Native UE6 double property 'iES Intensity Scale' (reflected __verse_0x7DA1B5A8_IESIntensityScale).", "Native properties"),
                Bool("useTemperature", false, "Native UE6 bool property 'useTemperature' (reflected __verse_0xA11033FE_UseTemperature).", "Native properties"),
                Num("temperature", 0, "Native UE6 double property 'temperature' (reflected __verse_0x179C82DE_Temperature).", "Native properties"),
            ]),
        Native(
            "RenderSettings_render_settings_volume_component", "Render Settings Volume", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.RenderSettings_render_settings_volume_component",
            "RenderSettings_render_settings_volume_component native Entity Framework component.",
            [
                Bool("is Enabled", false, "Native UE6 bool property 'is Enabled' (reflected __verse_0x41072F90__IsEnabled).", "Native properties"),
                Num("priority", 0, "Native UE6 FVerseRational property 'priority' (reflected __verse_0x8EB061B4__Priority).", "Native properties"),
                Num("blend Radius", 0, "Native UE6 double property 'blend Radius' (reflected __verse_0x45032F66__BlendRadius).", "Native properties"),
                Num("blend Weight", 0, "Native UE6 double property 'blend Weight' (reflected __verse_0x609EF35A__BlendWeight).", "Native properties"),
            ]),
        Native(
            "sphere_light_component", "Sphere Light", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.sphere_light_component",
            "sphere_light_component native Entity Framework component.",
            [
                Num("intensity", 0, "Native UE6 double property 'intensity' (reflected __verse_0x4E4E65F6__Intensity).", "Native properties"),
                Str("attenuationRadius", "", "Native UE6 TOptional property 'attenuationRadius' (reflected __verse_0x3835D83E__AttenuationRadius).", "Native properties", 256),
                Num("sourceRadius", 0, "Native UE6 double property 'sourceRadius' (reflected __verse_0x7E578E96__SourceRadius).", "Native properties"),
                Bool("useInverseSquaredFalloff", false, "Native UE6 bool property 'useInverseSquaredFalloff' (reflected __verse_0x0F962885_UseInverseSquaredFalloff).", "Native properties"),
                Num("lightFalloffExponent", 0, "Native UE6 double property 'lightFalloffExponent' (reflected __verse_0x2999BD8A_LightFalloffExponent).", "Native properties"),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("castShadows", false, "Native UE6 bool property 'castShadows' (reflected __verse_0x00FBC2A9__CastShadows).", "Native properties"),
                Color("colorFilter", "#FFFFFFFF", "Native UE6 FColors_color property 'colorFilter' (reflected __verse_0xE32647C2__ColorFilter).", "Native properties"),
                Num("specularScale", 0, "Native UE6 double property 'specularScale' (reflected __verse_0x279B2B7B__SpecularScale).", "Native properties"),
                Num("diffuseScale", 0, "Native UE6 double property 'diffuseScale' (reflected __verse_0xCB390A97__DiffuseScale).", "Native properties"),
                Bool("enableLightingChannel0", false, "Native UE6 bool property 'enableLightingChannel0' (reflected __verse_0x1D90928B_EnableLightingChannel0).", "Native properties"),
                Bool("enableLightingChannel1", false, "Native UE6 bool property 'enableLightingChannel1' (reflected __verse_0x78F72E33_EnableLightingChannel1).", "Native properties"),
                Bool("enableLightingChannel2", false, "Native UE6 bool property 'enableLightingChannel2' (reflected __verse_0x96589B21_EnableLightingChannel2).", "Native properties"),
                Bool("affectGlobalIllumination", false, "Native UE6 bool property 'affectGlobalIllumination' (reflected __verse_0xF603D50E_AffectGlobalIllumination).", "Native properties"),
                Num("indirectLightingIntensity", 0, "Native UE6 double property 'indirectLightingIntensity' (reflected __verse_0x8B995E90_IndirectLightingIntensity).", "Native properties"),
                Num("volumetricScatteringIntensity", 0, "Native UE6 double property 'volumetricScatteringIntensity' (reflected __verse_0xB5806F9F_VolumetricScatteringIntensity).", "Native properties"),
                Bool("castVolumetricShadow", false, "Native UE6 bool property 'castVolumetricShadow' (reflected __verse_0x8E6057EF_CastVolumetricShadow).", "Native properties"),
                Bool("enableLightShaftBloom", false, "Native UE6 bool property 'enableLightShaftBloom' (reflected __verse_0x98FE1A2F_EnableLightShaftBloom).", "Native properties"),
                Num("bloomScale", 0, "Native UE6 double property 'bloomScale' (reflected __verse_0x7D23CF9D_BloomScale).", "Native properties"),
                Num("bloomThreshold", 0, "Native UE6 double property 'bloomThreshold' (reflected __verse_0xA933531F_BloomThreshold).", "Native properties"),
                Num("bloomMaxBrightness", 0, "Native UE6 double property 'bloomMaxBrightness' (reflected __verse_0xEB74F9DB_BloomMaxBrightness).", "Native properties"),
                Color("bloomTint", "#FFFFFFFF", "Native UE6 FColors_color property 'bloomTint' (reflected __verse_0x91810B0D_BloomTint).", "Native properties"),
                Str("lightFunctionMaterial", "", "Native UE6 TOptional property 'lightFunctionMaterial' (reflected __verse_0xE3938718_LightFunctionMaterial).", "Native properties", 256),
                Vector("lightFunctionScale", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'lightFunctionScale' (reflected __verse_0x277113B9_LightFunctionScale).", "Native properties"),
                Num("lightFunctionFadeDistance", 0, "Native UE6 double property 'lightFunctionFadeDistance' (reflected __verse_0x3F951986_LightFunctionFadeDistance).", "Native properties"),
                Num("lightFunctionDisabledBrightness", 0, "Native UE6 double property 'lightFunctionDisabledBrightness' (reflected __verse_0x1FF6CEF0_LightFunctionDisabledBrightness).", "Native properties"),
                Str("iES Profile Texture", "", "Native UE6 TOptional property 'iES Profile Texture' (reflected __verse_0x44A5EF94_IESProfileTexture).", "Native properties", 256),
                Bool("use IES Intensity", false, "Native UE6 bool property 'use IES Intensity' (reflected __verse_0x0927903E_UseIESIntensity).", "Native properties"),
                Num("iES Intensity Scale", 0, "Native UE6 double property 'iES Intensity Scale' (reflected __verse_0x7DA1B5A8_IESIntensityScale).", "Native properties"),
                Bool("useTemperature", false, "Native UE6 bool property 'useTemperature' (reflected __verse_0xA11033FE_UseTemperature).", "Native properties"),
                Num("temperature", 0, "Native UE6 double property 'temperature' (reflected __verse_0x179C82DE_Temperature).", "Native properties"),
            ]),
        Native(
            "spot_light_component", "Spot Light", "rendering", "box", "/EntityFramework/_Verse/VNI/Component.spot_light_component",
            "spot_light_component native Entity Framework component.",
            [
                Num("intensity", 0, "Native UE6 double property 'intensity' (reflected __verse_0x4E4E65F6__Intensity).", "Native properties"),
                Str("attenuationRadius", "", "Native UE6 TOptional property 'attenuationRadius' (reflected __verse_0x3835D83E__AttenuationRadius).", "Native properties", 256),
                Num("sourceRadius", 0, "Native UE6 double property 'sourceRadius' (reflected __verse_0x7E578E96__SourceRadius).", "Native properties"),
                Num("innerConeAngleDegrees", 0, "Native UE6 double property 'innerConeAngleDegrees' (reflected __verse_0x64C9A4CA__InnerConeAngleDegrees).", "Native properties"),
                Num("outerConeAngleDegrees", 0, "Native UE6 double property 'outerConeAngleDegrees' (reflected __verse_0xE72451F6__OuterConeAngleDegrees).", "Native properties"),
                Bool("useInverseSquaredFalloff", false, "Native UE6 bool property 'useInverseSquaredFalloff' (reflected __verse_0x0F962885_UseInverseSquaredFalloff).", "Native properties"),
                Num("lightFalloffExponent", 0, "Native UE6 double property 'lightFalloffExponent' (reflected __verse_0x2999BD8A_LightFalloffExponent).", "Native properties"),
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("castShadows", false, "Native UE6 bool property 'castShadows' (reflected __verse_0x00FBC2A9__CastShadows).", "Native properties"),
                Color("colorFilter", "#FFFFFFFF", "Native UE6 FColors_color property 'colorFilter' (reflected __verse_0xE32647C2__ColorFilter).", "Native properties"),
                Num("specularScale", 0, "Native UE6 double property 'specularScale' (reflected __verse_0x279B2B7B__SpecularScale).", "Native properties"),
                Num("diffuseScale", 0, "Native UE6 double property 'diffuseScale' (reflected __verse_0xCB390A97__DiffuseScale).", "Native properties"),
                Bool("enableLightingChannel0", false, "Native UE6 bool property 'enableLightingChannel0' (reflected __verse_0x1D90928B_EnableLightingChannel0).", "Native properties"),
                Bool("enableLightingChannel1", false, "Native UE6 bool property 'enableLightingChannel1' (reflected __verse_0x78F72E33_EnableLightingChannel1).", "Native properties"),
                Bool("enableLightingChannel2", false, "Native UE6 bool property 'enableLightingChannel2' (reflected __verse_0x96589B21_EnableLightingChannel2).", "Native properties"),
                Bool("affectGlobalIllumination", false, "Native UE6 bool property 'affectGlobalIllumination' (reflected __verse_0xF603D50E_AffectGlobalIllumination).", "Native properties"),
                Num("indirectLightingIntensity", 0, "Native UE6 double property 'indirectLightingIntensity' (reflected __verse_0x8B995E90_IndirectLightingIntensity).", "Native properties"),
                Num("volumetricScatteringIntensity", 0, "Native UE6 double property 'volumetricScatteringIntensity' (reflected __verse_0xB5806F9F_VolumetricScatteringIntensity).", "Native properties"),
                Bool("castVolumetricShadow", false, "Native UE6 bool property 'castVolumetricShadow' (reflected __verse_0x8E6057EF_CastVolumetricShadow).", "Native properties"),
                Bool("enableLightShaftBloom", false, "Native UE6 bool property 'enableLightShaftBloom' (reflected __verse_0x98FE1A2F_EnableLightShaftBloom).", "Native properties"),
                Num("bloomScale", 0, "Native UE6 double property 'bloomScale' (reflected __verse_0x7D23CF9D_BloomScale).", "Native properties"),
                Num("bloomThreshold", 0, "Native UE6 double property 'bloomThreshold' (reflected __verse_0xA933531F_BloomThreshold).", "Native properties"),
                Num("bloomMaxBrightness", 0, "Native UE6 double property 'bloomMaxBrightness' (reflected __verse_0xEB74F9DB_BloomMaxBrightness).", "Native properties"),
                Color("bloomTint", "#FFFFFFFF", "Native UE6 FColors_color property 'bloomTint' (reflected __verse_0x91810B0D_BloomTint).", "Native properties"),
                Str("lightFunctionMaterial", "", "Native UE6 TOptional property 'lightFunctionMaterial' (reflected __verse_0xE3938718_LightFunctionMaterial).", "Native properties", 256),
                Vector("lightFunctionScale", 0, 0, 0, "Native UE6 FSpatialMath_vector3 property 'lightFunctionScale' (reflected __verse_0x277113B9_LightFunctionScale).", "Native properties"),
                Num("lightFunctionFadeDistance", 0, "Native UE6 double property 'lightFunctionFadeDistance' (reflected __verse_0x3F951986_LightFunctionFadeDistance).", "Native properties"),
                Num("lightFunctionDisabledBrightness", 0, "Native UE6 double property 'lightFunctionDisabledBrightness' (reflected __verse_0x1FF6CEF0_LightFunctionDisabledBrightness).", "Native properties"),
                Str("iES Profile Texture", "", "Native UE6 TOptional property 'iES Profile Texture' (reflected __verse_0x44A5EF94_IESProfileTexture).", "Native properties", 256),
                Bool("use IES Intensity", false, "Native UE6 bool property 'use IES Intensity' (reflected __verse_0x0927903E_UseIESIntensity).", "Native properties"),
                Num("iES Intensity Scale", 0, "Native UE6 double property 'iES Intensity Scale' (reflected __verse_0x7DA1B5A8_IESIntensityScale).", "Native properties"),
                Bool("useTemperature", false, "Native UE6 bool property 'useTemperature' (reflected __verse_0xA11033FE_UseTemperature).", "Native properties"),
                Num("temperature", 0, "Native UE6 double property 'temperature' (reflected __verse_0x179C82DE_Temperature).", "Native properties"),
            ]),
        Native(
            "presentation_component", "Presentation", "ui", "ui", "/EntityFramework/_Verse/VNI/Component.presentation_component",
            "presentation_component native Entity Framework component.",
            [
                Str("presentableTo", "", "Native UE6 TArray property 'presentableTo' (reflected __verse_0x8388122E_PresentableTo).", "Native properties", 256),
            ]),
        Native(
            "text_display_component", "Text Display", "ui", "ui", "/EntityFramework/_Verse/VNI/Component.text_display_component",
            "text_display_component native Entity Framework component.",
            [
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Str("message", "", "Native UE6 Verse_message* property 'message' (reflected __verse_0x72B10F24_Message).", "Native properties", 256),
                Color("color", "#FFFFFFFF", "Native UE6 FColors_color property 'color' (reflected __verse_0x65678AC7_Color).", "Native properties"),
                Num("visibleDistance", 0, "Native UE6 Ffloat_range property 'visibleDistance' (reflected __verse_0x515E2844_VisibleDistance).", "Native properties"),
                Num("fadeInTime", 0, "Native UE6 double property 'fadeInTime' (reflected __verse_0xE725FDA9_FadeInTime).", "Native properties"),
                Num("fadeOutTime", 0, "Native UE6 double property 'fadeOutTime' (reflected __verse_0x85320394_FadeOutTime).", "Native properties"),
            ]),
        Native(
            "data_layer_runtime_component", "Data Layer Runtime", "utilities", "settings", "/EntityFramework/_Verse/VNI/EntityDataLayers.data_layer_runtime_component",
            "data_layer_runtime_component native Entity Framework component.",
            [
            ]),
        Native(
            "map_ready_component", "Map Ready", "utilities", "settings", "/EntityFramework/_Verse/VNI/Component.map_ready_component",
            "map_ready_component native Entity Framework component.",
            [
                Str("mapReadyEvent", "", "Native UE6 Restricted_sticky_event* property 'mapReadyEvent' (reflected __verse_0xC2DAAF85_MapReadyEvent).", "Native properties", 256),
                Str("actorsReady", "", "Native UE6 Restricted_sticky_event* property 'actorsReady' (reflected __verse_0x86BF80A8_ActorsReady).", "Native properties", 256),
                Num("numAwaits", 0, "Native UE6 int64 property 'numAwaits' (reflected __verse_0x25DBDF99_NumAwaits).", "Native properties"),
            ]),
        Native(
            "streaming_component", "Streaming", "utilities", "settings", "/EntityFramework/_Verse/VNI/EntityStreaming.streaming_component",
            "streaming_component native Entity Framework component.",
            [
                Str("entityStreamingPolicy", "", "Native UE6 TOptional property 'entityStreamingPolicy' (reflected __verse_0x7B56FFA0_EntityStreamingPolicy).", "Native properties", 256),
                Str("childrenStreamingPolicy", "", "Native UE6 TOptional property 'childrenStreamingPolicy' (reflected __verse_0xCEE6E963_ChildrenStreamingPolicy).", "Native properties", 256),
                Str("streamingDistance", "", "Native UE6 TOptional property 'streamingDistance' (reflected __verse_0x275A2EBB_StreamingDistance).", "Native properties", 256),
                Str("filters", "", "Native UE6 TArray property 'filters' (reflected __verse_0x5ED3FAB3_Filters).", "Native properties", 256),
            ]),
        Native(
            "Vehicles_vehicle_component", "Vehicle Body (UE6)", "vehicle", "train", "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_vehicle_component",
            "Vehicles_vehicle_component native Entity Framework component.",
            [
            ]),
        Native(
            "Vehicles_driving_vehicle_component", "Vehicle Drive (UE6)", "vehicle", "train", "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_driving_vehicle_component",
            "Vehicles_driving_vehicle_component native Entity Framework component.",
            [
            ]),
        Native(
            "Vehicles_vehicle_suspension_component", "Vehicle Suspension (UE6)", "vehicle", "train", "/EntityFramework/_Verse/VNI/Vehicle.Vehicles_vehicle_suspension_component",
            "Vehicles_vehicle_suspension_component native Entity Framework component.",
            [
            ]),
        Native(
            "particle_system_component", "Particle System", "vfx", "sparkles", "/EntityFramework/_Verse/VNI/Component.particle_system_component",
            "particle_system_component native Entity Framework component.",
            [
                Bool("enabled", false, "Native UE6 bool property 'enabled' (reflected __verse_0x5CDFC2A5_Enabled).", "Native properties"),
                Bool("autoPlay", false, "Native UE6 bool property 'autoPlay' (reflected __verse_0xB514C3A8_AutoPlay).", "Native properties"),
                Bool("autoPlayInEditor", false, "Native UE6 bool property 'autoPlayInEditor' (reflected __verse_0xC94AC3E9_AutoPlayInEditor).", "Native properties"),
                Str("particleSystem", "", "Native UE6 Assets_particle_system* property 'particleSystem' (reflected __verse_0x1CB585BF_ParticleSystem).", "Native properties", 256),
                Bool("tickPostPhysicsInternal", false, "Native UE6 bool property 'tickPostPhysicsInternal' (reflected __verse_0xDA1FE107_TickPostPhysicsInternal).", "Native properties"),
                Bool("playingInternal", false, "Native UE6 bool property 'playingInternal' (reflected __verse_0xAD749ACB_PlayingInternal).", "Native properties"),
                Num("startCountInternal", 0, "Native UE6 int64 property 'startCountInternal' (reflected __verse_0x94391B42_StartCountInternal).", "Native properties"),
                Bool("loopsInternal", false, "Native UE6 bool property 'loopsInternal' (reflected __verse_0x24939945_LoopsInternal).", "Native properties"),
            ]),
    ];

    private static SceneGraphComponentDefinition Native(string nativeClass, string displayName, string category, string icon,
        string nativePath, string summary, SceneGraphPropertyDefinition[] properties) =>
        new("unreal-ue6." + nativeClass, displayName, category, "6.0.0", summary,
            "Native Epic Unreal Engine 6 component '" + nativeClass + "'. Properties were reflected from a live UE6 editor Scene Graph descriptor on 24 December 2026. Property values are read and written through the UE6 editor bridge (SceneGraphEditorSubsystem) and obeyed by the real engine; methods and events are defined by the engine's native Verse API. The 9to1 provider keeps this entry aligned with the pinned engine revision and replaces it cleanly when the upstream API changes.",
            SceneGraphSourceKind.Native, ProviderId, nativePath, properties, [], [], [],
            [SceneGraphExecutionEnvironment.UnrealEngine6, SceneGraphExecutionEnvironment.Editor, SceneGraphExecutionEnvironment.Runtime],
            [new SceneGraphLanguageBinding(SceneGraphLanguage.Verse, true, false, true, false, "Native Verse component implemented by Unreal Engine 6 Entity Framework; Verse is its engine language."),
             new SceneGraphLanguageBinding(SceneGraphLanguage.CSharp, false, false, false, false, "Configured through the 9to1 UE6 bridge; no direct 9to1 C# runtime binding is claimed."),
             new SceneGraphLanguageBinding(SceneGraphLanguage.Cpp, false, false, false, false, "Native engine C++ implementation; Verse is the component-facing API."),
             new SceneGraphLanguageBinding(SceneGraphLanguage.Rust, false, false, false, false, "Source authoring only; no native Rust binding is claimed."),
             new SceneGraphLanguageBinding(SceneGraphLanguage.Python, false, false, false, false, "Editor automation reads and writes reflected properties through the UE6 bridge; property edits verified on capsule_mesh_component radius and enabled."),
             new SceneGraphLanguageBinding(SceneGraphLanguage.Visual, false, false, false, false, "Shared Automations Graph binding follows the UE6 native adapter.")],
            ["native", "epic", "unreal", "ue6", category], icon)
        {
            NativeMapping = nativePath,
            RequiredFeatureId = NativeFeatureId,
            Examples = ["Inspect and edit reflected native properties through the UE6 editor bridge; Scene Graph composition places this native component on an ordinary UE6 entity."]
        };
}
