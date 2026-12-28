#if !ANDROID
using Haven.Desktop.Services;
using Haven.Infrastructure;
using HavenOS.Home.Core;

namespace Haven.Desktop;

public sealed partial class App
{
    private HomeNativeWindowsComposition? _originalLinuxRecoveryHome;
    private bool _originalLinuxRecoveryBeginIssued;

    // Only the process-local native Linux Home. Existing alternate/selected
    // rooted dependencies, Windows and Android keep their own startup routes.
    private void ConfigureOriginalLinuxRecoveryAdmission(WorkspaceSessionCoordinator sessions)
    {
        if (!OperatingSystem.IsLinux() || _actualLinuxRootClient is not null ||
            _actualLinuxNativeHomeStartupOwner is not null || _actualHomeRootClient is not null ||
            _actualNativeHomeStartupOwner is not null || _actualWindowsHome is not { } home) return;
        if (_originalLinuxRecoveryHome is not null)
            throw new InvalidOperationException("The actual Linux application recovery owner was already configured.");
        sessions.WithholdOriginalSaveAdmissionUntilHomeRecovery();
        _originalLinuxRecoveryHome = home;
    }

    // Called only after the actual App startup original has joined. An attempt
    // to write recovery, even if failed or interrupted, is NOT a never-run.
    private bool OriginalLinuxRecoveryWasNeverAdmitted() =>
        _originalLinuxRecoveryHome is not null && !Volatile.Read(ref _originalLinuxRecoveryBeginIssued);

    private async Task<bool> TryAdmitOriginalLinuxRecoveryAsync(DesktopOriginalWorkLifetime.Original original)
    {
        if (_originalLinuxRecoveryHome is not { } home) return true;
        if (!ReferenceEquals(home, _actualWindowsHome))
            throw new UnauthorizedAccessException("The original Linux Home recovery composition changed.");
        _ = (_services ?? throw new InvalidOperationException("The original App provider is unavailable."))
            .RequireOriginalWindowsHomeComponents(home);
        return await original.AwaitAsync(AcquireOriginalAppSynchronous(original,
            () => home.TryAdmitOriginalLinuxApplicationRecoveryAsync(original.Token)));
    }
}
#endif
