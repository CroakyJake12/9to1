#if !ANDROID
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace Haven.Desktop.Services;

/// <summary>A view of a Home-issued review. Neither a view nor a tool
/// permission can connect an existing local library by itself.</summary>
internal sealed record OriginalToolLibraryReview(HomeOriginalLocalStoreImportSession.Snapshot Source,
    string Message, string? ActionLabel)
{
    internal bool Ready => Source.CanBrowse;
}

internal sealed record OriginalToolLibraryHost(App.ToolLibrarySource Library, HomeNativeWindowsComposition Home,
    HomeNativeApprovalWindowOwner Approvals, Window Owner, AuthenticatedResourceActor Actor, CuiThemePreferenceContext? Theme)
{
    internal async Task<OriginalToolLibraryReview?> ObserveAsync(DesktopOriginalWorkLifetime.Original original,
        OriginalToolLibraryReview? shown, Func<bool> currentView, Action<Action> scope, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var imports = Library.Session;
        if (Actor is not { AccountId: null, OrganisationId: null } || !ReferenceEquals(Library.Home, Home) ||
            !Approvals.IsBoundToOriginalComposition(Home) ||
            !imports.IsOriginalSource(Library.Store, Library.Evidence, Home.Profiles, Home.Ownership))
            throw new UnauthorizedAccessException("Review the library from the original local profile.");

        // Home retains the exact underlying tasks, including audit recovery.
        // Each borrower joins the published command in its own lifetime.
        var retained = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        void Keep(Task task) { lock (retained) retained.Add(task); }
        async Task<T> Read<T>(Func<Task<T>> acquire)
        {
            Task<T>? task = null;
            try { scope(() => task = acquire()); }
            catch when (task is not null)
            {
                await original.AwaitAsync(task);
                throw;
            }
            return await original.AwaitAsync(task ?? throw new InvalidOperationException("The Home review was not admitted."));
        }
        bool Current()
        {
            token.ThrowIfCancellationRequested();
            return currentView() && Owner.IsVisible;
        }
        Task<HomeOriginalLocalStoreImportSession.Snapshot> Inspect() =>
            Read(() => imports.InspectWithinOriginalSourceAsync(scope, Keep, token));

        if (!Current() || await Read(() => Home.Profiles.GetCurrentAsync(scope, Keep, token).AsTask()) != Actor ||
            !Current()) return null;
        var current = await Inspect();
        if (!Current() || !imports.IsIssuedOriginalSnapshot(current)) return null;
        if (shown is { ActionLabel: not null, Source: var expected } && imports.IsIssuedOriginalSnapshot(expected) &&
            expected.StoreId is not null && expected.StoreId == current.StoreId &&
            expected.State == current.State && expected.RequestId == current.RequestId)
        {
            if (expected.CanRequest || expected.CanComplete || expected.CanRetryAudit)
                current = await Read(() => imports.AdvanceReviewedWithinOriginalSourceAsync(expected, scope, Keep, token));
            if (!Current() || !imports.IsIssuedOriginalSnapshot(current) || current.StoreId != expected.StoreId) return null;
            if (current is { State: HomeOriginalLocalStoreImportState.PendingApproval, RequestId: { } id } &&
                (expected.CanRequest || expected.State == HomeOriginalLocalStoreImportState.PendingApproval && expected.RequestId == id))
            {
                Dispatcher.UIThread.VerifyAccess();
                var decision = await Read(() => Theme is null
                    ? Approvals.OpenAndObserveDecisionOriginalAsync(id, token)
                    : Approvals.PresentLibraryReviewAsync(Owner, id, token, Theme, null));
                if (!decision.MatchesRequest(id, Actor))
                    throw new UnauthorizedAccessException("Review this request in the original profile.");
                if (!Current()) return null;
                current = await Inspect();
            }
        }
        if (!Current() || !imports.IsIssuedOriginalSnapshot(current) ||
            await Read(() => Home.Profiles.GetCurrentAsync(scope, Keep, token).AsTask()) != Actor || !Current()) return null;
        lock (retained)
            if (retained.Any(task => !task.IsCompleted))
                throw new InvalidOperationException("Home is still reviewing the library.");
        return current.State switch
        {
            HomeOriginalLocalStoreImportState.Imported => new(current, "Your local library is connected.", null),
            HomeOriginalLocalStoreImportState.RequiresReview => new(current, "Connect this device’s existing 9to1 library to your local profile to see tools and integrations. Tool permissions are separate.", "Review access"),
            HomeOriginalLocalStoreImportState.PendingApproval => new(current, "Home needs your approval to connect this local library.", "Review in Home"),
            HomeOriginalLocalStoreImportState.Approved => new(current, "Home approved access. Connect this library to the current profile.", "Connect library"),
            HomeOriginalLocalStoreImportState.Declined => new(current, "Access declined. Your library is unchanged.", "Request again"),
            HomeOriginalLocalStoreImportState.AuditPending => new(current, "Connected. Finish recording this decision in Home.", "Finish review"),
            HomeOriginalLocalStoreImportState.OutcomeUnconfirmed => new(current, "Home couldn’t confirm the last change. Check the library in Home before trying again.", null),
            _ => new(current, "The local library is unavailable. Reopen your local profile and check again.", null)
        };
    }
}
#endif
