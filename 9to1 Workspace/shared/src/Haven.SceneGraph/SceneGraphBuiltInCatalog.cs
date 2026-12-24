using System.Text.Json;
using static Haven.SceneGraph.SceneGraphDefinitionFactory;

namespace Haven.SceneGraph;

public static partial class SceneGraphBuiltInCatalog
{
    private const string MetasoundFeature = "9to1.feature.metasound";

    private static readonly Lazy<SceneGraphComponentDefinition[]> Definitions = new(BuildDefinitions);
    private static readonly Lazy<SceneGraphFeatureDefinition[]> FeatureList = new(BuildFeatures);

    public static IReadOnlyList<SceneGraphComponentDefinition> AllDefinitions => Definitions.Value;
    public static IReadOnlyList<SceneGraphFeatureDefinition> AllFeatures => FeatureList.Value;

    private static SceneGraphComponentDefinition[] BuildDefinitions() =>
    [
        .. CoreComponents,
        .. RenderingComponents,
        .. CharacterComponents,
        .. VehicleComponents,
        .. InventoryComponents,
        .. CombatComponents,
        .. PhysicsComponents,
        .. AiComponents,
        .. NavigationComponents,
        .. InputComponents,
        .. AnimationComponents,
        .. SoundComponents,
        .. VfxAndUiComponents,
        .. CameraAndNetworkComponents,
        .. UtilityComponents,
        .. EnvironmentComponents,
        .. SystemComponents
    ];

    private static SceneGraphFeatureDefinition[] BuildFeatures()
    {
        static string[] Ids(SceneGraphComponentDefinition[] components) => components.Select(component => component.Id).ToArray();
        return
        [
            Feature(CoreFeature, "Core", "Foundations", "Transform and tag capabilities shared by every entity.", "layers",
                Ids(CoreComponents), defaultEnabled: true, tags: ["core", "transform", "tags"],
                examples: ["Blank entity", "Entity Prefab"]),
            Feature(RenderingFeature, "Rendering", "Rendering", "Mesh rendering and configurable lights mapped to native engine rendering.", "box",
                Ids(RenderingComponents), defaultEnabled: true, tags: ["render", "mesh", "light"]),
            Feature(CharacterFeature, "Character Movement", "Gameplay", "Reusable ground and air character movement.", "route",
                Ids(CharacterComponents), defaultEnabled: true, tags: ["character", "movement"]),
            Feature(VehicleFeature, "Vehicle", "Gameplay", "Modular vehicle body, wheels, suspension, drive, drift, window and jump capabilities.", "arrow-up-right",
                Ids(VehicleComponents), defaultEnabled: true, requiredPlugins: [VehiclesPlugin], dependencies: [Requires(CoreFeature)],
                tags: ["vehicle", "driving"], examples: ["Vehicle template composed from independent vehicle capabilities"]),
            Feature(InventoryFeature, "Inventory", "Gameplay", "Inventory containers, item metadata, stacks, pickups and equipment slots.", "box",
                Ids(InventoryComponents), defaultEnabled: true, tags: ["inventory", "item", "pickup", "equipment"]),
            Feature(CombatFeature, "Combat", "Gameplay", "Hitscan, projectile, pellet and melee weapons, health, shields and damage routing.", "target",
                Ids(CombatComponents), defaultEnabled: true, dependencies: [Optional(InventoryFeature)],
                tags: ["weapon", "health", "damage", "combat"], examples: ["Ranged Weapon (Hitscan)", "Melee Weapon"]),
            Feature(PhysicsFeature, "Physics", "Simulation", "Rigid bodies and colliders mapped to native simulated physics.", "cpu",
                Ids(PhysicsComponents), defaultEnabled: true, tags: ["physics", "collision", "rigidbody"]),
            Feature(AiFeature, "Artificial Intelligence & Navigation", "Gameplay", "AI state control, perception and navigation agents.", "assistant-bot",
                Ids([.. AiComponents, .. NavigationComponents]), defaultEnabled: true, tags: ["ai", "navigation", "npc"]),
            Feature(InputFeature, "Input", "Input", "Input actions and input configuration as Scene Graph components backed by native input.", "gamepad",
                Ids(InputComponents), defaultEnabled: true, requiredPlugins: [EnhancedInputPlugin], tags: ["input", "action", "binding"]),
            Feature(AnimationFeature, "Animation", "Rendering", "Cue-driven animation playback and animation graph parameters.", "play",
                Ids(AnimationComponents), defaultEnabled: true, tags: ["animation", "cue", "graph"]),
            Feature(SoundFeature, "Sound", "Audio", "Cue-driven sound playback shared across weapons, characters, vehicles and environment.", "volume",
                Ids([.. SoundComponents.Where(component => component.Id != "9to1.sound.pgc-audio")]), defaultEnabled: true, tags: ["sound", "audio", "cue"]),
            Feature(VfxFeature, "Visual Effects", "Rendering", "Niagara-backed cue-driven visual effects.", "sparkles",
                Ids(VfxAndUiComponents.Where(component => component.Id == "9to1.vfx.player").ToArray()), defaultEnabled: true,
                requiredPlugins: [NiagaraPlugin], tags: ["vfx", "niagara", "effects"]),
            Feature(UiFeature, "User Interface", "Interface", "HUD reticles and CUI UI element bindings for Game entities.", "ui",
                Ids(VfxAndUiComponents.Where(component => component.Id.StartsWith("9to1.ui.", StringComparison.Ordinal)).ToArray()), defaultEnabled: true,
                dependencies: [Requires(CoreFeature)], tags: ["ui", "cui", "hud", "reticle"]),
            Feature(CameraFeature, "Camera", "Rendering", "Configurable camera lens, zoom, recoil response and shake.", "vision",
                Ids(CameraAndNetworkComponents.Where(component => component.Id.StartsWith("9to1.camera.", StringComparison.Ordinal)).ToArray()), defaultEnabled: true,
                tags: ["camera", "zoom", "shake"]),
            Feature(NetworkingFeature, "Networking", "Networking", "Replication and authority metadata mapped to native replication where available.", "devices-network",
                Ids(CameraAndNetworkComponents.Where(component => component.Id.StartsWith("9to1.networking.", StringComparison.Ordinal)).ToArray()), defaultEnabled: true,
                tags: ["network", "replication", "ownership"]),
            Feature(UtilitiesFeature, "Utilities", "Gameplay", "Spawners, trigger zones, timers, barriers, teleporters and sequence playback.", "sparkles",
                Ids(UtilityComponents), defaultEnabled: true, tags: ["utility", "spawner", "trigger", "timer"]),
            Feature(EnvironmentFeature, "Environment", "Simulation", "Environmental zones such as wind that act on physics bodies.", "compass",
                Ids(EnvironmentComponents), defaultEnabled: true, tags: ["environment", "wind", "zone"]),
            Feature(GameplaySystemsFeature, "Gameplay Systems", "Gameplay", "Match lifecycle, scoring and objectives.", "dashboard",
                Ids(SystemComponents), defaultEnabled: true, tags: ["match", "score", "objective"]),
            Feature(MetasoundFeature, "PGC Audio (MetaSound)", "Audio", "Procedural MetaSound playback and parameter control.", "wave",
                ["9to1.sound.pgc-audio"], defaultEnabled: false, requiredPlugins: [MetasoundPlugin],
                dependencies: [Requires(SoundFeature)],
                tags: ["metasound", "procedural", "audio", "pgc"],
                examples: ["Enable this feature to expose PGC_Audio in the Sound category."],
                nativeFeatureName: "MetasoundExperimental")
        ];
    }

    /// <summary>Creates a registry seeded with the canonical built-in provider. Engine
    /// providers register additional native definitions into the same registry.</summary>
    public static SceneGraphComponentRegistry CreateRegistry(bool includeHidden = false)
    {
        var registry = new SceneGraphComponentRegistry();
        registry.RegisterProvider(SceneGraphBuiltInProvider.Info);
        foreach (var definition in AllDefinitions)
        {
            if (!includeHidden && definition.Hidden) continue;
            registry.Register(definition);
        }
        foreach (var feature in AllFeatures)
        {
            if (!includeHidden && feature.Hidden) continue;
            registry.Register(feature);
        }
        return registry;
    }

    public static IReadOnlyList<string> DefaultEnabledFeatureIds() => AllFeatures.Where(feature => feature.DefaultEnabled && !feature.Hidden).Select(feature => feature.Id).ToArray();

    public static IReadOnlySet<string> ProvidedComponentIds(IEnumerable<string> enabledFeatureIds, ISceneGraphComponentRegistry registry)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var featureId in enabledFeatureIds)
        {
            var feature = registry.FindFeature(featureId);
            if (feature is null || feature.Hidden) continue;
            foreach (var componentId in feature.ProvidedComponents) ids.Add(componentId);
        }
        return ids;
    }
}

/// <summary>Scene Graph authoring templates shared by Build and Games. Templates are
/// conveniences built from ordinary registered components and event bindings; there is
/// no special template entity type, hidden classification or parallel implementation.
/// Fort Character remains hidden until Epic exposes the required APIs.</summary>
public static class SceneGraphBuiltInTemplates
{
    public const string MainCategory = "Main";
    public const string SystemsCategory = "Systems";
    public const string InventoryCategory = "Inventory";
    public const string UtilitiesCategory = "Utilities";

    public static IReadOnlyList<string> CategoryOrder { get; } = [MainCategory, SystemsCategory, InventoryCategory, UtilitiesCategory];

    private static readonly JsonElement TrueLiteral = SceneGraphDefinitionFactory.Json(true);
    private static readonly JsonElement FalseLiteral = SceneGraphDefinitionFactory.Json(false);

    private static readonly Lazy<IReadOnlyList<SceneGraphTemplateDefinition>> AllLazy = new(Build);
    public static IReadOnlyList<SceneGraphTemplateDefinition> All => AllLazy.Value;

    public static IReadOnlyList<SceneGraphTemplateDefinition> Visible(bool includeHidden = false) =>
        All.Where(template => includeHidden || !template.Hidden).ToArray();

    public static SceneGraphTemplateDefinition? Find(string id) =>
        All.FirstOrDefault(template => string.Equals(template.Id, id, StringComparison.OrdinalIgnoreCase));

    private static SceneGraphBindingArgument Map(string parameter, string source) => new(parameter, source);
    private static SceneGraphBindingArgument Literal(string parameter, JsonElement literal) => new(parameter, "literal", literal.CloneElement());
    private static SceneGraphBindingArgument BoolLiteral(string parameter, bool value) => Literal(parameter, value ? TrueLiteral : FalseLiteral);
    private static SceneGraphBindingArgument TextLiteral(string parameter, string value) => Literal(parameter, SceneGraphDefinitionFactory.Json(value));
    private static SceneGraphBindingArgument NumberLiteral(string parameter, double value) => Literal(parameter, SceneGraphDefinitionFactory.Json(value));

    private static readonly JsonElement DefaultWeaponCues = SceneGraphDefinitionFactory.Json(new object[]
    {
        new Dictionary<string, object?> { ["cueName"] = "Fire", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false },
        new Dictionary<string, object?> { ["cueName"] = "Reload", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false },
        new Dictionary<string, object?> { ["cueName"] = "Empty", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false }
    });

    private static readonly JsonElement DefaultAnimationCues = SceneGraphDefinitionFactory.Json(new object[]
    {
        new Dictionary<string, object?> { ["cueName"] = "Fire", ["animation"] = "", ["speed"] = 1.0, ["loop"] = false },
        new Dictionary<string, object?> { ["cueName"] = "Reload", ["animation"] = "", ["speed"] = 1.0, ["loop"] = false }
    });

    private static readonly JsonElement DefaultEffectCues = SceneGraphDefinitionFactory.Json(new object[]
    {
        new Dictionary<string, object?> { ["cueName"] = "MuzzleFlash", ["system"] = "", ["scale"] = 1.0, ["color"] = "#FFFFFFFF" },
        new Dictionary<string, object?> { ["cueName"] = "Impact", ["system"] = "", ["scale"] = 1.0, ["color"] = "#FFFFFFFF" }
    });

    private static readonly JsonElement RecoilPattern = SceneGraphDefinitionFactory.Json(new object[]
    {
        new Dictionary<string, object?> { ["x"] = 0.0, ["y"] = 0.35, ["z"] = 0.0 },
        new Dictionary<string, object?> { ["x"] = 0.1, ["y"] = 0.45, ["z"] = 0.0 }
    });

    private static Dictionary<string, JsonElement> Overrides(params (string Key, object? Value)[] values) =>
        values.ToDictionary(item => item.Key,
            item => item.Value is JsonElement element ? element.CloneElement() : SceneGraphDefinitionFactory.Json(item.Value),
            StringComparer.Ordinal);

    private static SceneGraphTemplateComponentSpec C(string id, string name, Dictionary<string, JsonElement>? overrides = null) =>
        new(id, name, overrides);

    private static SceneGraphTemplateBindingSpec B(string sourceComponent, string sourceEvent, string targetComponent,
        string targetMethod, params SceneGraphBindingArgument[] arguments) =>
        new(sourceComponent, sourceEvent, targetComponent, targetMethod, arguments);

    private static IReadOnlyList<SceneGraphTemplateDefinition> Build()
    {
        return
        [
            // ---------------- Main ----------------
            new("main.blank", "Blank", SceneGraphBuiltInTemplates.MainCategory,
                "A clean entity with a Transform you can position and extend with any components.",
                "add", ["entity", "blank", "empty"], [C("9to1.core.transform", "Transform")], [], false)
            { IllustrationKey = "template-blank", DefaultEntityName = "Entity", Version = 1 },

            new("main.object", "Object", SceneGraphBuiltInTemplates.MainCategory,
                "A renderable static object with a Transform and Mesh, ready for a model and material.",
                "box", ["entity", "object", "mesh", "prop"],
                [C("9to1.core.transform", "Transform"), C("9to1.rendering.mesh", "Mesh")], [], false)
            { IllustrationKey = "template-object", DefaultEntityName = "Object" },

            new("main.player", "Player", SceneGraphBuiltInTemplates.MainCategory,
                "A controllable player entity with character movement, camera, mesh and Jump input bound to Character_Movement.Jump.",
                "gamepad", ["entity", "player", "character", "input", "camera"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.character.movement", "Character_Movement"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.camera.camera", "Camera"),
                    C("9to1.input.action", "MoveInput", Overrides(("ActionName", "Move"), ("ValueType", "Axis2D"))),
                    C("9to1.input.action", "JumpInput", Overrides(("ActionName", "Jump"), ("ValueType", "Digital")))
                ],
                [
                    B("JumpInput", "OnPressed", "Character_Movement", "Jump")
                ], false)
            { IllustrationKey = "template-player", DefaultEntityName = "Player", RequiredFeatures = ["9to1.feature.character", "9to1.feature.camera", "9to1.feature.input"] },

            new("main.user-interface", "User Interface", SceneGraphBuiltInTemplates.MainCategory,
                "A HUD entity that binds a CUI resource into the scene with visibility and data context controls.",
                "ui", ["entity", "ui", "cui", "hud"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.ui.element", "UI_Element", Overrides(("UiResource", "ui/main.cui")))
                ], [], false)
            { IllustrationKey = "template-ui", DefaultEntityName = "HUD", RequiredFeatures = ["9to1.feature.ui"] },

            // ---------------- Systems ----------------
            new("systems.npc", "NPC", SceneGraphBuiltInTemplates.SystemsCategory,
                "A character NPC with movement, perception, AI targeting, navigation, health and damage routing wired together.",
                "assistant-bot", ["entity", "npc", "ai", "character"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.character.movement", "Character_Movement"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.ai.controller", "AI_Controller"),
                    C("9to1.ai.perception", "Perception"),
                    C("9to1.navigation.nav-agent", "NavAgent"),
                    C("9to1.combat.health", "Health"),
                    C("9to1.combat.damage-receiver", "Damage_Receiver")
                ],
                [
                    B("Perception", "OnDetected", "AI_Controller", "SetTarget", Map("entityId", "$payload.entityId"))
                ], false)
            { IllustrationKey = "template-npc", DefaultEntityName = "NPC", RequiredFeatures = ["9to1.feature.ai", "9to1.feature.combat", "9to1.feature.character"] },

            new("systems.creature", "Creature", SceneGraphBuiltInTemplates.SystemsCategory,
                "A physics-driven creature with mesh, collider, perception, AI, health, damage routing and animation.",
                "paw-print", ["entity", "creature", "ai", "physics"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.physics.body", "Physics_Body"),
                    C("9to1.physics.collider", "Collider"),
                    C("9to1.ai.controller", "AI_Controller"),
                    C("9to1.ai.perception", "Perception"),
                    C("9to1.animation.player", "Animation"),
                    C("9to1.combat.health", "Health"),
                    C("9to1.combat.damage-receiver", "Damage_Receiver")
                ],
                [
                    B("Perception", "OnDetected", "AI_Controller", "SetTarget", Map("entityId", "$payload.entityId"))
                ], false)
            { IllustrationKey = "template-creature", DefaultEntityName = "Creature", RequiredFeatures = ["9to1.feature.ai", "9to1.feature.physics", "9to1.feature.animation"] },

            new("systems.fort-character", "Fort Character", SceneGraphBuiltInTemplates.SystemsCategory,
                "Fort Character integration composed from the official Epic APIs once they are exposed by Unreal Engine 6.",
                "shield-check", ["entity", "fort character", "epic"],
                [], [], false)
            { IllustrationKey = "template-fort-character", Hidden = true, UnavailableCapability = "epic.fort-character",
              DefaultEntityName = "FortCharacter", RequiredFeatures = ["9to1.feature.fort-character"] },

            new("systems.physics-object", "Physics Object", SceneGraphBuiltInTemplates.SystemsCategory,
                "A simulated prop with mesh, rigid body and collider that responds to forces and collisions.",
                "cpu", ["entity", "physics", "prop", "rigidbody"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.physics.body", "Physics_Body"),
                    C("9to1.physics.collider", "Collider")
                ], [], false)
            { IllustrationKey = "template-physics-object", DefaultEntityName = "PhysicsObject", RequiredFeatures = ["9to1.feature.physics"] },

            new("systems.vehicle", "Vehicle", SceneGraphBuiltInTemplates.SystemsCategory,
                "A modular vehicle composed from body, suspension, wheels, drive, window, drift and jump components with driving inputs and presentation bindings.",
                "train", ["entity", "vehicle", "driving", "physics"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.vehicle.body", "Vehicle_Body"),
                    C("9to1.vehicle.suspension", "Vehicle_Suspension"),
                    C("9to1.vehicle.wheels", "Vehicle_Wheels"),
                    C("9to1.vehicle.drive", "Vehicle_Drive"),
                    C("9to1.vehicle.window", "Vehicle_Window"),
                    C("9to1.vehicle.drift", "Vehicle_Drift"),
                    C("9to1.vehicle.jump", "Vehicle_Jump"),
                    C("9to1.sound.player", "Sound", Overrides(("Cues", new object[]
                    {
                        new Dictionary<string, object?> { ["cueName"] = "GearShift", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false },
                        new Dictionary<string, object?> { ["cueName"] = "Jump", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false }
                    }))),
                    C("9to1.input.action", "ThrottleInput", Overrides(("ActionName", "Throttle"), ("ValueType", "Axis"))),
                    C("9to1.input.action", "SteerInput", Overrides(("ActionName", "Steer"), ("ValueType", "Axis"))),
                    C("9to1.input.action", "HandbrakeInput", Overrides(("ActionName", "Handbrake"), ("ValueType", "Digital"))),
                    C("9to1.input.action", "JumpInput", Overrides(("ActionName", "Jump"), ("ValueType", "Digital")))
                ],
                [
                    B("ThrottleInput", "OnAxisChanged", "Vehicle_Drive", "SetThrottle", Map("amount", "$payload.value")),
                    B("HandbrakeInput", "OnPressed", "Vehicle_Drive", "SetHandbrake", BoolLiteral("engaged", true)),
                    B("HandbrakeInput", "OnReleased", "Vehicle_Drive", "SetHandbrake", BoolLiteral("engaged", false)),
                    B("JumpInput", "OnPressed", "Vehicle_Jump", "Jump"),
                    B("Vehicle_Drive", "OnGearChanged", "Sound", "Play", TextLiteral("cue", "GearShift")),
                    B("Vehicle_Jump", "OnJumped", "Sound", "Play", TextLiteral("cue", "Jump"))
                ], false)
            { IllustrationKey = "template-vehicle", DefaultEntityName = "Vehicle", RequiredFeatures = ["9to1.feature.vehicle", "9to1.feature.input", "9to1.feature.sound"] },

            // ---------------- Inventory ----------------
            new("inventory.system", "Inventory System", SceneGraphBuiltInTemplates.InventoryCategory,
                "An inventory container with equipment slots for primary, secondary and utility items.",
                "box", ["inventory", "equipment", "items"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.inventory.inventory", "Inventory"),
                    C("9to1.inventory.equipment", "Equipment", Overrides(("Slots", new object[]
                    {
                        new Dictionary<string, object?> { ["slotName"] = "Primary", ["acceptedTags"] = new[] { "weapon", "ranged" }, ["equippedItemId"] = "", ["equippedComponentId"] = "" },
                        new Dictionary<string, object?> { ["slotName"] = "Secondary", ["acceptedTags"] = new[] { "weapon", "melee" }, ["equippedItemId"] = "", ["equippedComponentId"] = "" },
                        new Dictionary<string, object?> { ["slotName"] = "Utility", ["acceptedTags"] = new[] { "utility" }, ["equippedItemId"] = "", ["equippedComponentId"] = "" }
                    })))
                ], [], false)
            { IllustrationKey = "template-inventory-system", DefaultEntityName = "InventorySystem", RequiredFeatures = ["9to1.feature.inventory"] },

            new("inventory.item", "Item", SceneGraphBuiltInTemplates.InventoryCategory,
                "A collectable world item with item metadata, stack quantity and pickup collection into an inventory.",
                "bookmark", ["item", "pickup", "inventory"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.inventory.item", "Item"),
                    C("9to1.inventory.item-stack", "Item_Stack"),
                    C("9to1.inventory.item-pickup", "Item_Pickup")
                ], [], false)
            { IllustrationKey = "template-item", DefaultEntityName = "Item", RequiredFeatures = ["9to1.feature.inventory"] },

            new("inventory.ranged-hitscan", "Ranged Weapon (Hitscan)", SceneGraphBuiltInTemplates.InventoryCategory,
                "A hitscan weapon with firing, reload, recoil, animation, sound, effects, reticle, camera response and item metadata bound through typed events.",
                "target", ["weapon", "hitscan", "ranged", "gun"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.combat.hitscan-weapon", "Hitscan_Weapon", Overrides(("RecoilPattern", RecoilPattern))),
                    C("9to1.animation.player", "Animation", Overrides(("Cues", DefaultAnimationCues))),
                    C("9to1.sound.player", "Sound", Overrides(("Cues", DefaultWeaponCues))),
                    C("9to1.vfx.player", "Visual_Effect", Overrides(("Cues", DefaultEffectCues))),
                    C("9to1.ui.reticle", "Reticle"),
                    C("9to1.camera.camera", "Camera"),
                    C("9to1.inventory.item", "Item", Overrides(("DisplayName", "Hitscan Weapon"), ("Tags", new[] { "weapon", "ranged" }))),
                    C("9to1.input.action", "FireInput", Overrides(("ActionName", "Fire"), ("ValueType", "Digital"))),
                    C("9to1.input.action", "AimInput", Overrides(("ActionName", "Aim"), ("ValueType", "Digital"))),
                    C("9to1.input.action", "ReloadInput", Overrides(("ActionName", "Reload"), ("ValueType", "Digital")))
                ],
                [
                    B("FireInput", "OnPressed", "Hitscan_Weapon", "Fire"),
                    B("FireInput", "OnReleased", "Hitscan_Weapon", "Release"),
                    B("AimInput", "OnPressed", "Hitscan_Weapon", "Aim"),
                    B("AimInput", "OnReleased", "Hitscan_Weapon", "ReleaseAim"),
                    B("ReloadInput", "OnPressed", "Hitscan_Weapon", "Reload"),
                    B("Hitscan_Weapon", "OnFire", "Animation", "Play", TextLiteral("cue", "Fire")),
                    B("Hitscan_Weapon", "OnFire", "Sound", "Play", TextLiteral("cue", "Fire")),
                    B("Hitscan_Weapon", "OnFire", "Visual_Effect", "Play", TextLiteral("cue", "MuzzleFlash")),
                    B("Hitscan_Weapon", "OnReload", "Animation", "Play", TextLiteral("cue", "Reload")),
                    B("Hitscan_Weapon", "OnReload", "Sound", "Play", TextLiteral("cue", "Reload")),
                    B("Hitscan_Weapon", "OnMagazineEmpty", "Sound", "Play", TextLiteral("cue", "Empty")),
                    B("Hitscan_Weapon", "OnAim", "Reticle", "SetAiming", BoolLiteral("aiming", true)),
                    B("Hitscan_Weapon", "OnAimRelease", "Reticle", "SetAiming", BoolLiteral("aiming", false)),
                    B("Hitscan_Weapon", "OnAim", "Camera", "SetZoom", NumberLiteral("zoom", 1.25)),
                    B("Hitscan_Weapon", "OnAimRelease", "Camera", "SetZoom", NumberLiteral("zoom", 1)),
                    B("Hitscan_Weapon", "OnRecoil", "Camera", "AddRecoil", Map("recoil", "$payload.recoil")),
                    B("Hitscan_Weapon", "OnHit", "Reticle", "ShowHitMarker")
                ], false)
            { IllustrationKey = "template-ranged-hitscan", DefaultEntityName = "Rifle", RequiredFeatures = ["9to1.feature.combat", "9to1.feature.animation", "9to1.feature.sound", "9to1.feature.vfx", "9to1.feature.ui", "9to1.feature.camera", "9to1.feature.input", "9to1.feature.inventory"] },

            new("inventory.ranged-projectile", "Ranged Weapon (Projectile)", SceneGraphBuiltInTemplates.InventoryCategory,
                "A projectile weapon that launches travelling projectiles with speed, gravity, lifetime and splash damage.",
                "arrow-up-right", ["weapon", "projectile", "ranged", "launcher"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.combat.projectile-weapon", "Projectile_Weapon"),
                    C("9to1.animation.player", "Animation", Overrides(("Cues", DefaultAnimationCues))),
                    C("9to1.sound.player", "Sound", Overrides(("Cues", DefaultWeaponCues))),
                    C("9to1.vfx.player", "Visual_Effect", Overrides(("Cues", DefaultEffectCues))),
                    C("9to1.ui.reticle", "Reticle"),
                    C("9to1.inventory.item", "Item", Overrides(("DisplayName", "Projectile Weapon"), ("Tags", new[] { "weapon", "ranged" }))),
                    C("9to1.input.action", "FireInput", Overrides(("ActionName", "Fire"), ("ValueType", "Digital"))),
                    C("9to1.input.action", "ReloadInput", Overrides(("ActionName", "Reload"), ("ValueType", "Digital")))
                ],
                [
                    B("FireInput", "OnPressed", "Projectile_Weapon", "Fire"),
                    B("FireInput", "OnReleased", "Projectile_Weapon", "Release"),
                    B("ReloadInput", "OnPressed", "Projectile_Weapon", "Reload"),
                    B("Projectile_Weapon", "OnFire", "Animation", "Play", TextLiteral("cue", "Fire")),
                    B("Projectile_Weapon", "OnFire", "Sound", "Play", TextLiteral("cue", "Fire")),
                    B("Projectile_Weapon", "OnFire", "Visual_Effect", "Play", TextLiteral("cue", "MuzzleFlash")),
                    B("Projectile_Weapon", "OnHit", "Visual_Effect", "Play", TextLiteral("cue", "Impact")),
                    B("Projectile_Weapon", "OnHit", "Reticle", "ShowHitMarker"),
                    B("Projectile_Weapon", "OnReload", "Animation", "Play", TextLiteral("cue", "Reload")),
                    B("Projectile_Weapon", "OnReload", "Sound", "Play", TextLiteral("cue", "Reload")),
                    B("Projectile_Weapon", "OnMagazineEmpty", "Sound", "Play", TextLiteral("cue", "Empty"))
                ], false)
            { IllustrationKey = "template-ranged-projectile", DefaultEntityName = "Launcher", RequiredFeatures = ["9to1.feature.combat", "9to1.feature.physics", "9to1.feature.animation", "9to1.feature.sound", "9to1.feature.vfx", "9to1.feature.ui", "9to1.feature.input", "9to1.feature.inventory"] },

            new("inventory.ranged-pellet", "Ranged Weapon (Pellet)", SceneGraphBuiltInTemplates.InventoryCategory,
                "A multi-pellet ranged weapon with cone spread, shell ammunition and per-pellet damage falloff.",
                "sparkles", ["weapon", "pellet", "shotgun", "ranged"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.combat.pellet-weapon", "Pellet_Weapon"),
                    C("9to1.animation.player", "Animation", Overrides(("Cues", DefaultAnimationCues))),
                    C("9to1.sound.player", "Sound", Overrides(("Cues", DefaultWeaponCues))),
                    C("9to1.vfx.player", "Visual_Effect", Overrides(("Cues", DefaultEffectCues))),
                    C("9to1.ui.reticle", "Reticle"),
                    C("9to1.inventory.item", "Item", Overrides(("DisplayName", "Pellet Weapon"), ("Tags", new[] { "weapon", "ranged" }))),
                    C("9to1.input.action", "FireInput", Overrides(("ActionName", "Fire"), ("ValueType", "Digital"))),
                    C("9to1.input.action", "ReloadInput", Overrides(("ActionName", "Reload"), ("ValueType", "Digital")))
                ],
                [
                    B("FireInput", "OnPressed", "Pellet_Weapon", "Fire"),
                    B("FireInput", "OnReleased", "Pellet_Weapon", "Release"),
                    B("ReloadInput", "OnPressed", "Pellet_Weapon", "Reload"),
                    B("Pellet_Weapon", "OnFire", "Animation", "Play", TextLiteral("cue", "Fire")),
                    B("Pellet_Weapon", "OnFire", "Sound", "Play", TextLiteral("cue", "Fire")),
                    B("Pellet_Weapon", "OnFire", "Visual_Effect", "Play", TextLiteral("cue", "MuzzleFlash")),
                    B("Pellet_Weapon", "OnHit", "Reticle", "ShowHitMarker"),
                    B("Pellet_Weapon", "OnReload", "Animation", "Play", TextLiteral("cue", "Reload")),
                    B("Pellet_Weapon", "OnReload", "Sound", "Play", TextLiteral("cue", "Reload")),
                    B("Pellet_Weapon", "OnMagazineEmpty", "Sound", "Play", TextLiteral("cue", "Empty"))
                ], false)
            { IllustrationKey = "template-ranged-pellet", DefaultEntityName = "Shotgun", RequiredFeatures = ["9to1.feature.combat", "9to1.feature.animation", "9to1.feature.sound", "9to1.feature.vfx", "9to1.feature.ui", "9to1.feature.input", "9to1.feature.inventory"] },

            new("inventory.melee-weapon", "Melee Weapon", SceneGraphBuiltInTemplates.InventoryCategory,
                "A close-range weapon with swing timing, reach, arc, combo damage and presentation bindings.",
                "bolt", ["weapon", "melee", "sword"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.rendering.mesh", "Mesh"),
                    C("9to1.combat.melee-weapon", "Melee_Weapon"),
                    C("9to1.animation.player", "Animation", Overrides(("Cues", new object[]
                    {
                        new Dictionary<string, object?> { ["cueName"] = "Swing", ["animation"] = "", ["speed"] = 1.0, ["loop"] = false }
                    }))),
                    C("9to1.sound.player", "Sound", Overrides(("Cues", new object[]
                    {
                        new Dictionary<string, object?> { ["cueName"] = "Swing", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false },
                        new Dictionary<string, object?> { ["cueName"] = "Impact", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = false }
                    }))),
                    C("9to1.vfx.player", "Visual_Effect", Overrides(("Cues", DefaultEffectCues))),
                    C("9to1.inventory.item", "Item", Overrides(("DisplayName", "Melee Weapon"), ("Tags", new[] { "weapon", "melee" }))),
                    C("9to1.input.action", "AttackInput", Overrides(("ActionName", "Attack"), ("ValueType", "Digital")))
                ],
                [
                    B("AttackInput", "OnPressed", "Melee_Weapon", "Swing"),
                    B("AttackInput", "OnReleased", "Melee_Weapon", "Release"),
                    B("Melee_Weapon", "OnSwing", "Animation", "Play", TextLiteral("cue", "Swing")),
                    B("Melee_Weapon", "OnSwing", "Sound", "Play", TextLiteral("cue", "Swing")),
                    B("Melee_Weapon", "OnHit", "Sound", "Play", TextLiteral("cue", "Impact")),
                    B("Melee_Weapon", "OnHit", "Visual_Effect", "Play", TextLiteral("cue", "Impact"))
                ], false)
            { IllustrationKey = "template-melee-weapon", DefaultEntityName = "Sword", RequiredFeatures = ["9to1.feature.combat", "9to1.feature.animation", "9to1.feature.sound", "9to1.feature.vfx", "9to1.feature.input", "9to1.feature.inventory"] },

            // ---------------- Utilities ----------------
            new("utilities.object-spawner", "Object Spawner", SceneGraphBuiltInTemplates.UtilitiesCategory,
                "A trigger zone that spawns a configured prefab or template when entered.",
                "square-plus", ["utility", "spawner", "trigger"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.utilities.trigger-zone", "Trigger_Zone"),
                    C("9to1.utilities.object-spawner", "Object_Spawner")
                ],
                [
                    B("Trigger_Zone", "OnTriggered", "Object_Spawner", "Spawn")
                ], false)
            { IllustrationKey = "template-object-spawner", DefaultEntityName = "Spawner", RequiredFeatures = ["9to1.feature.utilities"] },

            new("utilities.trigger-zone", "Trigger Zone", SceneGraphBuiltInTemplates.UtilitiesCategory,
                "A configurable overlap zone that reports entity entry and exit for tag-filtered entities.",
                "target", ["utility", "trigger", "zone"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.utilities.trigger-zone", "Trigger_Zone")
                ], [], false)
            { IllustrationKey = "template-trigger-zone", DefaultEntityName = "TriggerZone", RequiredFeatures = ["9to1.feature.utilities"] },

            new("utilities.audio-player", "Audio Player", SceneGraphBuiltInTemplates.UtilitiesCategory,
                "A sound entity that starts its configured cue through a timer binding and supports looping playback.",
                "volume", ["utility", "audio", "sound"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.sound.player", "Sound", Overrides(("Loop", true), ("Cues", new object[]
                    {
                        new Dictionary<string, object?> { ["cueName"] = "Default", ["sound"] = "", ["volume"] = 1.0, ["pitch"] = 1.0, ["loop"] = true }
                    }))),
                    C("9to1.utilities.timer", "StartTimer", Overrides(("Duration", 0.1), ("AutoStart", true)))
                ],
                [
                    B("StartTimer", "OnCompleted", "Sound", "Play", TextLiteral("cue", "Default"))
                ], false)
            { IllustrationKey = "template-audio-player", DefaultEntityName = "AudioPlayer", RequiredFeatures = ["9to1.feature.sound", "9to1.feature.utilities"] },

            new("utilities.sequence-player", "Sequence Player", SceneGraphBuiltInTemplates.UtilitiesCategory,
                "A timed sequence that routes each cue to animation, sound and visual effect components.",
                "add-slide", ["utility", "sequence", "timeline", "cue"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.utilities.sequence-player", "Sequence_Player", Overrides(("PlayOnStart", true))),
                    C("9to1.animation.player", "Animation"),
                    C("9to1.sound.player", "Sound"),
                    C("9to1.vfx.player", "Visual_Effect")
                ],
                [
                    B("Sequence_Player", "OnCue", "Animation", "Play", Map("cue", "$payload.cueName")),
                    B("Sequence_Player", "OnCue", "Sound", "Play", Map("cue", "$payload.cueName")),
                    B("Sequence_Player", "OnCue", "Visual_Effect", "Play", Map("cue", "$payload.cueName"))
                ], false)
            { IllustrationKey = "template-sequence-player", DefaultEntityName = "Sequence", RequiredFeatures = ["9to1.feature.utilities", "9to1.feature.animation", "9to1.feature.sound", "9to1.feature.vfx"] },

            new("utilities.barrier", "Barrier", SceneGraphBuiltInTemplates.UtilitiesCategory,
                "A togglable barrier entity that blocks tagged entities until disabled.",
                "shield", ["utility", "barrier", "blocking"],
                [
                    C("9to1.core.transform", "Transform"),
                    C("9to1.utilities.barrier", "Barrier")
                ], [], false)
            { IllustrationKey = "template-barrier", DefaultEntityName = "Barrier", RequiredFeatures = ["9to1.feature.utilities"] }
        ];
    }
}
