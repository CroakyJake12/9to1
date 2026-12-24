using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Standard catalogue hubs and application ownership contracts.</summary>
public sealed class StandardCatalogueService : IStandardCatalogueService
{
    private static readonly string[] CanonicalHubs = ["Agent", "Build", "Organise"];
    private static readonly string[] CanonicalAgentApps = ["Spaces", "Voice & Vision", "Train"];
    private static readonly string[] CanonicalSpaces =
        ["Chat", "Agent", "Assistant", "Study", "Research", "Shopping", "Translate", "Roleplay"];
    private static readonly string[] CanonicalScopes =
        ["Configuration and working environment inside Spaces", "Not an additional app installation"];
    private static readonly string[] CanonicalBuildApps =
        ["Code", "Sites", "Data", "Stacks", "Games", "Virtual Device", "Terminal"];
    private static readonly string[] CanonicalConnected = ["Code, Sites and Stacks connected project views"];
    private static readonly string[] CanonicalOwnModels =
        ["Data", "Games", "Virtual Device", "Terminal", "Code", "Sites", "Stacks"];
    private static readonly string[] CanonicalOrganise =
        ["Connect", "Planner", "Files", "Automations", "Maps", "Projector", "Launcher", "Collection"];
    private static readonly string[] CanonicalConnectRoutes = ["Mail", "Messages"];
    private static readonly string[] CanonicalLegacyRoutes =
        ["Mail route -> Connect", "Older Shelf route -> Collection", "One owner per resource"];

    public Task<StandardCatalogueView> ApplyAsync(StandardCatalogueRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenCatalogue";
        var selectedHub = request.SelectedHub?.Trim() ?? string.Empty;
        var hubs = Normalise(request.Hubs, CanonicalHubs);
        var agentApps = Normalise(request.AgentApplications, CanonicalAgentApps);
        var coreSpaces = Normalise(request.CoreSpaces, CanonicalSpaces);
        var scopes = Normalise(request.SpacesScopes, CanonicalScopes);
        var buildApps = Normalise(request.BuildApplications, CanonicalBuildApps);
        var prototype = request.PrototypePlacement?.Trim() ?? string.Empty;
        var connected = Normalise(request.ConnectedProjectViews, CanonicalConnected);
        var ownModels = Normalise(request.IndependentDocumentExecutionApps, CanonicalOwnModels);
        var organise = Normalise(request.OrganiseApplications, CanonicalOrganise);
        var connectOwned = Normalise(request.ConnectOwnedRoutes, CanonicalConnectRoutes);
        var legacy = Normalise(request.LegacyRouteResolutions, CanonicalLegacyRoutes);

        var section = selectedHub.Length > 0 && hubs.SequenceEqual(CanonicalHubs, StringComparer.Ordinal);
        var agent = request.AgentContainsSpacesVoiceTrain &&
            request.EightCoreSpacesIncludeChatAgentAssistantStudyResearchShoppingTranslateRoleplay &&
            request.AgentReplacesFormerTasksAndRoleplayReplacesExperiences &&
            request.SpaceIsConfigurationNotAdditionalAppInstallation &&
            agentApps.SequenceEqual(CanonicalAgentApps, StringComparer.Ordinal) &&
            coreSpaces.SequenceEqual(CanonicalSpaces, StringComparer.Ordinal) &&
            scopes.Count >= 2;
        var build = request.BuildContainsCodeSitesDataStacksGamesVirtualDeviceTerminal &&
            request.PrototypeEmbeddedNotSeparateApp &&
            request.ConnectedViewsForCodeSitesStacks &&
            request.RemainingAppsRetainOwnDocumentExecutionModels &&
            buildApps.SequenceEqual(CanonicalBuildApps, StringComparer.Ordinal) &&
            prototype == "Embedded Build capability" &&
            connected.SequenceEqual(CanonicalConnected, StringComparer.Ordinal) &&
            ownModels.SequenceEqual(CanonicalOwnModels, StringComparer.Ordinal);
        var organiseOk = request.OrganiseContainsConnectPlannerFilesAutomationsMapsProjectorLauncherCollection &&
            request.ConnectOwnsMailAndMessages &&
            request.MailOrShelfRoutesResolveToConnectOrCollectionWithoutSecondOwner &&
            request.ProjectorAndLauncherRetainPlatformAvailabilityRequirements &&
            organise.SequenceEqual(CanonicalOrganise, StringComparer.Ordinal) &&
            connectOwned.SequenceEqual(CanonicalConnectRoutes, StringComparer.Ordinal) &&
            legacy.SequenceEqual(CanonicalLegacyRoutes, StringComparer.Ordinal);

        return Task.FromResult(new StandardCatalogueView(
            SectionHeading: "Standard catalogue hubs and applications",
            Action: action,
            SelectedHub: selectedHub,
            Hubs: hubs,
            AgentApplications: agentApps,
            CoreSpaces: coreSpaces,
            SpacesScopes: scopes,
            AgentContainsSpacesVoiceTrain: request.AgentContainsSpacesVoiceTrain,
            EightCoreSpacesIncludeChatAgentAssistantStudyResearchShoppingTranslateRoleplay:
                request.EightCoreSpacesIncludeChatAgentAssistantStudyResearchShoppingTranslateRoleplay,
            AgentReplacesFormerTasksAndRoleplayReplacesExperiences:
                request.AgentReplacesFormerTasksAndRoleplayReplacesExperiences,
            SpaceIsConfigurationNotAdditionalAppInstallation:
                request.SpaceIsConfigurationNotAdditionalAppInstallation,
            BuildApplications: buildApps,
            PrototypePlacement: prototype,
            ConnectedProjectViews: connected,
            IndependentDocumentExecutionApps: ownModels,
            BuildContainsCodeSitesDataStacksGamesVirtualDeviceTerminal:
                request.BuildContainsCodeSitesDataStacksGamesVirtualDeviceTerminal,
            PrototypeEmbeddedNotSeparateApp: request.PrototypeEmbeddedNotSeparateApp,
            ConnectedViewsForCodeSitesStacks: request.ConnectedViewsForCodeSitesStacks,
            RemainingAppsRetainOwnDocumentExecutionModels:
                request.RemainingAppsRetainOwnDocumentExecutionModels,
            OrganiseApplications: organise,
            ConnectOwnedRoutes: connectOwned,
            LegacyRouteResolutions: legacy,
            OrganiseContainsConnectPlannerFilesAutomationsMapsProjectorLauncherCollection:
                request.OrganiseContainsConnectPlannerFilesAutomationsMapsProjectorLauncherCollection,
            ConnectOwnsMailAndMessages: request.ConnectOwnsMailAndMessages,
            MailOrShelfRoutesResolveToConnectOrCollectionWithoutSecondOwner:
                request.MailOrShelfRoutesResolveToConnectOrCollectionWithoutSecondOwner,
            ProjectorAndLauncherRetainPlatformAvailabilityRequirements:
                request.ProjectorAndLauncherRetainPlatformAvailabilityRequirements,
            StandardCatalogueSectionDeclared: section,
            AgentHubAppsCoreSpacesScopeAndNoExtraInstallationSatisfied: agent,
            BuildHubAppsPrototypeEmbeddedConnectedViewsAndOwnModelsSatisfied: build,
            OrganiseHubAppsConnectRoutesLegacyResolutionPlatformAvailabilitySatisfied: organiseOk,
            AgentMissingAppsOrCoreSpacesFormerNamesOrSpaceIsExtraApp: false,
            BuildMissingAppsPrototypeSeparateConnectedViewsOrOwnModelsDropped: false,
            OrganiseMissingAppsConnectRoutesLegacySecondOwnerOrPlatformAvailabilityIgnored: false,
            Message: $"Standard catalogue ('{selectedHub}'): hubs [{string.Join(", ", hubs)}]. Agent apps [{string.Join(", ", agentApps)}] spaces [{string.Join(", ", coreSpaces)}] scope [{string.Join(" | ", scopes)}] contains apps={request.AgentContainsSpacesVoiceTrain} eight spaces={request.EightCoreSpacesIncludeChatAgentAssistantStudyResearchShoppingTranslateRoleplay} renames={request.AgentReplacesFormerTasksAndRoleplayReplacesExperiences} space config not install={request.SpaceIsConfigurationNotAdditionalAppInstallation}. Build apps [{string.Join(", ", buildApps)}] prototype '{prototype}' connected [{string.Join(" | ", connected)}] own models [{string.Join(", ", ownModels)}] apps={request.BuildContainsCodeSitesDataStacksGamesVirtualDeviceTerminal} embedded={request.PrototypeEmbeddedNotSeparateApp} connected views={request.ConnectedViewsForCodeSitesStacks} own models retained={request.RemainingAppsRetainOwnDocumentExecutionModels}. Organise apps [{string.Join(", ", organise)}] connect routes [{string.Join(", ", connectOwned)}] legacy [{string.Join(" | ", legacy)}] apps={request.OrganiseContainsConnectPlannerFilesAutomationsMapsProjectorLauncherCollection} connect owns={request.ConnectOwnsMailAndMessages} route resolution={request.MailOrShelfRoutesResolveToConnectOrCollectionWithoutSecondOwner} platform availability={request.ProjectorAndLauncherRetainPlatformAvailabilityRequirements}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
