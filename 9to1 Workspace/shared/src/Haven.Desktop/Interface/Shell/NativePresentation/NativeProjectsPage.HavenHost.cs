using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Projects;

namespace Haven.Desktop.Views.Shell.NativePresentation;

/// <summary>
/// The shell's actual Projects tab. The typed WorkspaceHomePageViewModel
/// owns project identity and existing actions; the scene owns their visible
/// projection. The tab retains this page across hide/back/forward and joins
/// its actual admitted work on retirement.
/// </summary>
internal sealed class NativeProjectsPage : ContentControl, IDisposable,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private readonly WorkspaceHomePageViewModel _workspace;
    private readonly NativeProjectUiStateStore _stateStore;
    private readonly Func<bool> _isCurrentTab;
    private readonly DesktopOriginalWorkLifetime _originalWork;
    private readonly ProjectsHavenScene _scene;
    private readonly HavenSceneControl _sceneHost;
    private readonly Dictionary<Guid, WorkspaceHomeCardViewModel> _sources = [];

    private bool _mounted;
    private long _mountEpoch;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _refreshSourcePending;
    private bool _refreshPosted;
    private bool _actionPending;

    internal NativeProjectsPage(WorkspaceHomePageViewModel workspace,
        NativeProjectUiStateStore stateStore, Func<bool> isCurrentTab)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        if (!_workspace.IsStudio)
            throw new ArgumentException("Projects needs the actual Studio workspace owner.", nameof(workspace));
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _isCurrentTab = isCurrentTab ?? throw new ArgumentNullException(nameof(isCurrentTab));
        _originalWork = new DesktopOriginalWorkLifetime(StopOriginalsAsync, CleanupOriginalsAsync);

        _scene = new ProjectsHavenScene();
        _sceneHost = new HavenSceneControl { Root = _scene.Root };
        Content = _sceneHost;
        Background = Brushes.Transparent;

        _scene.RefreshRequested += OnRefreshRequested;
        _scene.CreateRequested += OnCreateRequested;
        _scene.ConnectRequested += OnConnectRequested;
        _scene.OpenRequested += OnOpenRequested;
        _scene.PinRequested += OnPinRequested;
        _scene.ReadStateRequested += OnReadStateRequested;
        _scene.ArchiveRequested += OnArchiveRequested;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    internal ProjectsHavenScene Scene => _scene;
    internal HavenSceneControl SceneHost => _sceneHost;

    private bool CanRender(long epoch) => _mounted && _mountEpoch == epoch && !_originalWork.IsRetiring;
    private bool IsIssuedOwner(long epoch) => CanRender(epoch) && _isCurrentTab();

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_originalWork.IsRetiring || _mounted) return;
        _mounted = true;
        ++_mountEpoch;
        _workspace.PropertyChanged += OnSourcePropertyChanged;
        _workspace.Items.CollectionChanged += OnProjectCollectionChanged;
        // First attach and resumed tab obtain the current canonical catalogue,
        // not stale rows or an object graph guessed from another page.
        RequestRefresh(refreshSource: true);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => WithdrawProjection();

    private void WithdrawProjection()
    {
        if (!_mounted) return;
        _mounted = false;
        ++_mountEpoch;
        _workspace.PropertyChanged -= OnSourcePropertyChanged;
        _workspace.Items.CollectionChanged -= OnProjectCollectionChanged;
    }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e) => QueueProjection();
    private void OnProjectCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueProjection();

    private void QueueProjection()
    {
        if (!_mounted || _originalWork.IsRetiring || _refreshPosted) return;
        _refreshPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPosted = false;
            if (_mounted && !_originalWork.IsRetiring) RequestRefresh(refreshSource: false);
        }, DispatcherPriority.Background);
    }

    private void OnRefreshRequested(object? sender, EventArgs e) => RequestRefresh(refreshSource: true);
    private void OnCreateRequested(object? sender, EventArgs e) => StartAction(OpenCreatorAsync);
    private void OnConnectRequested(object? sender, EventArgs e) => StartAction(ConnectExistingAsync);
    private void OnOpenRequested(object? sender, ProjectActionEventArgs e) =>
        StartAction((original, epoch) => OpenProjectAsync(e.ProjectId, original, epoch));
    private void OnPinRequested(object? sender, ProjectToggleActionEventArgs e) =>
        StartAction((original, epoch) => SetPinnedAsync(e.ProjectId, e.Value, original, epoch));
    private void OnReadStateRequested(object? sender, ProjectToggleActionEventArgs e) =>
        StartAction((original, epoch) => SetReadStateAsync(e.ProjectId, e.Value, original, epoch));
    private void OnArchiveRequested(object? sender, ProjectActionEventArgs e) =>
        StartAction((original, epoch) => ArchiveProjectAsync(e.ProjectId, original, epoch));

    private void StartAction(Func<DesktopOriginalWorkLifetime.Original, long, Task> action)
    {
        var epoch = _mountEpoch;
        if (!CanRender(epoch)) return;
        if (!IsIssuedOwner(epoch))
        {
            _scene.SetStatus("Select this Projects tab before performing an action.", isError: true);
            return;
        }
        if (_actionPending || _refreshing)
        {
            _scene.SetStatus("Wait for the current Projects operation to finish.");
            return;
        }
        _ = _originalWork.RunAsync(async original =>
        {
            _actionPending = true;
            try
            {
                if (IsIssuedOwner(epoch)) await action(original, epoch);
            }
            catch (OperationCanceledException) when (_originalWork.IsRetiring) { }
            catch (Exception error)
            {
                original.Retain(error);
                if (CanRender(epoch)) _scene.SetStatus($"Projects action failed: {error.Message}", isError: true);
            }
            finally
            {
                _actionPending = false;
                if (_mounted && !_originalWork.IsRetiring && _refreshPending) RequestRefresh(refreshSource: false);
            }
        });
    }

    private async Task OpenCreatorAsync(DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        if (!IsIssuedOwner(epoch) || !_workspace.CreateBlankCommand.CanExecute(null)) return;
        _scene.SetStatus("Opening the project creator…");
        await original.AwaitAsync(_workspace.CreateBlankCommand.ExecuteAsync());
        // The existing controller owns creator navigation. Do not emit a second
        // fabricated opened event or change a replacement page's presentation.
        if (CanRender(epoch)) _scene.SetStatus(_workspace.Status);
    }

    private async Task ConnectExistingAsync(DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
        {
            _scene.SetStatus("Folder selection is unavailable on this device.", isError: true);
            return;
        }
        var folders = await original.AwaitAsync(topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Connect an existing project folder", AllowMultiple = false }));
        // Always release the actual returned storage item, even if the issuing
        // Projects tab was replaced while the native chooser was open.
        try
        {
            var folder = folders.FirstOrDefault();
            if (folder is null || !IsIssuedOwner(epoch)) return;
            var path = folder.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                _scene.SetStatus("The selected folder does not expose a local path and cannot be connected.", isError: true);
                return;
            }
            _scene.SetStatus("Connecting the selected project folder…");
            await original.AwaitAsync(_workspace.AddPathAsync(path));
            if (CanRender(epoch)) RequestRefresh(refreshSource: false);
        }
        finally
        {
            foreach (var item in folders) item.Dispose();
        }
    }

    private bool TryResolveProject(Guid id, long epoch, out WorkspaceHomeCardViewModel item)
    {
        if (IsIssuedOwner(epoch) && id != Guid.Empty && _sources.TryGetValue(id, out var actual) &&
            _workspace.Items.Contains(actual) && actual.Definition.Id == id &&
            actual.Definition.Mode == HavenMode.Studio && !actual.Definition.IsArchived)
        {
            item = actual;
            return true;
        }
        if (CanRender(epoch)) _scene.SetStatus("That project is no longer available in this Projects list.", isError: true);
        item = null!;
        return false;
    }

    private async Task OpenProjectAsync(Guid id, DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        if (!TryResolveProject(id, epoch, out var item)) return;
        _scene.SetStatus("Opening project…");
        var opened = await original.AwaitAsync(_workspace.OpenAdmittedProjectAsync(
            item, () => IsIssuedOwner(epoch) && _workspace.Items.Contains(item)));
        if (!opened)
        {
            if (CanRender(epoch)) _scene.SetStatus("The original project route was not opened.", isError: true);
            return;
        }
        // Only the shell's actual acknowledged opening marks this exact project
        // read. The successful route normally detaches this page.
        await original.AwaitAsync(_stateStore.MarkReadAsync(id, DateTimeOffset.UtcNow, CancellationToken.None));
        if (CanRender(epoch)) RequestRefresh(refreshSource: false);
    }

    private async Task ArchiveProjectAsync(Guid id, DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        if (!TryResolveProject(id, epoch, out var item) || !_workspace.ArchiveCommand.CanExecute(item)) return;
        _scene.SetStatus("Archiving project…");
        await original.AwaitAsync(_workspace.ArchiveCommand.ExecuteAsync(item));
        if (CanRender(epoch)) RequestRefresh(refreshSource: false);
    }

    private async Task SetPinnedAsync(Guid id, bool value, DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        if (!TryResolveProject(id, epoch, out _)) return;
        await original.AwaitAsync(_stateStore.SetPinnedAsync(id, value, original.Token));
        if (CanRender(epoch)) RequestRefresh(refreshSource: false);
    }

    private async Task SetReadStateAsync(Guid id, bool markUnread, DesktopOriginalWorkLifetime.Original original, long epoch)
    {
        if (!TryResolveProject(id, epoch, out _)) return;
        if (markUnread)
            await original.AwaitAsync(_stateStore.MarkUnreadAsync(id, original.Token));
        else
            await original.AwaitAsync(_stateStore.MarkReadAsync(id, DateTimeOffset.UtcNow, original.Token));
        if (CanRender(epoch)) RequestRefresh(refreshSource: false);
    }

    private void RequestRefresh(bool refreshSource)
    {
        if (!_mounted || _originalWork.IsRetiring) return;
        _refreshPending = true;
        _refreshSourcePending |= refreshSource;
        if (_refreshing || _actionPending) return;
        _ = _originalWork.RunAsync(RefreshProjectsAsync);
    }

    private async Task RefreshProjectsAsync(DesktopOriginalWorkLifetime.Original original)
    {
        _refreshing = true;
        var epoch = _mountEpoch;
        try
        {
            while (_refreshPending && CanRender(_mountEpoch))
            {
                epoch = _mountEpoch;
                var refreshSource = _refreshSourcePending;
                _refreshPending = _refreshSourcePending = false;
                if (refreshSource)
                {
                    _scene.SetStatus("Refreshing projects…");
                    await original.AwaitAsync(_workspace.RefreshCommand.ExecuteAsync());
                }
                var states = await original.AwaitAsync(_stateStore.GetAllAsync(original.Token));
                if (!CanRender(epoch)) continue;
                var items = new List<ProjectsHavenItem>();
                var exact = new Dictionary<Guid, WorkspaceHomeCardViewModel>();
                foreach (var card in _workspace.Items)
                {
                    original.Token.ThrowIfCancellationRequested();
                    var definition = card.Definition;
                    if (definition.Mode != HavenMode.Studio)
                        throw new InvalidOperationException("Projects returned an unrelated workspace scope.");
                    if (definition.IsArchived) continue;
                    if (definition.Id == Guid.Empty || !exact.TryAdd(definition.Id, card))
                        throw new InvalidOperationException("Projects returned a missing or ambiguous canonical project identity.");
                    var uiState = states.GetValueOrDefault(definition.Id) ?? ProjectUiState.Empty;
                    items.Add(new ProjectsHavenItem(definition.Id, card.Name, card.Path,
                        card.LastTask, card.Branch, card.WorkState, card.BuildState, card.RecommendedAction,
                        definition.UpdatedAt, uiState.IsPinned, uiState.IsUnread(definition.UpdatedAt)));
                }
                // Publish the same issued rows and their typed identities together.
                if (!CanRender(epoch)) continue;
                _sources.Clear();
                foreach (var (id, card) in exact) _sources.Add(id, card);
                _scene.SetItems(items);
                if (CanRender(epoch)) _scene.SetStatus(_workspace.Status);
            }
        }
        catch (OperationCanceledException) when (_originalWork.IsRetiring) { }
        catch (Exception error)
        {
            original.Retain(error);
            if (CanRender(epoch)) _scene.SetStatus($"Projects could not be refreshed: {error.Message}", isError: true);
        }
        finally { _refreshing = false; }
    }

    public void RequestRetirement() => _originalWork.RequestRetirement();
    public void DemandExternalOriginalRetirementJoin()
    {
        _originalWork.DemandExternalClose();
        _workspace.RefreshCommand.DemandExternalOriginalRetirementJoin();
        _workspace.CreateBlankCommand.DemandExternalOriginalRetirementJoin();
        _workspace.OpenCommand.DemandExternalOriginalRetirementJoin();
        _workspace.ArchiveCommand.DemandExternalOriginalRetirementJoin();
    }
    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        return _originalWork.CloseAndDrainAsync();
    }
    public void Dispose() => RequestRetirement();

    private Task StopOriginalsAsync()
    {
        WithdrawProjection();
        AttachedToVisualTree -= OnAttached;
        DetachedFromVisualTree -= OnDetached;
        _scene.RefreshRequested -= OnRefreshRequested;
        _scene.CreateRequested -= OnCreateRequested;
        _scene.ConnectRequested -= OnConnectRequested;
        _scene.OpenRequested -= OnOpenRequested;
        _scene.PinRequested -= OnPinRequested;
        _scene.ReadStateRequested -= OnReadStateRequested;
        _scene.ArchiveRequested -= OnArchiveRequested;
        return Task.CompletedTask;
    }

    private async Task CleanupOriginalsAsync()
    {
        // Initial read and every admitted mutation are retained through the
        // page original. Join the exact command owners before releasing visuals.
        var commands = new IDesktopOriginalRetirementParticipant[] {
            _workspace.RefreshCommand, _workspace.CreateBlankCommand,
            _workspace.OpenCommand, _workspace.ArchiveCommand };
        foreach (var command in commands) command.RequestRetirement();
        await Task.WhenAll(commands.Select(command => command.CloseAndDrainAsync()));
        _sources.Clear();
        _sceneHost.Root = null;
        _scene.Dispose();
    }
}
