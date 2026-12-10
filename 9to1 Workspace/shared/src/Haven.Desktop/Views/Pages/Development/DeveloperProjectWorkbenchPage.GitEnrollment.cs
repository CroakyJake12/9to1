using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record GitEnrollmentSurface(HomeDeveloperGitEnrollmentReview Home,
        Func<string, CancellationToken, Task<bool>> Present, Action<DeveloperProjectReference> PublishAddress);
    private GitEnrollmentSurface? _gitEnrollmentSurface;
    internal DeveloperGitEnrollmentObservation? LastGitEnrollment { get; private set; }

    internal async Task BindOriginalGitEnrollmentAsync(HomeDeveloperGitEnrollmentReview home,
        Func<string, CancellationToken, Task<bool>> present, Action<DeveloperProjectReference> publishAddress,
        CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || !CanConfigureRunTarget() ||
            _manualProcessOwner is not { SupportsGitInspection: true } ||
            !DeveloperGitCommand.Prepare(_project, Haven.Application.DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity).Succeeded)
            return;
        try
        {
            if (!await _manualReader!.SupportsOriginalDirectoryExplorerAsync(_project, token).ConfigureAwait(false))
                return;
        }
        catch (Exception unsupported) when (!token.IsCancellationRequested && unsupported is UnauthorizedAccessException or NotSupportedException)
        {
            return; // Optional connection never blocks a valid ordinary Build project.
        }
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_gitEnrollmentSurface is not null) throw new InvalidOperationException("The original Git action is already bound.");
            _gitEnrollmentSurface = new(home, present, publishAddress);
        }
    }

    private bool OffersOriginalGitEnrollment() => _gitEnrollmentSurface is not null &&
        _project.Repository is null && _project.Reference.RepositoryBindingId is null;

    private bool CanEnrollOriginalGit() => OffersOriginalGitEnrollment() && !HasLargeSectionDraft &&
        !HasUnadoptedRecoveryMerge() && !IsAutonomousMissionActive;

    private bool TryGetGitEnrollmentValue(string path, out object? value)
    {
        value = path switch
        {
            "OffersOriginalGitEnrollment" => OffersOriginalGitEnrollment(),
            "CanEnrollOriginalGit" => IsActionAvailable("dev.git-connect"),
            _ => null
        };
        return path is "OffersOriginalGitEnrollment" or "CanEnrollOriginalGit";
    }

    private ValueTask ConnectOriginalGitAsync(CancellationToken token)
    {
        GitEnrollmentSurface surface;
        DeveloperProjectReference before;
        long generation, recovery;
        lock (_gate)
        {
            if (IsActionAvailable("dev.git-connect") != true || _gitEnrollmentSurface is not { } actual)
                throw new UnauthorizedAccessException("Git connection is unavailable for this project.");
            surface = actual; before = _project.Reference;
            generation = _generation; recovery = _manualRecoveryGeneration; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                var continueRecovery = false;
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _businessToken);
                    var stop = linked.Token;
                    var selected = await ResolveProjectAsync(original, stop).ConfigureAwait(false);
                    if (selected.Reference != before || selected.Repository is not null)
                    {
                        await PublishAsync(original, () => _status = "This project changed. Reopen it before connecting Git.").ConfigureAwait(false);
                        return;
                    }
                    await PublishAsync(original, () => _status = "Checking Git for this project. No files or branches will change.").ConfigureAwait(false);
                    var result = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.ReviewOriginalRegisteredGitEnrollmentAsync(
                        _editorSessionStore!, _editorSessionExecution, _manualRecoveryKeys!, _manualRecoveryPaths!, selected,
                        _manualProcessOwner!, surface.Home, recovery, surface.Present,
                        body => InvokeOriginalSource(() => { body(); return true; }), stop))).ConfigureAwait(false);
                    lock (_gate) LastGitEnrollment = result;
                    if (result?.OriginalStoreResult is not { Succeeded: true, Value: { } saved })
                    {
                        await PublishAsync(original, () => _status = "Git wasn’t connected. Your files and branch are unchanged.").ConfigureAwait(false);
                        return;
                    }

                    DeveloperManualSourceReadOwner.OriginalDirectoryExplorer? retire;
                    lock (_gate)
                    {
                        if (_project.Reference != before)
                            throw new InvalidOperationException("Git was connected, but the current tab changed. Reopen the project.");
                        retire = _directoryExplorer; _directoryExplorer = null;
                        AdoptSavedProjectMetadata(saved.Project, saved.Scope, saved.RecoveryGeneration, saved.CleanSessionGeneration);
                        continueRecovery = saved.MigratedRecovery || _sourceTabs.Any(IsTabDirty) || _manualRecoveryAcknowledged is not null;
                    }
                    try
                    {
                        await PublishAsync(original, () =>
                        {
                            _status = "Git is connected. Your files and branch are unchanged. Use Refresh Explorer to reopen the file list.";
                            surface.PublishAddress(saved.Project.Reference);
                        }).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (retire is not null)
                            await original.AwaitAsync(InvokeOriginalSource(() => retire.DisposeAsync().AsTask())).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested || _businessToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    original.Retain(error);
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => _status = "Couldn’t confirm the Git connection. Reopen the project before trying again.").ConfigureAwait(false); }
                        catch (Exception publish) { original.Retain(publish); }
                }
                finally
                {
                    lock (_gate) _pending = false;
                    if (continueRecovery) ScheduleManualRecoverySave(forceCompleteSnapshot: true);
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
}
