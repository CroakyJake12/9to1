using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Adapts the existing Chat session pipeline to the Chat Space's turn executor contract.
///
/// This bridge resolves pending attachment IDs to prompt context, forwards the turn to
/// <see cref="ChatSessionService"/>, and forwards streaming deltas so the CUI surface can render
/// incremental responses and reasoning. Thread settings are enforced by canonical capability and
/// GenUI directive contracts rather than prompt hints alone.
/// </summary>
public sealed class HavenChatSpaceTurnExecutor(
    ChatSessionService sessions,
    UserPreferencesService preferences,
    ICapabilityRepository? capabilities = null,
    IMessageAttachmentService? attachments = null) : IChatSpaceTurnExecutor, IChatSpaceRosterSource
#if !ANDROID
    , IChatReservedConversationSource
#endif
{
#if !ANDROID
    public Task<IReadOnlySet<Guid>> ReadReservedChatIdsAsync(CancellationToken token) =>
        global::Avalonia.Application.Current is global::Haven.Desktop.App app
            ? app.ReadAssistantChatIdsAsync(token)
            : throw new InvalidOperationException("The current Home profile is unavailable.");
#endif
    public bool RequiresOriginalSource => true;
    internal IConversationProductionRepository? Production { get; init; }
    private readonly ChatSessionService _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    private readonly UserPreferencesService _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
    private readonly ICapabilityRepository? _capabilities = capabilities;
    private readonly IMessageAttachmentService? _attachments = attachments;

    public async Task<CollaborativeConversation> ResolveRosterAsync(Conversation conversation, AssistantTeam roster,
        CancellationToken token) => (await _sessions.ResolveTeamRosterAsync(conversation, roster, token)
            .ConfigureAwait(false)).Conversation;

    public async Task ExecuteAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var branch = request.BranchId ?? throw new InvalidOperationException("The original conversation branch is required before sending.");
        var admittedInput = request.ExistingUserInput is null && request.Conversation is
                { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false, IsArchived: false } &&
                _sessions.SupportsPersistedChatInputAdmission
            ? new PersistedChatInputIntent(request.Conversation, branch, request.AttachmentIds)
                { ExpectedComposerOptions = request.Options?.Saved }
            : null;
        if (admittedInput is not null) request = request with { AttachmentIds = admittedInput.AttachmentIds };
        var originalSource = request.OriginalSource ??
            throw new InvalidOperationException("The original send is no longer active. Reopen the conversation.");
        var options = _preferences.GenerationOptions;
        var files = await ResolveAttachmentsAsync(request, options, cancellationToken).ConfigureAwait(false);
        var (available, selected) = await ResolveChatToolsAsync(request, cancellationToken).ConfigureAwait(false);
        if (files is not null) options = files.Bind(options);
        string? originalRefusal = null;
        var stream = _sessions.SendWithCommittedInputFromOriginalAsync(
            admittedInput,
            admittedInput is null ? null : async (admission, token) =>
            {
                if (admission.Receipt is { } accepted)
                {
                    if (request.InputAccepted is { } acknowledge)
                        await acknowledge(accepted.Message, token).ConfigureAwait(false);
                }
                else originalRefusal = admission.RefusalMessage;
            },
            originalSource,
            request.Conversation,
            request.Prompt,
            request.Model,
            _preferences.DefaultEffort,
            selected,
            agentName: "Haven",
            agentInstructions: BuildAgentInstructions(request),
            duoMode: request.DuoMode,
            workspaceRoot: null,
            projectContext: null,
            projectInstructions: null,
            images: files?.Images,
            cancellationToken: cancellationToken,
            generationOptions: options,
            filePermission: _preferences.FilePermission,
            commandPermission: _preferences.CommandPermission,
            browserPermission: _preferences.BrowserPermission,
            availableCapabilities: available,
            userInputCommitted: admittedInput is null ? request.InputAccepted : null,
            expectedBranchId: branch,
            existingUserInput: request.ExistingUserInput);

        await foreach (var item in stream.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            progress?.Report(item);
        }
        // The controller already recovers a refused unaccepted input. Throw
        // only after the exact original stream settled its explicit no-write
        // disposition, rather than inventing capability/provider failure.
        if (originalRefusal is not null) throw new InvalidOperationException(originalRefusal);
    }

    /// <summary>Both composer modes use the same admitted input and progress
    /// callbacks. Attachment text is request context, never saved as user text.</summary>
    public async Task<CollaborativeTurnOutcome> ExecuteCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        var coordination = request.Coordination ?? throw new InvalidOperationException("Open the saved roster first.");
        coordination.DemandRoster(collaboration);
        var ids = Array.AsReadOnly(request.AttachmentIds.ToArray());
        var options = _preferences.GenerationOptions;
        var files = await ResolveAttachmentsAsync(new ChatSpaceTurnRequest(request.Conversation, request.Prompt,
            request.Model, ids, BranchId: request.BranchId), options, cancellationToken).ConfigureAwait(false);
        if (files is not null) options = files.Bind(options);
        var turn = new ChatTeamTurn(coordination, ids, request.ActionMode,
            request.EligibleModels, request.InputAccepted, progress, request.OriginalSource ??
                throw new InvalidOperationException("The original team send is no longer active."))
            { ExpectedComposerOptions = request.Options?.Saved, QuestionSurface = request.QuestionSurface };
        return await _sessions.SendCollaborativeOnBranchAsync(turn, request.Prompt, request.Model,
            _preferences.DefaultEffort, request.ToolGrant, request.DirectedParticipantIds, request.DirectedToAllAgents,
            options, _preferences.FilePermission, _preferences.CommandPermission,
            _preferences.BrowserPermission, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Supervised assignment execution through the canonical chat service, with the
    /// same capability/permission forwarding as <see cref="ExecuteCollaborativeAsync"/>; the
    /// service owns begin/execute/persist/complete semantics.</summary>
    public async Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, string taskId, string participantId,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        var activeCapabilities = await ResolveActiveCapabilitiesAsync(
            request.Conversation, request.ActionMode, cancellationToken).ConfigureAwait(false);
        return await _sessions.ExecuteAssignmentAsync(request.Conversation, collaboration, taskId, participantId, request.Model,
            _preferences.DefaultEffort,
            conversationToolGrant: request.ToolGrant,
            generationOptions: _preferences.GenerationOptions,
            workspaceRoot: request.WorkspaceRoot,
            capabilities: activeCapabilities,
            filePermission: _preferences.FilePermission,
            commandPermission: _preferences.CommandPermission,
            browserPermission: _preferences.BrowserPermission,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whole-procedure execution through the canonical chat service, with the same
    /// capability/permission forwarding as <see cref="ExecuteCollaborativeAsync"/>; the
    /// service owns graph sequencing and per-step evidence-bound completion.</summary>
    public async Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, CollaborativeProcedureGraph graph,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(graph);
        var activeCapabilities = await ResolveActiveCapabilitiesAsync(
            request.Conversation, request.ActionMode, cancellationToken).ConfigureAwait(false);
        return await _sessions.ExecuteProcedureAsync(request.Conversation, collaboration, graph, request.Model,
            _preferences.DefaultEffort,
            conversationToolGrant: request.ToolGrant,
            generationOptions: _preferences.GenerationOptions,
            workspaceRoot: request.WorkspaceRoot,
            capabilities: activeCapabilities,
            filePermission: _preferences.FilePermission,
            commandPermission: _preferences.CommandPermission,
            browserPermission: _preferences.BrowserPermission,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<ChatBranchAttachmentGuard?> ResolveAttachmentsAsync(
        ChatSpaceTurnRequest request, GenerationOptions options, CancellationToken token)
    {
        if (request.AttachmentIds.Count == 0) return null;
        if (_attachments is null || Production is null || request.BranchId is not { } branch)
            throw new InvalidOperationException("The original attachment service is unavailable for this request.");
        return await ChatBranchAttachmentGuard.CaptureAsync(_attachments, Production, request.Conversation, branch,
            request.AttachmentIds, request.ExistingUserInput, options, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ChatSpaceToolReference>> ResolveDraftToolsAsync(IReadOnlyList<Guid> ids,
        CancellationToken token)
    {
        var definitions = _capabilities is null ? [] :
            await _capabilities.GetCapabilitiesAsync(token).ConfigureAwait(false);
        var lookup = definitions.ToLookup(row => row.Id);
        return Array.AsReadOnly(ids.Select(id =>
        {
            var matches = lookup[id].Take(2).ToArray();
            if (matches.Length != 1) return new ChatSpaceToolReference(id, "", "Unavailable tool", false);
            var row = matches[0];
            var available = row.IsEnabled && row.IsAttachable && row.IsAgentUsable &&
                (row.Platforms & HostPlatform) != 0 &&
                row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired;
            return new ChatSpaceToolReference(id, row.Key, row.Name, available);
        }).ToArray());
    }

    private async Task<(ActiveCapability[] Available, ActiveCapability[] Selected)> ResolveChatToolsAsync(
        ChatSpaceTurnRequest request, CancellationToken token)
    {
        if (request.ActionMode == ChatActionMode.JustChat || request.AttachmentIds.Count != 0 ||
            request.ExistingUserInput is not null || _capabilities is null)
            return ([], []);
        var references = request.CatalogueReferencesJson is { } json ? ChatDraftCatalogue.Read(json) ??
            throw new InvalidOperationException("Review the attached tools in the original chat.") : null;
        var ids = references?.Capabilities.ToHashSet() ?? [];
        var definitions = await _capabilities.GetCapabilitiesAsync(token).ConfigureAwait(false);
        var eligible = definitions.Where(row => row.IsEnabled && row.IsAgentUsable &&
            row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired &&
            (row.Platforms & HostPlatform) != 0 &&
            (request.ActionMode == ChatActionMode.AllowAllActions || row.RiskClass <= CapabilityRiskClass.Low)).ToArray();
        var selected = eligible.Where(row => row.IsAttachable && ids.Contains(row.Id)).ToArray();
        if (selected.Length != ids.Count || selected.Select(item => item.Id).Distinct().Count() != ids.Count)
            throw new InvalidOperationException("An attached tool is no longer available. Review the selected tools.");
        // Product-owned clock and public search can be inferred from a direct
        // question. A connector or plugin always requires its exact selection.
        var available = eligible.Where(row => row.IsBuiltIn && row.Key is "current-time" or "web-search" ||
            selected.Contains(row)).Select(ActiveCapability.FromDefinition).ToArray();
        return (available, selected.Select(ActiveCapability.FromDefinition).ToArray());
    }

    private static CapabilityPlatform HostPlatform => OperatingSystem.IsAndroid() ? CapabilityPlatform.Android :
        OperatingSystem.IsWindows() ? CapabilityPlatform.Windows :
        OperatingSystem.IsLinux() ? CapabilityPlatform.Linux : CapabilityPlatform.None;

    private async Task<IReadOnlyCollection<ActiveCapability>> ResolveActiveCapabilitiesAsync(
        Conversation conversation,
        ChatActionMode actionMode,
        CancellationToken cancellationToken)
    {
        if (_capabilities is null || actionMode == ChatActionMode.JustChat)
            return Array.Empty<ActiveCapability>();

        var definitions = await _capabilities.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        var platform = HostPlatform;

        var allowedRisk = actionMode switch
        {
            ChatActionMode.AllowBasicActions => (CapabilityRiskClass?)CapabilityRiskClass.Low,
            _ => null
        };

        var candidates = definitions
            .Where(definition => definition.IsEnabled && definition.IsAgentUsable)
            .Where(definition => (definition.Platforms & platform) != 0)
            .Where(definition => allowedRisk is null || definition.RiskClass <= allowedRisk.Value)
            .Select(ActiveCapability.FromDefinition)
            .ToArray();

        var plan = _sessions.GetToolAvailability(
            conversation.Mode,
            workspaceRoot: null,
            candidates,
            _preferences.FilePermission,
            _preferences.CommandPermission,
            _preferences.BrowserPermission);

        return plan.FilterCapabilities(candidates);
    }

    private static string BuildAgentInstructions(ChatSpaceTurnRequest request) =>
        GenUiChatDirectiveParser.ModelInstructionFor(request.ResponseMode);
}
