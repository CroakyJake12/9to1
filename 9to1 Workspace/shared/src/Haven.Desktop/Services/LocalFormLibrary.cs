#if !ANDROID
using Haven.Application;
using Haven.Infrastructure;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

/// <summary>One standard tab's view of the original Forms owner. Checking
/// access cannot create a store or bind an existing library to a profile.</summary>
internal sealed class LocalFormLibrary
{
    private readonly HomeNativeWindowsComposition _home;
    private readonly AuthenticatedResourceActor _actor;
    private readonly VersionedAtomicSettingsStore _store;
    private readonly FormLocalStoreEvidenceProvider _evidence;
    private readonly HomeNativeApprovalWindowOwner _approvals;
    private readonly FormPublicationService _publications;
    private HomeLocalStoreSetupSession? _setup;
    private Guid? _storeId;

    internal LocalFormLibrary(IServiceProvider services, HomeNativeWindowsComposition home, AuthenticatedResourceActor actor)
    {
        _home = home;
        _actor = actor;
        _store = services.GetRequiredService<IVersionedSettingsStore>() as VersionedAtomicSettingsStore
            ?? throw new InvalidOperationException("Open Forms using the local library.");
        _evidence = services.GetRequiredService<FormLocalStoreEvidenceProvider>();
        _approvals = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        _publications = services.GetRequiredService<FormPublicationService>();
        if (!_approvals.IsBoundToOriginalComposition(home) ||
            !ReferenceEquals(_store, home.Services.GetService(typeof(IVersionedSettingsStore))) ||
            !ReferenceEquals(_evidence, home.Services.GetService(typeof(FormLocalStoreEvidenceProvider))))
            throw new UnauthorizedAccessException();
    }

    private async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_actor.AccountId is not null || _actor.OrganisationId is not null ||
            await _home.Profiles.GetCurrentAsync(token) != _actor)
            throw new UnauthorizedAccessException();
    }

    internal async Task<FormHostSession?> OpenAsync(bool connect, CancellationToken token)
    {
        await DemandAsync(token);
        var metadata = await _store.InspectExistingStoreMetadataAsync(token);
        if (metadata is null && (!connect || _storeId.HasValue)) return null;
        var setup = _setup ??= new(_evidence.ResourceKind, _store, _home.Profiles, _home.LocalStoreOwnership, _evidence);
        var state = await setup.InspectAsync(token);
        if (_storeId is { } original && original != state.StoreId ||
            metadata is not null && metadata.StoreIdentity.StoreId != state.StoreId)
            throw new UnauthorizedAccessException();
        _storeId = state.StoreId;
        await DemandAsync(token);
        if (connect && state.PendingAuditRequestId is not null)
        {
            await setup.RetryAuditAsync(token);
            state = await setup.InspectAsync(token);
        }
        if (connect && !state.IsOwned && state.PendingAuditRequestId is null)
        {
            var request = state.PendingRequestId is { } pending
                ? await _home.Permissions.GetAuthorizationAsync(pending, token)
                : await setup.RequestImportAsync(token);
            if (request.State == HomePermissionRequestState.PendingApproval)
            {
                var review = await _approvals.OpenAndObserveDecisionOriginalAsync(request.RequestId, token);
                await DemandAsync(token);
                if (!review.MatchesRequest(request.RequestId, _actor)) throw new UnauthorizedAccessException();
                request = await _home.Permissions.GetAuthorizationAsync(request.RequestId, token);
            }
            if (request.State is HomePermissionRequestState.Denied or HomePermissionRequestState.Cancelled or HomePermissionRequestState.Blocked)
            {
                _setup = null;
                return null;
            }
            if (request.State != HomePermissionRequestState.Approved || !request.IsAllowed) return null;
            await DemandAsync(token);
            await setup.CompleteImportAsync(token);
            state = await setup.InspectAsync(token);
        }
        if (!state.IsOwned || state.PendingAuditRequestId is not null || state.StoreId != _storeId) return null;
        await DemandAsync(token);
        return await _publications.OpenHostSessionAsync(_actor, token);
    }
}
#endif
