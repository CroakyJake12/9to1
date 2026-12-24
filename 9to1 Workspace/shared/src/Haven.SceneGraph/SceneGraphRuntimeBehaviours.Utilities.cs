using System.Text.Json;

namespace Haven.SceneGraph;

public sealed partial class SceneGraphRuntime
{
    private static void RegisterUtilityBehaviours(Dictionary<string, ComponentBehaviour> map)
    {
        map["9to1.utilities.object-spawner"] = new ObjectSpawnerBehaviour();
        map["9to1.utilities.trigger-zone"] = new TriggerZoneBehaviour();
        map["9to1.utilities.timer"] = new TimerBehaviour();
        map["9to1.utilities.barrier"] = new BarrierBehaviour();
        map["9to1.utilities.teleporter"] = new TeleporterBehaviour();
        map["9to1.utilities.sequence-player"] = new SequencePlayerBehaviour();
        map["9to1.environment.wind-zone"] = new WindZoneBehaviour();
        map["9to1.gameplay.game-mode"] = new GameModeBehaviour();
        map["9to1.gameplay.score-tracker"] = new ScoreTrackerBehaviour();
        map["9to1.gameplay.objective"] = new ObjectiveBehaviour();
    }
}

internal sealed class ObjectSpawnerBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetInteger("ActiveInstances", 0);
        component.SetNumber("CooldownRemaining", 0);
        _ = context;
    }

    private static bool HasSource(RuntimeContext context, RuntimeComponent component) =>
        component.Text("TemplateId").Length > 0
        || (component.Text("PrefabAsset").Length > 0 && context.ResolvePrefab(component.Text("PrefabAsset")) is not null);

    private bool CanSpawn(RuntimeComponent component) =>
        component.Flag("Active") && component.Integer("ActiveInstances") < component.Integer("MaximumInstances")
        && !(component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 1e-9);

    private bool SpawnAt(RuntimeContext context, RuntimeComponent component, (double X, double Y, double Z) position)
    {
        if (!component.Flag("Active")) return Fail(context, component, "Spawner is inactive.");
        if (component.Integer("ActiveInstances") >= component.Integer("MaximumInstances"))
        {
            context.Emit(component, "OnLimitReached");
            return false;
        }
        if (!HasSource(context, component))
            return Fail(context, component, "Configure a prefab asset or template id first.");
        SceneGraphTransform transform = new(new SceneGraphVector3(position.X, position.Y, position.Z),
            component.Entity.Transform.Rotation, SceneGraphVector3.One);
        try
        {
            var count = Math.Max(1, component.Integer("SpawnCount"));
            for (var index = 0; index < count; index++)
            {
                SceneGraphEntity spawned;
                var templateId = component.Text("TemplateId");
                var prefabPath = component.Text("PrefabAsset");
                if (prefabPath.Length > 0 && context.ResolvePrefab(prefabPath) is { } prefab)
                {
                    var name = context.NextSpawnName(prefab.Name);
                    spawned = context.SpawnFromPrefab(prefab, name, transform, null);
                    context.Emit(component, "OnSpawned", ("entityId", spawned.Id), ("templateId", prefab.Id));
                }
                else
                {
                    spawned = context.SpawnFromTemplate(templateId, context.NextSpawnName(templateId.Split('.')[^1]), transform, null);
                    context.Emit(component, "OnSpawned", ("entityId", spawned.Id), ("templateId", templateId));
                }
                component.SetInteger("ActiveInstances", component.Integer("ActiveInstances") + 1);
            }
            component.State["cooldown"] = component.Number("Cooldown");
            component.SetNumber("CooldownRemaining", component.Number("Cooldown"));
            return true;
        }
        catch (SceneGraphException error)
        {
            return Fail(context, component, error.Message);
        }
        catch (SceneGraphRuntimeException error)
        {
            return Fail(context, component, error.Message);
        }
    }

    private static bool Fail(RuntimeContext context, RuntimeComponent component, string reason)
    {
        context.Emit(component, "OnSpawnFailed", ("reason", reason.Length > 80 ? reason[..80] : reason));
        return false;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "CanSpawn":
                return JsonHelpers.Bool(CanSpawn(component) && HasSource(context, component));
            case "SetActive":
                component.SetFlag("Active", JsonHelpers.BoolFrom(arguments, "active"));
                return JsonHelpers.Bool(true);
            case "ClearInstances":
                component.SetInteger("ActiveInstances", 0);
                return JsonHelpers.Bool(true);
            case "Spawn":
            {
                var origin = context.WorldPosition(component.Entity);
                var offset = component.Vector("SpawnOffset");
                return JsonHelpers.Bool(SpawnAt(context, component, (origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z)));
            }
            case "SpawnAt":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "position");
                return JsonHelpers.Bool(SpawnAt(context, component, (x, y, z)));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("cooldown") is double cooldown && cooldown > 0)
        {
            cooldown = Math.Max(0, cooldown - deltaSeconds);
            component.State["cooldown"] = cooldown;
            component.SetNumber("CooldownRemaining", cooldown);
        }
        if (!component.Flag("AutoSpawn") || !component.Flag("Active")) return;
        if (component.State.GetValueOrDefault("cooldown") is double remaining && remaining <= 1e-9 && HasSource(context, component))
        {
            var origin = context.WorldPosition(component.Entity);
            var offset = component.Vector("SpawnOffset");
            SpawnAt(context, component, (origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z));
        }
    }
}

internal sealed class TriggerZoneBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Triggered", false);
        component.SetInteger("OverlapCount", 0);
        component.State["inside"] = new HashSet<string>(StringComparer.Ordinal);
        _ = context;
    }

    private static bool Accepted(RuntimeContext context, RuntimeComponent component, SceneGraphEntity entity)
    {
        var tags = JsonHelpers.StringArray(component.Value("FilterTags"));
        if (tags.Length == 0) return true;
        var entityTags = context.ComponentsOf(entity).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
        return tags.Any(tag => entityTags.Contains(tag, StringComparer.OrdinalIgnoreCase));
    }

    private static bool ActiveEntity(RuntimeContext context, SceneGraphEntity entity)
    {
        if (entity.Components.Count == 0) return false;
        return entity.Components.Any(instance => instance.Enabled && instance.DefinitionId is
            "9to1.physics.collider" or "9to1.physics.body" or "9to1.character.movement" or "9to1.core.tags" or "9to1.inventory.inventory");
    }

    private bool NotifyEnter(RuntimeContext context, RuntimeComponent component, string entityId)
    {
        if (!component.Flag("Enabled")) return false;
        if (component.Flag("Once") && component.Flag("Triggered")) return false;
        if (component.State.GetValueOrDefault("inside") is not HashSet<string> inside) component.State["inside"] = inside = new HashSet<string>(StringComparer.Ordinal);
        var entity = context.FindEntity(entityId);
        if (entity is null || !Accepted(context, component, entity)) return false;
        if (!inside.Add(entityId)) return false;
        component.SetInteger("OverlapCount", inside.Count);
        context.Emit(component, "OnEntered", ("entityId", entityId));
        if (!component.Flag("Triggered"))
        {
            component.SetFlag("Triggered", true);
            context.Emit(component, "OnTriggered", ("entityId", entityId));
        }
        if (component.Flag("Once")) component.SetFlag("Enabled", false);
        return true;
    }

    private void NotifyExit(RuntimeContext context, RuntimeComponent component, string entityId)
    {
        if (component.State.GetValueOrDefault("inside") is not HashSet<string> inside || !inside.Remove(entityId)) return;
        component.SetInteger("OverlapCount", inside.Count);
        context.Emit(component, "OnExited", ("entityId", entityId));
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Activate":
                component.SetFlag("Enabled", true);
                return JsonHelpers.Bool(true);
            case "Deactivate":
                component.SetFlag("Enabled", false);
                return JsonHelpers.Bool(true);
            case "Reset":
                component.SetFlag("Triggered", false);
                component.SetFlag("Enabled", true);
                component.SetInteger("OverlapCount", 0);
                component.State["inside"] = new HashSet<string>(StringComparer.Ordinal);
                return JsonHelpers.Bool(true);
            case "TestPoint":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "point");
                var centre = context.WorldPosition(component.Entity);
                var shape = component.Text("Shape");
                var radius = component.Number("Radius");
                var size = component.Vector("Size");
                if (shape == "Sphere") return JsonHelpers.Bool(RuntimeContext.Distance(centre.X, centre.Y, centre.Z, x, y, z) <= radius);
                return JsonHelpers.Bool(Math.Abs(x - centre.X) <= size.X / 2 && Math.Abs(y - centre.Y) <= size.Y / 2 && Math.Abs(z - centre.Z) <= size.Z / 2);
            }
            case "NotifyEnter":
                return JsonHelpers.Bool(NotifyEnter(context, component, JsonHelpers.StrFrom(arguments, "entityId")));
            case "NotifyExit":
                NotifyExit(context, component, JsonHelpers.StrFrom(arguments, "entityId"));
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        _ = deltaSeconds;
        if (!component.Flag("Enabled")) return;
        if (component.State.GetValueOrDefault("inside") is not HashSet<string> inside) component.State["inside"] = inside = new HashSet<string>(StringComparer.Ordinal);
        var centre = context.WorldPosition(component.Entity);
        var shape = component.Text("Shape");
        var radius = component.Number("Radius");
        var size = component.Vector("Size");
        var current = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in context.Entities)
        {
            if (entity.Id == component.Entity.Id || !ActiveEntity(context, entity)) continue;
            if (!Accepted(context, component, entity)) continue;
            if (context.EntityInsideZone(entity, centre, shape, radius, size)) current.Add(entity.Id);
        }
        foreach (var added in current.Where(id => !inside.Contains(id)).ToArray())
            NotifyEnter(context, component, added);
        foreach (var removed in inside.Where(id => !current.Contains(id)).ToArray())
            NotifyExit(context, component, removed);
    }
}

internal sealed class TimerBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetInteger("CompletedCount", 0);
        component.SetNumber("Remaining", 0);
        if (component.Flag("AutoStart"))
        {
            component.SetFlag("Running", true);
            component.SetNumber("Remaining", component.Number("Duration"));
            component.State["pendingStart"] = true;
        }
        else component.SetFlag("Running", false);
        _ = context;
    }

    private int AdvanceTimer(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Running")) return component.Integer("CompletedCount");
        var elapsed = deltaSeconds * Math.Max(0.01, component.Number("TimeScale"));
        var remaining = component.Number("Remaining") - elapsed;
        context.Emit(component, "OnTick", ("elapsed", elapsed));
        if (remaining > 0)
        {
            component.SetNumber("Remaining", remaining);
            return component.Integer("CompletedCount");
        }
        var completed = component.Integer("CompletedCount") + 1;
        component.SetInteger("CompletedCount", completed);
        context.Emit(component, "OnCompleted", ("completedCount", completed));
        var repeat = component.Flag("Repeat");
        var max = component.Integer("RepeatCount");
        if (repeat && (max == 0 || completed < max))
        {
            component.SetNumber("Remaining", component.Number("Duration") + remaining);
        }
        else
        {
            component.SetFlag("Running", false);
            component.SetNumber("Remaining", 0);
        }
        return completed;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Start":
            {
                var requested = JsonHelpers.NumberFrom(arguments, "duration");
                if (requested > 0) component.SetNumber("Duration", requested);
                component.State.Remove("pendingStart");
                component.SetFlag("Running", true);
                component.SetNumber("Remaining", component.Number("Duration"));
                context.Emit(component, "OnStarted", ("duration", component.Number("Duration")));
                return JsonHelpers.Bool(true);
            }
            case "Pause":
                if (!component.Flag("Running")) return JsonHelpers.Bool(false);
                component.SetFlag("Running", false);
                return JsonHelpers.Bool(true);
            case "Resume":
                if (component.Flag("Running")) return JsonHelpers.Bool(false);
                component.SetFlag("Running", true);
                if (component.Number("Remaining") <= 0) component.SetNumber("Remaining", component.Number("Duration"));
                return JsonHelpers.Bool(true);
            case "Stop":
                component.SetFlag("Running", false);
                component.SetNumber("Remaining", 0);
                return JsonHelpers.Bool(true);
            case "Reset":
                component.SetFlag("Running", false);
                component.SetNumber("Remaining", component.Number("Duration"));
                return JsonHelpers.Bool(true);
            case "Advance":
                return JsonHelpers.Int(AdvanceTimer(context, component, Math.Max(0, JsonHelpers.NumberFrom(arguments, "deltaSeconds"))));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("pendingStart") is true)
        {
            component.State.Remove("pendingStart");
            context.Emit(component, "OnStarted", ("duration", component.Number("Duration")));
        }
        AdvanceTimer(context, component, deltaSeconds);
    }
}

internal sealed class BarrierBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Blocking", component.Flag("Enabled"));
        _ = context;
    }

    private static void SetEnabled(RuntimeContext context, RuntimeComponent component, bool enabled)
    {
        var previous = component.Flag("Enabled");
        component.SetFlag("Enabled", enabled);
        component.SetFlag("Blocking", enabled);
        if (previous == enabled) return;
        context.Emit(component, enabled ? "OnEnabled" : "OnDisabled");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Enable":
                SetEnabled(context, component, true);
                return JsonHelpers.Bool(true);
            case "Disable":
                SetEnabled(context, component, false);
                return JsonHelpers.Bool(true);
            case "Toggle":
                SetEnabled(context, component, !component.Flag("Enabled"));
                return JsonHelpers.Bool(component.Flag("Enabled"));
            case "Blocks":
            {
                if (!component.Flag("Enabled")) return JsonHelpers.Bool(false);
                var blocked = JsonHelpers.StringArray(component.Value("BlockedTags"));
                if (blocked.Length == 0) return JsonHelpers.Bool(true);
                var tags = JsonHelpers.StringArray(arguments.GetValueOrDefault("tags"));
                return JsonHelpers.Bool(blocked.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase)));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        _ = deltaSeconds;
        if (!component.Flag("Enabled")) return;
        var centre = context.WorldPosition(component.Entity);
        var size = component.Vector("Size");
        var blocked = JsonHelpers.StringArray(component.Value("BlockedTags"));
        foreach (var entity in context.Entities)
        {
            if (entity.Id == component.Entity.Id) continue;
            if (context.FindComponentByDefinition(entity, "9to1.physics.body") is null) continue;
            var tags = context.ComponentsOf(entity).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
            if (blocked.Length > 0 && !blocked.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase))) continue;
            if (!context.EntityInsideZone(entity, centre, "Box", 0, size)) continue;
            var body = context.FindComponentByDefinition(entity, "9to1.physics.body")!;
            var velocity = body.Vector("Velocity");
            if (Math.Abs(velocity.X) + Math.Abs(velocity.Y) + Math.Abs(velocity.Z) < 1e-6) continue;
            context.Invoke(body, "Rest", new Dictionary<string, JsonElement>());
            context.Emit(component, "OnBlocked", ("entityId", entity.Id));
        }
    }
}

internal sealed class TeleporterBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetNumber("CooldownRemaining", 0);
        component.SetInteger("UseCount", 0);
        _ = context;
    }

    private (double X, double Y, double Z)? Destination(RuntimeContext context, RuntimeComponent component)
    {
        var destinationId = component.Text("DestinationEntityId");
        if (destinationId.Length > 0)
        {
            var destinationEntity = context.FindEntity(destinationId);
            if (destinationEntity is null) return null;
            var position = context.WorldPosition(destinationEntity);
            return (position.X, position.Y, position.Z);
        }
        return component.Vector("Destination");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetDestination":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "destination");
                component.SetVector("Destination", x, y, z);
                component.SetText("DestinationEntityId", "");
                return JsonHelpers.Bool(true);
            }
            case "SetDestinationEntity":
            {
                var id = JsonHelpers.StrFrom(arguments, "entityId");
                if (context.FindEntity(id) is null) return JsonHelpers.Bool(false);
                component.SetText("DestinationEntityId", id);
                return JsonHelpers.Bool(true);
            }
            case "ResetCooldown":
                component.SetNumber("CooldownRemaining", 0);
                return JsonHelpers.Bool(true);
            case "Teleport":
            {
                if (component.Number("CooldownRemaining") > 1e-9)
                {
                    context.Emit(component, "OnRefused", ("reason", "Cooldown"));
                    return JsonHelpers.Bool(false);
                }
                var target = context.FindEntity(JsonHelpers.StrFrom(arguments, "entityId"));
                if (target is null)
                {
                    context.Emit(component, "OnRefused", ("reason", "Target entity is missing."));
                    return JsonHelpers.Bool(false);
                }
                var allowed = JsonHelpers.StringArray(component.Value("AllowedTags"));
                if (allowed.Length > 0)
                {
                    var tags = context.ComponentsOf(target).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
                    if (!allowed.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
                    {
                        context.Emit(component, "OnRefused", ("reason", "Target lacks an allowed tag."));
                        return JsonHelpers.Bool(false);
                    }
                }
                var destination = Destination(context, component);
                if (destination is null)
                {
                    context.Emit(component, "OnRefused", ("reason", "Destination entity is missing."));
                    return JsonHelpers.Bool(false);
                }
                var from = context.WorldPosition(target);
                var rotation = component.Flag("PreserveRotation") ? target.Transform.Rotation : SceneGraphVector3.Zero;
                target.Transform = new SceneGraphTransform(new SceneGraphVector3(destination.Value.X, destination.Value.Y, destination.Value.Z), rotation, target.Transform.Scale);
                var transform = context.FindComponentByDefinition(target, "9to1.core.transform");
                if (transform is not null)
                {
                    transform.SetVector("Position", destination.Value.X, destination.Value.Y, destination.Value.Z);
                    transform.SetVector("Rotation", rotation.X, rotation.Y, rotation.Z);
                }
                component.SetNumber("CooldownRemaining", component.Number("Cooldown"));
                component.SetInteger("UseCount", component.Integer("UseCount") + 1);
                context.Emit(component, "OnTeleported", ("entityId", target.Id),
                    ("from", JsonHelpers.Vec(from.X, from.Y, from.Z)),
                    ("to", JsonHelpers.Vec(destination.Value.X, destination.Value.Y, destination.Value.Z)));
                if (component.Number("Cooldown") > 0)
                    context.Emit(component, "OnCooldownStarted", ("duration", component.Number("Cooldown")));
                return JsonHelpers.Bool(true);
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Number("CooldownRemaining") > 0)
            component.SetNumber("CooldownRemaining", Math.Max(0, component.Number("CooldownRemaining") - deltaSeconds));
    }
}

internal sealed class SequencePlayerBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Playing", false);
        component.SetFlag("Paused", false);
        component.SetNumber("CurrentTime", 0);
        if (component.Flag("PlayOnStart"))
        {
            component.SetFlag("Playing", true);
            component.State["pendingStart"] = true;
        }
        _ = context;
    }

    private static double EffectiveDuration(RuntimeComponent component)
    {
        var configured = component.Number("Duration");
        if (configured > 0) return configured;
        var latest = 0.0;
        if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } cues)
            foreach (var cue in cues.EnumerateArray())
                if (cue.ValueKind == JsonValueKind.Object && cue.TryGetProperty("time", out var time) && time.ValueKind == JsonValueKind.Number)
                    latest = Math.Max(latest, time.GetDouble());
        return Math.Max(1, latest + 1);
    }

    private void StartPlayback(RuntimeContext context, RuntimeComponent component)
    {
        component.SetFlag("Playing", true);
        component.SetFlag("Paused", false);
        component.SetNumber("CurrentTime", 0);
        component.State["firedCues"] = new HashSet<string>(StringComparer.Ordinal);
        context.Emit(component, "OnStarted");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "Play":
                component.State.Remove("pendingStart");
                StartPlayback(context, component);
                return JsonHelpers.Bool(true);
            case "Pause":
                if (!component.Flag("Playing") || component.Flag("Paused")) return JsonHelpers.Bool(false);
                component.SetFlag("Paused", true);
                return JsonHelpers.Bool(true);
            case "Resume":
                if (!component.Flag("Playing") || !component.Flag("Paused")) return JsonHelpers.Bool(false);
                component.SetFlag("Paused", false);
                return JsonHelpers.Bool(true);
            case "Stop":
                component.SetFlag("Playing", false);
                component.SetFlag("Paused", false);
                component.SetNumber("CurrentTime", 0);
                component.State.Remove("pendingStart");
                context.Emit(component, "OnStopped");
                return JsonHelpers.Bool(true);
            case "Seek":
            {
                var time = Math.Clamp(JsonHelpers.NumberFrom(arguments, "time"), 0, EffectiveDuration(component));
                component.SetNumber("CurrentTime", time);
                component.State["firedCues"] = new HashSet<string>(StringComparer.Ordinal);
                return JsonHelpers.Bool(true);
            }
            case "Advance":
                return JsonHelpers.Bool(AdvancePlayback(context, component, Math.Max(0, JsonHelpers.NumberFrom(arguments, "deltaSeconds"))));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    private static bool AdvancePlayback(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Playing") || component.Flag("Paused")) return false;
        var previous = component.Number("CurrentTime");
        var time = previous + deltaSeconds * Math.Max(0.01, component.Number("Speed"));
        var duration = EffectiveDuration(component);
        var fired = component.State.GetValueOrDefault("firedCues") as HashSet<string> ?? new HashSet<string>(StringComparer.Ordinal);
        component.State["firedCues"] = fired;
        if (component.Value("Cues") is { ValueKind: JsonValueKind.Array } cues)
        {
            foreach (var cue in cues.EnumerateArray())
            {
                if (cue.ValueKind != JsonValueKind.Object) continue;
                var cueTime = cue.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : -1;
                var cueName = cue.TryGetProperty("cueName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                if (cueTime < 0 || cueName.Length == 0) continue;
                var key = cueTime.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ":" + cueName;
                if (!fired.Contains(key) && cueTime > previous && cueTime <= time)
                {
                    fired.Add(key);
                    context.Emit(component, "OnCue", ("cueName", cueName), ("time", cueTime));
                }
            }
        }
        if (time >= duration)
        {
            component.SetNumber("CurrentTime", duration);
            context.Emit(component, "OnCompleted");
            if (component.Flag("Loop"))
            {
                component.SetNumber("CurrentTime", time % Math.Max(duration, 1e-6));
                fired.Clear();
            }
            else component.SetFlag("Playing", false);
        }
        else component.SetNumber("CurrentTime", time);
        return true;
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.State.GetValueOrDefault("pendingStart") is true)
        {
            component.State.Remove("pendingStart");
            component.State["firedCues"] = new HashSet<string>(StringComparer.Ordinal);
            context.Emit(component, "OnStarted");
        }
        AdvancePlayback(context, component, deltaSeconds);
    }
}

internal sealed class WindZoneBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "SetStrength":
                component.SetNumber("Strength", JsonHelpers.NumberFrom(arguments, "strength"));
                context.Emit(component, "OnChanged");
                return JsonHelpers.Bool(true);
            case "SetDirection":
            {
                var (x, y, z) = JsonHelpers.VecFrom(arguments, "direction");
                component.SetVector("Direction", x, y, z);
                context.Emit(component, "OnChanged");
                return JsonHelpers.Bool(true);
            }
            case "Enable":
                if (component.Flag("Enabled")) return JsonHelpers.Bool(false);
                component.SetFlag("Enabled", true);
                context.Emit(component, "OnEnabled");
                return JsonHelpers.Bool(true);
            case "Disable":
                if (!component.Flag("Enabled")) return JsonHelpers.Bool(false);
                component.SetFlag("Enabled", false);
                context.Emit(component, "OnDisabled");
                return JsonHelpers.Bool(true);
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (!component.Flag("Enabled")) return;
        var centre = context.WorldPosition(component.Entity);
        var size = component.Vector("Size");
        var dir = component.Vector("Direction");
        var length = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y + dir.Z * dir.Z);
        if (length < 1e-9) return;
        var affected = JsonHelpers.StringArray(component.Value("AffectedTags"));
        var strength = component.Number("Strength");
        _ = deltaSeconds;
        foreach (var entity in context.Entities)
        {
            if (entity.Id == component.Entity.Id) continue;
            var body = context.FindComponentByDefinition(entity, "9to1.physics.body");
            if (body is null) continue;
            if (affected.Length > 0)
            {
                var tags = context.ComponentsOf(entity).SelectMany(item => JsonHelpers.StringArray(item.Value("Tags"))).ToArray();
                if (!affected.Any(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase))) continue;
            }
            if (!context.EntityInsideZone(entity, centre, "Box", 0, size)) continue;
            var turbulence = component.Number("Turbulence");
            var factor = strength * (1 + Math.Sin(context.NextSpawnIndex() * 1.3) * turbulence * 0.01);
            context.Invoke(body, "ApplyForce", new Dictionary<string, JsonElement>
            {
                ["force"] = JsonHelpers.Vec(dir.X / length * factor, dir.Y / length * factor, dir.Z / length * factor)
            });
        }
    }
}

internal sealed class GameModeBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetText("State", "Lobby");
        component.SetNumber("Elapsed", 0);
        _ = context;
    }

    private static bool SetState(RuntimeContext context, RuntimeComponent component, string state)
    {
        var previous = component.Text("State");
        if (previous == state) return true;
        component.SetText("State", state);
        context.Emit(component, "OnStateChanged", ("previous", previous), ("current", state));
        return true;
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "StartMatch":
                if (component.Text("State") == "Playing") return JsonHelpers.Bool(false);
                SetState(context, component, "Playing");
                component.SetNumber("Elapsed", 0);
                context.Emit(component, "OnMatchStarted");
                return JsonHelpers.Bool(true);
            case "BeginStarting":
                if (component.Text("State") is not ("Lobby" or "Ended")) return JsonHelpers.Bool(false);
                SetState(context, component, "Starting");
                return JsonHelpers.Bool(true);
            case "EndMatch":
            {
                if (component.Text("State") == "Ended") return JsonHelpers.Bool(false);
                var reason = JsonHelpers.StrFrom(arguments, "reason", "Completed");
                SetState(context, component, "Ended");
                context.Emit(component, "OnMatchEnded", ("reason", reason));
                return JsonHelpers.Bool(true);
            }
            case "ResetMatch":
                component.SetNumber("Elapsed", 0);
                SetState(context, component, "Lobby");
                return JsonHelpers.Bool(true);
            case "Advance":
            {
                var delta = Math.Max(0, JsonHelpers.NumberFrom(arguments, "deltaSeconds"));
                return JsonHelpers.Bool(AdvanceMatch(context, component, delta));
            }
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }

    private static bool AdvanceMatch(RuntimeContext context, RuntimeComponent component, double deltaSeconds)
    {
        if (component.Text("State") != "Playing") return false;
        var elapsed = component.Number("Elapsed") + deltaSeconds;
        component.SetNumber("Elapsed", elapsed);
        var duration = component.Number("MatchDuration");
        if (duration > 0 && elapsed >= duration)
        {
            SetState(context, component, "Ended");
            context.Emit(component, "OnMatchEnded", ("reason", "TimeExpired"));
        }
        return true;
    }

    public override void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds) =>
        AdvanceMatch(context, component, deltaSeconds);
}

internal sealed class ScoreTrackerBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetNumber("LastDelta", 0);
        _ = context;
    }

    private static void Change(RuntimeContext context, RuntimeComponent component, double newScore, double delta)
    {
        component.SetNumber("Score", Math.Max(0, newScore));
        component.SetNumber("LastDelta", delta);
        context.Emit(component, "OnScoreChanged", ("score", component.Number("Score")), ("delta", delta));
        var limit = component.Number("ScoreLimit");
        if (limit > 0 && component.Number("Score") >= limit)
            context.Emit(component, "OnScoreLimitReached");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "AddScore":
            {
                var amount = JsonHelpers.NumberFrom(arguments, "amount");
                var team = JsonHelpers.StrFrom(arguments, "team");
                component.SetNumber("LastDelta", amount);
                if (team.Length == 0)
                {
                    Change(context, component, component.Number("Score") + amount, amount);
                    return JsonHelpers.Bool(true);
                }
                var teams = new List<(string Name, double Score)>();
                var found = false;
                if (component.Value("TeamScores") is { ValueKind: JsonValueKind.Array } existing)
                {
                    foreach (var entry in existing.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object) continue;
                        var name = entry.TryGetProperty("teamName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        var score = entry.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
                        if (string.Equals(name, team, StringComparison.OrdinalIgnoreCase)) { score = Math.Max(0, score + amount); found = true; }
                        teams.Add((name, score));
                    }
                }
                if (!found) teams.Add((team, Math.Max(0, amount)));
                component.Set("TeamScores", JsonSerializer.SerializeToElement(teams.Select(item => new Dictionary<string, object?>
                {
                    ["teamName"] = item.Name, ["score"] = item.Score
                }).ToArray()));
                var newScore = teams.First(item => string.Equals(item.Name, team, StringComparison.OrdinalIgnoreCase)).Score;
                context.Emit(component, "OnScoreChanged", ("score", newScore), ("delta", amount));
                var limit = component.Number("ScoreLimit");
                if (limit > 0 && newScore >= limit) context.Emit(component, "OnScoreLimitReached");
                return JsonHelpers.Bool(true);
            }
            case "GetScore":
            {
                var team = JsonHelpers.StrFrom(arguments, "team");
                if (team.Length == 0) return JsonHelpers.Num(component.Number("Score"));
                if (component.Value("TeamScores") is { ValueKind: JsonValueKind.Array } existing)
                    foreach (var entry in existing.EnumerateArray())
                        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("teamName", out var n) && n.ValueKind == JsonValueKind.String
                            && string.Equals(n.GetString(), team, StringComparison.OrdinalIgnoreCase)
                            && entry.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number)
                            return JsonHelpers.Num(s.GetDouble());
                return JsonHelpers.Num(0);
            }
            case "ResetScores":
                component.SetNumber("Score", 0);
                component.SetNumber("LastDelta", 0);
                if (component.Value("TeamScores") is { ValueKind: JsonValueKind.Array } teamArray)
                {
                    var names = new List<string>();
                    foreach (var entry in teamArray.EnumerateArray())
                        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("teamName", out var n) && n.ValueKind == JsonValueKind.String)
                            names.Add(n.GetString() ?? "");
                    component.Set("TeamScores", JsonSerializer.SerializeToElement(names.Select(name => new Dictionary<string, object?>
                    {
                        ["teamName"] = name, ["score"] = 0.0
                    }).ToArray()));
                }
                return JsonHelpers.Bool(true);
            case "IsLimitReached":
                return JsonHelpers.Bool(component.Number("ScoreLimit") > 0 && component.Number("Score") >= component.Number("ScoreLimit"));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}

internal sealed class ObjectiveBehaviour : ComponentBehaviour
{
    public override void Initialize(RuntimeContext context, RuntimeComponent component)
    {
        component.SetNumber("CurrentProgress", 0);
        component.SetFlag("Completed", false);
        _ = context;
    }

    private static void Complete(RuntimeContext context, RuntimeComponent component)
    {
        if (component.Flag("Completed")) return;
        component.SetFlag("Completed", true);
        component.SetNumber("CurrentProgress", component.Number("RequiredProgress"));
        context.Emit(component, "OnProgress", ("current", component.Number("CurrentProgress")), ("required", component.Number("RequiredProgress")));
        context.Emit(component, "OnCompleted");
    }

    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        switch (method)
        {
            case "AddProgress":
            {
                if (component.Flag("Completed")) return JsonHelpers.Num(component.Number("CurrentProgress"));
                var required = component.Number("RequiredProgress");
                var next = Math.Clamp(component.Number("CurrentProgress") + JsonHelpers.NumberFrom(arguments, "amount"), 0, required);
                component.SetNumber("CurrentProgress", next);
                context.Emit(component, "OnProgress", ("current", next), ("required", required));
                if (component.Flag("AutoComplete") && next >= required - 1e-9) Complete(context, component);
                return JsonHelpers.Num(next);
            }
            case "Complete":
                Complete(context, component);
                return JsonHelpers.Bool(true);
            case "Reset":
                component.SetFlag("Completed", false);
                component.SetNumber("CurrentProgress", 0);
                context.Emit(component, "OnReset");
                return JsonHelpers.Bool(true);
            case "ProgressFraction":
                return JsonHelpers.Num(Math.Clamp(component.Number("CurrentProgress") / Math.Max(1e-9, component.Number("RequiredProgress")), 0, 1));
            default:
                return base.Invoke(context, component, method, arguments);
        }
    }
}
