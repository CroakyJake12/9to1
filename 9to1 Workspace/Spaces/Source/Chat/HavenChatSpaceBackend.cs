using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

/// <summary>
/// Thin adapter over Haven's existing Chat repositories and services. It owns no persistence and
/// delegates every stored mutation to the shared production contracts.
/// </summary>
public sealed partial class HavenChatSpaceBackend : IChatSpaceBackend, IChatSpacePresentationSnapshotOwner, IChatSpaceDraftWriteOwner
{
    private readonly IConversationRepository conversations;
    private readonly IConversationProductionRepository production;
    private readonly ConversationPresentationReader presentationReader;
    private readonly IConversationVersioningService versioning;
    private readonly IMessageAttachmentService attachmentService;
    private readonly IChatSpaceModelCatalog models;
    private readonly IChatSpaceTurnExecutor turns;
    private readonly IConversationSafetyService safety;
    private readonly SpaceRegistry? registry;
    private readonly SpaceScope scope = SpaceScope.Chat;

    // Keep this actual overload: extensions already compiled against seven parameters retain
    // their Chat-only boundary rather than being rebound to a newly optional parameter.
    public HavenChatSpaceBackend(IConversationRepository conversations,
        IConversationProductionRepository production, IConversationVersioningService versioning,
        IMessageAttachmentService attachmentService, IChatSpaceModelCatalog models,
        IChatSpaceTurnExecutor turns, IConversationSafetyService safety)
    {
        this.conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        this.production = production ?? throw new ArgumentNullException(nameof(production));
        presentationReader = new(conversations, production);
        this.versioning = versioning ?? throw new ArgumentNullException(nameof(versioning));
        this.attachmentService = attachmentService ?? throw new ArgumentNullException(nameof(attachmentService));
        this.models = models ?? throw new ArgumentNullException(nameof(models));
        this.turns = turns ?? throw new ArgumentNullException(nameof(turns));
        this.safety = safety ?? throw new ArgumentNullException(nameof(safety));
    }

    /// <summary>One immutable selected-Space boundary per hosted view. The supplied context is
    /// identity, never a durable permission grant; every operation reads current membership.</summary>
    public HavenChatSpaceBackend(IConversationRepository conversations,
        IConversationProductionRepository production, IConversationVersioningService versioning,
        IMessageAttachmentService attachmentService, IChatSpaceModelCatalog models,
        IChatSpaceTurnExecutor turns, IConversationSafetyService safety,
        SpacesContext context, SpaceRegistry registry)
        : this(conversations, production, versioning, attachmentService, models, turns, safety)
    {
        ArgumentNullException.ThrowIfNull(context);
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        scope = context.Scope;
        if (scope.RegisteredSpaceId is not { } id || id == Guid.Empty ||
            context.RegisteredSpace is not { } registered || registered.Id != id ||
            registered.IsArchived || context.Definition.IsBuiltIn != registered.IsBuiltIn ||
            scope != ScopeFor(registered))
            throw new InvalidOperationException("The selected Space context does not match its registered identity.");
    }

    public Guid SpaceId => scope.RegisteredSpaceId!.Value;

    public async Task<IReadOnlyList<Conversation>> GetRecentChatsAsync(int limit, CancellationToken cancellationToken)
    {
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        var maximum = Math.Clamp(limit, 1, 100);
        // Explicitly scoped queries filter by Space BEFORE the repository applies LIMIT.
        // Legacy unassigned general Chats remain readable only in built-in Chat. Neither
        // selecting Chat nor reading its history migrates or rewrites their saved IDs.
        // Exclude only real memberships, before the page limit. A conversation
        // named "Main" is still a normal chat when no Assistant owns its ID.
        IReadOnlySet<Guid>? reserved = null;
        async Task<IReadOnlyList<Conversation>> ReadOlderAsync(int count) => registry is null
            ? await conversations.GetRecentInScopeAsync(ConversationScope.GeneralChat, count, cancellationToken).ConfigureAwait(false)
            : await conversations.GetUnassignedGeneralChatsAsync(count, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Conversation> rows = registry is null ? []
            : await conversations.GetBySpaceAsync(SpaceId, maximum, cancellationToken).ConfigureAwait(false);
        if (registry is null || SpaceId == SpaceRegistry.ChatSpaceId)
        {
            var older = await ReadOlderAsync(maximum).ConfigureAwait(false);
            if (older.Any(item => item.SpaceId is null) && turns is IChatReservedConversationSource owner)
            {
                reserved = await owner.ReadReservedChatIdsAsync(cancellationToken).ConfigureAwait(false);
                if (older.Count == maximum && older.Any(item => reserved.Contains(item.Id)))
                    older = await ReadOlderAsync(checked(maximum + reserved.Count)).ConfigureAwait(false);
            }
            rows = rows.Concat(older).DistinctBy(item => item.Id).ToArray();
        }
        var result = new List<Conversation>();
        foreach (var row in rows.Where(IsMember).Where(item => !item.IsArchived && !item.IsTemporary &&
            reserved?.Contains(item.Id) != true))
        {
            var current = await conversations.GetAsync(row.Id, cancellationToken).ConfigureAwait(false);
            if (current is not null && IsMember(current) && !current.IsArchived && !current.IsTemporary)
                result.Add(current);
        }
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        return result.OrderByDescending(item => item.UpdatedAt).Take(maximum).ToArray();
    }

    public async Task<ChatSpaceModelInventory> GetModelInventoryAsync(CancellationToken cancellationToken)
    {
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        if (registry is null) return await models.GetInventoryAsync(cancellationToken).ConfigureAwait(false);

        var resolver = new SpacePolicyResolver(registry);
        var policy = await resolver.ResolveAsync(SpaceId, cancellationToken).ConfigureAwait(false);
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        // Do not contact a provider when the current policy already excludes this catalogue.
        if (policy.ModelsCategoryDisabled) return FilterInventoryByPolicy(policy, new([], null));
        var provider = policy.Model.ProviderConstraint;
        var result = string.IsNullOrWhiteSpace(provider)
            ? await models.GetInventoryAsync(cancellationToken).ConfigureAwait(false)
            : await models.GetProviderInventoryAsync(provider, cancellationToken).ConfigureAwait(false);
        // Provider discovery can suspend. Use the policy in force after it returns, not
        // the earlier snapshot, so revocation during discovery is not silently ignored.
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        policy = await resolver.ResolveAsync(SpaceId, cancellationToken).ConfigureAwait(false);
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        return FilterInventoryByPolicy(policy, result);
    }

    private static ChatSpaceModelInventory FilterInventoryByPolicy(EffectiveSpacePolicy policy, ChatSpaceModelInventory result)
    {
        var configured = policy.Model.DefaultModelId is not null || policy.Model.ProviderConstraint is not null ||
            (policy.Model.RequiredCapabilities?.Count ?? 0) != 0 || policy.ModelsCategoryDisabled;
        if (policy.ModelsCategoryDisabled)
            return new([], null, PreventImplicitFallback: true,
                PolicyNotice: "Models are disabled by this Space or an ancestor policy.");

        var provider = policy.Model.ProviderConstraint;
        var candidates = string.IsNullOrWhiteSpace(provider) ? result.Models
            : result.Models.Where(model => model.ProviderIdentity is { } identity &&
                StringComparer.OrdinalIgnoreCase.Equals(identity.ProviderId, provider)).ToArray();
        if (!string.IsNullOrWhiteSpace(provider) && candidates.Count == 0)
            return new([], null, PreventImplicitFallback: true, PolicyNotice: result.PolicyNotice ??
                $"No eligible models are available from the provider required by this Space ({provider}).");

        var required = new List<ToolCapability>();
        foreach (var name in policy.Model.RequiredCapabilities ?? [])
        {
            if (!Enum.TryParse<ToolCapability>(name, ignoreCase: true, out var capability) || !Enum.IsDefined(capability))
                return new([], null, PreventImplicitFallback: true,
                    PolicyNotice: $"The Space requires unsupported model capability '{name}'; no model was selected.");
            required.Add(capability);
        }
        candidates = candidates.Where(model => required.All(model.Supports)).ToArray();
        var preferred = string.IsNullOrWhiteSpace(policy.Model.DefaultModelId)
            ? candidates.FirstOrDefault(model => model.Name == result.PreferredModelName)?.Name
            : candidates.FirstOrDefault(model =>
                StringComparer.OrdinalIgnoreCase.Equals(model.Name, policy.Model.DefaultModelId) ||
                model.ProviderIdentity is { } identity &&
                (StringComparer.OrdinalIgnoreCase.Equals($"{identity.ProviderId}:{identity.ModelId}", policy.Model.DefaultModelId) ||
                 !string.IsNullOrWhiteSpace(provider) && StringComparer.Ordinal.Equals(identity.ModelId, policy.Model.DefaultModelId)))?.Name;

        var missingConfiguredDefault = !string.IsNullOrWhiteSpace(policy.Model.DefaultModelId) && preferred is null;
        var notice = missingConfiguredDefault
            ? $"The configured Space default model '{policy.Model.DefaultModelId}' is not currently eligible. Choose an eligible model or update the Space policy; no substitute was selected."
            : configured && candidates.Count == 0
                ? "No currently available model satisfies this Space's effective model policy."
                : null;
        // A known Home choice filtered out by this Space is not permission
        // to start using the first unrelated provider in the list.
        var missingHomeChoice = string.IsNullOrWhiteSpace(policy.Model.DefaultModelId) &&
            !string.IsNullOrWhiteSpace(result.PreferredModelName) && preferred is null;
        return new(candidates, preferred, result.PreventImplicitFallback || missingHomeChoice ||
            missingConfiguredDefault || configured && candidates.Count == 0, notice ?? (missingHomeChoice
                ? "The selected model is unavailable in this Space. Choose an eligible model." : result.PolicyNotice));
    }

    private async Task<ModelDescriptor> RequireEligibleModelAsync(ModelDescriptor selected, CancellationToken cancellationToken)
    {
        var inventory = await GetModelInventoryAsync(cancellationToken).ConfigureAwait(false);
        return RequireEligibleModel(inventory, selected);
    }

    private static ModelDescriptor RequireEligibleModel(ChatSpaceModelInventory inventory, ModelDescriptor selected) =>
        inventory.Models.SingleOrDefault(item => item.Name.Equals(selected.Name, StringComparison.Ordinal) &&
            (selected.ProviderIdentity is null || selected.ProviderIdentity == item.ProviderIdentity))
            ?? throw new InvalidOperationException("The selected model is no longer available in the governed inventory." +
                (inventory.PolicyNotice is null ? string.Empty : " " + inventory.PolicyNotice));

    private async Task RequireCurrentModelPolicyAsync(ModelDescriptor model, CancellationToken cancellationToken)
    {
        if (registry is null) return;
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        var policy = await new SpacePolicyResolver(registry).ResolveAsync(SpaceId, cancellationToken).ConfigureAwait(false);
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        var inventory = FilterInventoryByPolicy(policy, new([model], null));
        if (inventory.Models.Count == 0)
            throw new InvalidOperationException("The selected model is no longer available in the governed inventory." +
                (inventory.PolicyNotice is null ? string.Empty : " " + inventory.PolicyNotice));
    }

    public async Task<Conversation> CreateChatAsync(CancellationToken cancellationToken)
    {
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var study = SpaceId == SpaceRegistry.StudySpaceId;
        var conversation = new Conversation(
            Guid.NewGuid(), study ? HavenMode.Study : HavenMode.Chat,
            study ? ConversationKind.QuickChat : ConversationKind.Chat, "New chat", null, null,
            false, false, now, now, SpaceId: SpaceId);
        cancellationToken.ThrowIfCancellationRequested();
        await conversations.UpsertConversationAsync(conversation, cancellationToken).ConfigureAwait(false);
        await RequireConversationAsync(conversation.Id, cancellationToken).ConfigureAwait(false);
        await production.EnsureRootBranchAsync(conversation.Id, cancellationToken).ConfigureAwait(false);
        return await RequireConversationAsync(conversation.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChatSpaceConversationData> GetConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var conversation = await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        var snapshot = await presentationReader.ReadAsync(conversation,
            token => RequireConversationAsync(conversationId, token), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ChatSpaceToolReference> tools = [];
        if (snapshot.Draft?.CatalogueReferencesJson is { } saved &&
            ChatDraftCatalogue.Read(saved) is { Capabilities.Length: > 0 } catalogue)
            tools = await turns.ResolveDraftToolsAsync(catalogue.Capabilities.Distinct().ToArray(), cancellationToken)
                .ConfigureAwait(false);
        return new(snapshot.Conversation, snapshot.Messages, snapshot.Attachments, snapshot.Branches, snapshot.Draft)
        { PresentationSnapshot = snapshot, Tools = tools };
    }

    public async Task DemandPresentationCurrentAsync(ChatSpaceConversationData data, bool requireDraftRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.PresentationSnapshot is not { } snapshot || snapshot.Conversation != data.Conversation ||
            !ReferenceEquals(snapshot.Messages, data.Messages) || !ReferenceEquals(snapshot.Attachments, data.Attachments) ||
            !ReferenceEquals(snapshot.Branches, data.Branches) || snapshot.Draft != data.Draft)
            throw new InvalidOperationException("The actual Chat Space transcript receipt is unavailable or changed.");
        await presentationReader.DemandCurrentAsync(snapshot,
            token => RequireConversationAsync(data.Conversation.Id, token), cancellationToken, requireDraftRevision).ConfigureAwait(false);
    }

    public bool SupportsExactDraftWrites => production is IConversationDraftCompareExchangeRepository;

    public Task<ConversationDraftWriteReceipt> SaveOwnedDraftAsync(ConversationDraftWriteOwner owner,
        string content, IReadOnlyList<Guid> attachmentIds, IReadOnlyList<Guid> removePendingAttachmentIds,
        CancellationToken cancellationToken) =>
        ChangeDraftAsync(owner, content, attachmentIds, removePendingAttachmentIds, null, cancellationToken);

    public Task<ConversationDraftWriteReceipt> SaveInlineDraftAsync(ConversationDraftWriteOwner owner, string content,
        IReadOnlyList<Guid> attachmentIds, IReadOnlyList<Guid> removePendingAttachmentIds, ChatInlineDraftEdit edit,
        CancellationToken token) =>
        ChangeDraftAsync(owner, content, attachmentIds, removePendingAttachmentIds, null, token, edit);

    public Task<ConversationDraftWriteReceipt> RemoveSelectedToolAsync(ConversationDraftWriteOwner owner,
        Guid toolId, CancellationToken token) => ChangeDraftAsync(owner, "", [], [], toolId, token);

    private async Task<ConversationDraftWriteReceipt> ChangeDraftAsync(ConversationDraftWriteOwner owner, string content,
        IReadOnlyList<Guid> attachmentIds, IReadOnlyList<Guid> removePendingAttachmentIds, Guid? removeTool,
        CancellationToken cancellationToken, ChatInlineDraftEdit? edit = null)
    {
        if (production is not IConversationDraftCompareExchangeRepository exact)
            throw new InvalidOperationException("The original persisted draft exchange is unavailable.");
        var id = owner.Conversation.Id;
        async Task Admit(CancellationToken token)
        {
            var current = await RequireConversationAsync(id, token).ConfigureAwait(false);
            ConversationPresentationReader.DemandSameScope(owner.Conversation, current);
            await EnsureMayActAsync(id, "chat.save-draft", token).ConfigureAwait(false);
            if (removePendingAttachmentIds.Count != 0)
                await EnsureMayActAsync(id, "chat.remove-attachment", token).ConfigureAwait(false);
        }
        if (removeTool is { } tool)
            return await owner.RemoveSelectedToolAsync(exact, tool, Admit, RequireActiveSpaceAsync, cancellationToken).ConfigureAwait(false);
        return await owner.CommitAsync(exact, content, attachmentIds, null, preserveCatalogueReferences: true,
            removePendingAttachmentIds, Admit, RequireActiveSpaceAsync, cancellationToken, inline: edit).ConfigureAwait(false);
    }

    public async Task SaveDraftAsync(
        Guid conversationId,
        Guid? branchId,
        string content,
        IReadOnlyList<Guid> attachmentIds,
        CancellationToken cancellationToken)
    {
        var actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        if (SupportsExactDraftWrites && actual.Conversation.Mode == HavenMode.Chat && actual.Conversation.Kind == ConversationKind.Chat)
        {
            // Retain the public direct operation for an explicitly requested current
            // branch; actual composing controllers use their earlier issued baseline.
            RequireCurrentBranch(actual, branchId);
            var snapshot = actual.PresentationSnapshot is { CanonicalBranchSequence: true } value
                ? value : throw new InvalidOperationException("The original persisted draft baseline is unavailable.");
            await SaveOwnedDraftAsync(new(snapshot.Conversation, snapshot.CurrentBranch.Id, snapshot.Draft),
                content, attachmentIds, [], cancellationToken).ConfigureAwait(false);
            return;
        }
        if (branchId is not null && !actual.Branches.Any(branch => branch.Id == branchId))
            throw new InvalidOperationException("The draft branch does not belong to this conversation.");
        if (attachmentIds.Any(id => !actual.Attachments.Any(item => item.Id == id && item.MessageId is null &&
                (item.BranchId is null || item.BranchId == branchId))))
            throw new InvalidOperationException("A draft attachment is not owned by this conversation branch.");
        await EnsureMayActAsync(conversationId, "chat.save-draft", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content) && attachmentIds.Count == 0)
        {
            await production.DeleteDraftAsync(conversationId, branchId, cancellationToken).ConfigureAwait(false);
            return;
        }
        await production.SaveDraftAsync(
            new ConversationDraft(
                conversationId,
                branchId,
                content,
                JsonSerializer.Serialize(attachmentIds),
                DateTimeOffset.UtcNow)
            { CatalogueReferencesJson = actual.Draft?.BranchId == branchId ? actual.Draft?.CatalogueReferencesJson : null },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<MessageAttachment> ImportAttachmentAsync(
        Guid conversationId,
        Guid? branchId,
        string path,
        CancellationToken cancellationToken)
    {
        var actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, branchId);
        await EnsureMayActAsync(conversationId, "chat.attach", cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false), branchId);
        var imported = await attachmentService.ImportAsync(conversationId, null, branchId, path, null, cancellationToken).ConfigureAwait(false);
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        return imported;
    }

    public async Task RemoveAttachmentAsync(Guid conversationId, Guid? branchId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequirePendingAttachment(actual, branchId, attachmentId);
        if (SupportsExactDraftWrites && actual.Conversation.Mode == HavenMode.Chat && actual.Conversation.Kind == ConversationKind.Chat)
        {
            var snapshot = actual.PresentationSnapshot is { CanonicalBranchSequence: true } value
                ? value : throw new InvalidOperationException("The original persisted draft baseline is unavailable.");
            var draft = ConversationDraftWriteValue.From(snapshot.Draft);
            await SaveOwnedDraftAsync(new(snapshot.Conversation, snapshot.CurrentBranch.Id, snapshot.Draft),
                draft.Content, draft.AttachmentIds.Where(id => id != attachmentId).ToArray(), [attachmentId], cancellationToken).ConfigureAwait(false);
            return;
        }
        await EnsureMayActAsync(conversationId, "chat.remove-attachment", cancellationToken).ConfigureAwait(false);
        // Safety may suspend while a send claims this attachment. Fresh validation
        // gives an actionable failure; the repository guard closes the final race.
        actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequirePendingAttachment(actual, branchId, attachmentId);
        if (!await attachmentService.TryDeletePendingAsync(attachmentId, conversationId, branchId!.Value, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("The pending attachment or its conversation branch changed before removal.");
    }

    private static void DemandOriginalOptions(ChatBranchOptions? expected, ChatSpaceConversationData actual)
    {
        if (expected is not null && (actual.PresentationSnapshot is not { } current ||
            current.CurrentBranch != expected.Branch || current.ComposerOptions != expected.Saved))
            throw new ConversationComposerOptionsConflictException();
    }

    private static void RequirePendingAttachment(ChatSpaceConversationData actual, Guid? branchId, Guid attachmentId)
    {
        RequireCurrentBranch(actual, branchId);
        if (!actual.Attachments.Any(item => item.Id == attachmentId && item.ConversationId == actual.Conversation.Id
                && item.MessageId is null && (item.BranchId is null || item.BranchId == branchId)))
            throw new InvalidOperationException("Only a pending attachment on this conversation branch can be removed.");
    }

    public async Task SendAsync(ChatSpaceTurnRequest request, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        if (conversations is IConversationAdmittedChatInputRepository)
            request = request with { AttachmentIds = Array.AsReadOnly(request.AttachmentIds.ToArray()) };
        var actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        if (conversations is IConversationAdmittedChatInputRepository)
            ConversationPresentationReader.DemandSameScope(request.Conversation, actual.Conversation);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.send", cancellationToken).ConfigureAwait(false);
        var model = await RequireEligibleModelAsync(request.Model, cancellationToken).ConfigureAwait(false);
        // The inventory lookup may await a provider: do not dispatch the earlier membership,
        // branch, attachment or safety snapshot if another action changed it while waiting.
        actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        if (conversations is IConversationAdmittedChatInputRepository)
            ConversationPresentationReader.DemandSameScope(request.Conversation, actual.Conversation);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.send", cancellationToken).ConfigureAwait(false);
        if (request.AttachmentIds.Any(id => !actual.Attachments.Any(item => item.Id == id && item.ConversationId == actual.Conversation.Id &&
                item.MessageId is null && (item.BranchId is null || item.BranchId == request.BranchId))))
            throw new InvalidOperationException("A submitted attachment is no longer owned by this conversation.");
        if (request.ExistingUserInput is not null)
            throw new InvalidOperationException("Existing input is admitted only by the canonical regeneration action.");
        if (turns.RequiresOriginalSource)
        {
            if (request.OriginalSource is null || request.BranchId is not { } branch)
                throw new InvalidOperationException("This message requires its active chat window and branch.");
            if (actual.Conversation is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false } &&
                !(await ReadCoordinationAsync(actual.Conversation, branch, cancellationToken).ConfigureAwait(false)).IsSingleModel)
                throw new InvalidOperationException("The team changed. Review its roster before sending.");
        }
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        DemandOriginalOptions(request.Options, actual);
        await turns.ExecuteAsync(request with
        {
            Conversation = actual.Conversation, Model = model,
            CatalogueReferencesJson = actual.Draft?.BranchId == request.BranchId ? actual.Draft?.CatalogueReferencesJson : null
        }, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Collaborative (Multi-Agent/Team) turn admission mirrors <see cref="SendAsync"/>
    /// exactly — membership, current branch, safety, eligible model and Space model policy are
    /// rechecked after every await — then delegates execution to the turn executor, which owns
    /// participant execution through the canonical chat service. Collaborative turns are
    /// bound to their exact saved roster, branch and pending attachments.</summary>
    public async Task<CollaborativeTurnOutcome> SendCollaborativeAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        if (!string.Equals(collaboration.ConversationId, request.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The collaborative conversation does not name this canonical conversation; refusing to persist a turn across conversations.");
        var actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-send", cancellationToken).ConfigureAwait(false);
        var inventory = await GetModelInventoryAsync(cancellationToken).ConfigureAwait(false);
        var model = RequireEligibleModel(inventory, request.Model);
        actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-send", cancellationToken).ConfigureAwait(false);
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        DemandOriginalOptions(request.Options, actual);
        var expected = request.Coordination ?? throw new InvalidOperationException("Reopen the saved team before sending.");
        var current = await ReadCoordinationAsync(actual.Conversation, expected.BranchId, cancellationToken).ConfigureAwait(false);
        expected.DemandSameRevision(current);
        current.DemandRoster(collaboration);
        if (current.BranchId != request.BranchId)
            throw new InvalidOperationException("The team and draft no longer share the same branch.");
        // A saved tool reference is a request, never a grant. Intersect it with
        // the caller ceiling and each role's current protected catalogue.
        if (actual.Tools.Any(tool => !tool.Available) ||
            !actual.Tools.SequenceEqual(request.SelectedTools))
            throw new InvalidOperationException("The tools attached to this draft changed. Review them before sending.");
        var grant = request.ToolGrant;
        if (actual.Tools.Count > 0)
            grant = actual.Tools.Where(tool => grant is null || grant.Contains(tool.Key))
                .Select(tool => tool.Key).ToHashSet(StringComparer.Ordinal);
        return await turns.ExecuteCollaborativeAsync(request with
        {
            Conversation = actual.Conversation, Model = model, Coordination = current, ToolGrant = grant,
            EligibleModels = Array.AsReadOnly(inventory.Models.ToArray())
        },
            collaboration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Supervised assignment admission mirrors <see cref="SendCollaborativeAsync"/>
    /// exactly — membership, current branch, safety, eligible model and Space model policy are
    /// rechecked after every await — then delegates to the turn executor, which owns assignment
    /// execution through the canonical chat service.</summary>
    public async Task<CollaborativeAssignmentOutcome> ExecuteAssignmentAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, string taskId, string participantId,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        if (!string.Equals(collaboration.ConversationId, request.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The collaborative conversation does not name this canonical conversation; refusing to execute an assignment across conversations.");
        var actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-assignment", cancellationToken).ConfigureAwait(false);
        var model = await RequireEligibleModelAsync(request.Model, cancellationToken).ConfigureAwait(false);
        actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-assignment", cancellationToken).ConfigureAwait(false);
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        DemandOriginalOptions(request.Options, actual);
        return await turns.ExecuteAssignmentAsync(request with { Conversation = actual.Conversation, Model = model },
            collaboration, taskId, participantId, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Procedure admission mirrors <see cref="ExecuteAssignmentAsync"/> exactly —
    /// membership, current branch, safety, eligible model and Space model policy are rechecked
    /// after every await — then delegates to the turn executor, which owns graph sequencing
    /// through the canonical chat service.</summary>
    public async Task<CollaborativeProcedureOutcome> ExecuteProcedureAsync(ChatSpaceCollaborativeTurnRequest request,
        CollaborativeConversation collaboration, CollaborativeProcedureGraph graph,
        IProgress<ChatStreamEvent>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(collaboration);
        ArgumentNullException.ThrowIfNull(graph);
        if (!string.Equals(collaboration.ConversationId, request.Conversation.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The collaborative conversation does not name this canonical conversation; refusing to execute a procedure across conversations.");
        var actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-procedure", cancellationToken).ConfigureAwait(false);
        var model = await RequireEligibleModelAsync(request.Model, cancellationToken).ConfigureAwait(false);
        actual = await GetConversationAsync(request.Conversation.Id, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, request.BranchId);
        await EnsureMayActAsync(actual.Conversation.Id, "chat.collaborative-procedure", cancellationToken).ConfigureAwait(false);
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        DemandOriginalOptions(request.Options, actual);
        return await turns.ExecuteProcedureAsync(request with { Conversation = actual.Conversation, Model = model },
            collaboration, graph, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task PersistStoppedPartialAsync(Guid conversationId, Guid branchId, ChatMessage acceptedInput, ChatMessage message, CancellationToken cancellationToken)
    {
        // acceptedInput is the exact post-commit callback record from this send. Do not
        // substitute a queried/latest user message; the bound store checks this record
        // against current original-branch history before admitting the assistant insert.
        ArgumentNullException.ThrowIfNull(acceptedInput);
        ArgumentNullException.ThrowIfNull(message);
        if (acceptedInput.ConversationId != conversationId || acceptedInput.Role != MessageRole.User ||
            message.ConversationId != conversationId || message.Role != MessageRole.Assistant || string.IsNullOrWhiteSpace(message.Content))
            throw new InvalidOperationException("A stopped partial requires its exact accepted user input and a non-empty assistant reply in the same conversation.");
        var actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, branchId);
        if (actual.Messages.Any(existing => existing.Id == message.Id))
            throw new InvalidOperationException("The stopped partial message ID already exists; refusing to overwrite canonical response history.");
        await EnsureMayActAsync(conversationId, "chat.persist-stopped-partial", cancellationToken).ConfigureAwait(false);
        // Safety/membership checks may await. Re-observe the exact branch afterward;
        // the branch-bound repository then closes the final race transactionally.
        actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(actual, branchId);
        if (actual.Messages.Any(existing => existing.Id == message.Id))
            throw new InvalidOperationException("The stopped partial message ID appeared during admission; refusing to overwrite canonical response history.");
        var branchStore = conversations as IConversationBranchBoundRepository
            ?? throw new InvalidOperationException("The canonical conversation store cannot bind the stopped reply to its original branch.");
        await using var invocation = branchStore.BindInvocation(conversationId, branchId);
        // A new branch-bound handle starts unadmitted. Admit only the exact input returned
        // by this send's acceptance callback; the repository validates it against current
        // canonical branch history before allowing the assistant response insert.
        await EnsureMayActAsync(conversationId, "chat.persist-stopped-partial", cancellationToken).ConfigureAwait(false);
        await invocation.AdmitExistingUserInputAsync(acceptedInput, cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.persist-stopped-partial", cancellationToken).ConfigureAwait(false);
        await invocation.AddMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationBranch> CreateBranchAsync(
        Guid conversationId,
        Guid messageId,
        string? name,
        CancellationToken cancellationToken)
    {
        await RequireMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.branch", cancellationToken).ConfigureAwait(false);
        var current = await versioning.EnsureCurrentBranchAsync(conversationId, cancellationToken).ConfigureAwait(false);
        var branch = await production.CreateBranchAsync(
            conversationId,
            current.Id,
            messageId,
            string.IsNullOrWhiteSpace(name) ? $"Branch {DateTimeOffset.Now:g}" : name.Trim(),
            ConversationBranchReason.Manual,
            cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.branch", cancellationToken).ConfigureAwait(false);
        await production.SetCurrentBranchAsync(conversationId, branch.Id, cancellationToken).ConfigureAwait(false);
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        return branch;
    }

    public async Task SwitchBranchAsync(Guid conversationId, Guid branchId, CancellationToken cancellationToken)
    {
        var data = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        if (!data.Branches.Any(branch => branch.Id == branchId)) throw new InvalidOperationException("The branch does not belong to this conversation.");
        await EnsureMayActAsync(conversationId, "chat.switch-branch", cancellationToken).ConfigureAwait(false);
        await production.SetCurrentBranchAsync(conversationId, branchId, cancellationToken).ConfigureAwait(false);
    }

    public Task RegenerateAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model,
        CancellationToken cancellationToken) => RegenerateCoreAsync(conversationId, assistantMessageId, model, null, cancellationToken);

    public Task RegenerateFromOriginalAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model,
        Action<Action> originalSource, CancellationToken token) =>
        RegenerateCoreAsync(conversationId, assistantMessageId, model,
            originalSource ?? throw new ArgumentNullException(nameof(originalSource)), token);

    private async Task RegenerateCoreAsync(Guid conversationId, Guid assistantMessageId, ModelDescriptor model,
        Action<Action>? originalSource, CancellationToken cancellationToken)
    {
        if (turns.RequiresOriginalSource && originalSource is null)
            throw new InvalidOperationException("Open this chat to regenerate a reply from its original message.");
        var actual = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        model = await RequireEligibleModelAsync(model, cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.regenerate", cancellationToken).ConfigureAwait(false);
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        var messages = actual.Messages;
        var index = Array.FindIndex(messages.ToArray(), item => item.Id == assistantMessageId);
        if (index < 0) throw new InvalidOperationException("The response no longer exists in this chat.");
        var assistant = messages[index];
        if (assistant.Role != MessageRole.Assistant)
            throw new InvalidOperationException("Only assistant responses can be regenerated.");
        if (assistant.Metadata.ContainsKey("teamId"))
            throw new InvalidOperationException("Send a fresh request to the current roster. A retry cannot reuse a different assistant’s permissions.");
        var precedingUser = messages.Take(index).LastOrDefault(item => item.Role == MessageRole.User)
            ?? throw new InvalidOperationException("The response has no preceding user message.");
        var latestAssistant = messages.LastOrDefault(item => item.Role == MessageRole.Assistant);
        var isLatest = latestAssistant?.Id == assistantMessageId;
        var branch = await versioning.PrepareRegenerationAsync(
            conversationId,
            assistantMessageId,
            isLatest,
            isLatest ? ResponseRegenerationMode.Here : ResponseRegenerationMode.NewBranch,
            cancellationToken).ConfigureAwait(false);
        var admitted = await GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        RequireCurrentBranch(admitted, branch.Id);
        await EnsureMayActAsync(conversationId, "chat.regenerate", cancellationToken).ConfigureAwait(false);
        await RequireCurrentModelPolicyAsync(model, cancellationToken).ConfigureAwait(false);
        await turns.ExecuteAsync(
            new ChatSpaceTurnRequest(admitted.Conversation, precedingUser.Content, model,
                (actual.PresentationSnapshot?.VisibleAttachments() ?? actual.Attachments)
                    .Where(item => item.MessageId == precedingUser.Id).Select(item => item.Id).ToArray(), ActionMode: ChatActionMode.JustChat, BranchId: branch.Id, ExistingUserInput: precedingUser)
                { OriginalSource = originalSource },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationSafetySnapshot> GetSafetySnapshotAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        var snapshot = await safety.GetSnapshotAsync(conversationId, cancellationToken).ConfigureAwait(false);
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    private async Task<ChatMessage> RequireMessageAsync(Guid conversationId, Guid messageId, CancellationToken token)
    {
        var data = await GetConversationAsync(conversationId, token).ConfigureAwait(false);
        return data.Messages.FirstOrDefault(item => item.Id == messageId && item.ConversationId == conversationId)
            ?? throw new KeyNotFoundException("The message is not available in this conversation.");
    }
    public async Task<string> GetMessageContentAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken) =>
        (await RequireMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false)).Content;
    public async Task DeleteMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken)
    {
        await RequireMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.delete-message", cancellationToken).ConfigureAwait(false);
        await conversations.DeleteMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false);
    }
    public async Task ForgetMessageAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken)
    {
        await RequireMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false);
        await EnsureMayActAsync(conversationId, "chat.forget", cancellationToken).ConfigureAwait(false);
        await conversations.MarkMessagesCompactedAsync(conversationId, [messageId], cancellationToken).ConfigureAwait(false);
    }

    public async Task EditUserMessageAsync(
        Guid conversationId,
        Guid messageId,
        string content,
        MessageEditMode mode,
        CancellationToken cancellationToken)
    {
        var message = await RequireMessageAsync(conversationId, messageId, cancellationToken).ConfigureAwait(false);
        if (message.Role != MessageRole.User) throw new InvalidOperationException("Only user messages can be edited through this action.");
        await EnsureMayActAsync(conversationId, "chat.edit", cancellationToken).ConfigureAwait(false);
        await versioning.EditUserMessageAsync(conversationId, messageId, content, mode, cancellationToken).ConfigureAwait(false);
    }

    public Task<DualModelRun> RunDualAsync(string prompt, ModelDescriptor first, string secondModelName,
        DuoMode mode, CancellationToken cancellationToken) =>
        Task.FromException<DualModelRun>(new NotSupportedException("Dual-model Chat requires canonical persistence and is not available on this surface yet."));

    private async Task EnsureMayActAsync(Guid conversationId, string operation, CancellationToken cancellationToken)
    {
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        await safety.EnsureMayActAsync(conversationId, operation, cancellationToken).ConfigureAwait(false);
        await RequireConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Conversation> RequireConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        var current = await conversations.GetAsync(conversationId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Chat '{conversationId}' was not found.");
        cancellationToken.ThrowIfCancellationRequested();
        if (current.Id != conversationId || !IsMember(current) || current.IsArchived ||
            current.SpaceId is null && turns is IChatReservedConversationSource owner &&
            (await owner.ReadReservedChatIdsAsync(cancellationToken).ConfigureAwait(false)).Contains(current.Id))
            throw new InvalidOperationException("The conversation is not available in the selected Space.");
        await RequireActiveSpaceAsync(cancellationToken).ConfigureAwait(false);
        return current;
    }

    private bool IsMember(Conversation conversation)
    {
        var belongs = conversation.SpaceId == SpaceId ||
            conversation.SpaceId is null && SpaceId == SpaceRegistry.ChatSpaceId && ConversationScope.GeneralChat.Matches(conversation);
        if (!belongs) return false;
        if (registry is null) return ConversationScope.GeneralChat.Matches(conversation);
        return conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat ||
            conversation.Mode == HavenMode.Study && conversation.Kind is ConversationKind.QuickChat or ConversationKind.LessonChat;
    }

    private async Task RequireActiveSpaceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (registry is null) return; // Original Chat-only constructor has no registry dependency.
        var current = await registry.ReadExistingAsync(SpaceId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (current is null || current.IsArchived || scope != ScopeFor(current))
            throw new InvalidOperationException("The selected Space is no longer available.");
        // This is an availability/membership check, not a grant of model, tool or source access.
        // Canonical safety and executor permissions remain mandatory at their owning boundaries.
    }

    private static SpaceScope ScopeFor(SpaceDefinition space)
    {
        if (!space.IsBuiltIn) return SpaceScope.ForCustom(space.Id);
        return new[] { SpaceScope.Chat, SpaceScope.Study, SpaceScope.Tasks, SpaceScope.Agent,
            SpaceScope.Shopping, SpaceScope.Research, SpaceScope.Translate, SpaceScope.Experiences }
            .Single(item => item.RegisteredSpaceId == space.Id);
    }

    private static void RequireCurrentBranch(ChatSpaceConversationData actual, Guid? expected)
    {
        if (expected is null || !actual.Branches.Any(branch => branch.Id == expected && branch.ConversationId == actual.Conversation.Id && branch.IsCurrent))
            throw new InvalidOperationException("The original conversation branch changed. Reopen it before continuing.");
    }
}
