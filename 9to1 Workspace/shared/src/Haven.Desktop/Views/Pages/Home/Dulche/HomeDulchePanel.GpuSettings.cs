namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeDulchePanel
{
    private readonly DulcheGpuConnections _gpuConnections;

    private bool CanUseGpuPanel() => _active && _connected && !_lifetime.IsCancellationRequested &&
        !_generating && !_runStopUnconfirmed && !HasActiveInferenceOperation;

    private Task ManageGpuSettingsAsync(CommandIntent intent, CancellationToken token) =>
        _gpuConnections.ManageAsync(intent.Command, intent.GpuSelection,
            _ => Task.FromResult(CanUseGpuPanel()), token);
}
