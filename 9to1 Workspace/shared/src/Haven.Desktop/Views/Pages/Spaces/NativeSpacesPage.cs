using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views.Pages.Spaces;

/// <summary>Platform host for the Haven-native Spaces picker and editor.</summary>
public sealed class NativeSpacesPage : UserControl, IActivatablePage, IDisposable, IAsyncDisposable,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private readonly SpaceRegistry _registry;
    private readonly IConversationRepository? _conversations;
    private readonly Func<Conversation, Task>? _openConversation;
    private readonly Func<SpaceDefinition, Task>? _launchSpace;
    private readonly Func<SpaceDefinition, Task>? _manageLayout;
    private readonly SpaceGeneratedSurfaceRenderer? _generatedSurfaceRenderer;
    private readonly SpaceEditPlanner? _editPlanner;
    private readonly SpacesHavenScene _scene;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly List<SpaceGeneratedSurfaceMount> _previewMounts = [];
    private readonly object _previewGate = new();
    [ThreadStatic] private static List<NativeSpacesPage>? _physicalSources;
    private long _generation;
    private long _refreshEpoch;
    private volatile bool _active = true;
    private Task? _latestAction;
    private SpaceGeneratedSurfaceMount? _generatedSurfaceMount;
    private CancellationTokenSource? _refreshCancellation;
    private IReadOnlyList<SpaceDefinition> _spaces = [];
    private Guid? _selectedId;

    public NativeSpacesPage(
        SpaceRegistry registry,
        Func<SpaceDefinition, Task>? launchSpace = null,
        Func<SpaceDefinition, Task>? manageLayout = null,
        IConversationRepository? conversations = null,
        Func<Conversation, Task>? openConversation = null)
        : this(registry, null, null, launchSpace, null, manageLayout, conversations, openConversation)
    {
    }

    internal NativeSpacesPage(
        SpaceRegistry registry,
        SpaceGeneratedSurfaceRenderer? generatedSurfaceRenderer,
        SpaceEditPlanner? editPlanner,
        Func<SpaceDefinition, Task>? launchSpace = null,
        Func<Guid, Task>? deleteSpace = null,
        Func<SpaceDefinition, Task>? manageLayout = null,
        IConversationRepository? conversations = null,
        Func<Conversation, Task>? openConversation = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _conversations = conversations;
        _openConversation = openConversation;
        _generatedSurfaceRenderer = generatedSurfaceRenderer;
        _editPlanner = editPlanner;
        _launchSpace = launchSpace;
        // The retained legacy constructor parameter is not an admitted durable
        // deletion owner. It accepted only a Guid and could detach rows before
        // the canonical registry/actor/store had admitted the exact revision.
        // No production guarded conversation-membership writer is composed yet;
        // do not invoke such a callback or substitute the raw repository fallback.
        _ = deleteSpace;
        _manageLayout = manageLayout;
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _scene = new SpacesHavenScene(OwnOriginalSceneCallback, DemandOriginalSceneWrite);
        OwnOriginalSceneCallback(() =>
        {
            _scene.SetLaunchAvailable(_launchSpace is not null);
            _scene.SetLayoutEditorAvailable(_manageLayout is not null);
            _scene.SetEditWithHavenAvailable(_editPlanner is not null);
        });
        Scene = new HavenSceneControl { Root = _scene.Root };
        AutomationProperties.SetAutomationId(this, "HavenNativeSpacesPage");
        AutomationProperties.SetName(this, "9to1 Spaces");
        AutomationProperties.SetAutomationId(Scene, "HavenNativeSpacesScene");
        AutomationProperties.SetName(Scene, "Spaces picker and editor");
        Content = Scene;
        SizeChanged += OnSizeChanged;

        _scene.CreateRequested += OnCreateRequested;
        _scene.ArchivedVisibilityChanged += OnArchivedVisibilityChanged;
        _scene.SpaceSelected += OnSpaceSelected;
        _scene.ConversationSelected += OnConversationSelected;
        _scene.NewConversationRequested += OnNewConversationRequested;
        _scene.SaveRequested += OnSaveRequested;
        _scene.LaunchRequested += OnLaunchRequested;
        _scene.ForkRequested += OnForkRequested;
        _scene.ArchiveRequested += OnArchiveRequested;
        _scene.AddFileRequested += OnAddFileRequested;
        _scene.RemoveFileRequested += OnRemoveFileRequested;
        _scene.ManageLayoutRequested += OnManageLayoutRequested;
        _scene.EditWithHavenRequested += OnEditWithHavenRequested;
    }

    public HavenSceneControl Scene { get; }

    internal SpacesHavenScene OriginalScene => _scene;
    internal Task? LatestOriginalAction => _latestAction;

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        _work.DemandAdmission();
        _active = true;
        Interlocked.Increment(ref _generation);
        return RunActionAsync(() => RefreshAsync(cancellationToken), "refresh Spaces");
    }

    public void Deactivate()
    {
        _active = false;
        Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _refreshCancellation, null)?.Cancel();
    }

    internal Task RefreshNowAsync(CancellationToken cancellationToken = default) =>
        RunActionAsync(() => RefreshAsync(cancellationToken), "refresh Spaces");

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_work.IsRetiring || !_active) return;
        OwnOriginalSceneCallback(() => _scene.SetCompactLayout(e.NewSize.Width > 0 && e.NewSize.Width < 760d));
    }

    private async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPublish()) return;
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Spaces refresh.");
        var refresh = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
        var previous = Interlocked.Exchange(ref _refreshCancellation, refresh);
        previous?.Cancel();
        var token = refresh.Token;
        var epoch = Interlocked.Increment(ref _refreshEpoch);
        bool IsCurrentRefresh() => !token.IsCancellationRequested && Volatile.Read(ref _refreshEpoch) == epoch;
        try
        {
            var spaces = await ObserveAsync(() => _registry.GetAllAsync(_scene.IncludeArchived, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await PublishAsync(() => { if (IsCurrentRefresh()) ApplySpaces(spaces); });
            await RefreshConversationsAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The original owner retains an actual canceled read; cancellation is not drain proof.
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            original.Retain(exception);
            await PublishAsync(() => { if (IsCurrentRefresh()) _scene.SetStatus($"Spaces could not refresh: {exception.Message}"); });
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _refreshCancellation, null, refresh), refresh)) refresh.Dispose();
            else refresh.Dispose();
        }
    }

    private async Task RefreshConversationsAsync(CancellationToken cancellationToken = default)
    {
        SpaceNavigationRequest? request = null;
        long rowsEpoch = 0;
        await PublishAsync(() =>
        {
            request = _scene.CaptureNavigation();
            rowsEpoch = _scene.BeginConversationRefresh();
        });
        if (request is null || cancellationToken.IsCancellationRequested) return;
        var selected = request;
        if (_conversations is null)
        {
            await PublishAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested && _scene.IsConversationRefreshCurrent(selected, rowsEpoch))
                    _scene.SetConversations([]);
            });
            return;
        }

        var conversations = await ObserveAsync(() => _conversations.GetBySpaceAsync(selected.SpaceId, 500, cancellationToken)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await PublishAsync(() =>
        {
            if (!cancellationToken.IsCancellationRequested && _scene.IsConversationRefreshCurrent(selected, rowsEpoch))
                _scene.SetConversations(conversations);
        });
    }
    private void ApplySpaces(IReadOnlyList<SpaceDefinition> spaces)
    {
        _spaces = spaces;
        if (_selectedId is not { } selected || spaces.All(space => space.Id != selected))
            _selectedId = spaces.FirstOrDefault(space => !space.IsArchived)?.Id ?? spaces.FirstOrDefault()?.Id;
        _scene.SetSpaces(spaces, _selectedId);
        var current = CurrentSpace();
        _scene.SetSpace(current);
        RefreshGeneratedPreview(current);
        _scene.SetStatus(null);
    }

    private async void OnCreateRequested(object? sender, EventArgs e)
    {
        var selected = _selectedId;
        var epoch = _scene.SelectionEpoch;
        await RunMutationAsync(async () =>
        {
            var created = await ObserveAsync(() => _registry.CreateDefaultWithDescriptionAsync(
                "Describe what you want this Space to help with.", CancellationToken.None));
            // The created record has its own durable identity. Redirect only
            // while the original manager selection has not been superseded.
            await PublishAsync(() =>
            {
                if (_selectedId == selected && _scene.SelectionEpoch == epoch) _selectedId = created.Id;
            });
            await RefreshAsync();
        }, "create Space");
    }

    private async void OnArchivedVisibilityChanged(object? sender, bool includeArchived) =>
        await RunActionAsync(() => RefreshAsync(), "refresh Spaces");

    private async void OnSpaceSelected(object? sender, Guid id)
    {
        await RunActionAsync(async () =>
        {
            _selectedId = id;
            _scene.SetSpaces(_spaces, id);
            var current = CurrentSpace();
            _scene.SetSpace(current);
            RefreshGeneratedPreview(current);
            _scene.SetStatus(null);
            await RefreshConversationsAsync();
        }, "refresh Space chats");
    }

    private async void OnConversationSelected(object? sender, SpaceConversationOpenRequest request)
    {
        if (_conversations is null || _openConversation is null) return;
        await RunMutationAsync(async () =>
        {
            if (!await IsObservedConversationAsync(request) ||
                await ReadObservedNavigationAsync(request.Space) is null) return;
            // Read only the existing exact scoped catalogue, never look up an
            // arbitrary or moved GUID in the global conversation repository.
            var scoped = await ObserveAsync(() => _conversations.GetBySpaceAsync(request.Space.SpaceId, 500, CancellationToken.None));
            var conversation = scoped.SingleOrDefault(row => row.Id == request.Row.Id);
            if (conversation is null || conversation != request.Row || conversation.SpaceId != request.Space.SpaceId ||
                conversation.IsTemporary || conversation.IsArchived)
            {
                await PublishAsync(() =>
                {
                    if (_scene.IsConversationCurrent(request)) _scene.SetStatus("This chat changed. Refresh Spaces before opening it.");
                });
                return;
            }
            if (await ReadObservedNavigationAsync(request.Space) is null) return;
            await DispatchObservedNavigationAsync(request.Space, () => _openConversation(conversation), request);
        }, "open Space chat");
    }

    private async void OnNewConversationRequested(object? sender, SpaceNavigationRequest request)
    {
        if (_launchSpace is null) return;
        await RunMutationAsync(async () =>
        {
            var space = await ReadObservedNavigationAsync(request, requireActive: true);
            if (space is null) return;
            if (await DispatchObservedNavigationAsync(request, () => _launchSpace(space)))
                await RefreshConversationsAsync();
        }, "start Space chat");
    }

    private async void OnSaveRequested(object? sender, SpaceEditorDraft draft)
    {
        var current = CurrentSpace();
        if (current is null) return;
        if (draft.GeneratedSurface is { } generated)
        {
            try { _ = SpaceGeneratedSurfaceRenderer.ParseInputs(generated.InputsJson); }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                _scene.SetStatus($"Generated surface inputs are invalid: {exception.Message}");
                return;
            }
        }

        await RunMutationAsync(async () =>
        {
            var updated = current with
            {
                Name = draft.Name,
                Description = draft.Description,
                ModelName = draft.ModelName,
                Instructions = draft.Instructions,
                ThinkingMode = draft.ThinkingMode,
                ExamplePairs = draft.ExamplePairs,
                GeneratedSurface = draft.GeneratedSurface
            };
            await ObserveAsync(() => _registry.UpdateAsync(updated, CancellationToken.None));
            await RefreshAsync();
            await PublishAsync(() => _scene.SetStatus("Space saved."));
        }, "save Space");
    }

    private async void OnLaunchRequested(object? sender, SpaceNavigationRequest request)
    {
        if (_launchSpace is null) return;
        await RunActionAsync(async () =>
        {
            var space = await ReadObservedNavigationAsync(request, requireActive: true);
            if (space is not null) await DispatchObservedNavigationAsync(request, () => _launchSpace(space));
        }, "open Space");
    }

    private async void OnForkRequested(object? sender, Guid id)
    {
        var current = CurrentSpace();
        if (current is null || current.Id != id) return;
        var epoch = _scene.SelectionEpoch;
        await RunMutationAsync(async () =>
        {
            if (!await IsObservedSelectionAsync(current.Id, current.Revision, epoch)) return;
            var fork = await ObserveAsync(() => _registry.ForkObservedAsync(id, current.Revision,
                cancellationToken: CancellationToken.None));
            await PublishAsync(() =>
            {
                if (_selectedId == id && _scene.SelectionEpoch == epoch) _selectedId = fork.Id;
            });
            await RefreshAsync();
            await PublishAsync(() =>
            {
                if (_selectedId == fork.Id) _scene.SetStatus($"Forked as {fork.Name}.");
            });
        }, "fork Space");
    }

    private async void OnArchiveRequested(object? sender, Guid id)
    {
        var current = CurrentSpace();
        if (current is null || current.Id != id) return;
        var epoch = _scene.SelectionEpoch;
        await RunMutationAsync(async () =>
        {
            if (!await IsObservedSelectionAsync(current.Id, current.Revision, epoch)) return;
            if (current.IsArchived)
                await ObserveAsync(() => _registry.RestoreAsync(id, current.Revision, CancellationToken.None));
            else
                await ObserveAsync(() => _registry.SetArchivedAsync(id, true, current.Revision, CancellationToken.None));
            await PublishAsync(() =>
            {
                if (!current.IsArchived && !_scene.IncludeArchived && _selectedId == id && _scene.SelectionEpoch == epoch)
                    _selectedId = null;
            });
            await RefreshAsync();
        }, current.IsArchived ? "restore Space" : "archive Space");
    }

    private async void OnAddFileRequested(object? sender, SpaceFilePermission permission)
        => await RunActionAsync(() => AddFilesAsync(permission), "choose Space files");

    private async Task AddFilesAsync(SpaceFilePermission permission)
    {
        var current = CurrentSpace();
        if (current is null) return;
        var epoch = _scene.SelectionEpoch;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            _scene.SetStatus("The platform file picker is unavailable.");
            return;
        }

        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await ObserveAsync(() => storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Add files to {current.Name}",
                AllowMultiple = true
            }));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _work.Executing!.Retain(exception);
            await PublishAsync(() => _scene.SetStatus($"Could not open the file picker: {exception.Message}"));
            return;
        }
        if (files.Count == 0) return;
        var paths = files.Select(file => file.TryGetLocalPath()).ToArray();
        if (paths.Any(string.IsNullOrWhiteSpace))
        {
            await PublishAsync(() => _scene.SetStatus("Some selected items are not local file references. Nothing was added."));
            return;
        }
        var localPaths = paths.Select(path => path!).ToArray();

        await RunMutationAsync(async () =>
        {
            if (!await IsObservedSelectionAsync(current.Id, current.Revision, epoch))
            {
                await PublishAsync(() => _scene.SetStatus("The Space selection changed while the picker was open. Nothing was added."));
                return;
            }
            // One actual registry CAS for the complete explicitly selected
            // batch; do not partially attach paths or expand their permission.
            var saved = await ObserveAsync(() => _registry.AddFilesAsync(current.Id, localPaths, permission,
                current.Revision, CancellationToken.None));
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var addedPaths = localPaths.Select(path => Path.GetFullPath(path)).ToHashSet(comparer);
            var count = saved.Files.Count(file => addedPaths.Contains(file.Path) && file.Permission == permission);
            await RefreshAsync();
            await PublishAsync(() =>
            {
                if (_selectedId == current.Id)
                    _scene.SetStatus($"Added {count} file reference{(count == 1 ? string.Empty : "s")} as {(permission == SpaceFilePermission.ReadWrite ? "read & write" : "read-only")}.");
            });
        }, "add files");
    }

    private async void OnRemoveFileRequested(object? sender, SpaceFileRemovalRequest request)
    {
        var current = CurrentSpace();
        if (current is null || current.Id != request.SpaceId || current.Revision != request.Revision ||
            _scene.SelectionEpoch != request.SelectionEpoch)
            return;
        await RunMutationAsync(async () =>
        {
            if (!await IsObservedSelectionAsync(request.SpaceId, request.Revision, request.SelectionEpoch)) return;
            await ObserveAsync(() => _registry.RemoveFileAsync(request.SpaceId, request.Path,
                request.Revision, CancellationToken.None));
            await RefreshAsync();
        }, "remove file");
    }

    private async Task<bool> IsObservedSelectionAsync(Guid id, long revision, long epoch)
    {
        bool current = false;
        await PublishAsync(() => current = _scene.SelectionEpoch == epoch && _selectedId == id &&
            CurrentSpace()?.Revision == revision);
        return current;
    }

    private async void OnEditWithHavenRequested(object? sender, string instruction)
        => await RunMutationAsync(() => PlanEditAsync(instruction), "plan Space changes");

    private async Task PlanEditAsync(string instruction)
    {
        var current = CurrentSpace();
        if (_editPlanner is null || current is null) return;
        var draftRevision = _scene.DraftRevision;
        var selectionEpoch = _scene.SelectionEpoch;
        var pageGeneration = Volatile.Read(ref _generation);
        var original = _work.Executing!;
        bool IsCurrentDraft() => _selectedId == current.Id && _scene.DraftRevision == draftRevision;
        await PublishAsync(() => _scene.SetStatus("Planning safe Space changes…"));
        try
        {
            var result = await ObserveAsync(() => _editPlanner.PlanAsync(instruction, current, CancellationToken.None));
            if (!result.Succeeded || result.Patch is null)
            {
                await PublishAsync(() => { if (IsCurrentDraft()) _scene.SetStatus(result.Message); });
                return;
            }
            await PublishAsync(() =>
            {
                if (!IsCurrentDraft()) return;
                // Applying a patch raises synchronous invalidation callbacks. A callback
                // may replace the selected draft between setters; every following Write
                // must still belong to this same target, even for an A→B→A replacement.
                original.BindPublicationGuard(() => _active && Volatile.Read(ref _generation) == pageGeneration
                    && _selectedId == current.Id && _scene.SelectionEpoch == selectionEpoch);
                _scene.ApplyEditPatch(result.Patch);
            });
        }
        catch (OperationCanceledException error)
        {
            _work.Executing!.Retain(error);
            await PublishAsync(() => { if (IsCurrentDraft()) _scene.SetStatus("Space edit cancelled."); });
        }
    }

    private async void OnManageLayoutRequested(object? sender, SpaceNavigationRequest request)
    {
        if (_manageLayout is null) return;
        await RunActionAsync(async () =>
        {
            var space = await ReadObservedNavigationAsync(request);
            if (space is not null) await DispatchObservedNavigationAsync(request, () => _manageLayout(space));
        }, "open layout editor");
    }

    private async Task<bool> IsObservedConversationAsync(SpaceConversationOpenRequest request)
    {
        bool admitted = false;
        await PublishAsync(() => admitted = _scene.IsConversationCurrent(request));
        return admitted;
    }

    private async Task<SpaceDefinition?> ReadObservedNavigationAsync(SpaceNavigationRequest request, bool requireActive = false)
    {
        if (!await IsObservedSelectionAsync(request.SpaceId, request.Revision, request.SelectionEpoch)) return null;
        var observed = await ObserveAsync(() => _registry.ReadExistingAsync(request.SpaceId, CancellationToken.None));
        if (observed is null || observed.Revision != request.Revision || requireActive && observed.IsArchived)
        {
            await PublishAsync(() =>
            {
                if (_scene.IsNavigationCurrent(request))
                    _scene.SetStatus(observed?.IsArchived == true && requireActive
                        ? "Restore this Space before launching it." : "This Space changed. Refresh Spaces before opening it.");
            });
            return null;
        }
        return await IsObservedSelectionAsync(request.SpaceId, request.Revision, request.SelectionEpoch) ? observed : null;
    }

    // Dispatch exactly the admitted destination at the real UI publication boundary.
    // The preexisting host still owns its own activation, tab and policy checks;
    // this ensures a delayed manager event cannot substitute a different target.
    private async Task<bool> DispatchObservedNavigationAsync(SpaceNavigationRequest request, Func<Task> destination,
        SpaceConversationOpenRequest? conversation = null)
    {
        Task? actual = null;
        await PublishAsync(() =>
        {
            if (_scene.IsNavigationCurrent(request) && _selectedId == request.SpaceId &&
                (conversation is null || _scene.IsConversationCurrent(conversation)))
                actual = ObserveAsync(destination);
        });
        if (actual is null) return false;
        await actual.ConfigureAwait(false);
        return true;
    }

    private void RefreshGeneratedPreview(SpaceDefinition? space)
    {
        _scene.SetGeneratedPreview(null, null);
        _generatedSurfaceMount?.RequestRetirement();
        _generatedSurfaceMount = null;

        if (space?.GeneratedSurface is null) return;
        if (_generatedSurfaceRenderer is null)
        {
            _scene.SetGeneratedPreview(null, "Live preview will appear when Spaces is connected to 9to1's trusted GenUI runtime.");
            return;
        }

        try
        {
            lock (_previewGate)
            {
                _previewMounts.RemoveAll(mount => mount.OriginalClose?.IsCompletedSuccessfully == true);
                if (_previewMounts.Count >= 128)
                    throw new InvalidOperationException("Unresolved Space previews require page retirement before another preview is acquired.");
            }
            _generatedSurfaceMount = InvokePhysicalSource(() => _generatedSurfaceRenderer.Render(space));
            lock (_previewGate) _previewMounts.Add(_generatedSurfaceMount); // Retain before publishing/replacing the preview.
            if (_work.IsRetiring) _generatedSurfaceMount.RequestRetirement();
            else _scene.SetGeneratedPreview(_generatedSurfaceMount.Root, $"Live {space.GeneratedSurface.TemplateKey} surface");
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (exception is SpaceGeneratedSurfaceRenderException failed)
                lock (_previewGate) _previewMounts.Add(failed.ActualMount);
            _work.Executing?.Retain(exception);
            if (CanPublish()) _scene.SetGeneratedPreview(null, $"Generated surface could not render: {exception.Message}");
        }
    }

    private SpaceDefinition? CurrentSpace() => _selectedId is { } id ? _spaces.FirstOrDefault(space => space.Id == id) : null;

    private Task RunMutationAsync(Func<Task> operation, string action) => RunOwnedAsync(operation, action, true);

    private Task RunActionAsync(Func<Task> operation, string action) => RunOwnedAsync(operation, action, false);

    private Task RunOwnedAsync(Func<Task> operation, string action, bool mutation)
    {
        var generation = Volatile.Read(ref _generation);
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => _active && Volatile.Read(ref _generation) == generation);
            try
            {
                original.DemandPublication();
                if (mutation) await PublishAsync(() => _scene.SetBusy(true));
                await ObserveAsync(operation);
            }
            catch (Exception error)
            {
                original.Retain(error); // Includes handled errors and faulted OCE payloads.
                if (original.IsPublicationCurrent)
                    await PublishAsync(() => _scene.SetStatus($"Could not {action}: {error.Message}"));
            }
            finally
            {
                if (mutation && original.IsPublicationCurrent)
                    await PublishAsync(() => _scene.SetBusy(false));
            }
        }, actual => _latestAction = actual);
    }

    private bool CanPublish() => _active && !_work.IsRetiring && (_work.Executing?.IsPublicationCurrent ?? true);

    private void DemandOriginalSceneWrite()
    {
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Spaces scene write.");
        original.DemandPublication();
    }

    private void OwnOriginalSceneCallback(Action callback)
    {
        if (!CanPublish()) return;
        var generation = Volatile.Read(ref _generation);
        InvokePhysicalSource(() =>
        {
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => _active && Volatile.Read(ref _generation) == generation);
                original.DemandPublication();
                callback();
            });
            return true;
        });
    }

    private Task PublishAsync(Action callback)
    {
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Spaces publication.");
        var actual = InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            InvokePhysicalSource(() =>
            {
                original.RunAcceptedPublicationCallback(callback);
                return true;
            })).GetTask());
        return original.AwaitAsync(actual);
    }

    private Task ObserveAsync(Func<Task> source)
    {
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Spaces action.");
        original.DemandPublication();
        return original.AwaitAsync(InvokePhysicalSource(source));
    }

    private Task<T> ObserveAsync<T>(Func<Task<T>> source)
    {
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Spaces source.");
        original.DemandPublication();
        return original.AwaitAsync(InvokePhysicalSource(source));
    }

    private T InvokePhysicalSource<T>(Func<T> source)
    {
        var stack = _physicalSources ??= [];
        stack.Add(this);
        try { return source(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or JsonException;

    public void DemandExternalOriginalRetirementJoin()
    {
        if (_physicalSources?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An original Spaces source callback cannot join its own page retirement.");
        _work.DemandExternalClose();
        foreach (var mount in CapturePreviewMounts()) mount.DemandExternalOriginalRetirementJoin();
    }

    public void RequestRetirement() => _work.RequestRetirement();
    public Task CloseAndDrainAsync() { DemandExternalOriginalRetirementJoin(); return _work.CloseAndDrainAsync(); }

    private Task StopOriginalPresentationAsync()
    {
        _active = false;
        Interlocked.Increment(ref _generation);
        SizeChanged -= OnSizeChanged;
        Interlocked.Exchange(ref _refreshCancellation, null)?.Cancel();
        _scene.CreateRequested -= OnCreateRequested;
        _scene.ArchivedVisibilityChanged -= OnArchivedVisibilityChanged;
        _scene.SpaceSelected -= OnSpaceSelected;
        _scene.ConversationSelected -= OnConversationSelected;
        _scene.NewConversationRequested -= OnNewConversationRequested;
        _scene.SaveRequested -= OnSaveRequested;
        _scene.LaunchRequested -= OnLaunchRequested;
        _scene.ForkRequested -= OnForkRequested;
        _scene.ArchiveRequested -= OnArchiveRequested;
        _scene.AddFileRequested -= OnAddFileRequested;
        _scene.RemoveFileRequested -= OnRemoveFileRequested;
        _scene.ManageLayoutRequested -= OnManageLayoutRequested;
        _scene.EditWithHavenRequested -= OnEditWithHavenRequested;
        var failures = new List<Exception>();
        foreach (var mount in CapturePreviewMounts())
            try { mount.RequestRetirement(); } catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException("Original Space preview retirement failed.", failures);
        return Task.CompletedTask;
    }

    private async Task DetachOriginalPresentationAsync()
    {
        var failures = new List<Exception>();
        foreach (var mount in CapturePreviewMounts())
            try
            {
                mount.RequestRetirement();
                var actualClose = mount.OriginalClose ?? throw new InvalidOperationException("No actual Space preview close was acquired.");
                await actualClose.ConfigureAwait(false);
            }
            catch (Exception error) { failures.Add(error); }
        // Failed child retirement retains its physical tree and the exact mount custody.
        // Detaching the parent here would discard the unresolved child's presentation.
        if (failures.Count != 0) throw new AggregateException("Original Space preview cleanup failed; the scene remains retained.", failures);
        var actual = InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() => _work.RunCloseCallback(() =>
        {
            if (ReferenceEquals(Scene.Root, _scene.Root)) Scene.Root = null;
            _scene.Dispose();
            if (ReferenceEquals(Content, Scene)) Content = null;
            _generatedSurfaceMount = null;
            lock (_previewGate) _previewMounts.Clear();
        })).GetTask());
        try { await actual.ConfigureAwait(false); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException("Original Space preview/scene cleanup failed.", failures);
    }

    public void Dispose() => RequestRetirement();
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());

    private SpaceGeneratedSurfaceMount[] CapturePreviewMounts()
    { lock (_previewGate) return _previewMounts.ToArray(); }
}
