using Haven.Application.Automations;
using Haven.SceneGraph;

namespace Haven.Application.Games;

/// <summary>Projects the declarative typed event bindings of one canonical Scene Graph entity into
/// the shared Automations Graph document model (the same graph codec, nodes, ports and edges used by
/// Visual script resources). Node titles, subtitles, port labels and payload/argument metadata come
/// from the shared Scene Graph component definitions that also power the Inspector, Component
/// Directory, template chooser and engine adapters; nothing here is a Games-specific graph model.</summary>
public static class GamesSceneGraphAutomationGraph
{
    public const string EventCategory = "scene-graph.event";
    public const string MethodCategory = "scene-graph.method";

    public static AutomationGraphDefinition Build(GamesCanonicalScene scene, string entityId, SceneGraphComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(registry);
        var entity = scene.Entities.FirstOrDefault(item => item.Id == entityId)
            ?? throw new GamesCanonicalException("The entity " + entityId + " does not exist in scene " + scene.Name + ".");
        var bindings = new List<(GamesCanonicalComponent Source, GamesCanonicalComponent Target, GamesCanonicalEventBinding Binding)>();
        foreach (var component in entity.Components)
        {
            if (component.Type != "component" || component.EventBindings is null) continue;
            foreach (var binding in component.EventBindings)
            {
                var target = entity.Components.FirstOrDefault(item => item.Id == binding.TargetComponentId);
                if (target is not null) bindings.Add((component, target, binding));
            }
        }
        var nodes = new List<AutomationGraphNodeDefinition>();
        var edges = new List<AutomationGraphEdgeDefinition>();
        var ordered = bindings
            .OrderBy(item => item.Source.Id, StringComparer.Ordinal)
            .ThenBy(item => item.Binding.Id, StringComparer.Ordinal)
            .ToList();
        var eventNodes = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var row = 0;
        foreach (var (source, target, binding) in ordered)
        {
            var sourceDefinition = registry.Resolve(source.Definition ?? "", source.DefinitionVersion);
            var targetDefinition = registry.Resolve(target.Definition ?? "", target.DefinitionVersion);
            if (sourceDefinition is null || targetDefinition is null) continue;
            var eventDefinition = sourceDefinition.Events.FirstOrDefault(item => item.Name == binding.SourceEvent);
            var methodDefinition = targetDefinition.Methods.FirstOrDefault(item => item.Name == binding.TargetMethod);
            if (eventDefinition is null || methodDefinition is null) continue;
            var eventKey = source.Id + "|" + binding.SourceEvent;
            if (!eventNodes.TryGetValue(eventKey, out var eventNodeId))
            {
                eventNodeId = Guid.NewGuid();
                eventNodes[eventKey] = eventNodeId;
                var eventMetadata = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["sceneGraph.entityId"] = entity.Id,
                    ["sceneGraph.entityName"] = entity.Name,
                    ["sceneGraph.componentId"] = source.Id,
                    ["sceneGraph.definition"] = sourceDefinition.Id,
                    ["sceneGraph.definitionVersion"] = sourceDefinition.Version,
                    ["sceneGraph.event"] = eventDefinition.Name
                };
                foreach (var payload in eventDefinition.Payload)
                    eventMetadata["payload." + payload.Name] = payload.Type.Kind.ToString();
                nodes.Add(new AutomationGraphNodeDefinition(eventNodeId, EventCategory, null,
                    "event:" + sourceDefinition.Id + "." + eventDefinition.Name,
                    new Dictionary<string, string>(StringComparer.Ordinal))
                {
                    Title = eventDefinition.Name,
                    Subtitle = entity.Name + " · " + sourceDefinition.DisplayName,
                    X = 40,
                    Y = 40 + row * 150,
                    Width = 250,
                    Height = 112,
                    Ports =
                    [
                        new AutomationGraphPortDefinition("out", "On " + eventDefinition.Name,
                            AutomationGraphPortDirection.Output, "flow", true)
                    ],
                    Metadata = eventMetadata
                });
            }
            var methodNodeId = Guid.NewGuid();
            var methodMetadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sceneGraph.entityId"] = entity.Id,
                ["sceneGraph.componentId"] = target.Id,
                ["sceneGraph.definition"] = targetDefinition.Id,
                ["sceneGraph.definitionVersion"] = targetDefinition.Version,
                ["sceneGraph.method"] = methodDefinition.Name,
                ["sceneGraph.bindingId"] = binding.Id
            };
            foreach (var argument in binding.Arguments)
                methodMetadata["argument." + argument.ParameterName] = argument.Source;
            nodes.Add(new AutomationGraphNodeDefinition(methodNodeId, MethodCategory, null,
                "method:" + targetDefinition.Id + "." + methodDefinition.Name,
                new Dictionary<string, string>(StringComparer.Ordinal))
            {
                Title = methodDefinition.Name,
                Subtitle = target.Name + " · " + targetDefinition.DisplayName,
                X = 380,
                Y = 40 + row * 150,
                Width = 250,
                Height = 112,
                Ports =
                [
                    new AutomationGraphPortDefinition("in", "Do", AutomationGraphPortDirection.Input, "flow", true)
                ],
                Metadata = methodMetadata
            });
            edges.Add(new AutomationGraphEdgeDefinition(eventNodeId, methodNodeId)
            {
                Label = binding.SourceEvent + " → " + methodDefinition.Name
            });
            row++;
        }
        return new AutomationGraphDefinition(AutomationGraphDefinition.CurrentVersion, nodes, edges);
    }
}
