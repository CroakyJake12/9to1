using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed partial class BuildBrowseAppContentFactory
{
    private readonly SemaphoreSlim _gamesRegistrationGate = new(1, 1);
    private readonly Dictionary<(string Profile, string Root), DeveloperManualProjectEntryAdapter> _gamesRegistrationAttempts = [];

    private DeveloperManualProjectEntryAdapter CreateManualEntryAdapter(
        Func<string, CancellationToken, Task>? presentReview, bool allowNativeLargeRegistration = false) => new(
        _services.GetRequiredService<FilesDeveloperOriginalSourceSelection>(),
        _services.GetRequiredService<IDeveloperProjectOriginalReadAdmissionSource>(),
        _services.GetRequiredService<FilesDeveloperOriginalSetupScopeSource>(),
        _services.GetRequiredService<HomeDeveloperProjectSetupJournal>(),
        _services.GetRequiredService<IDeveloperProjectOriginalSetupPermissionSource>(),
        _services.GetRequiredService<FilesDeveloperOriginalFolderSetupProducer>(),
        _services.GetRequiredService<IDeveloperWorkspaceStore>(), presentReview, originalRootOnly: null,
        nativeLargeRegistration: allowNativeLargeRegistration ? _services.GetService<HomeDeveloperNativeRootRegistration>() : null);

    /// <summary>Trusted caller is the admitted Games tab with a committed saved project selection.
    /// Reuses Build's normal manual registration, including exact READ and Home setup approvals.
    /// An address is emitted only after the original adapter has positively completed registration.
    /// This is an in-process gesture, not a new public or restorable raw-path route.</summary>
    internal async Task<GamesBuildScriptHandoff.OpenDecision> RegisterGamesScriptAsync(string profile, string projectRoot, string script,
        Func<CancellationToken, Task> revalidateGames, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _appLifetime, _hostLifetime);
        token = lifetime.Token;
        await _gamesRegistrationGate.WaitAsync(token);
        try
        {
            await revalidateGames(token);
            var workspaces = _services.GetRequiredService<IDeveloperWorkspaceStore>();
            var listed = await workspaces.ListAsync(token);
            await revalidateGames(token);
            if (!listed.Succeeded || listed.Value is null) return default;
            var existing = GamesBuildScriptHandoff.Inspect(listed.Value, projectRoot, script, token);
            if (!existing.CanRegister && existing.Address is null) return default;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
            var key = (profile, OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root);
            // Reconcile a retained registration attempt before treating its rows as ready.
            // A genuine retained attempt may have written metadata without completing custody.
            var retained = _gamesRegistrationAttempts.GetValueOrDefault(key);
            if (retained?.RetainedGamesSetupDeclined == true)
                return new(existing.Address); // Reopen in Games, or use a separately completed canonical registration.
            if (retained is null && !existing.CanRegister) return new(existing.Address);

            if (_approvalHost is not { } window ||
                _services.GetService<HomeNativeApprovalWindowOwner>() is not { } approvals ||
                !approvals.IsBoundToOriginalComposition(_home))
                return default;
            var files = _services.GetRequiredService<NativeFilesWorkspaceService>();
            var configuration = await files.GetConfigurationAsync(token);
            await revalidateGames(token);
            if (configuration is null)
                return GamesBuildScriptHandoff.IsCuiDocument(script) ? default : new(null, FilesNotInitialized: true);
            if (!configuration.AppFolders.TryGetValue("write", out var folder)
                || folder.Value == Guid.Empty || ValidateProjectDestination(configuration.RootDirectory, root, create: false) is not null)
                return default;

            if (retained is null)
                _gamesRegistrationAttempts[key] = retained = CreateManualEntryAdapter(PresentReviewAsync);
            try
            {
                var reference = await retained.TryRegisterGamesFolderAsync(configuration.StoreId, folder.Value, root, token);
                await revalidateGames(token);
                if (reference is null && retained.RetainedGamesSetupDeclined)
                    return new(null, GamesBuildScriptHandoff.DeclinedApproval.Setup); // keep the same declined journal
                _gamesRegistrationAttempts.Remove(key);
                return reference is null ? new(null, GamesBuildScriptHandoff.DeclinedApproval.Read)
                    : new(BuildBrowseAppContentAddress.ForManualDocument(reference, script));
            }
            catch
            {
                // A READ denial before an identity is prepared can be retried explicitly.
                // Preserve a real setup identity when one exists; never remint after a partial write.
                if (retained.RetainedSetupId is null) _gamesRegistrationAttempts.Remove(key);
                throw;
            }

            Task PresentReviewAsync(string requestId, CancellationToken approvalToken) =>
                Dispatcher.UIThread.InvokeAsync<Task>(() =>
                {
                    approvalToken.ThrowIfCancellationRequested();
                    _hostLifetime.ThrowIfCancellationRequested();
                    if (!approvals.IsBoundToOriginalComposition(_home))
                        throw new UnauthorizedAccessException("The original Home approval surface is unavailable.");
                    return approvals.PresentInlineOriginalAsync(window, requestId, approvalToken, reportReviewExpiry: true);
                }, DispatcherPriority.Normal, approvalToken).GetTask().Unwrap();
        }
        finally { _gamesRegistrationGate.Release(); }
    }
}
