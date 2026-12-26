using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

internal sealed partial class NativeAppContentRegistry
{
    internal static Task ContinueAfterFilesSetupAsync(IBrowseAppContentSession? source, Guid tabId, string profileId,
        AppContentAddress address, Func<Task> continuation, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (source is not RegisteredSession owner)
            throw new InvalidOperationException("The Files tab is no longer open.");
        return owner.ContinueAfterFilesSetupAsync(tabId, profileId, address, continuation, token);
    }

    private sealed partial class RegisteredSession
    {
        internal Task ContinueAfterFilesSetupAsync(Guid tabId, string profileId, AppContentAddress address,
            Func<Task> continuation, CancellationToken token)
        {
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (!MatchesOriginalProfile(tabId, profileId) || _inner is not FilesBrowseAppContentSession files ||
                    !IsExactOwnerCurrent(files, address))
                    throw new InvalidOperationException("Reopen Files from this profile to set up your workspace.");
                Task ResumeOriginal()
                {
                    Dispatcher.UIThread.VerifyAccess();
                    token.ThrowIfCancellationRequested();
                    return IsExactOwnerCurrent(files, address) ? continuation() : Task.CompletedTask;
                }
                return Retain(WithinOriginal(() => files.ContinueAfterOriginalWorkspaceSetupAsync(ResumeOriginal, token)));
            }
        }
    }
}
