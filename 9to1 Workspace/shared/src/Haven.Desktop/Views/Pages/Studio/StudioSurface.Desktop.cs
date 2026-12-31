#if !ANDROID
using Haven.Desktop.Services;

namespace HavenOS.AIStudio;

public sealed partial class StudioSurface : ILocalWorkspaceContent
{
    bool ILocalWorkspaceContent.CanLeave => _bindings.CanLeave();

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stop = cancellationToken.Register(_view.Cancel);
        await OpenAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    public void Deactivate()
    {
        if (_closingTask is null) _view.Cancel();
    }

    Task ILocalWorkspaceContent.FinishAsync() => DisposeAsync().AsTask();
    void IDisposable.Dispose() => Deactivate();
}
#endif
