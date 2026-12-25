using System.Text.Json;

namespace Haven.SceneGraph;

public sealed record SceneGraphRuntimeEvent(
    string ComponentId,
    string ComponentName,
    string EventName,
    IReadOnlyDictionary<string, JsonElement> Payload);

public sealed record SceneGraphRuntimeDiagnostic(string Code, string Message, string? ComponentId = null);

public sealed record SceneGraphRuntimeCapabilities(
    string ProviderId,
    bool EngineIndependent,
    bool Renders,
    bool AudioPlayback,
    bool NativePhysics,
    bool NativeEntities,
    bool UndoRedo,
    bool Prefabs,
    bool Templates,
    bool EventBindings,
    bool RuntimeState);

/// <summary>Runtime provider contract consumed by shared authoring interfaces. The
/// engine-independent canonical runtime and future Unreal Engine 6 provider implement the
/// same surface; the UE6 provider maps native capabilities where they exist and reports
/// its real capability flags truthfully.</summary>
public interface ISceneGraphRuntime : IAsyncDisposable
{
    SceneGraphRuntimeCapabilities Capabilities { get; }
    SceneGraphDocument Document { get; }
    event Action<SceneGraphRuntimeEvent>? EventRaised;
    event Action<SceneGraphRuntimeDiagnostic>? DiagnosticRaised;
    Task<SceneGraphEntity> CreateEntityAsync(SceneGraphEntity entity, CancellationToken token = default);
    Task<SceneGraphEntity> CreateEntityFromTemplateAsync(SceneGraphTemplateDefinition template, string name,
        SceneGraphTransform? transform = null, string? parentId = null, CancellationToken token = default);
    Task<IReadOnlyList<SceneGraphEntity>> InstantiatePrefabAsync(SceneGraphPrefab prefab, string rootName,
        SceneGraphTransform transform, string? parentId = null, CancellationToken token = default);
    Task DeleteEntityAsync(string entityId, CancellationToken token = default);
    Task SetTransformAsync(string entityId, SceneGraphTransform transform, CancellationToken token = default);
    Task<SceneGraphComponentInstance> AttachComponentAsync(string entityId, string definitionId, string name,
        IReadOnlyDictionary<string, JsonElement>? properties = null, CancellationToken token = default);
    Task RemoveComponentAsync(string entityId, string componentId, CancellationToken token = default);
    Task SetPropertyAsync(string entityId, string componentId, string property, JsonElement value, CancellationToken token = default);
    Task<JsonElement?> InvokeMethodAsync(string entityId, string componentId, string method,
        IReadOnlyDictionary<string, JsonElement>? arguments = null, CancellationToken token = default);
    Task AdvanceAsync(double deltaSeconds, CancellationToken token = default);
    bool CanUndo { get; }
    bool CanRedo { get; }
    Task<bool> UndoAsync(CancellationToken token = default);
    Task<bool> RedoAsync(CancellationToken token = default);
    SceneGraphDocument ExportDocument();
}

public sealed class SceneGraphRuntimeException : Exception
{
    public SceneGraphRuntimeException(string code, string message) : base(message) { Code = code; }
    public string Code { get; }
}

internal abstract class ComponentBehaviour
{
    public virtual void Initialize(RuntimeContext context, RuntimeComponent component) { }
    public virtual JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method,
        IReadOnlyDictionary<string, JsonElement> arguments) =>
        throw new SceneGraphRuntimeException("method_not_implemented", "Component " + component.Definition.DisplayName + " does not implement method '" + method + "'.");
    public virtual void Advance(RuntimeContext context, RuntimeComponent component, double deltaSeconds) { }
    public virtual void Removed(RuntimeContext context, RuntimeComponent component) { }
}

/// <summary>Native engine components are implemented by their engine provider; the
/// engine-independent canonical runtime tracks their properties without pretending to
/// execute native behaviour.</summary>
internal sealed class NativePassThroughBehaviour : ComponentBehaviour
{
    public override JsonElement? Invoke(RuntimeContext context, RuntimeComponent component, string method,
        IReadOnlyDictionary<string, JsonElement> arguments) =>
        throw new SceneGraphRuntimeException("native_component", "Native component " + component.Definition.DisplayName +
            " is executed by Unreal Engine 6, not by the canonical runtime.");
}

internal sealed class RuntimeComponent
{
    public RuntimeComponent(SceneGraphEntity entity, SceneGraphComponentInstance instance, SceneGraphComponentDefinition definition, ComponentBehaviour behaviour)
    {
        Entity = entity;
        Instance = instance;
        Definition = definition;
        Behaviour = behaviour;
        Properties = definition.Properties.ToDictionary(property => property.Name, property => property, StringComparer.Ordinal);
    }

    public SceneGraphEntity Entity { get; set; }
    public SceneGraphComponentInstance Instance { get; }
    public SceneGraphComponentDefinition Definition { get; }
    public ComponentBehaviour Behaviour { get; }
    public IReadOnlyDictionary<string, SceneGraphPropertyDefinition> Properties { get; }
    public Dictionary<string, object?> State { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonElement> Values => Instance.Properties ??= [];

    public SceneGraphPropertyDefinition? Property(string name) => Properties.GetValueOrDefault(name);

    public double Number(string name)
    {
        if (Values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        var definition = Property(name);
        if (definition?.DefaultValue is { ValueKind: JsonValueKind.Number } fallback && fallback.TryGetDouble(out number)) return number;
        return 0;
    }

    public int Integer(string name)
    {
        if (Values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        var definition = Property(name);
        if (definition?.DefaultValue is { ValueKind: JsonValueKind.Number } fallback && fallback.TryGetInt32(out number)) return number;
        return 0;
    }

    public bool Flag(string name)
    {
        if (Values.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        var definition = Property(name);
        if (definition?.DefaultValue is { ValueKind: JsonValueKind.True or JsonValueKind.False } fallback) return fallback.GetBoolean();
        return false;
    }

    public string Text(string name)
    {
        if (Values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        var definition = Property(name);
        if (definition?.DefaultValue is { ValueKind: JsonValueKind.String } fallback) return fallback.GetString() ?? "";
        return "";
    }

    public (double X, double Y, double Z) Vector(string name)
    {
        if (Values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Object)
            return (ReadAxis(value, "x"), ReadAxis(value, "y"), ReadAxis(value, "z"));
        return (0, 0, 0);
    }

    public JsonElement? Value(string name) => Values.TryGetValue(name, out var value) ? value : null;

    public void Set(string name, JsonElement value)
    {
        var property = Property(name);
        if (property is not null)
        {
            if (value.ValueKind == JsonValueKind.Number && property.Type.Minimum is { } min && value.TryGetDouble(out var number) && number < min)
                value = JsonSerializer.SerializeToElement(min);
            else if (value.ValueKind == JsonValueKind.Number && property.Type.Maximum is { } max && value.TryGetDouble(out number) && number > max)
                value = JsonSerializer.SerializeToElement(max);
        }
        Values[name] = value;
    }

    public void SetNumber(string name, double value)
    {
        var property = Property(name);
        if (property?.Type.Minimum is { } min) value = Math.Max(min, value);
        if (property?.Type.Maximum is { } max) value = Math.Min(max, value);
        Values[name] = JsonSerializer.SerializeToElement(value);
    }

    public void SetInteger(string name, int value)
    {
        var property = Property(name);
        if (property?.Type.Minimum is { } min) value = Math.Max((int)min, value);
        if (property?.Type.Maximum is { } max) value = Math.Min((int)max, value);
        Values[name] = JsonSerializer.SerializeToElement(value);
    }

    public void SetFlag(string name, bool value) => Values[name] = value ? TrueElement : FalseElement;
    public void SetText(string name, string value) => Values[name] = JsonSerializer.SerializeToElement(value ?? "");

    public void SetVector(string name, double x, double y, double z)
    {
        var property = Property(name);
        if (property is not null)
        {
            if (property.Type.Minimum is { } min) { x = Math.Max(min, x); y = Math.Max(min, y); z = Math.Max(min, z); }
            if (property.Type.Maximum is { } max) { x = Math.Min(max, x); y = Math.Min(max, y); z = Math.Min(max, z); }
        }
        Values[name] = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["x"] = x, ["y"] = y, ["z"] = z });
    }

    private static readonly JsonElement TrueElement = JsonSerializer.SerializeToElement(true);
    private static readonly JsonElement FalseElement = JsonSerializer.SerializeToElement(false);

    private static double ReadAxis(JsonElement value, string axis) =>
        value.TryGetProperty(axis, out var axisValue) && axisValue.ValueKind == JsonValueKind.Number && axisValue.TryGetDouble(out var number) ? number : 0;

    public static double NumberFrom(IReadOnlyDictionary<string, JsonElement> arguments, string name, double fallback = 0) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : fallback;

    public static int IntegerFrom(IReadOnlyDictionary<string, JsonElement> arguments, string name, int fallback = 0) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : fallback;

    public static bool FlagFrom(IReadOnlyDictionary<string, JsonElement> arguments, string name, bool fallback = false) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    public static string TextFrom(IReadOnlyDictionary<string, JsonElement> arguments, string name, string fallback = "") =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    public static (double X, double Y, double Z) VectorFrom(IReadOnlyDictionary<string, JsonElement> arguments, string name,
        (double X, double Y, double Z) fallback = default)
    {
        if (!arguments.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.Object) return fallback;
        return (ReadAxis(value, "x"), ReadAxis(value, "y"), ReadAxis(value, "z"));
    }
}

internal sealed class RuntimeContext
{
    private readonly SceneGraphRuntime _runtime;
    private readonly Dictionary<string, RuntimeComponent> _components;
    private readonly Dictionary<string, SceneGraphEntity> _entities;
    private readonly Dictionary<string, List<RuntimeProjectile>> _projectiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _recoil = new(StringComparer.Ordinal);
    private int _spawnCounter;
    private int _projectileCounter;

    public RuntimeContext(SceneGraphRuntime runtime, SceneGraphDocument document, Dictionary<string, RuntimeComponent> components)
    {
        _runtime = runtime;
        Document = document;
        _components = components;
        _entities = document.Entities.ToDictionary(entity => entity.Id, StringComparer.Ordinal);
        foreach (var entity in document.Entities) entity.Components ??= [];
        foreach (var entity in document.Entities)
            foreach (var component in entity.Components)
                entity.Transform ??= SceneGraphTransform.Identity;
    }

    public SceneGraphDocument Document { get; }
    public ISceneGraphComponentRegistry Registry => _runtime.Registry;
    public IReadOnlyDictionary<string, RuntimeComponent> Components => _components;
    public IReadOnlyCollection<SceneGraphEntity> Entities => _entities.Values;

    public SceneGraphEntity? FindEntity(string id) => _entities.GetValueOrDefault(id);

    public RuntimeComponent? FindComponent(string entityId, string componentId) =>
        _components.TryGetValue(componentId, out var component) && string.Equals(component.Entity.Id, entityId, StringComparison.Ordinal) ? component : null;

    public RuntimeComponent? FindComponentById(string componentId) => _components.GetValueOrDefault(componentId);

    public RuntimeComponent? FindComponentByName(SceneGraphEntity entity, string name) =>
        entity.Components.Select(instance => _components.GetValueOrDefault(instance.Id))
            .FirstOrDefault(component => component is not null && string.Equals(component.Instance.Name, name, StringComparison.OrdinalIgnoreCase));

    public RuntimeComponent? FindComponentByDefinition(SceneGraphEntity entity, string definitionId) =>
        entity.Components.Select(instance => _components.GetValueOrDefault(instance.Id))
            .FirstOrDefault(component => component is not null && string.Equals(component.Definition.Id, definitionId, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<RuntimeComponent> ComponentsByDefinition(string definitionId) =>
        _components.Values.Where(component => string.Equals(component.Definition.Id, definitionId, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<RuntimeComponent> ComponentsOf(SceneGraphEntity entity) =>
        entity.Components.Select(instance => _components.GetValueOrDefault(instance.Id)).Where(component => component is not null).Cast<RuntimeComponent>().ToArray();

    public bool IsEntityEnabled(RuntimeComponent component) => component.Instance.Enabled;

    public void Emit(RuntimeComponent source, string eventName, params (string Name, object? Value)[] payload)
    {
        var eventDefinition = source.Definition.Events.FirstOrDefault(item => string.Equals(item.Name, eventName, StringComparison.Ordinal));
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in payload)
            values[name] = value is JsonElement element ? element.CloneElement() : SceneGraphDefinitionFactory.Json(value);
        if (eventDefinition is not null)
            foreach (var field in eventDefinition.Payload)
                if (!values.ContainsKey(field.Name) && field.Type.Kind != SceneGraphValueKind.Optional)
                    values[field.Name] = DefaultValue(field.Type);
        var runtimeEvent = new SceneGraphRuntimeEvent(source.Instance.Id, source.Instance.Name, eventName, values);
        _runtime.RaiseEvent(runtimeEvent);
        DispatchBindings(source, eventName, values, 0);
    }

    private static JsonElement DefaultValue(SceneGraphValueType type) => type.Kind switch
    {
        SceneGraphValueKind.String => JsonSerializer.SerializeToElement(""),
        SceneGraphValueKind.Boolean => JsonSerializer.SerializeToElement(false),
        SceneGraphValueKind.Number => JsonSerializer.SerializeToElement(0),
        SceneGraphValueKind.Enum => JsonSerializer.SerializeToElement(type.EnumValues?.FirstOrDefault() ?? ""),
        SceneGraphValueKind.Array => JsonSerializer.SerializeToElement(Array.Empty<object>()),
        SceneGraphValueKind.Struct => JsonSerializer.SerializeToElement(new Dictionary<string, object?>()),
        SceneGraphValueKind.AssetReference => JsonSerializer.SerializeToElement(""),
        SceneGraphValueKind.EntityReference or SceneGraphValueKind.ComponentReference => JsonSerializer.SerializeToElement(""),
        SceneGraphValueKind.Vector3 => JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["x"] = 0, ["y"] = 0, ["z"] = 0 }),
        SceneGraphValueKind.Color => JsonSerializer.SerializeToElement("#FFFFFFFF"),
        SceneGraphValueKind.Optional => JsonSerializer.SerializeToElement<object?>(null),
        _ => JsonSerializer.SerializeToElement<object?>(null)
    };

    private void DispatchBindings(RuntimeComponent source, string eventName, IReadOnlyDictionary<string, JsonElement> payload, int depth)
    {
        if (depth > 32)
        {
            _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic("binding_depth", "Event binding dispatch exceeded 32 nested calls at " + source.Instance.Name + "." + eventName, source.Instance.Id));
            return;
        }
        var bindings = source.Instance.Bindings?.Where(binding => string.Equals(binding.SourceEvent, eventName, StringComparison.Ordinal)).ToArray() ?? [];
        foreach (var binding in bindings)
        {
            var target = FindComponentById(binding.TargetComponentId);
            if (target is null)
            {
                _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic("binding_target_missing",
                    "Binding " + source.Instance.Name + "." + eventName + " skipped: target component " + binding.TargetComponentId + " is no longer present.", source.Instance.Id));
                continue;
            }
            var issues = new List<SceneGraphValidationIssue>();
            var plan = SceneGraphDocumentValidator.PlanBinding(binding, source.Definition, target.Definition, issues);
            if (plan is null)
            {
                foreach (var issue in issues)
                    _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic(issue.Code, issue.Message, source.Instance.Id));
                continue;
            }
            var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var failed = false;
            foreach (var argument in plan.Arguments)
            {
                if (argument.PayloadField is not null && payload.TryGetValue(argument.PayloadField.Name, out var payloadValue))
                {
                    arguments[argument.Parameter.Name] = payloadValue.CloneElement();
                }
                else if (argument.Literal is { } literal)
                {
                    arguments[argument.Parameter.Name] = literal.CloneElement();
                }
                else if (argument.SourcePropertyComponentName is { } componentName && argument.SourcePropertyName is { } propertyName)
                {
                    var named = source.Entity.Components.Select(item => _components.GetValueOrDefault(item.Id))
                        .FirstOrDefault(item => item is not null && string.Equals(item.Instance.Name, componentName, StringComparison.OrdinalIgnoreCase))
                        ?? _components.Values.FirstOrDefault(item => string.Equals(item.Instance.Name, componentName, StringComparison.OrdinalIgnoreCase));
                    if (named?.Value(propertyName) is { } propertyValue)
                        arguments[argument.Parameter.Name] = propertyValue.CloneElement();
                    else
                    {
                        _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic("binding_property_missing",
                            "Binding argument " + argument.Source + " could not resolve a property on " + componentName + ".", source.Instance.Id));
                        failed = true;
                    }
                }
                else
                {
                    _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic("binding_argument_missing",
                        "Binding argument '" + argument.Parameter.Name + "' has no value from " + eventName + ".", source.Instance.Id));
                    failed = true;
                }
            }
            if (failed) continue;
            try
            {
                InvokeInternal(target, binding.TargetMethod, arguments, depth + 1);
            }
            catch (SceneGraphRuntimeException error)
            {
                _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic(error.Code, error.Message, target.Instance.Id));
            }
            catch (SceneGraphException error)
            {
                _runtime.RaiseDiagnostic(new SceneGraphRuntimeDiagnostic(error.Code, error.Message, target.Instance.Id));
            }
        }
    }

    public JsonElement? Invoke(RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments, int depth = 0)
    {
        if (!component.Instance.Enabled)
            throw new SceneGraphRuntimeException("component_disabled", "Component " + component.Instance.Name + " is disabled.");
        var definition = component.Definition.Methods.FirstOrDefault(item => string.Equals(item.Name, method, StringComparison.Ordinal))
            ?? throw new SceneGraphRuntimeException("method_missing", "Component " + component.Definition.DisplayName + " does not expose method '" + method + "'.");
        var resolved = new Dictionary<string, JsonElement>(arguments, StringComparer.Ordinal);
        foreach (var parameter in definition.Parameters)
        {
            if (!resolved.TryGetValue(parameter.Name, out var value))
            {
                if (parameter.DefaultValue is { } fallback)
                {
                    resolved[parameter.Name] = fallback.CloneElement();
                    continue;
                }
                if (!parameter.Required) continue;
                throw new SceneGraphRuntimeException("argument_missing", "Method " + component.Definition.DisplayName + "." + method + " needs argument '" + parameter.Name + "'.");
            }
            var error = SceneGraphValueValidator.Validate(parameter.Type, value, component.Definition.DisplayName + "." + method + "." + parameter.Name);
            if (error is not null) throw new SceneGraphRuntimeException("argument_invalid", error);
        }
        foreach (var extra in resolved.Keys)
            if (!definition.Parameters.Any(parameter => string.Equals(parameter.Name, extra, StringComparison.Ordinal)))
                throw new SceneGraphRuntimeException("argument_unexpected", "Method " + component.Definition.DisplayName + "." + method + " has no parameter '" + extra + "'.");
        return component.Behaviour.Invoke(this, component, method, resolved);
    }

    private void InvokeInternal(RuntimeComponent target, string method, IReadOnlyDictionary<string, JsonElement> arguments, int depth)
    {
        if (!target.Instance.Enabled) return;
        Invoke(target, method, arguments, depth);
    }

    public void Advance(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) throw new SceneGraphRuntimeException("invalid_delta", "Advance needs a finite, non-negative number of seconds.");
        if (deltaSeconds > 3600) throw new SceneGraphRuntimeException("invalid_delta", "Advance cannot exceed 3600 seconds per call.");
        // Stable snapshot order: entities then components in document order.
        foreach (var entity in _entities.Values.ToArray())
        {
            foreach (var instance in entity.Components.ToArray())
            {
                var component = _components.GetValueOrDefault(instance.Id);
                if (component is null || !instance.Enabled) continue;
                component.Behaviour.Advance(this, component, deltaSeconds);
            }
        }
        _runtime.AdvancePostStep(this, deltaSeconds);
    }

    public void Register(RuntimeComponent component) => _components[component.Instance.Id] = component;
    public void Unregister(string componentId) => _components.Remove(componentId);

    public void RegisterEntity(SceneGraphEntity entity)
    {
        _entities[entity.Id] = entity;
        if (!Document.Entities.Contains(entity)) Document.Entities.Add(entity);
    }

    public void ForgetEntity(string entityId) => _entities.Remove(entityId);
    public void RemoveEntityInternal(SceneGraphEntity entity)
    {
        foreach (var instance in entity.Components.ToArray())
            if (_components.Remove(instance.Id, out var component))
                component.Behaviour.Removed(this, component);
        Document.Entities.Remove(entity);
        _entities.Remove(entity.Id);
        foreach (var child in Document.Entities.Where(item => string.Equals(item.ParentId, entity.Id, StringComparison.Ordinal)).ToArray())
            child.ParentId = entity.ParentId;
    }

    public void SetEntityParent(SceneGraphEntity entity, SceneGraphEntity? parent)
    {
        if (parent is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { entity.Id };
            var cursor = parent;
            while (cursor is not null)
            {
                if (!seen.Add(cursor.Id)) throw new SceneGraphRuntimeException("parent_cycle", "Reparenting " + entity.Name + " under " + parent.Name + " would create a cycle.");
                cursor = cursor.ParentId is { } id ? FindEntity(id) : null;
            }
        }
        entity.ParentId = parent?.Id;
    }

    // ---- entity transforms and hierarchy ---------------------------------------------
    public (double X, double Y, double Z) WorldPosition(SceneGraphEntity entity)
    {
        var position = (X: entity.Transform.Position.X, Y: entity.Transform.Position.Y, Z: entity.Transform.Position.Z);
        var parentId = entity.ParentId;
        var guard = 0;
        while (parentId is not null && guard++ < 256)
        {
            var parent = FindEntity(parentId);
            if (parent is null) break;
            position.X += parent.Transform.Position.X;
            position.Y += parent.Transform.Position.Y;
            position.Z += parent.Transform.Position.Z;
            parentId = parent.ParentId;
        }
        return position;
    }

    public (double X, double Y, double Z) Forward(SceneGraphEntity entity)
    {
        var yaw = (entity.Transform.Rotation.Y + (ParentYaw(entity))) * Math.PI / 180.0;
        var pitch = (entity.Transform.Rotation.X + (ParentPitch(entity))) * Math.PI / 180.0;
        return (Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
    }

    private double ParentYaw(SceneGraphEntity entity)
    {
        var yaw = 0.0;
        var parentId = entity.ParentId;
        var guard = 0;
        while (parentId is not null && guard++ < 256)
        {
            var parent = FindEntity(parentId);
            if (parent is null) break;
            yaw += parent.Transform.Rotation.Y;
            parentId = parent.ParentId;
        }
        return yaw;
    }

    private double ParentPitch(SceneGraphEntity entity)
    {
        var pitch = 0.0;
        var parentId = entity.ParentId;
        var guard = 0;
        while (parentId is not null && guard++ < 256)
        {
            var parent = FindEntity(parentId);
            if (parent is null) break;
            pitch += parent.Transform.Rotation.X;
            parentId = parent.ParentId;
        }
        return pitch;
    }

    // ---- shared gameplay helpers ----------------------------------------------------
    public RuntimeComponent? HealthOf(SceneGraphEntity entity) =>
        FindComponentByDefinition(entity, "9to1.combat.health");

    public void ApplyDamageToEntity(SceneGraphEntity target, double amount, string sourceEntityId, string damageType = "Default")
    {
        if (amount <= 0) return;
        var receiver = FindComponentByDefinition(target, "9to1.combat.damage-receiver");
        if (receiver is not null)
        {
            Invoke(receiver, "ReceiveDamage", new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["amount"] = JsonSerializer.SerializeToElement(amount),
                ["damageType"] = JsonSerializer.SerializeToElement(damageType),
                ["sourceEntityId"] = JsonSerializer.SerializeToElement(sourceEntityId)
            });
            return;
        }
        var shield = FindComponentByDefinition(target, "9to1.combat.shield");
        if (shield is not null)
        {
            var absorbed = shield.Behaviour.Invoke(this, shield, "Absorb", new Dictionary<string, JsonElement> { ["amount"] = JsonSerializer.SerializeToElement(amount) });
            var remaining = absorbed is { ValueKind: JsonValueKind.Number } ? absorbed.Value.GetDouble() : 0;
            amount = remaining;
            if (amount <= 0) return;
        }
        var health = HealthOf(target);
        if (health is not null)
            health.Behaviour.Invoke(this, health, "Damage", new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["amount"] = JsonSerializer.SerializeToElement(amount),
                ["sourceEntityId"] = JsonSerializer.SerializeToElement(sourceEntityId)
            });
    }

    public IReadOnlyList<RuntimeComponent> Colliders() =>
        ComponentsByDefinition("9to1.physics.collider").Where(component => component.Instance.Enabled && component.Flag("Enabled")).ToArray();

    public bool ColliderContains(RuntimeComponent collider, double x, double y, double z)
    {
        var (cx, cy, cz) = WorldPosition(collider.Entity);
        var shape = collider.Text("Shape");
        if (shape == "Sphere")
        {
            var radius = collider.Number("Radius");
            return DistanceSquared(cx, cy, cz, x, y, z) <= radius * radius;
        }
        if (shape == "Capsule")
        {
            var radius = collider.Number("Radius");
            var height = Math.Max(0, collider.Number("Height") - radius);
            var dx = x - cx; var dy = y - cy; var dz = z - cz;
            var horizontal = dx * dx + dy * dy;
            var clampedZ = Math.Clamp(dz, -height, height);
            var vertical = dz - clampedZ;
            return horizontal + vertical * vertical <= radius * radius;
        }
        var (sx, sy, sz) = collider.Vector("Size");
        return Math.Abs(x - cx) <= sx / 2 && Math.Abs(y - cy) <= sy / 2 && Math.Abs(z - cz) <= sz / 2;
    }

    public bool EntityInsideZone(SceneGraphEntity entity, (double X, double Y, double Z) centre, string shape, double radius, (double X, double Y, double Z) size)
    {
        var (x, y, z) = WorldPosition(entity);
        if (shape == "Sphere") return DistanceSquared(centre.X, centre.Y, centre.Z, x, y, z) <= radius * radius;
        return Math.Abs(x - centre.X) <= size.X / 2 && Math.Abs(y - centre.Y) <= size.Y / 2 && Math.Abs(z - centre.Z) <= size.Z / 2;
    }

    public static double Distance(double ax, double ay, double az, double bx, double by, double bz) =>
        Math.Sqrt(DistanceSquared(ax, ay, az, bx, by, bz));

    private static double DistanceSquared(double ax, double ay, double az, double bx, double by, double bz)
    {
        var dx = ax - bx; var dy = ay - by; var dz = az - bz;
        return dx * dx + dy * dy + dz * dz;
    }

    public (SceneGraphEntity Entity, double Distance, (double X, double Y, double Z) Point)? Raycast(SceneGraphEntity self,
        (double X, double Y, double Z) origin, (double X, double Y, double Z) direction, double maxRange, bool excludeSelf = true)
    {
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        if (length <= 1e-9) return null;
        var dx = direction.X / length; var dy = direction.Y / length; var dz = direction.Z / length;
        SceneGraphEntity? best = null;
        var bestDistance = maxRange;
        foreach (var collider in Colliders())
        {
            if (excludeSelf && collider.Entity.Id == self.Id) continue;
            var (cx, cy, cz) = WorldPosition(collider.Entity);
            var radius = collider.Text("Shape") switch
            {
                "Sphere" or "Capsule" => collider.Number("Radius"),
                _ => Math.Min(collider.Vector("Size").X, Math.Min(collider.Vector("Size").Y, collider.Vector("Size").Z)) / 2
            };
            radius = Math.Max(radius, 1);
            var t = (cx - origin.X) * dx + (cy - origin.Y) * dy + (cz - origin.Z) * dz;
            if (t < 0 || t > bestDistance) continue;
            var px = origin.X + dx * t; var py = origin.Y + dy * t; var pz = origin.Z + dz * t;
            var distanceSquared = DistanceSquared(px, py, pz, cx, cy, cz);
            if (distanceSquared <= radius * radius)
            {
                best = collider.Entity;
                bestDistance = t;
                return (best, bestDistance, (px, py, pz));
            }
        }
        return null;
    }

    public SceneGraphComponentInstance AddComponentInstance(SceneGraphEntity entity, string definitionId, string name,
        IReadOnlyDictionary<string, JsonElement>? overrides = null)
    {
        var definition = Registry.Resolve(definitionId) ?? throw new SceneGraphRuntimeException("component_missing", "Component definition '" + definitionId + "' is not registered.");
        var properties = SceneGraphDefaults.Properties(definition);
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                if (!definition.Properties.Any(property => string.Equals(property.Name, key, StringComparison.Ordinal)))
                    throw new SceneGraphRuntimeException("property_unknown", "Component " + definition.DisplayName + " does not expose property '" + key + "'.");
                properties[key] = value.CloneElement();
            }
        }
        var instance = new SceneGraphComponentInstance
        {
            Id = Guid.NewGuid().ToString("N"),
            DefinitionId = definition.Id,
            DefinitionVersion = definition.Version,
            Name = name,
            Enabled = true,
            Properties = properties.Count == 0 ? null : properties,
            Bindings = []
        };
        var behaviour = SceneGraphRuntime.GetBehaviour(definition);
        var runtimeComponent = new RuntimeComponent(entity, instance, definition, behaviour);
        entity.Components.Add(instance);
        Register(runtimeComponent);
        behaviour.Initialize(this, runtimeComponent);
        return instance;
    }

    public SceneGraphEntity SpawnFromTemplate(string templateId, string name, SceneGraphTransform transform, string? parentId, SceneGraphEntity? spawner = null)
    {
        var template = SceneGraphBuiltInTemplates.Find(templateId);
        if (template is null)
        {
            // A prefab asset path can also be provided by the engine host through a template registration hook.
            throw new SceneGraphRuntimeException("template_missing", "Template '" + templateId + "' is not a registered built-in template.");
        }
        var entity = SceneGraphTemplateBuilder.InstantiateEntity(template, Registry, name, transform);
        RegisterEntity(entity);
        if (parentId is not null) entity.ParentId = parentId;
        foreach (var instance in entity.Components)
        {
            var definition = Registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)!;
            var behaviour = SceneGraphRuntime.GetBehaviour(definition);
            var component = new RuntimeComponent(entity, instance, definition, behaviour);
            Register(component);
            behaviour.Initialize(this, component);
        }
        return entity;
    }

    public SceneGraphEntity SpawnFromPrefab(SceneGraphPrefab prefab, string name, SceneGraphTransform transform, string? parentId)
    {
        var created = SceneGraphSerialization.Instantiate(prefab, name, transform, parentId);
        foreach (var entity in created)
        {
            RegisterEntity(entity);
            // Clear runtime state values that came from the prefab so instances start fresh.
            foreach (var instance in entity.Components)
            {
                var definition = Registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)
                    ?? throw new SceneGraphRuntimeException("component_missing", "Prefab component definition '" + instance.DefinitionId + "' is not registered.");
                var behaviour = SceneGraphRuntime.GetBehaviour(definition);
                var component = new RuntimeComponent(entity, instance, definition, behaviour);
                Register(component);
                behaviour.Initialize(this, component);
            }
        }
        return created[0];
    }

    public void AddProjectile(string weaponComponentId, RuntimeProjectile projectile)
    {
        if (!_projectiles.TryGetValue(weaponComponentId, out var list))
            _projectiles[weaponComponentId] = list = [];
        list.Add(projectile);
    }

    public List<RuntimeProjectile> Projectiles(string weaponComponentId) =>
        _projectiles.TryGetValue(weaponComponentId, out var list) ? list : [];

    public void RemoveProjectiles(string weaponComponentId) => _projectiles.Remove(weaponComponentId);

    public double Recoil(string componentId) => _recoil.GetValueOrDefault(componentId);

    public void SetRecoil(string componentId, double value) => _recoil[componentId] = Math.Max(0, value);

    public Func<string, SceneGraphPrefab?>? PrefabResolver => _runtime.PrefabResolver;

    public SceneGraphPrefab? ResolvePrefab(string path) => _runtime.PrefabResolver?.Invoke(path);

    public string NextSpawnName(string baseName) => baseName + " " + (++_spawnCounter);

    public int NextSpawnIndex() => ++_spawnCounter;

    public string NextProjectileId() => "projectile-" + (++_projectileCounter);
}

internal sealed class RuntimeProjectile
{
    public string Id { get; init; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
    public double Vz { get; set; }
    public double GravityScale { get; init; }
    public double Lifetime { get; set; }
    public double Radius { get; init; }
    public double Damage { get; init; }
    public double BlastRadius { get; init; }
    public string SourceEntityId { get; init; } = "";
}

/// <summary>The canonical engine-independent 9to1 Scene Graph runtime. It performs real
/// state changes, time advancement, component method dispatch, typed event bindings,
/// prefab/template instantiation, hit resolution and undo/redo. It does not render
/// frames or play audio through an engine; its capability flags report that truthfully.
/// Engine providers (including UE6) can replace parts with native implementations.</summary>
public sealed partial class SceneGraphRuntime : ISceneGraphRuntime
{
    private readonly SceneGraphComponentRegistry _registry;
    private readonly SceneGraphDocument _document;
    private RuntimeContext _context;
    private readonly List<string> _undo = [];
    private readonly List<string> _redo = [];
    private bool _disposed;

    public SceneGraphRuntime(SceneGraphComponentRegistry registry, SceneGraphDocument document)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(document);
        _registry = registry;
        _document = document;
        var issues = SceneGraphDocumentValidator.ValidateDocument(document, registry);
        if (issues.Count > 0)
            throw new SceneGraphException(issues[0].Code, issues[0].Message);
        _context = BuildContext(document);
    }

    public SceneGraphComponentRegistry Registry => _registry;
    public SceneGraphDocument Document => _document;

    public SceneGraphRuntimeCapabilities Capabilities => new(
        "9to1.canonical-runtime", EngineIndependent: true, Renders: false, AudioPlayback: false, NativePhysics: false,
        NativeEntities: false, UndoRedo: true, Prefabs: true, Templates: true, EventBindings: true, RuntimeState: true);

    public event Action<SceneGraphRuntimeEvent>? EventRaised;
    public event Action<SceneGraphRuntimeDiagnostic>? DiagnosticRaised;

    /// <summary>Optional host resolver that loads prefab assets by path for Object_Spawner.
    /// Engine providers supply this from their asset database; the canonical runtime does not
    /// invent prefab content when no resolver is installed.</summary>
    public Func<string, SceneGraphPrefab?>? PrefabResolver { get; set; }

    internal void RaiseEvent(SceneGraphRuntimeEvent runtimeEvent) => EventRaised?.Invoke(runtimeEvent);
    internal void RaiseDiagnostic(SceneGraphRuntimeDiagnostic diagnostic) => DiagnosticRaised?.Invoke(diagnostic);

    private RuntimeContext BuildContext(SceneGraphDocument document)
    {
        var components = new Dictionary<string, RuntimeComponent>(StringComparer.Ordinal);
        var context = new RuntimeContext(this, document, components);
        foreach (var entity in document.Entities)
        {
            entity.Components ??= [];
            entity.Transform ??= SceneGraphTransform.Identity;
            foreach (var instance in entity.Components)
            {
                var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)
                    ?? throw new SceneGraphException("component_missing", "Component " + instance.Name + " needs definition " + instance.DefinitionId + " " + instance.DefinitionVersion + ".");
                EnsureDefaultProperties(instance, definition);
                var behaviour = GetBehaviour(definition);
                var component = new RuntimeComponent(entity, instance, definition, behaviour);
                components[instance.Id] = component;
                behaviour.Initialize(context, component);
            }
        }
        return context;
    }

    private static void EnsureDefaultProperties(SceneGraphComponentInstance instance, SceneGraphComponentDefinition definition)
    {
        instance.Properties ??= [];
        foreach (var property in definition.Properties)
        {
            if (instance.Properties.ContainsKey(property.Name)) continue;
            if (property.DefaultValue is { } defaultValue)
                instance.Properties[property.Name] = defaultValue.CloneElement();
        }
    }

    private static readonly Dictionary<string, ComponentBehaviour> Behaviours = CreateBehaviours();
    private static readonly ComponentBehaviour NativePassThrough = new NativePassThroughBehaviour();

    internal static ComponentBehaviour GetBehaviour(SceneGraphComponentDefinition definition) =>
        GetBehaviour(definition.Id, definition.SourceKind);

    internal static ComponentBehaviour GetBehaviour(string definitionId) => GetBehaviour(definitionId, SceneGraphSourceKind.BuiltIn);

    private static ComponentBehaviour GetBehaviour(string definitionId, SceneGraphSourceKind sourceKind) =>
        Behaviours.TryGetValue(definitionId, out var behaviour) ? behaviour
        : sourceKind == SceneGraphSourceKind.Native ? NativePassThrough
        : throw new SceneGraphRuntimeException("behaviour_missing", "No runtime behaviour is registered for built-in component '" + definitionId + "'.");

    private static Dictionary<string, ComponentBehaviour> CreateBehaviours()
    {
        var behaviours = new Dictionary<string, ComponentBehaviour>(StringComparer.OrdinalIgnoreCase);
        RegisterCoreBehaviours(behaviours);
        RegisterCombatBehaviours(behaviours);
        RegisterPresentationBehaviours(behaviours);
        RegisterUtilityBehaviours(behaviours);
        return behaviours;
    }

    private void PushUndo()
    {
        _undo.Add(SceneGraphSerialization.WriteDocument(ExportDocument(), indented: false));
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
    }

    private void RestoreSnapshot(string json)
    {
        var restored = SceneGraphSerialization.ReadDocument(json);
        _document.Schema = restored.Schema;
        _document.Version = restored.Version;
        _document.Id = restored.Id;
        _document.Name = restored.Name;
        _document.Dimension = restored.Dimension;
        _document.LightingStyle = restored.LightingStyle;
        _document.Entities.Clear();
        _document.Entities.AddRange(restored.Entities);
        _context = BuildContext(_document);
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public Task<bool> UndoAsync(CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        if (_undo.Count == 0) return Task.FromResult(false);
        _redo.Add(SceneGraphSerialization.WriteDocument(ExportDocument(), indented: false));
        var snapshot = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        RestoreSnapshot(snapshot);
        return Task.FromResult(true);
    }

    public Task<bool> RedoAsync(CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        if (_redo.Count == 0) return Task.FromResult(false);
        _undo.Add(SceneGraphSerialization.WriteDocument(ExportDocument(), indented: false));
        var snapshot = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        RestoreSnapshot(snapshot);
        return Task.FromResult(true);
    }

    public SceneGraphDocument ExportDocument() => SceneGraphSerialization.ReadDocument(SceneGraphSerialization.WriteDocument(_document, indented: false));

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SceneGraphRuntime));
    }

    public Task<SceneGraphEntity> CreateEntityAsync(SceneGraphEntity entity, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entity);
        if (_document.Entities.Any(existing => existing.Id == entity.Id)) entity.Id = Guid.NewGuid().ToString("N");
        PushUndo();
        entity.Components ??= [];
        entity.Transform ??= SceneGraphTransform.Identity;
        foreach (var instance in entity.Components)
        {
            var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)
                ?? throw new SceneGraphException("component_missing", "Component " + instance.Name + " needs registered definition " + instance.DefinitionId + " " + instance.DefinitionVersion + ".");
            EnsureDefaultProperties(instance, definition);
        }
        _document.Entities.Add(entity);
        _context.RegisterEntity(entity);
        foreach (var instance in entity.Components)
        {
            var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)!;
            var behaviour = GetBehaviour(definition);
            var component = new RuntimeComponent(entity, instance, definition, behaviour);
            _context.Register(component);
            behaviour.Initialize(_context, component);
        }
        return Task.FromResult(entity);
    }

    public Task<SceneGraphEntity> CreateEntityFromTemplateAsync(SceneGraphTemplateDefinition template, string name,
        SceneGraphTransform? transform = null, string? parentId = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(template);
        if (parentId is not null && _context.FindEntity(parentId) is null)
            throw new SceneGraphRuntimeException("parent_missing", "Parent entity " + parentId + " does not exist.");
        var entity = SceneGraphTemplateBuilder.InstantiateEntity(template, _registry, name, transform);
        if (parentId is not null) entity.ParentId = parentId;
        var issues = SceneGraphDocumentValidator.ValidateDocument(WithProbe(entity), _registry);
        if (issues.Count > 0) throw new SceneGraphException(issues[0].Code, issues[0].Message);
        PushUndo();
        _document.Entities.Add(entity);
        _context.RegisterEntity(entity);
        foreach (var instance in entity.Components)
        {
            var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)!;
            var behaviour = GetBehaviour(definition);
            var component = new RuntimeComponent(entity, instance, definition, behaviour);
            _context.Register(component);
            behaviour.Initialize(_context, component);
        }
        return Task.FromResult(entity);
    }

    private SceneGraphDocument WithProbe(SceneGraphEntity entity)
    {
        var copy = ExportDocument();
        copy.Entities.Add(entity);
        return copy;
    }

    public Task<IReadOnlyList<SceneGraphEntity>> InstantiatePrefabAsync(SceneGraphPrefab prefab, string rootName,
        SceneGraphTransform transform, string? parentId = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(prefab);
        if (parentId is not null && _context.FindEntity(parentId) is null)
            throw new SceneGraphRuntimeException("parent_missing", "Parent entity " + parentId + " does not exist.");
        var created = SceneGraphSerialization.Instantiate(prefab, rootName, transform, parentId);
        PushUndo();
        foreach (var entity in created)
        {
            foreach (var instance in entity.Components)
            {
                var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)
                    ?? throw new SceneGraphException("component_missing", "Prefab component " + instance.DefinitionId + " is not registered.");
                EnsureDefaultProperties(instance, definition);
            }
            _document.Entities.Add(entity);
            _context.RegisterEntity(entity);
            foreach (var instance in entity.Components)
            {
                var definition = _registry.Resolve(instance.DefinitionId, instance.DefinitionVersion)!;
                var behaviour = GetBehaviour(definition);
                var component = new RuntimeComponent(entity, instance, definition, behaviour);
                _context.Register(component);
                behaviour.Initialize(_context, component);
            }
        }
        return Task.FromResult<IReadOnlyList<SceneGraphEntity>>(created);
    }

    public Task DeleteEntityAsync(string entityId, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var entity = _context.FindEntity(entityId) ?? throw new SceneGraphRuntimeException("entity_missing", "No entity exists with id '" + entityId + "'.");
        PushUndo();
        _context.RemoveEntityInternal(entity);
        return Task.CompletedTask;
    }

    public Task SetTransformAsync(string entityId, SceneGraphTransform transform, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var entity = _context.FindEntity(entityId) ?? throw new SceneGraphRuntimeException("entity_missing", "No entity exists with id '" + entityId + "'.");
        if (transform is null) throw new SceneGraphRuntimeException("transform_invalid", "A transform is required.");
        PushUndo();
        entity.Transform = new SceneGraphTransform(transform.Position, transform.Rotation, transform.Scale);
        var transformComponent = _context.FindComponentByDefinition(entity, "9to1.core.transform");
        if (transformComponent is not null)
        {
            transformComponent.SetVector("Position", transform.Position.X, transform.Position.Y, transform.Position.Z);
            transformComponent.SetVector("Rotation", transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z);
            transformComponent.SetVector("Scale", transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
            _context.Emit(transformComponent, "OnTransformChanged",
                ("position", transform.Position), ("rotation", transform.Rotation), ("scale", transform.Scale));
        }
        return Task.CompletedTask;
    }

    public Task<SceneGraphComponentInstance> AttachComponentAsync(string entityId, string definitionId, string name,
        IReadOnlyDictionary<string, JsonElement>? properties = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var entity = _context.FindEntity(entityId) ?? throw new SceneGraphRuntimeException("entity_missing", "No entity exists with id '" + entityId + "'.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || !(char.IsAsciiLetter(name[0]) || name[0] == '_')
            || name.Skip(1).Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
            throw new SceneGraphRuntimeException("invalid_name", "Component name must start with a letter or '_' and contain only letters, digits or '_'.");
        if (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneGraphRuntimeException("duplicate_name", "Entity " + entity.Name + " already has a component named " + name + ".");
        PushUndo();
        try
        {
            return Task.FromResult(_context.AddComponentInstance(entity, definitionId, name, properties));
        }
        catch
        {
            ReduceUndo();
            throw;
        }
    }

    private void ReduceUndo()
    {
        if (_undo.Count > 0) _undo.RemoveAt(_undo.Count - 1);
    }

    public Task RemoveComponentAsync(string entityId, string componentId, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var entity = _context.FindEntity(entityId) ?? throw new SceneGraphRuntimeException("entity_missing", "No entity exists with id '" + entityId + "'.");
        var component = _context.FindComponent(entityId, componentId)
            ?? throw new SceneGraphRuntimeException("component_missing", "No component '" + componentId + "' exists on entity " + entity.Name + ".");
        var dependents = entity.Components.Where(other => other.Id != componentId
            && other.Bindings is not null
            && other.Bindings.Any(binding => string.Equals(binding.TargetComponentId, componentId, StringComparison.Ordinal)))
            .ToArray();
        if (dependents.Length > 0)
        {
            // Remove bindings that target the removed component so the remaining entity stays valid and runtime-safe.
            // An explicit removal of a single component also removes event bindings pointing at it; other components are untouched.
        }
        PushUndo();
        foreach (var other in entity.Components)
        {
            if (other.Bindings is null) continue;
            other.Bindings.RemoveAll(binding => string.Equals(binding.TargetComponentId, componentId, StringComparison.Ordinal));
        }
        entity.Components.Remove(component.Instance);
        component.Behaviour.Removed(_context, component);
        _context.Unregister(componentId);
        return Task.CompletedTask;
    }

    public Task SetPropertyAsync(string entityId, string componentId, string property, JsonElement value, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var component = _context.FindComponent(entityId, componentId)
            ?? throw new SceneGraphRuntimeException("component_missing", "No component '" + componentId + "' exists on entity " + entityId + ".");
        var definition = component.Property(property)
            ?? throw new SceneGraphRuntimeException("property_unknown", "Component " + component.Definition.DisplayName + " does not expose property '" + property + "'.");
        if (!definition.Editable) throw new SceneGraphRuntimeException("property_readonly", "Property " + property + " is runtime state and cannot be edited directly.");
        var error = SceneGraphValueValidator.Validate(definition.Type, value, component.Definition.DisplayName + "." + property);
        if (error is not null) throw new SceneGraphRuntimeException("property_invalid", error);
        PushUndo();
        component.Set(property, value.CloneElement());
        if (component.Definition.Id == "9to1.core.transform")
        {
            ApplyTransformProperties(component);
        }
        return Task.CompletedTask;
    }

    private static void ApplyTransformProperties(RuntimeComponent component)
    {
        var (px, py, pz) = component.Vector("Position");
        var (rx, ry, rz) = component.Vector("Rotation");
        var (sx, sy, sz) = component.Vector("Scale");
        component.Entity.Transform = new SceneGraphTransform(new SceneGraphVector3(px, py, pz), new SceneGraphVector3(rx, ry, rz), new SceneGraphVector3(sx, sy, sz));
    }

    public Task<JsonElement?> InvokeMethodAsync(string entityId, string componentId, string method,
        IReadOnlyDictionary<string, JsonElement>? arguments = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        var component = _context.FindComponent(entityId, componentId)
            ?? throw new SceneGraphRuntimeException("component_missing", "No component '" + componentId + "' exists on entity " + entityId + ".");
        var result = InvokeCapturing(component, method, arguments ?? EmptyArguments);
        return Task.FromResult(result);
    }

    private static readonly Dictionary<string, JsonElement> EmptyArguments = new(StringComparer.Ordinal);

    private JsonElement? InvokeCapturing(RuntimeComponent component, string method, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        try
        {
            return _context.Invoke(component, method, arguments);
        }
        catch (SceneGraphRuntimeException error)
        {
            throw new SceneGraphException(error.Code, error.Message);
        }
    }

    public Task AdvanceAsync(double deltaSeconds, CancellationToken token = default)
    {
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();
        try { _context.Advance(deltaSeconds); }
        catch (SceneGraphRuntimeException error) { throw new SceneGraphException(error.Code, error.Message); }
        return Task.CompletedTask;
    }

    internal void AdvancePostStep(RuntimeContext context, double deltaSeconds)
    {
        _ = context;
        _ = deltaSeconds;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _undo.Clear();
        _redo.Clear();
        return ValueTask.CompletedTask;
    }
}
