#if !ANDROID
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Assistants.NativeUI;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private HomeOriginalLocalStoreImportSession.Snapshot? _reviewedLibrary;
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
        var imports = source.Session;
        if (source.Home != _home || !imports.IsOriginalSource(source.Store, source.Evidence, _home.Profiles, _home.Ownership))
            throw new UnauthorizedAccessException("The library or profile has changed.");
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
        // Home owns, awaits and qualifies the exact original sources, including
        // pending audit recovery. Hold that same cohort until its operation
        // settles, and join the session at app shutdown after all borrowers.
        var retained = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        void Keep(Task actual) { lock (retained) retained.Add(actual); }
        void Scope(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this, () => { body(); return true; });
        async Task<HomeOriginalLocalStoreImportSession.Snapshot> Inspect() =>
            await original.AwaitAsync(Acquire(original, () => imports.InspectWithinOriginalSourceAsync(Scope, Keep, token)));
        var current = await Inspect();
        RequireView();
        if (expected != null && ReferenceEquals(latest, expected) && ReferenceEquals(latest, _presentedLibrary) &&
            previous != null && imports.IsIssuedOriginalSnapshot(previous) && imports.IsIssuedOriginalSnapshot(current) &&
            previous.StoreId == current.StoreId && previous.RequestId == current.RequestId && previous.State == current.State)
        {
            if (current.CanRequest)
                current = await original.AwaitAsync(Acquire(original, () => imports.RequestImportWithinOriginalSourceAsync(Scope, Keep, token)));
            else if (current.CanComplete)
                current = await original.AwaitAsync(Acquire(original, () => imports.CompleteImportWithinOriginalSourceAsync(Scope, Keep, token)));
            else if (current.CanRetryAudit)
                current = await original.AwaitAsync(Acquire(original, () => imports.RetryAuditWithinOriginalSourceAsync(Scope, Keep, token)));
            // A click on Review access may open Home immediately. Neither the
            // pending decision nor the following connection is auto-approved.
            if (current is { State: HomeOriginalLocalStoreImportState.PendingApproval, RequestId: { } id } &&
                imports.IsIssuedOriginalSnapshot(current) && current.StoreId == previous.StoreId)
            {
                Dispatcher.UIThread.VerifyAccess();
                var approvals = Acquire(original, () => _provider.GetRequiredService<HomeNativeApprovalWindowOwner>());
                RequireView();
                var theme = this.GetVisualAncestors().OfType<App.UnifiedWorkspaceHost>().FirstOrDefault()?.RecoveryTheme;
                var decision = await original.AwaitAsync(Acquire(original, () => theme == null
                    ? approvals.OpenAndObserveDecisionOriginalAsync(id, token)
                    : approvals.PresentLibraryReviewAsync(_originalWindow, id, token, theme, null)));
                if (!decision.MatchesRequest(id, _den.Actor))
                    throw new UnauthorizedAccessException("Review this request in the original profile.");
                current = await Inspect();
            }
        }
        await RequireReadyAsync(original, token);
        RequireView();
        if (!imports.IsIssuedOriginalSnapshot(current))
            throw new UnauthorizedAccessException("Review the library in the original profile.");
        lock (retained)
            if (retained.Any(t => !t.IsCompleted)) throw new InvalidOperationException("Home is still reviewing the library.");
        _reviewedLibrary = current;
        return _presentedLibrary = current.State switch
        {
            HomeOriginalLocalStoreImportState.Imported => new AssistantLibraryReview(true, "Your local library is connected.", null),
            HomeOriginalLocalStoreImportState.RequiresReview => new(false, "Connect this device’s existing 9to1 library to your local profile to see tools and integrations. Tool permissions are separate.", "Review access"),
            HomeOriginalLocalStoreImportState.PendingApproval => new(false, "Home needs your approval to connect this local library.", "Review in Home"),
            HomeOriginalLocalStoreImportState.Approved => new(false, "Home approved access. Connect this library to the current profile.", "Connect library"),
            HomeOriginalLocalStoreImportState.Declined => new(false, "Access declined. Your library is unchanged.", "Request again"),
            HomeOriginalLocalStoreImportState.AuditPending => new(false, "Connected. Finish recording this decision in Home.", "Finish review"),
            HomeOriginalLocalStoreImportState.OutcomeUnconfirmed => new(false, "Home couldn’t confirm the last change. Check the library in Home before trying again.", null),
            _ => new(false, "The local library is unavailable. Reopen your local profile and check again.", null)
        };
    });
}
#endif
