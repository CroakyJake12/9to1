using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>
/// One foreground creation gesture, bounded to an empty local project and the
/// exact absent-file writes in its built-in starter. Carries no reusable grants.
/// </summary>
public sealed class HomeLocalStarterConsent : IDisposable
{
    private static readonly AsyncLocal<HomeLocalStarterConsent?> Current = new();
    private readonly AuthenticatedResourceActor _actor;
    private readonly HomePermissionTrustService _owner;
    private readonly string _root;
    private readonly CancellationToken _lifetime;
    private readonly Dictionary<string, string> _pending;
    private readonly long _start = Environment.TickCount64;
    private readonly object _gate = new();
    private int _remainingReads;
    private bool _registered, _closed;

    private HomeLocalStarterConsent(HomePermissionTrustService owner, AuthenticatedResourceActor actor, string root,
        IReadOnlyDictionary<string, string> files, CancellationToken lifetime)
    {
        _owner = owner;
        _actor = actor;
        _root = root;
        _lifetime = lifetime;
        _pending = new(files, StringComparer.Ordinal);
        // Selection, the initial workbench view and per-file absence,
        // create and read-back. Each READ still consumes its own claim.
        _remainingReads = 2 + 3 * files.Count;
    }

    public static HomeLocalStarterConsent? Begin(HomePermissionTrustService owner, AuthenticatedResourceActor actor, string root,
        IReadOnlyDictionary<string, string> files, CancellationToken lifetime)
    {
        if (Current.Value is not null || actor is not { AccountId: null, OrganisationId: null } ||
            !lifetime.CanBeCanceled || lifetime.IsCancellationRequested ||
            !Path.IsPathFullyQualified(root) || Path.GetFullPath(root) != root ||
            files.Count is < 1 or > 64 || files.Any(pair => string.IsNullOrWhiteSpace(pair.Key) ||
                Path.GetFileName(pair.Key) != pair.Key || pair.Key is "." or ".." ||
                pair.Value.Length != 64 || !pair.Value.All(Uri.IsHexDigit))) return null;
        return Current.Value = new(owner, actor, root, files, lifetime);
    }

    internal static bool Take(HomePermissionTrustService owner, HomeResourcePreparedReview review, string? root,
        string? file = null, string? after = null)
    {
        var active = Current.Value;
        if (active == null || !ReferenceEquals(active._owner, owner) || active._root != root || active._actor != review.Actor ||
            review.Submission.Scope.TargetAppId != "dev" || review.Scopes.Length != 1) return false;
        lock (active._gate)
        {
            if (active._closed || active._lifetime.IsCancellationRequested ||
                Environment.TickCount64 - active._start > 120_000) return false;
            switch (review.Submission.Scope.ActionName)
            {
                case HomeDeveloperProjectReadAdmissionSource.ReadAction:
                case HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction:
                    if (file != null || active._remainingReads == 0 || review.Scopes[0].Access != ResourceAccess.Read)
                        return false;
                    active._remainingReads--;
                    return true;
                case HomeDeveloperProjectSetupPermissionSource.SetupAction:
                    if (active._registered || file != null || review.Scopes[0].Access != ResourceAccess.Write)
                        return false;
                    active._registered = true;
                    return true;
                case HomeDeveloperProjectEditAdmissionSource.CreateAction:
                    return active._registered && file is not null && review.Scopes[0].Access == ResourceAccess.Write &&
                        active._pending.TryGetValue(file, out var hash) && hash == after && active._pending.Remove(file);
                default:
                    return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) _closed = true;
        if (ReferenceEquals(Current.Value, this)) Current.Value = null;
    }
}

public sealed partial class HomeResourceOperationBroker
{
    internal async Task<HomePreparedReviewObservation> ConfirmManualExplorerReadAsync(
        HomeResourcePreparedReview review, CancellationToken token)
    {
        if (review.IssuedBy(this) && review.CanonicalAdmission && review.BoundOnce &&
            review.Actor is { AccountId: null, OrganisationId: null } &&
            review.Submission.Scope is { TargetAppId: "dev", ActionName:
                HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction or
                HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction } &&
            review.Scopes is [{ Kind: "dev.project.source", Access: ResourceAccess.Read }])
            await permissions.ConfirmBuildStepAsync(review, token).ConfigureAwait(false);
        return await ObservePreparedReviewAsync(review, token).ConfigureAwait(false);
    }

    internal async Task<HomePreparedReviewObservation> AuthorizeStarterStepAsync(HomeResourcePreparedReview review,
        string? root, CancellationToken token, string? file = null, string? after = null)
    {
        var result = await AuthorizePreparedReviewAsync(review, token).ConfigureAwait(false);
        if (result is not { State: HomePreparedReviewState.RequestObserved,
                Request.State: HomePermissionRequestState.PendingApproval } ||
            !HomeLocalStarterConsent.Take(permissions, review, root, file, after)) return result;

        // Record a separate one-time decision for each validated owner step.
        // The caller still has to claim the exact capability and complete the audit.
        await permissions.ConfirmBuildStepAsync(review, token).ConfigureAwait(false);
        return await ObservePreparedReviewAsync(review, token).ConfigureAwait(false);
    }
}
