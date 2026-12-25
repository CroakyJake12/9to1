using System.Text.Json;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Haven.Infrastructure.Games.Unreal;

namespace NineToOne.Games.CanonicalAcceptance;

/// <summary>Operational acceptance driver for the engine-independent canonical project
/// and scene codec. Every command performs real file operations on a disposable
/// project; none starts an engine or claims UE6 editor behaviour.</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0) { Usage(); return 64; }
            var store = new GamesCanonicalProjectStore();
            var token = CancellationToken.None;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            token = cancel.Token;
            switch (args[0])
            {
                case "create":
                    Require(args, 4, "create <parent> <name> <dimension> [engineRevision]");
                    var project = await store.CreateAsync(args[1], args[2], args[3],
                        args.Length > 4 ? args[4] : GameEngineFoundation.PinnedUe6Revision, token);
                    Console.WriteLine("created " + project.Name + " (" + project.Id + ") in " + Path.Combine(Path.GetFullPath(args[1]), args[2]));
                    Console.WriteLine(JsonSerializer.Serialize(project, JsonOptions));
                    return 0;
                case "add-scene":
                    Require(args, 4, "add-scene <projectRoot> <name> <dimension>");
                    var scene = await store.AddSceneAsync(args[1], args[2], args[3], token);
                    Console.WriteLine("scene " + scene.Id + " " + scene.Path + " " + scene.Dimension);
                    return 0;
                case "scenes":
                    Require(args, 2, "scenes <projectRoot>");
                    var scenesProject = await store.OpenProjectAsync(args[1], token);
                    Console.WriteLine("SCENES count=" + scenesProject.Scenes.Length + " main=" + (scenesProject.MainScene ?? "-"));
                    foreach (var listedScene in scenesProject.Scenes)
                    {
                        var openedScene = await store.OpenSceneAsync(args[1], listedScene.Path, token);
                        Console.WriteLine("SCENE id=" + listedScene.Id + " name=" + listedScene.Name + " dimension=" +
                            listedScene.Dimension + " entities=" + openedScene.Entities.Length + " path=" + listedScene.Path +
                            (listedScene.Id == scenesProject.MainScene ? " main=true" : ""));
                    }
                    return 0;
                case "add-entity":
                    Require(args, 4, "add-entity <projectRoot> <scenePath> <name> [parentEntityId]");
                    var entity = await store.AddEntityAsync(args[1], args[2], args[3], args.Length > 4 ? args[4] : null, token);
                    Console.WriteLine("entity " + entity.Id + " " + entity.Name + " parent=" + (entity.Parent ?? "null"));
                    return 0;
                case "attach-csharp":
                    Require(args, 7, "attach-csharp <projectRoot> <scenePath> <entityId> <name> <scriptPath> <property=value>...");
                    var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    for (var index = 6; index < args.Length; index++)
                    {
                        var split = args[index].IndexOf('=');
                        if (split <= 0) throw new GamesCanonicalException("A property must be written name=value: " + args[index]);
                        properties[args[index][..split]] = Scalar(args[index][(split + 1)..]);
                    }
                    var component = await store.AttachCsharpComponentAsync(args[1], args[2], args[3], args[4], args[5], properties, token);
                    Console.WriteLine("component " + component.Id + " " + component.Name + " script=" + component.Script);
                    Console.WriteLine(JsonSerializer.Serialize(component, JsonOptions));
                    return 0;
                case "set-property":
                    Require(args, 7, "set-property <projectRoot> <scenePath> <entityId> <componentId> <key> <value>");
                    await store.SetPropertyAsync(args[1], args[2], args[3], args[4], args[5], Scalar(args[6]), token);
                    Console.WriteLine("property " + args[5] + " set");
                    return 0;
                case "scaffold-ue6":
                    Require(args, 2, "scaffold-ue6 <projectRoot> [editorBridgeSourceDirectory]");
                    var scaffolded = await GamesUe6ProjectScaffold.EnsureAsync(args[1], args.Length > 2 ? args[2] : null, token);
                    Console.WriteLine("ue6_project file=" + scaffolded.ProjectFile + " contentPlugin=" + scaffolded.ContentPluginName +
                        " folder=" + scaffolded.ContentPluginFolder + " map=" + scaffolded.DefaultMapPath);
                    return 0;
                case "add-component":
                    Require(args, 7, "add-component <projectRoot> <scenePath> <entityId> <type> <name> <reference>");
                    var addedComponent = await store.AddComponentAsync(args[1], args[2], args[3], args[4], args[5], args[6], token);
                    Console.WriteLine("component " + addedComponent.Id + " name=\"" + addedComponent.Name + "\" type=" +
                        addedComponent.Type + " reference=" + (addedComponent.Script ?? addedComponent.Resource ?? ""));
                    Console.WriteLine(JsonSerializer.Serialize(addedComponent, JsonOptions));
                    return 0;
                case "capabilities":
                    Require(args, 2, "capabilities <projectRoot>");
                    var capabilityState = await store.GetCapabilitiesAsync(args[1], token);
                    Console.WriteLine("features=" + string.Join(",", capabilityState.EnabledFeatures));
                    Console.WriteLine("components=" + string.Join(",", capabilityState.EnabledComponents));
                    return 0;
                case "enable-capability":
                case "disable-capability":
                    Require(args, 3, args[0] + " <projectRoot> <capabilityId>");
                    var changedCapabilities = await store.SetCapabilityAsync(args[1], args[2], args[0] == "enable-capability", token);
                    Console.WriteLine("features=" + string.Join(",", changedCapabilities.EnabledFeatures));
                    Console.WriteLine("components=" + string.Join(",", changedCapabilities.EnabledComponents));
                    return 0;
                case "apply-template":
                    Require(args, 5, "apply-template <projectRoot> <scenePath> <templateId> <name> [parentEntityId|-]");
                    var templateResult = await store.ApplyEntityTemplateAsync(args[1], args[2], args[3], args[4],
                        args.Length > 5 && args[5] != "-" ? args[5] : null, token);
                    Console.WriteLine("entity " + templateResult.Entity.Id + " name=\"" + templateResult.Entity.Name + "\" components=" +
                        templateResult.Entity.Components.Length + " bindings=" + templateResult.Entity.Components.Sum(component => component.EventBindings?.Length ?? 0));
                    if (templateResult.EnabledCapabilities.Length > 0)
                        Console.WriteLine("enabled=" + string.Join(",", templateResult.EnabledCapabilities));
                    if (templateResult.CreatedResources.Length > 0)
                        Console.WriteLine("resources=" + string.Join(",", templateResult.CreatedResources));
                    Console.WriteLine(JsonSerializer.Serialize(templateResult.Entity, JsonOptions));
                    return 0;
                case "create-prefab":
                    Require(args, 4, "create-prefab <projectRoot> <templateId> <name>");
                    var prefabResult = await store.CreateEntityPrefabAsync(args[1], args[2], args[3], token);
                    Console.WriteLine("prefab " + prefabResult.Asset.Id + " name=\"" + prefabResult.Asset.Name + "\" path=" +
                        prefabResult.Asset.Path + " kind=" + prefabResult.Asset.Kind + " sha256=" + prefabResult.Asset.Sha256);
                    if (prefabResult.EnabledCapabilities.Length > 0)
                        Console.WriteLine("enabled=" + string.Join(",", prefabResult.EnabledCapabilities));
                    return 0;
                case "attach-builtin":
                    Require(args, 6, "attach-builtin <projectRoot> <scenePath> <entityId> <definitionId> <name> [property=value ...]");
                    var builtinProperties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    for (var index = 6; index < args.Length; index++)
                    {
                        var split = args[index].IndexOf('=');
                        if (split <= 0) throw new GamesCanonicalException("A property must be written name=value: " + args[index]);
                        builtinProperties[args[index][..split]] = Scalar(args[index][(split + 1)..]);
                    }
                    var builtinComponent = await store.AttachBuiltInComponentAsync(args[1], args[2], args[3], args[4], args[5], builtinProperties, token);
                    Console.WriteLine("component " + builtinComponent.Id + " name=\"" + builtinComponent.Name + "\" definition=" +
                        builtinComponent.Definition + "@" + builtinComponent.DefinitionVersion + " properties=" +
                        builtinComponent.Properties?.Count);
                    Console.WriteLine(JsonSerializer.Serialize(builtinComponent, JsonOptions));
                    return 0;
                case "bind-event":
                    Require(args, 8, "bind-event <projectRoot> <scenePath> <entityId> <sourceComponentId> <sourceEvent> <targetComponentId> <targetMethod>");
                    var createdBinding = await store.AddEventBindingAsync(args[1], args[2], args[3], args[4], args[5], args[6], args[7], null, token);
                    Console.WriteLine("binding " + createdBinding.Id + " " + createdBinding.SourceEvent + " -> " + createdBinding.TargetMethod +
                        " arguments=" + string.Join(",", createdBinding.Arguments.Select(argument => argument.ParameterName + ":" + argument.Source)));
                    return 0;
                case "remove-binding":
                    Require(args, 6, "remove-binding <projectRoot> <scenePath> <entityId> <componentId> <bindingId>");
                    var removedBinding = await store.RemoveEventBindingAsync(args[1], args[2], args[3], args[4], args[5], token);
                    Console.WriteLine("removed binding " + removedBinding.Id + " " + removedBinding.SourceEvent + " -> " + removedBinding.TargetMethod);
                    return 0;
                case "create-prefab-from-entity":
                    Require(args, 5, "create-prefab-from-entity <projectRoot> <scenePath> <entityId> <name>");
                    var entityPrefab = await store.CreatePrefabFromEntityAsync(args[1], args[2], args[3], args[4], token);
                    Console.WriteLine("prefab " + entityPrefab.Asset.Id + " name=\"" + entityPrefab.Asset.Name + "\" path=" +
                        entityPrefab.Asset.Path + " sha256=" + entityPrefab.Asset.Sha256 + " kind=" + entityPrefab.Asset.Kind);
                    return 0;
                case "create-visual-graph":
                    Require(args, 5, "create-visual-graph <projectRoot> <scenePath> <entityId> <name> [folder]");
                    var visualGraph = await store.CreateVisualGraphAsync(args[1], args[2], args[3], args[4],
                        args.Length > 5 ? args[5] : null, token);
                    Console.WriteLine("script " + visualGraph.Name + " language=" + visualGraph.Language +
                        " path=" + visualGraph.Path + " sha256=" + visualGraph.Sha256);
                    Console.WriteLine("runtime=" + visualGraph.RuntimeStatus);
                    return 0;
                case "create-script":
                    Require(args, 4, "create-script <projectRoot> <name> <language> [folder]");
                    var script = await store.CreateScriptAsync(args[1], args[2], args[3], args.Length > 4 ? args[4] : null, token);
                    Console.WriteLine("script " + script.Name + " language=" + script.Language + " path=" + script.Path +
                        " sha256=" + script.Sha256);
                    Console.WriteLine("runtime=" + script.RuntimeStatus);
                    return 0;
                case "create-asset":
                    Require(args, 4, "create-asset <projectRoot> <tileId> <name> [sourcePath]");
                    var createdAsset = await store.CreateAssetResourceAsync(args[1], args[2], args[3], args.Length > 4 ? args[4] : null, token);
                    Console.WriteLine("asset " + createdAsset.Id + " name=\"" + createdAsset.Name + "\" kind=" + createdAsset.Kind +
                        " path=" + createdAsset.Path + " sha256=" + createdAsset.Sha256);
                    return 0;
                case "remove-component":
                    Require(args, 5, "remove-component <projectRoot> <scenePath> <entityId> <componentId>");
                    var componentEntity = await store.RemoveComponentAsync(args[1], args[2], args[3], args[4], token);
                    Console.WriteLine("entity " + componentEntity.Id + " name=\"" + componentEntity.Name + "\" removed=" +
                        args[4] + " remaining=" + string.Join(",", componentEntity.Components.Select(item => item.Name + ":" + item.Type)));
                    return 0;
                case "entities":
                    Require(args, 3, "entities <projectRoot> <scenePath>");
                    var listedProject = await store.OpenProjectAsync(args[1], token);
                    var listedScenePath = args[2].Replace('\\', '/');
                    if (listedProject.Scenes.All(scene => scene.Path != listedScenePath))
                        throw new GamesCanonicalException("The scene " + listedScenePath + " is not part of this project.");
                    var entityScene = await store.OpenSceneAsync(args[1], listedScenePath, token);
                    Console.WriteLine("ENTITIES scene=" + listedScenePath + " name=" + entityScene.Name + " count=" + entityScene.Entities.Length);
                    foreach (var listedEntity in entityScene.Entities)
                        Console.WriteLine("ENTITY id=" + listedEntity.Id + " name=\"" + listedEntity.Name + "\" parent=" +
                            (listedEntity.Parent ?? "-") + " components=" + listedEntity.Components.Length);
                    return 0;
                case "rename-entity":
                    Require(args, 5, "rename-entity <projectRoot> <scenePath> <entityId> <newName>");
                    var renamedEntity = await store.SetEntityNameAsync(args[1], args[2], args[3], args[4], token);
                    Console.WriteLine("entity " + renamedEntity.Id + " name=\"" + renamedEntity.Name + "\" parent=" +
                        (renamedEntity.Parent ?? "-"));
                    return 0;
                case "reparent-entity":
                    Require(args, 5, "reparent-entity <projectRoot> <scenePath> <entityId> <parentEntityId|->");
                    var reparentedEntity = await store.SetEntityParentAsync(args[1], args[2], args[3],
                        args[4] == "-" ? null : args[4], token);
                    Console.WriteLine("entity " + reparentedEntity.Id + " " + reparentedEntity.Name + " parent=" +
                        (reparentedEntity.Parent ?? "-"));
                    return 0;
                case "set-position":
                    Require(args, 7, "set-position <projectRoot> <scenePath> <entityId> <x> <y> <z>");
                    if (!double.TryParse(args[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var positionX)
                        || !double.TryParse(args[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var positionY)
                        || !double.TryParse(args[6], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var positionZ))
                        throw new GamesCanonicalException("Entity position X, Y and Z must be numbers.");
                    var movedEntity = await store.SetEntityPositionAsync(args[1], args[2], args[3],
                        positionX, positionY, positionZ, token);
                    Console.WriteLine("entity " + movedEntity.Id + " " + movedEntity.Name + " pos=" +
                        string.Join(",", movedEntity.Transform.Position.Select(value =>
                            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
                    return 0;
                case "set-rotation":
                    Require(args, 7, "set-rotation <projectRoot> <scenePath> <entityId> <x> <y> <z>");
                    if (!TryVector(args, out var rotationX, out var rotationY, out var rotationZ))
                        throw new GamesCanonicalException("Entity rotation X, Y and Z must be numbers.");
                    var rotatedEntity = await store.SetEntityRotationAsync(args[1], args[2], args[3],
                        rotationX, rotationY, rotationZ, token);
                    Console.WriteLine("entity " + rotatedEntity.Id + " " + rotatedEntity.Name + " rot=" +
                        string.Join(",", rotatedEntity.Transform.Rotation.Select(value =>
                            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
                    return 0;
                case "set-scale":
                    Require(args, 7, "set-scale <projectRoot> <scenePath> <entityId> <x> <y> <z>");
                    if (!TryVector(args, out var scaleX, out var scaleY, out var scaleZ))
                        throw new GamesCanonicalException("Entity scale X, Y and Z must be numbers.");
                    var scaledEntity = await store.SetEntityScaleAsync(args[1], args[2], args[3],
                        scaleX, scaleY, scaleZ, token);
                    Console.WriteLine("entity " + scaledEntity.Id + " " + scaledEntity.Name + " scale=" +
                        string.Join(",", scaledEntity.Transform.Scale.Select(value =>
                            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))));
                    return 0;
                case "import-asset":
                    Require(args, 5, "import-asset <projectRoot> <sourceFile> <name> <kind>");
                    var asset = await store.ImportAssetAsync(args[1], args[2], args[3], args[4], token);
                    Console.WriteLine("asset " + asset.Id + " " + asset.Path + " sha256=" + asset.Sha256);
                    return 0;
                case "add-hud":
                    Require(args, 2, "add-hud <projectRoot>");
                    var hud = await store.AddHudButtonAsync(args[1], token);
                    Console.WriteLine("hud ui=" + hud.UiPath + " button=" + hud.ButtonId + " (" + hud.ButtonText + ") -> " +
                        hud.TargetComponentName + "." + hud.TargetMethod + " script=" + hud.HandlerScript);
                    return 0;
                case "hud":
                    Require(args, 2, "hud <projectRoot>");
                    var hudButton = await store.GetHudButtonAsync(args[1], token)
                        ?? throw new GamesHudWiringException("unwired", "This canonical project has no HUD button wiring.");
                    var hudProject = await store.OpenProjectAsync(args[1], token);
                    if (hudProject.MainScene is null)
                        throw new GamesHudWiringException("no_main_scene", "The project has no main scene.");
                    var hudSceneRef = hudProject.Scenes.First(scene => scene.Id == hudProject.MainScene);
                    var hudScene = await store.OpenSceneAsync(args[1], hudSceneRef.Path, token);
                    GamesCanonicalComponent? hudHandler = null;
                    foreach (var hudEntity in hudScene.Entities)
                        foreach (var hudComponent in hudEntity.Components)
                            if (hudComponent.Id == hudButton.TargetComponentId) hudHandler = hudComponent;
                    if (hudHandler is null)
                        throw new GamesHudWiringException("unknown_target", "The wired C# component is missing from the scene.");
                    var hudRun = new GamesCsharpComponentHost(args[1]).Invoke(hudHandler, hudButton.TargetMethod, token);
                    Console.WriteLine("HUD_EVENT " + hudButton.ButtonId + "." + GamesHudHostContract.ClickedEvent +
                        " -> " + hudButton.TargetComponentName + "." + hudButton.TargetMethod);
                    Console.WriteLine("HUD_HOST type=" + hudRun.TypeName + " transactional=" + hudRun.Transactional.ToString().ToLowerInvariant());
                    Console.WriteLine(JsonSerializer.Serialize(hudRun.Values, JsonOptions));
                    return 0;
                case "hud-session":
                    Require(args, 2, "hud-session <projectRoot> [invocations]");
                    var sessionHud = await store.GetHudButtonAsync(args[1], token)
                        ?? throw new GamesHudWiringException("unwired", "This canonical project has no HUD button wiring.");
                    var sessionHudProject = await store.OpenProjectAsync(args[1], token);
                    if (sessionHudProject.MainScene is null)
                        throw new GamesHudWiringException("no_main_scene", "The project has no main scene.");
                    var sessionHudSceneRef = sessionHudProject.Scenes.First(scene => scene.Id == sessionHudProject.MainScene);
                    var sessionHudScene = await store.OpenSceneAsync(args[1], sessionHudSceneRef.Path, token);
                    GamesCanonicalComponent? sessionHudHandler = null;
                    foreach (var sessionEntity in sessionHudScene.Entities)
                        foreach (var sessionComponent in sessionEntity.Components)
                            if (sessionComponent.Id == sessionHud.TargetComponentId) sessionHudHandler = sessionComponent;
                    if (sessionHudHandler is null)
                        throw new GamesHudWiringException("unknown_target", "The wired C# component is missing from the scene.");
                    var sessionCount = 2;
                    if (args.Length > 2 && (!int.TryParse(args[2], out sessionCount) || sessionCount < 1 || sessionCount > 100))
                        throw new GamesCanonicalException("The invocation count must be an integer from 1 to 100.");
                    var persistentHud = new GamesCsharpComponentHost(args[1]).StartSession(sessionHudHandler, sessionHud.TargetMethod, token);
                    try
                    {
                        Console.WriteLine("HUD_EVENT " + sessionHud.ButtonId + "." + GamesHudHostContract.ClickedEvent +
                            " -> " + sessionHud.TargetComponentName + "." + sessionHud.TargetMethod);
                        Console.WriteLine("HUD_HOST type=" + persistentHud.TypeName + " transactional=" +
                            persistentHud.Transactional.ToString().ToLowerInvariant() + " persistent=true");
                        Console.WriteLine("HUD_READY invoked=" + persistentHud.ReadyInvoked.ToString().ToLowerInvariant());
                        for (var invocation = 1; invocation <= sessionCount; invocation++)
                        {
                            var sessionRun = persistentHud.Invoke(sessionHud.TargetMethod, token);
                            Console.WriteLine("HUD_INVOCATION " + sessionRun.SessionInvocations + " reused=" +
                                sessionRun.ReusedInstance.ToString().ToLowerInvariant() + " " +
                                JsonSerializer.Serialize(sessionRun.Values, JsonOptions));
                        }
                    }
                    finally
                    {
                        persistentHud.Dispose();
                        Console.WriteLine("HUD_EXIT component=" + sessionHud.TargetComponentName + " invoked=" +
                            persistentHud.ExitInvoked.ToString().ToLowerInvariant() + " error=" +
                            (persistentHud.ExitError ?? "none"));
                        if (persistentHud.ExitValues is { } exitValues)
                            Console.WriteLine(JsonSerializer.Serialize(exitValues, JsonOptions));
                    }
                    return 0;
                case "scene-graph":
                    Require(args, 2, "scene-graph <projectRoot>");
                    var graphProject = await store.OpenProjectAsync(args[1], token);
                    if (graphProject.MainScene is null)
                        throw new GamesCanonicalException("The project has no main scene.");
                    var graphSceneRef = graphProject.Scenes.First(scene => scene.Id == graphProject.MainScene);
                    var graphScene = await store.OpenSceneAsync(args[1], graphSceneRef.Path, token);
                    var graphLinks = graphScene.Entities.Count(entity => entity.Parent is not null);
                    Console.WriteLine("SCENE_GRAPH name=" + graphSceneRef.Name + " dimension=" + graphScene.Dimension +
                        " entities=" + graphScene.Entities.Length + " links=" + graphLinks);
                    foreach (var graphEntity in graphScene.Entities)
                    {
                        var parentName = graphEntity.Parent is null ? "-" :
                            graphScene.Entities.FirstOrDefault(item => item.Id == graphEntity.Parent)?.Name ?? "?";
                        var graphComponents = graphEntity.Components.Length == 0 ? "(none)" :
                            string.Join(",", graphEntity.Components.Select(component => component.Name + ":" + component.Type));
                        var graphPosition = string.Join(",", graphEntity.Transform.Position.Select(value =>
                            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
                        Console.WriteLine("NODE name=" + graphEntity.Name + " parent=" + parentName +
                            " pos=" + graphPosition + " components=" + graphComponents);
                    }
                    return 0;
                case "hud-assets":
                    Require(args, 2, "hud-assets <projectRoot>");
                    var hudAssets = await store.GetHudAssetsAsync(args[1], token);
                    Console.WriteLine("HUD_ASSETS count=" + hudAssets.Count);
                    foreach (var hudAsset in hudAssets)
                        Console.WriteLine("HUD_ASSET path=" + hudAsset.UiPath + " id=" + hudAsset.UiId +
                            " name=" + hudAsset.UiName + " chars=" + hudAsset.Markup.Length + " buttons=" +
                            (hudAsset.Buttons.Length == 0 ? "(none)" : string.Join(",", hudAsset.Buttons.Select(item =>
                                item.ButtonId + "->" + item.TargetComponentName + "." + item.TargetMethod))));
                    return 0;
                case "hud-dispatch":
                    Require(args, 3, "hud-dispatch <projectRoot> <buttonId> [buttonId...]");
                    var dispatchHuds = await store.GetHudButtonsAsync(args[1], token);
                    if (dispatchHuds.Count == 0)
                        throw new GamesHudWiringException("unwired", "This canonical project has no HUD button wiring.");
                    var dispatchProject = await store.OpenProjectAsync(args[1], token);
                    if (dispatchProject.MainScene is null)
                        throw new GamesHudWiringException("no_main_scene", "The project has no main scene.");
                    var dispatchSceneRef = dispatchProject.Scenes.First(scene => scene.Id == dispatchProject.MainScene);
                    var dispatchScene = await store.OpenSceneAsync(args[1], dispatchSceneRef.Path, token);
                    var dispatchSessions = new Dictionary<string, GamesCsharpComponentSession>(StringComparer.Ordinal);
                    var dispatchOrder = new List<GamesCanonicalHudButton>();
                    try
                    {
                        for (var index = 2; index < args.Length; index++)
                        {
                            var buttonId = args[index];
                            var dispatchHud = dispatchHuds.FirstOrDefault(item => item.ButtonId == buttonId)
                                ?? throw new GamesHudWiringException("unknown_button", "The HUD has no wired button '" + buttonId + "'.");
                            var dispatchTarget = FindComponent(dispatchScene, dispatchHud.TargetComponentId)
                                ?? throw new GamesHudWiringException("unknown_target", "The wired C# component " + dispatchHud.TargetComponentId + " is missing from the scene.");
                            if (!dispatchSessions.TryGetValue(dispatchTarget.Id, out var dispatchSession))
                            {
                                dispatchSession = new GamesCsharpComponentHost(args[1]).StartSession(dispatchTarget, dispatchHud.TargetMethod, token);
                                dispatchSessions[dispatchTarget.Id] = dispatchSession;
                                dispatchOrder.Add(dispatchHud);
                            }
                            var dispatchRun = dispatchSession.Invoke(dispatchHud.TargetMethod, token);
                            Console.WriteLine("HUD_INVOCATION button=" + dispatchHud.ButtonId + " event=" + dispatchHud.ButtonId +
                                "." + GamesHudHostContract.ClickedEvent + " component=" + dispatchHud.TargetComponentName +
                                " method=" + dispatchHud.TargetMethod + " session=" + dispatchRun.SessionInvocations +
                                " reused=" + dispatchRun.ReusedInstance.ToString().ToLowerInvariant() + " ready=" +
                                dispatchRun.ReadyInvoked.ToString().ToLowerInvariant() + " " +
                                JsonSerializer.Serialize(dispatchRun.Values, JsonOptions));
                        }
                    }
                    finally
                    {
                        foreach (var dispatched in dispatchOrder)
                        {
                            var dispatchSession = dispatchSessions[dispatched.TargetComponentId];
                            dispatchSession.Dispose();
                            Console.WriteLine("HUD_EXIT component=" + dispatched.TargetComponentName + " invoked=" +
                                dispatchSession.ExitInvoked.ToString().ToLowerInvariant() + " error=" +
                                (dispatchSession.ExitError ?? "none"));
                            if (dispatchSession.ExitValues is { } exitValues)
                                Console.WriteLine(JsonSerializer.Serialize(exitValues, JsonOptions));
                        }
                    }
                    return 0;
                case "hud-state-reset":
                    Require(args, 3, "hud-state-reset <projectRoot> <stateDir>");
                    var resetProject = await store.OpenProjectAsync(args[1], token);
                    var resetStateStore = new GamesCsharpStateStore(args[2]);
                    var resetCount = resetStateStore.ResetProjectState(resetProject.Id);
                    Console.WriteLine("HUD_STATE_RESET project=" + resetProject.Id + " dir=" + resetStateStore.Root +
                        " removed=" + resetCount);
                    return 0;
                case "hud-state":
                    Require(args, 4, "hud-state <projectRoot> <stateDir> <buttonId> [buttonId...]");
                    var stateHuds = await store.GetHudButtonsAsync(args[1], token);
                    if (stateHuds.Count == 0)
                        throw new GamesHudWiringException("unwired", "This canonical project has no HUD button wiring.");
                    var stateProject = await store.OpenProjectAsync(args[1], token);
                    if (stateProject.MainScene is null)
                        throw new GamesHudWiringException("no_main_scene", "The project has no main scene.");
                    var stateSceneRef = stateProject.Scenes.First(scene => scene.Id == stateProject.MainScene);
                    var stateScene = await store.OpenSceneAsync(args[1], stateSceneRef.Path, token);
                    var stateStore = new GamesCsharpStateStore(args[2]);
                    var stateSessions = new Dictionary<string, GamesCsharpComponentSession>(StringComparer.Ordinal);
                    var stateOrder = new List<GamesCanonicalHudButton>();
                    Console.WriteLine("HUD_STATE dir=" + stateStore.Root + " project=" + stateProject.Id);
                    try
                    {
                        for (var index = 3; index < args.Length; index++)
                        {
                            var buttonId = args[index];
                            var stateHud = stateHuds.FirstOrDefault(item => item.ButtonId == buttonId)
                                ?? throw new GamesHudWiringException("unknown_button", "The HUD has no wired button '" + buttonId + "'.");
                            var stateTarget = FindComponent(stateScene, stateHud.TargetComponentId)
                                ?? throw new GamesHudWiringException("unknown_target", "The wired C# component " + stateHud.TargetComponentId + " is missing from the scene.");
                            if (!stateSessions.TryGetValue(stateTarget.Id, out var stateSession))
                            {
                                stateSession = new GamesCsharpComponentHost(args[1], stateStore, stateProject.Id)
                                    .StartSession(stateTarget, stateHud.TargetMethod, token);
                                stateSessions[stateTarget.Id] = stateSession;
                                stateOrder.Add(stateHud);
                            }
                            var stateRun = stateSession.Invoke(stateHud.TargetMethod, token);
                            Console.WriteLine("HUD_INVOCATION button=" + stateHud.ButtonId + " component=" + stateHud.TargetComponentName +
                                " method=" + stateHud.TargetMethod + " session=" + stateRun.SessionInvocations +
                                " reused=" + stateRun.ReusedInstance.ToString().ToLowerInvariant() + " ready=" +
                                stateRun.ReadyInvoked.ToString().ToLowerInvariant() + " restored=" +
                                stateRun.StateRestored.ToString().ToLowerInvariant() + " stale=" +
                                stateRun.StateStale.ToString().ToLowerInvariant() + " " +
                                JsonSerializer.Serialize(stateRun.Values, JsonOptions));
                        }
                    }
                    finally
                    {
                        foreach (var stated in stateOrder)
                        {
                            var stateSession = stateSessions[stated.TargetComponentId];
                            stateSession.Dispose();
                            Console.WriteLine("HUD_EXIT component=" + stated.TargetComponentName + " invoked=" +
                                stateSession.ExitInvoked.ToString().ToLowerInvariant() + " error=" +
                                (stateSession.ExitError ?? "none") + " stateError=" +
                                (stateSession.StateSaveError ?? "none"));
                            if (stateSession.ExitValues is { } exitValues)
                                Console.WriteLine(JsonSerializer.Serialize(exitValues, JsonOptions));
                        }
                    }
                    return 0;
                case "scene-graph-foundation":
                    Require(args, 2, "scene-graph-foundation <check|template|runtime> [arguments]");
                    if (args.Length >= 2 && args[1] == "check") return RunSceneGraphCheck();
                    if (args.Length >= 2 && args[1] == "runtime") return SceneGraphRuntimeCheck.Run();
                    if (args.Length >= 3 && args[1] == "template")
                    {
                        var templateArg = Haven.SceneGraph.SceneGraphBuiltInTemplates.Find(args[2])
                            ?? throw new GamesCanonicalException("Template '" + args[2] + "' is not registered.");
                        var registry = Haven.SceneGraph.SceneGraphBuiltInCatalog.CreateRegistry(includeHidden: true);
                        var instance = Haven.SceneGraph.SceneGraphTemplateBuilder.InstantiateEntity(templateArg, registry,
                            args.Length > 3 ? args[3] : templateArg.DefaultEntityName ?? templateArg.Name);
                        Console.WriteLine(Haven.SceneGraph.SceneGraphSerialization.WriteDocument(new Haven.SceneGraph.SceneGraphDocument
                        {
                            Name = templateArg.Name,
                            Entities = [instance]
                        }));
                        return 0;
                    }
                    Console.WriteLine("scene-graph-foundation check|template <id> [name]");
                    return 0;
                case "tib":
                    RunTibAcceptance();
                    return 0;
                case "bridge":
                    Require(args, 3, "bridge <handshakeFile> <command> [jsonArgs]");
                    await using (var client = new Ue6EditorBridgeClient())
                    {
                        await client.ConnectAsync(args[1], token);
                        var welcome = client.Welcome!;
                        Console.WriteLine("welcome engine=" + welcome.Engine + " version=" + welcome.EngineVersion +
                            " pid=" + welcome.Pid + " project=" + welcome.Project +
                            " capabilities=" + string.Join(",", welcome.Capabilities));
                        IReadOnlyDictionary<string, JsonElement>? bridgeArgs = null;
                        if (args.Length > 3)
                        {
                            bridgeArgs = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args[3])
                                ?? throw new GamesCanonicalException("The bridge arguments are empty.");
                        }
                        var result = await client.SendAsync(args[2], bridgeArgs, token);
                        Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
                    }
                    return 0;
                case "show":
                    Require(args, 2, "show <projectRoot>");
                    var loaded = await store.OpenProjectAsync(args[1], token);
                    Console.WriteLine(JsonSerializer.Serialize(loaded, JsonOptions));
                    foreach (var sceneRef in loaded.Scenes)
                    {
                        var loadedScene = await store.OpenSceneAsync(args[1], sceneRef.Path, token);
                        Console.WriteLine("scene " + loadedScene.Id + " " + loadedScene.Name + " " + loadedScene.Dimension +
                            " entities=" + loadedScene.Entities.Length + " lighting=" + loadedScene.LightingStyle);
                        foreach (var item in loadedScene.Entities)
                            foreach (var itemComponent in item.Components)
                                Console.WriteLine("  " + item.Name + " [" + item.Id + "] " + itemComponent.Type + " " +
                                    itemComponent.Name + " " + JsonSerializer.Serialize(itemComponent.Properties ?? new Dictionary<string, JsonElement>(), JsonOptions).Replace("\n", " "));
                    }
                    return 0;
                case "stage":
                    Require(args, 2, "stage <projectRoot>");
                    var stage = await store.StageAsync(args[1], token);
                    Console.WriteLine("canonicalDigest=" + stage.CanonicalDigest);
                    Console.WriteLine("staging=" + Path.Combine(Path.GetFullPath(args[1]), ".9to1", "staging", "ue6"));
                    Console.WriteLine("map=" + stage.Map.Length + " materialized=" + stage.Materialized.ToString().ToLowerInvariant());
                    foreach (var entry in stage.Map)
                        Console.WriteLine(entry.Kind + " " + entry.Path + " -> " + entry.EngineObjectPath + " rev=" + entry.CanonicalRevision);
                    return 0;
                case "verify":
                    Require(args, 2, "verify <projectRoot>");
                    var verified = await store.OpenProjectAsync(args[1], token);
                    var stageOne = await store.StageAsync(args[1], token);
                    var sceneCount = 0;
                    foreach (var sceneRef in verified.Scenes)
                    {
                        var loadedScene = await store.OpenSceneAsync(args[1], sceneRef.Path, token);
                        sceneCount += loadedScene.Entities.Length;
                    }
                    var stagePath = Path.Combine(Path.GetFullPath(args[1]), ".9to1", "staging", "ue6", "stage.json");
                    var mappingPath = Path.Combine(Path.GetFullPath(args[1]), ".9to1", "staging", "ue6", "mapping.json");
                    if (!File.Exists(stagePath) || !File.Exists(mappingPath))
                        throw new GamesCanonicalException("The derived staging files are missing after stage.");
                    Console.WriteLine("verify=ok project=" + verified.Name + " scenes=" + verified.Scenes.Length +
                        " sceneEntities=" + sceneCount + " assets=" + verified.Assets.Length + " map=" + stageOne.Map.Length +
                        " digest=" + stageOne.CanonicalDigest);
                    return 0;
                default:
                    Usage();
                    return 64;
            }
        }
        catch (Exception error) when (error is GamesCanonicalException or Ue6EditorBridgeException or GamesHudWiringException
            or GamesCsharpHostException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Console.Error.WriteLine(error switch
            {
                Ue6EditorBridgeException bridge => "ERROR[" + bridge.Code + "]: " + bridge.Message,
                GamesHudWiringException wiring => "ERROR[" + wiring.Code + "]: " + wiring.Message,
                GamesCsharpHostException host => "ERROR[" + host.Code + "]: " + host.Message,
                _ => "ERROR: " + error.Message
            });
            return 1;
        }
    }

    private static int RunSceneGraphCheck()
    {
        var registry = Haven.SceneGraph.SceneGraphBuiltInCatalog.CreateRegistry(includeHidden: true);
        var categories = Haven.SceneGraph.SceneGraphComponentCategories.All;
        Console.WriteLine("registry providers=" + registry.Providers.Count + " components=" + registry.All.Count +
            " features=" + registry.Features.Count + " categories=" + categories.Count + " templates=" +
            Haven.SceneGraph.SceneGraphBuiltInTemplates.All.Count + " visibleTemplates=" + Haven.SceneGraph.SceneGraphBuiltInTemplates.Visible().Count);
        var failures = new List<string>();
        foreach (var category in categories)
        {
            var count = registry.All.Count(definition => definition.Category == category.Id);
            Console.WriteLine("category " + category.Id + " hidden=" + category.Hidden.ToString().ToLowerInvariant() + " components=" + count);
            if (category.Hidden && count > 0) failures.Add("Hidden category " + category.Id + " exposes " + count + " components.");
        }
        foreach (var feature in registry.Features)
        {
            var resolution = registry.ResolveFeatures([feature.Id]);
            if (!resolution.IsComplete) failures.Add("Feature " + feature.Id + " does not resolve: " + string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
            var resolvedFeature = registry.FindFeature(feature.Id)!;
            foreach (var componentId in resolvedFeature.ProvidedComponents)
                if (registry.Resolve(componentId) is null) failures.Add("Feature " + feature.Id + " provides unregistered component " + componentId + ".");
        }
        foreach (var definition in registry.All)
        {
            var resolution = registry.ResolveDependencies([definition.Id]);
            if (!resolution.IsComplete) failures.Add("Component " + definition.Id + " does not resolve: " + string.Join("; ", resolution.MissingRequired.Concat(resolution.Conflicts)));
            if (!registry.Providers.Any(provider => provider.ProviderId == definition.ProviderId))
                failures.Add("Component " + definition.Id + " refers to unregistered provider " + definition.ProviderId + ".");
            if (definition.Methods.Length == 0 && definition.Properties.Length <= 2)
                Console.WriteLine("thin-component " + definition.Id + " methods=" + definition.Methods.Length + " properties=" + definition.Properties.Length);
        }
        foreach (var template in Haven.SceneGraph.SceneGraphBuiltInTemplates.All)
        {
            if (template.Hidden)
            {
                var hasHiddenCategory = template.Id == "systems.fort-character";
                if (hasHiddenCategory) Console.WriteLine("hidden-template " + template.Id);
                continue;
            }
            try
            {
                var entity = Haven.SceneGraph.SceneGraphTemplateBuilder.InstantiateEntity(template, registry,
                    template.DefaultEntityName ?? template.Name);
                var document = new Haven.SceneGraph.SceneGraphDocument { Name = template.Name, Entities = [entity] };
                var issues = Haven.SceneGraph.SceneGraphDocumentValidator.ValidateDocument(document, registry);
                foreach (var issue in issues) failures.Add("Template " + template.Id + " (" + issue.Code + "): " + issue.Message);
                var bindings = entity.Components.Sum(component => component.Bindings?.Count ?? 0);
                Console.WriteLine("template " + template.Id + " components=" + entity.Components.Count + " bindings=" + bindings + " issues=" + issues.Count);
                if (template.CreatesPrefab || template.Id.StartsWith("inventory.ranged-", StringComparison.Ordinal) || template.Id == "systems.vehicle")
                {
                    var prefab = Haven.SceneGraph.SceneGraphTemplateBuilder.InstantiatePrefab(template with { CreatesPrefab = true }, registry, (template.DefaultEntityName ?? template.Name) + " Prefab", template.Description);
                    var prefabRoundTrip = Haven.SceneGraph.SceneGraphSerialization.ReadPrefab(Haven.SceneGraph.SceneGraphSerialization.WritePrefab(prefab));
                    var prefabDoc = new Haven.SceneGraph.SceneGraphDocument { Name = prefabRoundTrip.Name, Entities = prefabRoundTrip.Entities };
                    var prefabIssues = Haven.SceneGraph.SceneGraphDocumentValidator.ValidateDocument(prefabDoc, registry);
                    foreach (var issue in prefabIssues) failures.Add("Prefab template " + template.Id + " (" + issue.Code + "): " + issue.Message);
                }
            }
            catch (Exception error)
            {
                failures.Add("Template " + template.Id + " threw " + error.GetType().Name + ": " + error.Message);
            }
        }
        if (Haven.SceneGraph.SceneGraphBuiltInTemplates.Visible().Any(template => template.Id == "systems.fort-character" || template.Hidden))
            failures.Add("Fort Character template must remain hidden while Epic APIs are unavailable.");
        if (registry.All.Any(definition => definition.Category == Haven.SceneGraph.SceneGraphComponentCategories.FortCharacter))
            failures.Add("Fort Character category must remain hidden and empty while Epic APIs are unavailable.");
        foreach (var failure in failures) Console.WriteLine("FAIL " + failure);
        Console.WriteLine("SCENE_GRAPH_CHECK=" + (failures.Count == 0 ? "PASS" : "FAIL") + " failures=" + failures.Count);
        return failures.Count == 0 ? 0 : 2;
    }

    private static void Require(string[] args, int count, string usage)
    {
        if (args.Length < count) throw new GamesCanonicalException("Usage: " + usage);
    }

    private static void RunTibAcceptance()
    {
        var seen = new HashSet<GamesInteropErrorCode>();
        static GamesInteropErrorCode Expect(Action action)
        {
            try { action(); }
            catch (GamesInteropException error)
            {
                Console.WriteLine("refused code=" + error.Code + " :: " + error.Message);
                return error.Code;
            }
            throw new GamesCanonicalException("The fail-closed TIB contract unexpectedly allowed an operation.");
        }

        try
        {
            _ = new GamesInteropManifest(2, "9to1 Games", Array.Empty<GamesInteropEntry>());
            throw new GamesCanonicalException("A wrong interop manifest version was accepted.");
        }
        catch (GamesInteropException error) when (error.Code == GamesInteropErrorCode.ToolchainIncompatible)
        {
            seen.Add(error.Code);
            Console.WriteLine("refused code=" + error.Code + " :: wrong manifest version");
        }

        var manifest = new GamesInteropManifest(1, "9to1 Games",
        [
            new("scene.transform.read", "9to1 Games", "snapshot-read",
                GameTransactionOperationClass.DeterministicPureOrSnapshotRead,
                [GamesTransactionPhase.InsideAttempt, GamesTransactionPhase.AfterCommit], true),
            new("entity.transform.write", "9to1 Games", "engine-bridge",
                GameTransactionOperationClass.ReversibleAttemptLocalOrEngineOwnedWrite,
                [GamesTransactionPhase.InsideAttempt], true),
            new("audio.play", "9to1 Wave", "post-commit-route",
                GameTransactionOperationClass.NonRollbackableDeferredOrProhibited,
                [GamesTransactionPhase.InsideAttempt, GamesTransactionPhase.AfterCommit], true),
            new("unverified.write", "9to1 Games", "engine-bridge",
                GameTransactionOperationClass.ReversibleAttemptLocalOrEngineOwnedWrite,
                [GamesTransactionPhase.InsideAttempt], false)
        ]);
        var host = new GamesCsharpHostContract(manifest, new UnsupportedGameEngineTransactionalBridge());
        Console.WriteLine("bridgeQualified=" + host.BridgeQualified.ToString().ToLowerInvariant() + " :: " + host.BridgeState);
        if (host.BridgeQualified) throw new GamesCanonicalException("The unsupported bridge was reported as qualified.");

        var attempt = host.BeginAttempt("csharp gameplay attempt");
        attempt.Call("scene.transform.read", GamesTransactionPhase.InsideAttempt);
        Console.WriteLine("allowed pure snapshot read inside attempt");
        seen.Add(Expect(() => attempt.Call("not.declared", GamesTransactionPhase.InsideAttempt)));
        seen.Add(Expect(() => attempt.Call("scene.transform.read", GamesTransactionPhase.OutermostCommit)));
        seen.Add(Expect(() => attempt.Call("unverified.write", GamesTransactionPhase.InsideAttempt)));
        seen.Add(Expect(() => attempt.Call("entity.transform.write", GamesTransactionPhase.InsideAttempt)));
        seen.Add(Expect(() => attempt.Call("audio.play", GamesTransactionPhase.InsideAttempt)));

        var handle = attempt.CreateHandle("native-object-1");
        attempt.RequireHandle(handle);
        var discarded = attempt.DeferEffect("Wave", "play click", "click-1");
        attempt.Abort();
        seen.Add(Expect(() => attempt.RequireHandle(handle)));
        if (discarded.Status != GamesDeferredStatus.Discarded)
            throw new GamesCanonicalException("Abort did not discard the pending deferred effect.");
        Console.WriteLine("aborted effect status=" + discarded.Status + " dispatched=" + (discarded.Status == GamesDeferredStatus.Dispatched).ToString().ToLowerInvariant());

        var second = host.BeginAttempt("csharp gameplay attempt 2");
        var uncertain = second.DeferEffect("Wave", "play click", "click-2");
        seen.Add(Expect(second.Commit));
        if (uncertain.Status != GamesDeferredStatus.Uncertain)
            throw new GamesCanonicalException("An unconfirmed commit left the deferred effect in " + uncertain.Status + ".");
        Console.WriteLine("unconfirmed commit effect status=" + uncertain.Status + " dispatched=" + (uncertain.Status == GamesDeferredStatus.Dispatched).ToString().ToLowerInvariant());
        if (discarded.Status == GamesDeferredStatus.Dispatched || uncertain.Status == GamesDeferredStatus.Dispatched)
            throw new GamesCanonicalException("An unqualified bridge dispatched a deferred effect.");

        var required = new HashSet<GamesInteropErrorCode>
        {
            GamesInteropErrorCode.UnclassifiedSymbol, GamesInteropErrorCode.IllegalPhase,
            GamesInteropErrorCode.EscapedHandle, GamesInteropErrorCode.UnqualifiedWrite,
            GamesInteropErrorCode.DeferredEffectUncertain, GamesInteropErrorCode.ToolchainIncompatible
        };
        if (!required.IsSubsetOf(seen))
            throw new GamesCanonicalException("Not all TIB-06 refusal codes were exercised.");
        Console.WriteLine("TIB_ACCEPTANCE=PASS codes=" + string.Join(",", required.OrderBy(code => code)) +
            " bridgeQualified=false dispatched=0 scope=contract-fail-closed-not-verse-runtime");
    }

    private static bool TryVector(string[] args, out double x, out double y, out double z)
    {
        x = y = z = 0;
        return double.TryParse(args[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x)
            && double.TryParse(args[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y)
            && double.TryParse(args[6], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z);
    }

    private static GamesCanonicalComponent? FindComponent(GamesCanonicalScene scene, string componentId) =>
        scene.Entities.SelectMany(entity => entity.Components).FirstOrDefault(component => component.Id == componentId);

    private static JsonElement Scalar(string raw)
    {
        JsonElement value;
        try { value = JsonSerializer.Deserialize<JsonElement>(raw); }
        catch (JsonException) { value = JsonSerializer.SerializeToElement(raw); }
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            throw new GamesCanonicalException("Property values must be a JSON string, number or boolean: " + raw);
        return value;
    }

    private static void Usage()
    {
        Console.Error.WriteLine("""
            Usage: GamesCanonicalAcceptance <command> ...
              create <parent> <name> <2d|3d> [engineRevision]
              add-scene <projectRoot> <name> <2d|3d>
              scenes <projectRoot>
              add-entity <projectRoot> <scenePath> <name> [parentEntityId]
              attach-csharp <projectRoot> <scenePath> <entityId> <name> <scriptPath> <property=value>...
              set-property <projectRoot> <scenePath> <entityId> <componentId> <key> <value>
              entities <projectRoot> <scenePath>
              scaffold-ue6 <projectRoot> [editorBridgeSourceDirectory]
              add-component <projectRoot> <scenePath> <entityId> <type> <name> <reference>
              remove-component <projectRoot> <scenePath> <entityId> <componentId>
              rename-entity <projectRoot> <scenePath> <entityId> <newName>
              reparent-entity <projectRoot> <scenePath> <entityId> <parentEntityId|->
              set-position <projectRoot> <scenePath> <entityId> <x> <y> <z>
              set-rotation <projectRoot> <scenePath> <entityId> <x> <y> <z>
              set-scale <projectRoot> <scenePath> <entityId> <x> <y> <z>
              import-asset <projectRoot> <sourceFile> <name> <kind>
              show <projectRoot>
              stage <projectRoot>
              verify <projectRoot>
              bridge <handshakeFile> <command> [jsonArgs]
              add-hud <projectRoot>
              hud <projectRoot>
              hud-session <projectRoot> [invocations]
              scene-graph <projectRoot>
              hud-assets <projectRoot>
              hud-dispatch <projectRoot> <buttonId> [buttonId...]
              hud-state <projectRoot> <stateDir> <buttonId> [buttonId...]
              hud-state-reset <projectRoot> <stateDir>
              tib
            """);
    }
}
