#if !ANDROID
using System.Text;
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>One user-requested text turn on Home's exact saved local route.
/// No discovery-based model choice, tools, background work, memory or fallback.</summary>
internal sealed class SelectedLocalText(IProviderModelClient models, HomeModelSelectionSource selection,
    UserPreferencesService preferences, AuthenticatedResourceActor actor, Func<bool> current)
{
    internal sealed record Reply(string Text, ModelProviderIdentity Model, string? Reasoning);
    private long _generation;
    internal bool CanSelect => Dispatcher.UIThread.CheckAccess() && !RuntimeSafetyState.IsSafeMode && current();

    private static readonly ModelRequestRoutingConstraints LocalOnly = new(AllowCloud: false, AllowFallback: false)
        { AllowMesh = false };

    private async Task<bool> CurrentAsync(CancellationToken token) =>
        await Dispatcher.UIThread.InvokeAsync(() => !RuntimeSafetyState.IsSafeMode && current(),
            DispatcherPriority.Normal, token);

    internal async Task<HavenModelProjectionSnapshot?> ResolveAsync(CancellationToken token)
    {
        if (!await CurrentAsync(token)) return null;
        var generation = Interlocked.Increment(ref _generation);
        var configured = await selection.ResolveConfiguredAsync(generation, token).ConfigureAwait(false);
        if (configured is not { IsLocal: true, LocalityKnown: true, ScopeName: "User", RouteRevision: > 0,
                ModelId.Length: > 0, ProviderId.Length: > 0 } ||
            configured.Actor != actor || configured.ScopeId != actor.ProfileId ||
            !LocalOnly.PermitsProvider(configured.ProviderId)) return null;
        var active = await selection.ResolveAsync(generation, token).ConfigureAwait(false);
        if (active is not { IsLocal: true, LocalityKnown: true } || active.Actor != actor ||
            active.RouteId != configured.RouteId || active.RouteRevision != configured.RouteRevision ||
            active.ProviderId != configured.ProviderId || active.ModelId != configured.ModelId ||
            active.SurfaceKey != configured.SurfaceKey || active.AuthenticationRevision != actor.AuthenticationRevision ||
            !await CurrentAsync(token)) return null;
        return active;
    }

    internal async Task<Reply?> CompleteAsync(HavenModelProjectionSnapshot reviewed, string instructions,
        string input, CancellationToken token)
    {
        var target = await ResolveAsync(token).ConfigureAwait(false);
        if (target is not { ProviderId: { } provider, ModelId: { } model } ||
            target.Actor != reviewed.Actor || target.RouteId != reviewed.RouteId ||
            target.RouteRevision != reviewed.RouteRevision || target.SurfaceKey != reviewed.SurfaceKey ||
            target.ProviderId != reviewed.ProviderId || target.ModelId != reviewed.ModelId ||
            target.SelectedReasoningId != reviewed.SelectedReasoningId ||
            string.IsNullOrWhiteSpace(input)) return null;
        var identity = new ModelProviderIdentity(provider, model, true);
        var rate = new ChatGenerationRate();
        var request = new OllamaChatRequest(provider + ":" + model,
            [new("user", input)], preferences.DefaultEffort, instructions, EnableTools: false,
            Options: preferences.GenerationOptions with
            {
                ActionLimit = 0,
                RequestedContextConstraints = new(AllowPersistentMemoryRead: false),
                RequestedRoutingConstraints = LocalOnly
            })
        {
            GenerationRate = rate, ReasoningId = target.SelectedReasoningId,
            ReasoningTargetProviderId = provider, ReasoningTargetModelName = model
        };
        var text = new StringBuilder();
        await foreach (var delta in models.StreamChatAsync(request, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (delta is null || delta.Length > 1024 * 1024 - text.Length)
                throw new InvalidOperationException("The response cannot be displayed in this view.");
            text.Append(delta);
        }
        token.ThrowIfCancellationRequested();
        if (!rate.ConfirmsFinish(identity) || text.Length == 0 ||
            !await selection.CanPublishResultAsync(target, token).ConfigureAwait(false) ||
            !await CurrentAsync(token)) return null;
        var answer = text.ToString().Trim();
        return answer.Length == 0 ? null : new(answer, identity, target.SelectedReasoningId);
    }
}
#endif
