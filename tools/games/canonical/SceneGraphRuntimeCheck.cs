using System.Text.Json;
using Haven.SceneGraph;

namespace NineToOne.Games.CanonicalAcceptance;

/// <summary>Operational check of the shared Scene Graph runtime: instantiates the real
/// built-in templates and exercises behaviour through public methods, typed event
/// bindings, time advancement, prefab instantiation and undo/redo. Not a unit-test suite
/// and not a substitute for graphical editor acceptance.</summary>
internal static class SceneGraphRuntimeCheck
{
    private static readonly List<string> Failures = [];
    private static readonly List<SceneGraphRuntimeEvent> Events = [];
    private static readonly List<SceneGraphRuntimeDiagnostic> Diagnostics = [];

    private static void Check(bool condition, string label)
    {
        if (condition) Console.WriteLine("ok " + label);
        else
        {
            Failures.Add(label);
            Console.WriteLine("FAIL " + label);
        }
    }

    private static SceneGraphRuntime NewRuntime(SceneGraphDocument document, SceneGraphComponentRegistry registry)
    {
        var runtime = new SceneGraphRuntime(registry, document);
        runtime.EventRaised += runtimeEvent => Events.Add(runtimeEvent);
        runtime.DiagnosticRaised += diagnostic => Diagnostics.Add(diagnostic);
        return runtime;
    }

    private static SceneGraphEntity TemplateEntity(SceneGraphTemplateDefinition template, SceneGraphComponentRegistry registry,
        string name, double x = 0, double y = 0, double z = 0, double yaw = 0)
    {
        var transform = new SceneGraphTransform(new SceneGraphVector3(x, y, z), new SceneGraphVector3(0, yaw, 0), SceneGraphVector3.One);
        return SceneGraphTemplateBuilder.InstantiateEntity(template, registry, name, transform);
    }

    private static SceneGraphComponentInstance Component(SceneGraphEntity entity, string name) =>
        entity.Components.First(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase));

    private static double Number(SceneGraphComponentInstance component, string key) =>
        component.Properties is not null && component.Properties.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number : throw new InvalidOperationException(component.Name + "." + key + " is not a number.");

    private static bool Flag(SceneGraphComponentInstance component, string key) =>
        component.Properties is not null && component.Properties.TryGetValue(key, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : throw new InvalidOperationException(component.Name + "." + key + " is not a boolean.");

    private static string Text(SceneGraphComponentInstance component, string key) =>
        component.Properties is not null && component.Properties.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static bool HasEvent(string componentName, string eventName) =>
        Events.Any(item => string.Equals(item.ComponentName, componentName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.EventName, eventName, StringComparison.Ordinal));

    private static async Task<JsonElement?> Call(SceneGraphRuntime runtime, SceneGraphEntity entity, string componentName, string method,
        params (string Name, object? Value)[] arguments)
    {
        var component = Component(entity, componentName);
        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
            args[name] = value is JsonElement element ? element : JsonSerializer.SerializeToElement(value);
        return await runtime.InvokeMethodAsync(entity.Id, component.Id, method, args);
    }

    private static SceneGraphEntity Target(SceneGraphComponentRegistry registry, string name, double x, double y, double z)
    {
        var transform = registry.Resolve("9to1.core.transform")!;
        var collider = registry.Resolve("9to1.physics.collider")!;
        var health = registry.Resolve("9to1.combat.health")!;
        var receiver = registry.Resolve("9to1.combat.damage-receiver")!;
        var tags = registry.Resolve("9to1.core.tags")!;
        var entity = new SceneGraphEntity { Name = name, Transform = SceneGraphTransform.At(x, y, z) };
        foreach (var definition in new[] { transform, tags, collider, health, receiver })
        {
            var properties = SceneGraphDefaults.Properties(definition);
            var instance = new SceneGraphComponentInstance
            {
                DefinitionId = definition.Id,
                DefinitionVersion = definition.Version,
                Name = definition.Id switch
                {
                    "9to1.core.transform" => "Transform",
                    "9to1.core.tags" => "Tags",
                    "9to1.physics.collider" => "Collider",
                    "9to1.combat.health" => "Health",
                    _ => "Damage_Receiver"
                },
                Properties = properties,
                Bindings = []
            };
            if (definition.Id == "9to1.core.transform")
            {
                properties["Position"] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = x, ["y"] = y, ["z"] = z });
                properties["Rotation"] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0 });
                properties["Scale"] = SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = 1.0, ["y"] = 1.0, ["z"] = 1.0 });
            }
            if (definition.Id == "9to1.core.tags")
                properties["Tags"] = SceneGraphDefinitionFactory.Json(new[] { "TrainingDummy" });
            if (definition.Id == "9to1.physics.collider")
            {
                properties["Shape"] = SceneGraphDefinitionFactory.Json("Sphere");
                properties["Radius"] = SceneGraphDefinitionFactory.Json(150.0);
            }
            entity.Components.Add(instance);
        }
        return entity;
    }

    public static int Run()
    {
        var registry = SceneGraphBuiltInCatalog.CreateRegistry();
        try
        {
            HitscanScenario(registry).GetAwaiter().GetResult();
            ProjectileScenario(registry).GetAwaiter().GetResult();
            PelletAndMeleeScenario(registry).GetAwaiter().GetResult();
            VehicleScenario(registry).GetAwaiter().GetResult();
            PlayerScenario(registry).GetAwaiter().GetResult();
            NpcScenario(registry).GetAwaiter().GetResult();
            UtilityScenario(registry).GetAwaiter().GetResult();
            InventoryScenario(registry).GetAwaiter().GetResult();
            PrefabAndUndoScenario(registry).GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Failures.Add("Unhandled " + error.GetType().Name + ": " + error.Message);
            Console.WriteLine("FAIL Unhandled " + error.GetType().Name + ": " + error.Message);
            Console.WriteLine(error.StackTrace);
        }
        foreach (var diagnostic in Diagnostics)
            Console.WriteLine("diagnostic " + diagnostic.Code + ": " + diagnostic.Message);
        Check(Diagnostics.Count == 0, "no runtime diagnostics during template scenarios");
        Console.WriteLine("RUNTIME_CHECK=" + (Failures.Count == 0 ? "PASS" : "FAIL") + " checks_events=" + Events.Count + " failures=" + Failures.Count);
        return Failures.Count == 0 ? 0 : 2;
    }

    private static async Task HitscanScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("inventory.ranged-hitscan")!;
        var weapon = TemplateEntity(template, registry, "Rifle", 0, 0, 100);
        var target = Target(registry, "Dummy", 600, 0, 100);
        var document = new SceneGraphDocument { Name = "Hitscan scenario", Entities = [weapon, target] };
        var runtime = NewRuntime(document, registry);

        await Call(runtime, weapon, "FireInput", "SetPressed", ("pressed", true));
        var weaponComponent = Component(weapon, "Hitscan_Weapon");
        var health = Component(target, "Health");
        Check(Number(weaponComponent, "Ammunition") == 29, "hitscan input press fires one round");
        Check(Number(health, "CurrentHealth") == 75, "hitscan hit applies weapon damage to target health");
        Check(HasEvent("Hitscan_Weapon", "OnFire") && HasEvent("Hitscan_Weapon", "OnHit"), "hitscan typed OnFire and OnHit events");
        Check(HasEvent("Animation", "OnPlayed") && HasEvent("Sound", "OnStarted") && HasEvent("Visual_Effect", "OnActivated") && HasEvent("Reticle", "OnHitMarker"),
            "hitscan bindings drive Animation, Sound, Visual_Effect and Reticle");

        await runtime.AdvanceAsync(0.13);
        Check(Number(weaponComponent, "Ammunition") == 28 && Number(health, "CurrentHealth") == 50, "hitscan automatic fire advances with time and rate");
        await Call(runtime, weapon, "FireInput", "SetPressed", ("pressed", false));
        Check(HasEvent("Hitscan_Weapon", "OnRelease"), "hitscan trigger release event");

        await Call(runtime, weapon, "AimInput", "SetPressed", ("pressed", true));
        Check(Flag(weaponComponent, "IsAiming") && Flag(Component(weapon, "Reticle"), "Aiming"), "hitscan aim binding updates weapon and reticle");
        Check(Math.Abs(Number(Component(weapon, "Camera"), "Zoom") - 1.25) < 1e-9, "hitscan aim binding changes camera zoom");
        await Call(runtime, weapon, "AimInput", "SetPressed", ("pressed", false));
        Check(!Flag(weaponComponent, "IsAiming") && Math.Abs(Number(Component(weapon, "Camera"), "Zoom") - 1) < 1e-9, "hitscan aim release restores camera zoom");

        await Call(runtime, weapon, "ReloadInput", "SetPressed", ("pressed", true));
        Check(Flag(weaponComponent, "IsReloading"), "reload input starts reload");
        await runtime.AdvanceAsync(2.1);
        Check(!Flag(weaponComponent, "IsReloading") && Number(weaponComponent, "Ammunition") == 30, "reload completes after reload duration");
        Check(HasEvent("Hitscan_Weapon", "OnReloadComplete"), "reload completion event");
    }

    private static async Task ProjectileScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("inventory.ranged-projectile")!;
        var weapon = TemplateEntity(template, registry, "Launcher", 0, 0, 100);
        var target = Target(registry, "ProjectileTarget", 800, 0, 100);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Projectile", Entities = [weapon, target] }, registry);
        await Call(runtime, weapon, "FireInput", "SetPressed", ("pressed", true));
        var weaponComponent = Component(weapon, "Projectile_Weapon");
        Check(Number(weaponComponent, "Ammunition") == 11 && HasEvent("Projectile_Weapon", "OnProjectileLaunched"), "projectile weapon consumes ammunition and launches");
        await runtime.AdvanceAsync(0.25);
        Check(HasEvent("Projectile_Weapon", "OnHit") && Number(Component(target, "Health"), "CurrentHealth") == 40, "projectile travels and damages collider target");
        Check(HasEvent("Sound", "OnStarted") && HasEvent("Visual_Effect", "OnActivated"), "projectile hit triggers bound impact effects");
    }

    private static async Task PelletAndMeleeScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var pelletTemplate = SceneGraphBuiltInTemplates.Find("inventory.ranged-pellet")!;
        var shotgun = TemplateEntity(pelletTemplate, registry, "Shotgun", 0, 0, 100);
        var target = Target(registry, "PelletTarget", 300, 0, 100);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Pellet", Entities = [shotgun, target] }, registry);
        await Call(runtime, shotgun, "FireInput", "SetPressed", ("pressed", true));
        Check(Number(Component(shotgun, "Pellet_Weapon"), "Ammunition") == 5, "pellet weapon consumes a shell");
        Check(HasEvent("Pellet_Weapon", "OnHit"), "pellet weapon resolves hits");
        Check(Number(Component(target, "Health"), "CurrentHealth") < 100, "pellet hits reduce target health");

        Events.Clear();
        var meleeTemplate = SceneGraphBuiltInTemplates.Find("inventory.melee-weapon")!;
        var sword = TemplateEntity(meleeTemplate, registry, "Sword", 0, 0, 100);
        var meleeTarget = Target(registry, "MeleeTarget", 180, 0, 100);
        var meleeRuntime = NewRuntime(new SceneGraphDocument { Name = "Melee", Entities = [sword, meleeTarget] }, registry);
        await Call(meleeRuntime, sword, "AttackInput", "SetPressed", ("pressed", true));
        Check(HasEvent("Melee_Weapon", "OnSwing") && HasEvent("Melee_Weapon", "OnHit"), "melee swing resolves a hit");
        Check(Number(Component(meleeTarget, "Health"), "CurrentHealth") == 65, "melee hit applies configured damage");
        await Call(meleeRuntime, sword, "AttackInput", "SetPressed", ("pressed", false));
        await meleeRuntime.AdvanceAsync(0.7);
        await Call(meleeRuntime, sword, "AttackInput", "SetPressed", ("pressed", true));
        Check(Number(Component(meleeTarget, "Health"), "CurrentHealth") < 65, "melee combo increases damage after release and cooldown");
    }

    private static async Task VehicleScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("systems.vehicle")!;
        var vehicle = TemplateEntity(template, registry, "Buggy", 0, 0, 0);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Vehicle", Entities = [vehicle] }, registry);
        await Call(runtime, vehicle, "ThrottleInput", "SetAxis", ("value", 1.0));
        var drive = Component(vehicle, "Vehicle_Drive");
        Check(Number(drive, "Throttle") == 1 && Number(drive, "CurrentGear") == 1, "vehicle throttle binding starts drive");
        await runtime.AdvanceAsync(1.0);
        Check(Number(drive, "Speed") > 10, "vehicle drive accelerates with time");
        Check(Component(vehicle, "Transform").Properties!["Position"].GetProperty("x").GetDouble() > 1, "vehicle moves along its forward axis");
        await Call(runtime, vehicle, "JumpInput", "SetPressed", ("pressed", true));
        Check(HasEvent("Vehicle_Jump", "OnJumped") && HasEvent("Sound", "OnStarted"), "vehicle jump binding emits jump and bound sound cue");
        await Call(runtime, vehicle, "HandbrakeInput", "SetPressed", ("pressed", true));
        Check(HasEvent("Vehicle_Drive", "OnHandbrakeChanged"), "vehicle handbrake binding");
        var driftResult = await Call(runtime, vehicle, "Vehicle_Drift", "StartDrift");
        Check(driftResult is { ValueKind: JsonValueKind.True }, "vehicle drift starts while moving");
        await runtime.AdvanceAsync(0.5);
        Check(Number(Component(vehicle, "Vehicle_Drift"), "DriftScore") > 0, "vehicle drift accumulates score");
        await Call(runtime, vehicle, "Vehicle_Drift", "StopDrift");
        Check(HasEvent("Vehicle_Drift", "OnDriftEnded"), "vehicle drift stop emits score event");
        await Call(runtime, vehicle, "Vehicle_Window", "Shatter", ("impulse", SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = 10.0, ["y"] = 0.0, ["z"] = 0.0 })));
        Check(Flag(Component(vehicle, "Vehicle_Window"), "Shattered"), "vehicle window shatters");
        var suspension = await Call(runtime, vehicle, "Vehicle_Suspension", "SetStiffness", ("stiffness", 60000.0));
        Check(suspension is { ValueKind: JsonValueKind.True } && Number(Component(vehicle, "Vehicle_Suspension"), "Stiffness") == 60000, "vehicle suspension API configures stiffness");
    }

    private static async Task PlayerScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("main.player")!;
        var player = TemplateEntity(template, registry, "Player", 0, 0, 0);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Player", Entities = [player] }, registry);
        await Call(runtime, player, "JumpInput", "SetPressed", ("pressed", true));
        var movement = Component(player, "Character_Movement");
        Check(!Flag(movement, "Grounded") && HasEvent("Character_Movement", "OnJumped"), "player jump input triggers Character_Movement.Jump");
        await runtime.AdvanceAsync(0.2);
        Check(Component(player, "Transform").Properties!["Position"].GetProperty("z").GetDouble() > 0, "character rises during jump");
        await runtime.AdvanceAsync(1.5);
        Check(Flag(movement, "Grounded") && HasEvent("Character_Movement", "OnLanded"), "character lands and emits OnLanded");
        var moveResult = await Call(runtime, player, "Character_Movement", "Move", ("direction", SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = 1.0, ["y"] = 0.0, ["z"] = 0.0 })));
        Check(moveResult is { ValueKind: JsonValueKind.True }, "character movement accepts a direction");
        await runtime.AdvanceAsync(0.5);
        Check(Component(player, "Transform").Properties!["Position"].GetProperty("x").GetDouble() > 10, "character moves while input is applied");
    }

    private static async Task NpcScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("systems.npc")!;
        var npc = TemplateEntity(template, registry, "Guard", 0, 0, 0);
        var target = Target(registry, "Intruder", 500, 0, 0);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "NPC", Entities = [npc, target] }, registry);
        await runtime.AdvanceAsync(0.05);
        var controller = Component(npc, "AI_Controller");
        Check(Text(controller, "TargetEntityId") == target.Id, "perception OnDetected binding targets the detected entity");
        Check(Text(controller, "State") is "Chase" or "Attack", "AI controller enters chase after detection");
        var before = Component(npc, "Transform").Properties!["Position"].GetProperty("x").GetDouble();
        await runtime.AdvanceAsync(0.2);
        var after = Component(npc, "Transform").Properties!["Position"].GetProperty("x").GetDouble();
        Check(after > before, "AI controller moves toward its target");
    }

    private static async Task UtilityScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var spawnerTemplate = SceneGraphBuiltInTemplates.Find("utilities.object-spawner")!;
        var spawner = TemplateEntity(spawnerTemplate, registry, "Spawner", 0, 0, 0);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Utilities", Entities = [spawner] }, registry);
        await runtime.SetPropertyAsync(spawner.Id, Component(spawner, "Object_Spawner").Id, "TemplateId", JsonSerializer.SerializeToElement("main.object"));
        var probe = Target(registry, "Probe", 0, 0, 0);
        await runtime.CreateEntityAsync(probe);
        var beforeCount = runtime.Document.Entities.Count;
        await runtime.AdvanceAsync(0.05);
        Check(runtime.Document.Entities.Count == beforeCount + 1, "trigger zone overlap invokes Object_Spawner and creates a template entity");
        Check(Number(Component(spawner, "Object_Spawner"), "ActiveInstances") == 1, "spawner tracks active instances");
        var spawned = runtime.Document.Entities[^1];
        Check(spawned.Components.Any(component => component.DefinitionId == "9to1.rendering.mesh"), "spawned entity carries ordinary template components");

        Events.Clear();
        var audioTemplate = SceneGraphBuiltInTemplates.Find("utilities.audio-player")!;
        var audio = TemplateEntity(audioTemplate, registry, "AudioPlayer", 0, 0, 0);
        var audioRuntime = NewRuntime(new SceneGraphDocument { Name = "Audio", Entities = [audio] }, registry);
        await audioRuntime.AdvanceAsync(0.2);
        Check(HasEvent("StartTimer", "OnCompleted") && HasEvent("Sound", "OnStarted"), "audio player timer completion triggers Sound.Play cue binding");

        Events.Clear();
        var sequenceTemplate = SceneGraphBuiltInTemplates.Find("utilities.sequence-player")!;
        var sequence = TemplateEntity(sequenceTemplate, registry, "Sequence", 0, 0, 0);
        var sequenceRuntime = NewRuntime(new SceneGraphDocument { Name = "Sequence", Entities = [sequence] }, registry);
        await sequenceRuntime.SetPropertyAsync(sequence.Id, Component(sequence, "Sequence_Player").Id, "Duration", JsonSerializer.SerializeToElement(0.5));
        var cues = JsonSerializer.SerializeToElement(new object[]
        {
            new Dictionary<string, object?> { ["time"] = 0.2, ["cueName"] = "Fire" }
        });
        await sequenceRuntime.SetPropertyAsync(sequence.Id, Component(sequence, "Sequence_Player").Id, "Cues", cues);
        await sequenceRuntime.AdvanceAsync(0.25);
        Check(HasEvent("Sequence_Player", "OnCue") && HasEvent("Sequence_Player", "OnStarted"), "sequence player advances and emits cue events");
        await sequenceRuntime.AdvanceAsync(0.3);
        Check(HasEvent("Sequence_Player", "OnCompleted"), "sequence player completes after duration");

        Events.Clear();
        var teleportTemplate = SceneGraphBuiltInTemplates.Find("utilities.trigger-zone")!;
        var teleporter = TemplateEntity(teleportTemplate, registry, "Teleporter", 0, 0, 0);
        var teleportRegistryDoc = new SceneGraphDocument { Name = "Teleport", Entities = [teleporter] };
        var teleportRuntime = NewRuntime(teleportRegistryDoc, registry);
        var teleporterDefinition = registry.Resolve("9to1.utilities.teleporter")!;
        var teleportInstance = await teleportRuntime.AttachComponentAsync(teleporter.Id, teleporterDefinition.Id, "Teleporter");
        await teleportRuntime.SetPropertyAsync(teleporter.Id, teleportInstance.Id, "Destination",
            SceneGraphDefinitionFactory.Json(new Dictionary<string, object?> { ["x"] = 500.0, ["y"] = 25.0, ["z"] = 10.0 }));
        var traveler = TemplateEntity(SceneGraphBuiltInTemplates.Find("main.blank")!, registry, "Traveler", 0, 0, 0);
        await teleportRuntime.CreateEntityAsync(traveler);
        var teleported = await Call(teleportRuntime, teleporter, "Teleporter", "Teleport", ("entityId", traveler.Id));
        Check(teleported is { ValueKind: JsonValueKind.True } && Component(traveler, "Transform").Properties!["Position"].GetProperty("x").GetDouble() == 500,
            "teleporter moves the target entity Transform");
    }

    private static async Task InventoryScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var systemTemplate = SceneGraphBuiltInTemplates.Find("inventory.system")!;
        var holder = TemplateEntity(systemTemplate, registry, "Chest", 0, 0, 0);
        var runtime = NewRuntime(new SceneGraphDocument { Name = "Inventory", Entities = [holder] }, registry);
        var inventory = Component(holder, "Inventory");
        var added = await Call(runtime, holder, "Inventory", "AddItem", ("itemDefinitionId", "ammo"), ("displayName", "Ammo"), ("quantity", 30), ("weight", 0.1));
        Check(added is { ValueKind: JsonValueKind.True } && Number(inventory, "TotalWeight") == 3, "inventory AddItem updates weight and stacks");
        var counted = await Call(runtime, holder, "Inventory", "CountItem", ("itemDefinitionId", "ammo"));
        Check(counted is { ValueKind: JsonValueKind.Number } && counted.Value.GetInt32() == 30, "inventory CountItem returns quantity");
        var removed = await Call(runtime, holder, "Inventory", "RemoveItem", ("itemDefinitionId", "ammo"), ("quantity", 5));
        Check(removed is { ValueKind: JsonValueKind.True } && Number(inventory, "TotalWeight") == 2.5, "inventory RemoveItem fences weight and quantity");
        var chest = TemplateEntity(systemTemplate, registry, "Chest2", 0, 0, 0);
        await runtime.CreateEntityAsync(chest);
        var targetInventory = Component(chest, "Inventory");
        var transferred = await Call(runtime, holder, "Inventory", "TransferTo", ("targetInventory", targetInventory.Id), ("itemDefinitionId", "ammo"), ("quantity", 5));
        Check(transferred is { ValueKind: JsonValueKind.True } && (await Call(runtime, chest, "Inventory", "CountItem", ("itemDefinitionId", "ammo")))!.Value.GetInt32() == 5,
            "inventory TransferTo moves quantity between inventory components");

        var itemEntity = TemplateEntity(SceneGraphBuiltInTemplates.Find("inventory.item")!, registry, "AmmoPickup", 10, 0, 0);
        await runtime.CreateEntityAsync(itemEntity);
        await runtime.SetPropertyAsync(itemEntity.Id, Component(itemEntity, "Item").Id, "Tags", SceneGraphDefinitionFactory.Json(new[] { "weapon", "ranged" }));
        await runtime.SetPropertyAsync(itemEntity.Id, Component(itemEntity, "Item_Pickup").Id, "ItemDefinitionId", JsonSerializer.SerializeToElement("ammo"));
        await runtime.SetPropertyAsync(itemEntity.Id, Component(itemEntity, "Item_Pickup").Id, "DisplayName", JsonSerializer.SerializeToElement("Ammo"));
        var equipped = await Call(runtime, holder, "Equipment", "Equip", ("slotName", "Primary"), ("itemEntityId", itemEntity.Id));
        Check(equipped is { ValueKind: JsonValueKind.True }, "equipment equips an item entity into a compatible slot");
        var collected = await Call(runtime, itemEntity, "Item_Pickup", "Collect", ("collectorEntityId", holder.Id), ("targetInventory", inventory.Id));
        Check(collected is { ValueKind: JsonValueKind.True } && Flag(Component(itemEntity, "Item_Pickup"), "Collected"), "item pickup grants quantity to inventory");
        var used = await Call(runtime, holder, "Inventory", "RemoveItem", ("itemDefinitionId", "ammo"), ("quantity", 1));
        Check(used is { ValueKind: JsonValueKind.True }, "inventory remains operable after equipment and pickup");
    }

    private static async Task PrefabAndUndoScenario(SceneGraphComponentRegistry registry)
    {
        Events.Clear(); Diagnostics.Clear();
        var template = SceneGraphBuiltInTemplates.Find("inventory.ranged-hitscan")!;
        var prefab = SceneGraphTemplateBuilder.InstantiatePrefab(template with { CreatesPrefab = true }, registry, "Rifle Prefab", template.Description);
        var roundTrip = SceneGraphSerialization.ReadPrefab(SceneGraphSerialization.WritePrefab(prefab));
        var document = new SceneGraphDocument { Name = "Prefab scene" };
        var runtime = NewRuntime(document, registry);
        var placed = await runtime.InstantiatePrefabAsync(roundTrip, "Placed Rifle", SceneGraphTransform.Identity);
        var instance = placed[0];
        var issues = SceneGraphDocumentValidator.ValidateDocument(runtime.ExportDocument(), registry);
        Check(issues.Count == 0, "instantiated prefab passes shared document validation with remapped bindings");
        var target = Target(registry, "PrefabTarget", 600, 0, 100);
        await runtime.CreateEntityAsync(target);
        await runtime.SetTransformAsync(instance.Id, SceneGraphTransform.At(0, 0, 100));
        var rifleInput = instance.Components.First(component => component.Name == "FireInput");
        await runtime.InvokeMethodAsync(instance.Id, rifleInput.Id, "SetPressed", new Dictionary<string, JsonElement> { ["pressed"] = JsonSerializer.SerializeToElement(true) });
        Check(HasEvent("Hitscan_Weapon", "OnHit"), "prefab instance fires through remapped event bindings");

        var current = runtime.Document.Entities.First(entity => entity.Id == instance.Id).Transform;
        await runtime.SetTransformAsync(instance.Id, SceneGraphTransform.At(250, 0, 100));
        var moved = runtime.Document.Entities.First(entity => entity.Id == instance.Id).Transform.Position.X;
        var undo = await runtime.UndoAsync();
        var afterUndo = runtime.Document.Entities.First(entity => entity.Id == instance.Id).Transform.Position.X;
        var redo = await runtime.RedoAsync();
        var afterRedo = runtime.Document.Entities.First(entity => entity.Id == instance.Id).Transform.Position.X;
        Check(moved == 250 && undo && afterUndo == current.Position.X && redo && afterRedo == 250, "runtime undo/redo restores authored transform");

        var component = runtime.Document.Entities.First(entity => entity.Id == instance.Id).Components.First(item => item.Name == "Hitscan_Weapon");
        await runtime.SetPropertyAsync(instance.Id, component.Id, "FireRate", JsonSerializer.SerializeToElement(12.0));
        Check(component.Properties!["FireRate"].GetDouble() == 12, "runtime property edit persists in exported document");
        var exported = SceneGraphSerialization.ReadDocument(SceneGraphSerialization.WriteDocument(runtime.ExportDocument()));
        Check(exported.Entities.Any(entity => entity.Id == instance.Id), "runtime document round-trips through shared serialisation");
    }
}
