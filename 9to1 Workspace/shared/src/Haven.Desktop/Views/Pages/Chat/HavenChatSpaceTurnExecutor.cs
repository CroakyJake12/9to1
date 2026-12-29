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
            : null;
        if (admittedInput is not null) request = request with { AttachmentIds = admittedInput.AttachmentIds };
        var (prompt, images) = await ResolveAttachmentsAsync(request, cancellationToken).ConfigureAwait(false);
        var activeCapabilities = await ResolveActiveCapabilitiesAsync(request, cancellationToken).ConfigureAwait(false);
        string? originalRefusal = null;
        var stream = _sessions.SendOnBranchAsync(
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
            branch,
            request.Conversation,
            prompt,
            request.Model,
            _preferences.DefaultEffort,
            activeCapabilities,
            agentName: "Haven",
            agentInstructions: BuildAgentInstructions(request),
            duoMode: request.DuoMode,
            workspaceRoot: null,
            projectContext: null,
            projectInstructions: null,
            images: images,
            cancellationToken: cancellationToken,
            generationOptions: _preferences.GenerationOptions,
            filePermission: _preferences.FilePermission,
            commandPermission: _preferences.CommandPermission,
            browserPermission: _preferences.BrowserPermission,
            existingUserInput: request.ExistingUserInput,
            attachmentIds: request.ExistingUserInput is null ? request.AttachmentIds : [],
            inputAccepted: request.InputAccepted);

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
        var (context, images) = await ResolveAttachmentsAsync(new ChatSpaceTurnRequest(request.Conversation, "",
            request.Model, ids, BranchId: request.BranchId), cancellationToken).ConfigureAwait(false);
        var turn = new ChatTeamTurn(coordination, ids, context.Trim(), images, request.ActionMode,
            request.EligibleModels, request.InputAccepted, progress);
        return await _sessions.SendCollaborativeOnBranchAsync(turn, request.Prompt, request.Model,
            _preferences.DefaultEffort, request.ToolGrant, request.DirectedParticipantIds, request.DirectedToAllAgents,
            _preferences.GenerationOptions, _preferences.FilePermission, _preferences.CommandPermission,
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

    private async Task<(string Prompt, IReadOnlyList<string>? Images)> ResolveAttachmentsAsync(
        ChatSpaceTurnRequest request,
        CancellationToken cancellationToken)
    {
        if (request.AttachmentIds.Count == 0)
            return (request.Prompt, null);

        if (_attachments is null)
            throw new InvalidOperationException("The original attachment service is unavailable for this request.");

        var context = await _attachments.BuildPromptContextAsync(
            request.Conversation.Id,
            request.AttachmentIds,
            options: null,
            cancellationToken).ConfigureAwait(false);

        var prompt = request.Prompt;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(context.ExtractedText)) parts.Add(context.ExtractedText);
        if (context.Notices.Count > 0) parts.Add("Attachment processing:\n" + string.Join("\n", context.Notices));
        if (request.ExistingUserInput is null && parts.Count > 0) prompt += "\n\n" + string.Join("\n\n", parts);

        return (prompt, context.ImageBase64.Count == 0 ? null : context.ImageBase64);
    }

    private Task<IReadOnlyCollection<ActiveCapability>> ResolveActiveCapabilitiesAsync(
        ChatSpaceTurnRequest request,
        CancellationToken cancellationToken) =>
        ResolveActiveCapabilitiesAsync(request.Conversation, request.ActionMode, cancellationToken);

    private async Task<IReadOnlyCollection<ActiveCapability>> ResolveActiveCapabilitiesAsync(
        Conversation conversation,
        ChatActionMode actionMode,
        CancellationToken cancellationToken)
    {
        if (_capabilities is null || actionMode == ChatActionMode.JustChat)
            return Array.Empty<ActiveCapability>();

        var definitions = await _capabilities.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        var platform = OperatingSystem.IsWindows() ? CapabilityPlatform.Windows
            : OperatingSystem.IsLinux() ? CapabilityPlatform.Linux
            : OperatingSystem.IsAndroid() ? CapabilityPlatform.Android
            : CapabilityPlatform.None;

        var allowedRisk = actionMode switch
        {
            ChatActionMode.AllowBasicActions => (CapabilityRiskClass?)CapabilityRiskClass.Low,
            _ => null
        };

        var candidates = definitions
            .Where(definition => definition.IsEnabled && definition.IsAgentUsable)
            .Where(definition => (definition.Platforms & platform) != 0 || platform == CapabilityPlatform.None)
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
