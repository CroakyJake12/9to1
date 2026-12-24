using System.Text.Json;

namespace Haven.SceneGraph;

public sealed record SceneGraphValidationIssue(string Code, string Message, string? EntityId = null, string? ComponentId = null);

public sealed record SceneGraphBindingPlan(
    SceneGraphEventBinding Binding,
    SceneGraphEventDefinition Event,
    SceneGraphMethodDefinition Method,
    IReadOnlyList<SceneGraphBindingArgumentBinding> Arguments);

public sealed record SceneGraphBindingArgumentBinding(
    SceneGraphParameterDefinition Parameter,
    string Source,
    SceneGraphPayloadField? PayloadField,
    SceneGraphValueType? SourceType,
    JsonElement? Literal,
    string? SourcePropertyComponentName,
    string? SourcePropertyName);

/// <summary>Validates documents, component instances and event bindings against the
/// shared registry and plans typed event-to-method invocations. Authoring interfaces use
/// the same rules; a binding that cannot be satisfied is refused rather than silently
/// dropped at runtime.</summary>
public static class SceneGraphDocumentValidator
{
    public static SceneGraphBindingPlan? PlanBinding(SceneGraphEventBinding binding, SceneGraphComponentDefinition source,
        SceneGraphComponentDefinition target, List<SceneGraphValidationIssue>? issues = null)
    {
        void Add(string code, string message) => issues?.Add(new SceneGraphValidationIssue(code, message));
        var eventDefinition = source.Events.FirstOrDefault(item => string.Equals(item.Name, binding.SourceEvent, StringComparison.Ordinal));
        if (eventDefinition is null)
        {
            Add("binding_event_missing", "Component " + source.DisplayName + " does not expose event '" + binding.SourceEvent + "'.");
            return null;
        }
        var method = target.Methods.FirstOrDefault(item => string.Equals(item.Name, binding.TargetMethod, StringComparison.Ordinal));
        if (method is null)
        {
            Add("binding_method_missing", "Component " + target.DisplayName + " does not expose method '" + binding.TargetMethod + "'.");
            return null;
        }
        var arguments = new List<SceneGraphBindingArgumentBinding>();
        foreach (var parameter in method.Parameters)
        {
            var mapping = binding.Arguments.FirstOrDefault(argument => string.Equals(argument.ParameterName, parameter.Name, StringComparison.Ordinal));
            if (mapping is null)
            {
                if (parameter.Required && parameter.DefaultValue is null)
                    Add("binding_argument_missing", "Method " + target.DisplayName + "." + method.Name + " needs argument '" + parameter.Name + "'.");
                continue;
            }
            var sourceText = mapping.Source ?? "";
            if (sourceText == "$" || sourceText.StartsWith("$payload.", StringComparison.Ordinal))
            {
                SceneGraphPayloadField? field = null;
                if (sourceText == "$")
                {
                    if (eventDefinition.Payload.Length != 1)
                    {
                        Add("binding_payload_ambiguous", "Event " + source.DisplayName + "." + eventDefinition.Name + " has " +
                            (eventDefinition.Payload.Length == 0 ? "no payload" : eventDefinition.Payload.Length + " payload fields") +
                            "; map a named payload field for '" + parameter.Name + "'.");
                        continue;
                    }
                    field = eventDefinition.Payload[0];
                }
                else
                {
                    var fieldName = sourceText["$payload.".Length..];
                    field = eventDefinition.Payload.FirstOrDefault(item => string.Equals(item.Name, fieldName, StringComparison.Ordinal));
                    if (field is null)
                    {
                        Add("binding_payload_missing", "Event " + source.DisplayName + "." + eventDefinition.Name + " has no payload field '" + fieldName + "'.");
                        continue;
                    }
                }
                if (!SceneGraphValueValidator.AreCompatible(field.Type, parameter.Type))
                    Add("binding_type_mismatch", "Payload field '" + field.Name + "' (" + field.Type.DisplayName + ") cannot feed " +
                        target.DisplayName + "." + method.Name + " parameter '" + parameter.Name + "' (" + parameter.Type.DisplayName + ").");
                arguments.Add(new SceneGraphBindingArgumentBinding(parameter, sourceText, field, field.Type, null, null, null));
            }
            else if (sourceText.StartsWith("property:", StringComparison.Ordinal))
            {
                var reference = sourceText["property:".Length..];
                var split = reference.LastIndexOf('.');
                if (split <= 0 || split == reference.Length - 1)
                {
                    Add("binding_argument_invalid", "Property argument '" + sourceText + "' must name <component>.<property>.");
                    continue;
                }
                arguments.Add(new SceneGraphBindingArgumentBinding(parameter, sourceText, null, null, null,
                    reference[..split], reference[(split + 1)..]));
            }
            else
            {
                if (mapping.Literal is { } literal)
                {
                    var error = SceneGraphValueValidator.Validate(parameter.Type, literal, target.DisplayName + "." + method.Name + "." + parameter.Name);
                    if (error is not null) Add("binding_literal_invalid", error);
                    arguments.Add(new SceneGraphBindingArgumentBinding(parameter, "literal", null, parameter.Type, literal.CloneElement(), null, null));
                }
                else if (sourceText.StartsWith("literal:", StringComparison.Ordinal))
                {
                    try
                    {
                        using var document = JsonDocument.Parse(sourceText["literal:".Length..]);
                        var value = document.RootElement.CloneElement();
                        var error = SceneGraphValueValidator.Validate(parameter.Type, value, target.DisplayName + "." + method.Name + "." + parameter.Name);
                        if (error is not null) Add("binding_literal_invalid", error);
                        arguments.Add(new SceneGraphBindingArgumentBinding(parameter, sourceText, null, parameter.Type, value, null, null));
                    }
                    catch (JsonException)
                    {
                        Add("binding_literal_invalid", "Literal argument for '" + parameter.Name + "' is not valid JSON.");
                    }
                }
                else
                {
                    Add("binding_argument_invalid", "Argument '" + mapping.ParameterName + "' must map a $event payload field, property:<component>.<property> or literal.");
                }
            }
        }
        foreach (var extra in binding.Arguments)
            if (!method.Parameters.Any(parameter => string.Equals(parameter.Name, extra.ParameterName, StringComparison.Ordinal)))
                Add("binding_argument_unexpected", "Method " + target.DisplayName + "." + method.Name + " has no parameter '" + extra.ParameterName + "'.");
        return new SceneGraphBindingPlan(binding, eventDefinition, method, arguments);
    }

    public static IReadOnlyList<SceneGraphValidationIssue> ValidateComponent(SceneGraphComponentInstance instance,
        SceneGraphComponentDefinition definition, ISceneGraphComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(registry);
        var issues = new List<SceneGraphValidationIssue>();
        if (instance.Properties is not null)
        {
            foreach (var (name, value) in instance.Properties)
            {
                var property = definition.Properties.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
                if (property is null)
                {
                    issues.Add(new SceneGraphValidationIssue("property_unknown", "Component " + definition.DisplayName + " does not expose property '" + name + "'."));
                    continue;
                }
                var error = SceneGraphValueValidator.Validate(property.Type, value, definition.DisplayName + "." + name);
                if (error is not null) issues.Add(new SceneGraphValidationIssue("property_invalid", error));
            }
        }
        foreach (var dependency in definition.Dependencies)
        {
            if (dependency.Kind != SceneGraphDependencyKind.Required) continue;
            if (registry.Resolve(dependency.DefinitionId, dependency.VersionRange) is null)
                issues.Add(new SceneGraphValidationIssue("dependency_missing", "Component " + definition.DisplayName + " requires " +
                    dependency.DefinitionId + (dependency.VersionRange is null ? "" : " " + dependency.VersionRange) + "."));
        }
        return issues;
    }

    public static IReadOnlyList<SceneGraphValidationIssue> ValidateDocument(SceneGraphDocument document, ISceneGraphComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(registry);
        var issues = new List<SceneGraphValidationIssue>();
        void Add(string code, string message, string? entityId = null, string? componentId = null) =>
            issues.Add(new SceneGraphValidationIssue(code, message, entityId, componentId));

        if (!string.Equals(document.Schema, SceneGraphSchema.DocumentSchema, StringComparison.Ordinal))
            Add("schema_invalid", "Document schema must be '" + SceneGraphSchema.DocumentSchema + "'.");
        if (document.Version != SceneGraphSchema.DocumentVersion)
            Add("version_unsupported", "Document version " + document.Version + " is not supported by this Scene Graph foundation.");
        if (string.IsNullOrWhiteSpace(document.Id)) Add("id_invalid", "The document needs a stable id.");
        if (string.IsNullOrWhiteSpace(document.Name)) Add("name_invalid", "The document needs a name.");
        if (document.Entities.Count > SceneGraphSchema.MaximumEntities)
            Add("limit_exceeded", "The document has more than " + SceneGraphSchema.MaximumEntities + " entities.");
        if (document.Dimension is not ("2d" or "3d"))
            Add("dimension_invalid", "Scene dimension must be 2d or 3d.");

        var entityIds = new HashSet<string>(StringComparer.Ordinal);
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        var instances = new List<(SceneGraphEntity Entity, SceneGraphComponentInstance Instance, SceneGraphComponentDefinition Definition)>();
        foreach (var entity in document.Entities)
        {
            if (string.IsNullOrWhiteSpace(entity.Id) || !entityIds.Add(entity.Id))
                Add("entity_id_invalid", "Entity '" + entity.Name + "' has an empty or duplicate id.", entity.Id);
            if (string.IsNullOrWhiteSpace(entity.Name)) Add("entity_name_invalid", "Every entity needs a name.", entity.Id);
            ValidateTransform(entity.Transform, entity.Name, entity.Id, issues);
            if (entity.Components.Count > SceneGraphSchema.MaximumComponentsPerEntity)
                Add("limit_exceeded", "Entity " + entity.Name + " exceeds the component limit.", entity.Id);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var component in entity.Components)
            {
                if (string.IsNullOrWhiteSpace(component.Id) || !componentIds.Add(component.Id))
                    Add("component_id_invalid", "Component '" + component.Name + "' on " + entity.Name + " has an empty or duplicate id.", entity.Id, component.Id);
                if (string.IsNullOrWhiteSpace(component.Name)) Add("component_name_invalid", "Every component needs a name.", entity.Id, component.Id);
                if (!names.Add(component.Name)) Add("component_name_duplicate", "Entity " + entity.Name + " has two components named " + component.Name + ".", entity.Id, component.Id);
                var definition = registry.Resolve(component.DefinitionId, component.DefinitionVersion);
                if (definition is null)
                {
                    Add("component_definition_missing", "Component " + component.Name + " needs definition '" + component.DefinitionId +
                        "' version " + component.DefinitionVersion + ", which is not registered or not compatible.", entity.Id, component.Id);
                    continue;
                }
                if (definition.Hidden || string.Equals(definition.Category, SceneGraphComponentCategories.FortCharacter, StringComparison.OrdinalIgnoreCase)
                    && !SceneGraphComponentCategories.FortCharacterAvailable)
                    Add("component_hidden", "Component " + definition.DisplayName + " uses a category that is not available yet.", entity.Id, component.Id);
                foreach (var issue in ValidateComponent(component, definition, registry))
                    issues.Add(issue with { EntityId = entity.Id, ComponentId = component.Id });
                instances.Add((entity, component, definition));
            }
        }
        foreach (var entity in document.Entities)
        {
            if (entity.ParentId is null) continue;
            if (!entityIds.Contains(entity.ParentId))
                Add("parent_missing", "Entity " + entity.Name + " refers to missing parent " + entity.ParentId + ".", entity.Id);
            var seen = new HashSet<string>(StringComparer.Ordinal) { entity.Id };
            var parentId = entity.ParentId;
            while (parentId is not null)
            {
                if (!seen.Add(parentId))
                {
                    Add("parent_cycle", "Entity " + entity.Name + " has a parent cycle.", entity.Id);
                    break;
                }
                parentId = document.Entities.FirstOrDefault(item => item.Id == parentId)?.ParentId;
            }
        }
        foreach (var (entity, instance, definition) in instances)
        {
            if (instance.Bindings is null) continue;
            if (instance.Bindings.Count > SceneGraphSchema.MaximumBindingsPerComponent)
                Add("limit_exceeded", "Component " + instance.Name + " has too many event bindings.", entity.Id, instance.Id);
            foreach (var binding in instance.Bindings)
            {
                if (string.IsNullOrWhiteSpace(binding.Id) || string.IsNullOrWhiteSpace(binding.SourceEvent)
                    || string.IsNullOrWhiteSpace(binding.TargetComponentId) || string.IsNullOrWhiteSpace(binding.TargetMethod))
                {
                    Add("binding_invalid", "An event binding on " + instance.Name + " needs an id, event, target component and method.", entity.Id, instance.Id);
                    continue;
                }
                var target = instances.FirstOrDefault(item => string.Equals(item.Instance.Id, binding.TargetComponentId, StringComparison.Ordinal));
                if (target.Instance is null)
                {
                    Add("binding_target_missing", "Binding " + binding.SourceEvent + " on " + instance.Name + " targets missing component " + binding.TargetComponentId + ".", entity.Id, instance.Id);
                    continue;
                }
                var localIssues = new List<SceneGraphValidationIssue>();
                PlanBinding(binding, definition, target.Definition, localIssues);
                foreach (var issue in localIssues)
                    issues.Add(issue with { EntityId = entity.Id, ComponentId = instance.Id });
            }
        }
        return issues;
    }

    private static void ValidateTransform(SceneGraphTransform? transform, string entityName, string? entityId, List<SceneGraphValidationIssue> issues)
    {
        if (transform is null)
        {
            issues.Add(new SceneGraphValidationIssue("transform_missing", "Entity " + entityName + " is missing its transform.", entityId));
            return;
        }
        foreach (var (label, vector) in new[] { ("position", transform.Position), ("rotation", transform.Rotation), ("scale", transform.Scale) })
        {
            if (vector is null || !double.IsFinite(vector.X) || !double.IsFinite(vector.Y) || !double.IsFinite(vector.Z)
                || Math.Abs(vector.X) > 1_000_000 || Math.Abs(vector.Y) > 1_000_000 || Math.Abs(vector.Z) > 1_000_000)
                issues.Add(new SceneGraphValidationIssue("transform_invalid", "Entity " + entityName + " has an invalid transform " + label + ".", entityId));
        }
    }
}
