#if !ANDROID
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Assistants.NativeUI;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private OriginalToolLibraryReview? _reviewedLibrary;
    private AssistantLibraryReview? _presentedLibrary;

    private Task PresentToolSetupAsync(string requestId, CancellationToken caller) => _work.RunAsync(async original =>
    {
        using var scope = original.CreateOwnedLinkedScope(caller, _window.Token);
        var token = scope.Token;
        await RequireReadyAsync(original, token);
        if (_surface is not { } active || !active.Bindings.ShowingConfiguration) return;
        DemandPublication(active);
        var approvals = Acquire(original, () => _provider.GetRequiredService<HomeNativeApprovalWindowOwner>());
        if (!approvals.IsBoundToOriginalComposition(_home))
            throw new UnauthorizedAccessException("Reopen the assistant in its original profile.");
        var theme = this.GetVisualAncestors().OfType<App.UnifiedWorkspaceHost>().FirstOrDefault()?.RecoveryTheme;
        var decision = await original.AwaitAsync(Acquire(original, () => theme == null
            ? approvals.OpenAndObserveDecisionOriginalAsync(requestId, token)
            : approvals.PresentLibraryReviewAsync(_originalWindow, requestId, token, theme, null)));
        if (!decision.MatchesRequest(requestId, _den.Actor))
            throw new UnauthorizedAccessException("The tool setup review changed.");
        // Only the independent business driver can report what actually changed.
    });

    // One Home-owned import session per local library. Choosing a toolbar
    // option never grants access. Only the original pending Home decision
    // followed by the explicit Connect step can bind an existing store.
    private Task<AssistantLibraryReview> ReviewLibraryAsync(AssistantLibraryReview? expected, CancellationToken caller)
        => _work.RunAsync(async original =>
    {
        using var lifetime = original.CreateOwnedLinkedScope(caller, _window.Token);
        var token = lifetime.Token;
        await RequireReadyAsync(original, token);
        if (_surface is not { } active) throw new UnauthorizedAccessException("Reopen the assistant.");
        var draft = active.Bindings.Draft;
        var revision = draft?.Revision;
        var project = !active.Bindings.ShowingConfiguration && active.Bindings.IsProjectSelectionVisible;
        var conversation = active.CurrentConversationBinding;
        var generation = active.PresentationGeneration;
        if (project ? conversation == null || !active.IsPresentationCurrent(conversation, generation)
                    : !active.Bindings.ShowingConfiguration || draft?.Identity == null)
            throw new UnauthorizedAccessException("Open a saved assistant to review its library.");
        var source = Acquire(original, () => _provider.GetRequiredService<App.ToolLibrarySource>());
        var approvals = Acquire(original, () => _provider.GetRequiredService<HomeNativeApprovalWindowOwner>());
        var theme = this.GetVisualAncestors().OfType<App.UnifiedWorkspaceHost>().FirstOrDefault()?.RecoveryTheme;
        var host = new OriginalToolLibraryHost(source, _home, approvals, _originalWindow, _den.Actor, theme);
        var previous = _reviewedLibrary;
        var latest = _presentedLibrary;
        void RequireView()
        {
            DemandPublication(active);
            if (project ? !active.Bindings.IsProjectSelectionVisible || active.Bindings.ShowingConfiguration ||
                          !active.IsPresentationCurrent(conversation!, generation)
                        : !active.Bindings.ShowingConfiguration || !ReferenceEquals(draft, active.Bindings.Draft) || draft?.Revision != revision)
                throw new UnauthorizedAccessException("The original assistant view changed.");
        }
        void Scope(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { body(); return true; });
        bool Current()
        {
            RequireView();
            return ReferenceEquals(previous, _reviewedLibrary) && ReferenceEquals(latest, _presentedLibrary);
        }
        var shown = expected is not null && ReferenceEquals(expected, latest) ? previous : null;
        var review = await original.AwaitAsync(Acquire(original, () => host.ObserveAsync(original, shown, Current, Scope, token)));
        await RequireReadyAsync(original, token);
        RequireView();
        if (review is null || !Current())
            throw new UnauthorizedAccessException("Review the library in the original profile.");
        _reviewedLibrary = review;
        return _presentedLibrary = new AssistantLibraryReview(review.Ready, review.Message, review.ActionLabel);
    });
}
#endif
