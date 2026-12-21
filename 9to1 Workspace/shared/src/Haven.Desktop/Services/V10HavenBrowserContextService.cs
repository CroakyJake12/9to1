using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical Haven/browser contextual-agent
/// context. Targets, pills, captured source/scope, browser operation choices,
/// stale recovery and access decisions are all owned by the shared
/// IHavenBrowserContextService; this adapter owns no context state.</summary>
internal sealed class V10HavenBrowserContextService
{
    private readonly V10FoundationService _foundation;

    public V10HavenBrowserContextService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<HavenBrowserContextView> StartAsync(
        string contextId, string conversationId, string draftId, string draftInstruction,
        IReadOnlyList<HavenContextTargetInput> targets, bool readPage = true,
        bool controlCurrentTab = false, bool operateSelectedTabs = false,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.StartAsync(new HavenBrowserContextStartRequest(
            contextId, conversationId, draftId, draftInstruction, targets,
            PermissionLevel: "ask", ReadPage: readPage, ControlCurrentTab: controlCurrentTab,
            OperateSelectedTabs: operateSelectedTabs, Entry: "haven-contextual-agent"),
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView?> TryInspectAsync(string contextId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        try
        {
            return await runtime.HavenBrowserContexts.InspectAsync(contextId, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Code == "haven-context.not_found")
        {
            return null;
        }
    }

    public async Task<HavenContextTargetDetails?> TryOpenTargetDetailsAsync(string contextId, string pillId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        try
        {
            return await runtime.HavenBrowserContexts.OpenTargetDetailsAsync(contextId, pillId,
                runtime.OwnerContext, token).ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Code == "haven-context.target_not_found"
            || exception.Error.Code == "haven-context.not_found")
        {
            return null;
        }
    }

    public async Task<HavenBrowserContextView> RemoveTargetAsync(string contextId, string pillId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.RemoveTargetAsync(contextId, pillId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> SelectOperationsAsync(string contextId, bool readPage,
        bool controlCurrentTab, bool operateSelectedTabs, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.SelectOperationsAsync(contextId, readPage,
            controlCurrentTab, operateSelectedTabs, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> InvalidateTargetAsync(string contextId, string pillId,
        string reason, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.InvalidateTargetAsync(contextId, pillId, reason,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> RefreshTargetAsync(string contextId, string pillId,
        HavenContextTargetInput replacement, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.RefreshTargetAsync(contextId, pillId, replacement,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> AddTargetAsync(string contextId,
        HavenContextTargetInput target, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.AddTargetAsync(contextId, target,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserContextView> UpdateDraftInstructionAsync(string contextId,
        string draftInstruction, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.UpdateDraftInstructionAsync(contextId, draftInstruction,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HavenBrowserContextCandidate>> FilterContextOptionsAsync(
        string contextId, IReadOnlyList<HavenBrowserContextCandidate> candidates, string? query,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContexts.FilterContextOptionsAsync(contextId, candidates, query,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
