using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.ViewModels;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

internal delegate Task WorkspaceAction(Func<Task> action);

internal interface ILocalWorkspaceContent : IActivatablePage, IDisposable
{
    bool CanLeave { get; }
    Task FinishAsync();
}

#if !ANDROID
/// <summary>Joins a first-party page and its admitted operations. A workspace
/// receives a way to run an action, never credentials or a new service lifetime.</summary>
internal sealed class LocalWorkspaceContent : UserControl, IOriginalWorkspacePage
{
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly AuthenticatedResourceActor _actor;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly Func<WorkspaceAction, ILocalWorkspaceContent> _open;
    private ILocalWorkspaceContent? _content;
    private bool _published, _everPublished;
    private int _admitted;

    internal LocalWorkspaceContent(HomeLocalProfileIdentity profiles, AuthenticatedResourceActor actor,
        Func<WorkspaceAction, ILocalWorkspaceContent> open)
    {
        _profiles = profiles;
        _actor = actor;
        _open = open;
        _work = new DesktopOriginalWorkLifetime(StopAsync, ReleaseAsync);
    }

    public Task? OriginalInitialization { get; private set; }
    public Task? OriginalClose => _work.OriginalClose;

    public Task InitializeAsync(CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        return OriginalInitialization ?? _work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            await DemandActorAsync(original, linked.Token);
            _content = _open(RunAsync);
            Content = (Control)_content;
            await original.AwaitAsync(_content.ActivateAsync(linked.Token));
            original.DemandPublication();
        }, actual => OriginalInitialization = actual);
    }

    private async Task DemandActorAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var current = await original.AwaitAsync(_profiles.GetCurrentAsync(token).AsTask());
        original.DemandPublication();
        if (current != _actor) throw new UnauthorizedAccessException("Reopen this workspace in the original profile.");
    }

    private Task RunAsync(Func<Task> action)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_published || _work.IsRetiring || !IsEnabled) return Task.CompletedTask;
        return _work.RunAsync(async original =>
        {
            _admitted++;
            try
            {
                await DemandActorAsync(original, original.Token);
                if (_published) await original.AwaitAsync(action());
            }
            catch (OperationCanceledException) when (_work.IsRetiring) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Never leave an old actor’s view accessible after an identity
                // check failed. Allow ordinary close and retain any draft.
                if (!_work.IsRetiring)
                {
                    IsEnabled = false;
                    Content = null;
                    _content?.Deactivate();
                    Console.Error.WriteLine($"[9to1 workspace suspended] {error.GetType().Name}");
                }
            }
            finally { _admitted--; }
        });
    }

    public void PublishOriginalTab(Action callback)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (OriginalInitialization is not { IsCompletedSuccessfully: true } || _work.IsRetiring)
            throw new InvalidOperationException("Wait for workspace initialization.");
        _work.RunSynchronous(original =>
        {
            original.DemandPublication();
            _published = _everPublished = true;
            try { callback(); }
            catch { _published = false; throw; }
            original.DemandPublication();
        });
    }

    public bool CanPrepareOriginalBrowseClose() =>
        _published && !_work.IsRetiring && _admitted == 0 && _content is { CanLeave: true };

    internal bool CanRetireFailedInitialization(Task? initialization, Task close) =>
        !_everPublished && initialization is { IsFaulted: true } && ReferenceEquals(initialization, OriginalInitialization) &&
        ReferenceEquals(close, OriginalClose) && _work.CanRetireAfterFailedInitialization(initialization, close);

    public void RequestRetirement()
    {
        _published = false;
        _work.RequestRetirement();
    }

    public Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();

    private Task StopAsync()
    {
        _content?.Deactivate();
        return Task.CompletedTask;
    }

    private async Task ReleaseAsync()
    {
        if (_content is not null)
        {
            await _content.FinishAsync();
            _content.Dispose();
        }
        Content = null;
        _content = null;
    }
}
#endif
