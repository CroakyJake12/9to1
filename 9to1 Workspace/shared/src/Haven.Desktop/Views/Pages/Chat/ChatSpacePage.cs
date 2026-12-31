using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Native CUI host for Team and Swarm in Spaces. The ordinary Single Model
/// route uses <see cref="NewChatPage"/> and shares the reading preference.
///
/// The page owns one <see cref="ChatSpaceController"/>, one <see cref="ChatSpaceCuiBindings"/>
/// and one <see cref="CuiSceneHost"/>. It follows the same lifetime patterns as
/// <c>SpaceTaskWidgetPage</c>: an <see cref="IActivatablePage"/> activation, an original-work
/// lifetime, and explicit external retirement.
/// </summary>
public sealed partial class ChatSpacePage : UserControl, IActivatablePage,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard,
    INotifyPropertyChanged, IDisposable, IAsyncDisposable
{
    private readonly ChatSpaceController _controller;
    private readonly Func<Guid, CancellationToken, Task<CollaborativeConversation?>>? _collaborativeRoster;
    private readonly Func<CancellationToken, Task<HavenOS.Apps.Assistants.Contracts.AssistantCatalogueObservation>>? _catalogueReader;
    private readonly AssistantTeamsPanel? _teamEditor;
    private readonly ICuiSceneReadiness _readiness;
    private readonly CuiSceneHost _host;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly ChatSpaceCuiBindings _bindings;
    private readonly ChatComposerCuiView _composerView;
    private readonly ChatPermissionCardCuiView _permissionCard;
    private readonly ChatTranscriptCuiView _transcriptView;
    private readonly IPlatformShellService? _clipboard;
    private Task? _permissionClose;
    private Task? _transcriptClose;
    private readonly object _gate = new();
    [ThreadStatic] private static List<ChatSpacePage>? _sourceCallbacks;
    private bool _active;
    private bool _initialized;
    private long _generation;
    private Task? _hostClose;
    private Task? _composerClose;
    // The hosted route retains this exact scene, including the already styled
    // composer and roster mounts. A second Show would try to name those controls again.
    private Task<CuiSceneAvailability>? _hostedOriginalShow;

    public ChatSpacePage(IChatSpaceBackend backend, ICuiSceneReadiness readiness, Guid? conversationId = null, IPlatformShellService? clipboard = null,
        Func<MessageRole, (bool Visible, string? Source)>? avatarResolver = null,
        Func<Guid, CancellationToken, Task<CollaborativeConversation?>>? collaborativeRoster = null,
        AssistantTeamsPanel? teamEditor = null,
        RemediationCoordinator? remediations = null,
        Func<CancellationToken, Task<HavenOS.Apps.Assistants.Contracts.AssistantCatalogueObservation>>? catalogueReader = null)
    {
        _collaborativeRoster = collaborativeRoster;
        _catalogueReader = catalogueReader;
        _clipboard = clipboard is null or Haven.Infrastructure.PlatformShellService
            ? new AvaloniaTopLevelClipboardService(this, clipboard)
            : clipboard;
        _teamEditor = teamEditor;
        _teamEditor?.SetConversationId(conversationId);
        _controller = new ChatSpaceController(backend ?? throw new ArgumentNullException(nameof(backend)), _clipboard, avatarResolver, remediations)
            { QuestionSurface = new TeamQuestionSurface(this) };
        _teamEditor?.BindCoordination(_controller.ReadCoordinationAsync, _controller.SaveCoordinationAsync);
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _bindings = new ChatSpaceCuiBindings(
            () => _controller.State,
            DispatchAsync,
            (expected, actual) => ReferenceEquals(expected, actual),
            () => _controller.CanStopActiveResponse);
        _controller.StateChanged += OnControllerStateChanged;
        // This page is the scene's binding context, so the CUI reconciler subscribes to THIS
        // event. Forwarding the projection's own notification is what makes a republished
        // transcript, composer or recent-chat row actually re-render; without it the scene
        // loads once and never updates.
        _bindings.PropertyChanged += OnBindingsPropertyChanged;
        Document = ChatSpaceCuiDocument.Load();
        // The shared canonical composer is mounted into the authored `composer-mount` slot below.
        ChatComposerCuiView? composerView = null;
        composerView = new ChatComposerCuiView(new ChatSpaceComposerSource(
            () => _controller.State, DispatchAsync, () => composerView!.Input,
            () => _controller.CanStopActiveResponse, DeliveryRefusal, _bindings.ExplainSendRefusal,
            () => (_mode, _coordination?.Roster?.TeamId, _coordination?.Roster?.Revision, _draftDirty)));
        _bindings.BindDeliveryGate(DeliveryRefusal);
        _composerView = composerView;
        if (composerView.Source is ChatSpaceComposerSource source)
        {
            source.SteeringTarget = WaitingParticipant;
            source.Destination = ComposerDestination;
            source.OfferSteering = SteerWaitingParticipant;
        }
        _composerView.BindFileDrop(files => DispatchAsync("chat.attach", new DroppedFiles(files)));
        _permissionCard = new(new ChatPermissionCardBindings(CurrentTeamPermission, ResolveTeamPermissionAsync),
            new ChatQuestionCardBindings(CurrentTeamQuestion, ResolveTeamQuestionAsync), theme: null);
        _transcriptView = new ChatTranscriptCuiView(DispatchTranscriptActionAsync);
        _transcriptView.SetContentMaxWidth(_readingWidth);
        _transcriptView.SetReadingInset(0d);
        _transcriptView.CodeActionRequested += OnTranscriptCodeActionRequested;
        var controlRegistry = new CuiControlRegistry();
        NineToOne.Web.BrowserCanonicalIcons.Register(controlRegistry);
        controlRegistry.BindAuthoredControl("transcript-mount", _ => _transcriptView);
        var composerDock = _permissionCard.DockAbove(_composerView);
        controlRegistry.BindAuthoredControl("composer-mount", _ => composerDock);
        if (_teamEditor is not null)
            controlRegistry.BindAuthoredControl("team-editor-mount", _ =>
            {
                if (_teamEditor.Parent is Decorator decorator) decorator.Child = null;
                else if (_teamEditor.Parent is ContentControl content) content.Content = null;
                else if (_teamEditor.Parent is Panel panel) panel.Children.Remove(_teamEditor);
                return _teamEditor;
            });
        InitializeModeExtensions();
        _host = new CuiSceneHost(controlRegistry);
        AutomationProperties.SetAutomationId(this, "ChatSpacePage");
        AutomationProperties.SetName(this, "Chat Space (CUI)");
        SizeChanged += (_, _) =>
        {
            _bindings.UpdateViewportWidth(Bounds.Width);
            UpdateModeHeaderWidth(Bounds.Width);
            _transcriptView.SetCompactActions(Bounds.Width > 0 && Bounds.Width / Math.Max(0.5, _transcriptView.InterfaceScale) <= 640);
        };
        Content = _host;
        InitialConversationId = conversationId;
    }

    public Guid? InitialConversationId { get; }
    public CuiDocument Document { get; }
    public ChatSpaceController Controller => _controller;
    internal bool DisplaysToolBranch(Guid conversation, Guid branch)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
            if (!_active || _work.IsRetiring || branch == Guid.Empty) return false;
        return _controller.State is { IsSafetyLocked: false, IsLoading: false, Conversation: { } displayed } &&
            displayed.Id == conversation && displayed.CurrentBranchId == branch;
    }
    internal CuiSceneHost OriginalHost => _host;
    public new event PropertyChangedEventHandler? PropertyChanged;

    // Standalone hosts keep their authored width. Only the admitted Spaces
    // route can supply the same profile preference as ordinary Chat.
    private double _readingWidth = 820d;
    private sealed record ReadingColumn(HavenLayoutPreferences<ConversationLayout> Layout, Func<bool> IsPublished,
        HavenLayoutPreferences<ChatDiagnostics>? Diagnostics);
    private ReadingColumn? _readingColumn;
    private Action<HavenLayoutPreferences<ConversationLayout>.Snapshot>? _widthChanged;

    private Action<HavenLayoutPreferences<ChatDiagnostics>.Snapshot>? _diagnosticsChanged;

    internal void BindHostedReadingWidth(HavenLayoutPreferences<ConversationLayout> layout, Func<bool> isPublished,
        HavenLayoutPreferences<ChatDiagnostics>? diagnostics = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_hostedNavigation is null || _active || _readingColumn is not null)
                throw new InvalidOperationException("The original Team view must own its reading width.");
            _readingColumn = new(layout, isPublished, diagnostics);
        }
    }

    private void ObserveReadingWidth(long generation)
    {
        if (_readingColumn is not { } column) return;
        void Apply(HavenLayoutPreferences<ConversationLayout>.Snapshot snapshot)
        {
            bool Current() => IsCurrent(generation) && column.IsPublished() &&
                ReferenceEquals(column.Layout.Current, snapshot);
            if (!Current() || _readingWidth == snapshot.Value.ColumnWidth) return;
            _readingWidth = snapshot.Value.ColumnWidth;
            _transcriptView.SetContentMaxWidth(_readingWidth);
            if (Current()) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("ReadingWidth"));
        }

        lock (_gate)
        {
            if (!IsCurrent(generation)) return;
            DetachReadingWidthLocked();
            _widthChanged = Apply;
            column.Layout.Committed += _widthChanged;
            if (column.Diagnostics is { } diagnostics)
            {
                _diagnosticsChanged = snapshot =>
                {
                    if (IsCurrent(generation) && column.IsPublished() && ReferenceEquals(diagnostics.Current, snapshot))
                    {
                        _bindings.ShowComposerDiagnostics(snapshot.Value.Enabled);
                        _transcriptView.ShowDiagnostics(snapshot.Value.Enabled);
                    RefreshTranscript();
                    }
                };
                diagnostics.Committed += _diagnosticsChanged;
            }
        }
        if (column.Layout.Current is { } current) Apply(current);
        if (column.Diagnostics?.Current is { } saved) _diagnosticsChanged?.Invoke(saved);
    }

    private void DetachReadingWidthLocked()
    {
        if (_readingColumn is { } column && _widthChanged is { } changed)
            column.Layout.Committed -= changed;
        _widthChanged = null;
        if (_readingColumn?.Diagnostics is { } diagnostics && _diagnosticsChanged is { } listener)
            diagnostics.Committed -= listener;
        _diagnosticsChanged = null;
    }

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (_gate) { _work.DemandAdmission(); _active = true; generation = ++_generation; }
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
            original.DemandPublication();
            await RefreshOriginalAsync(original, generation, scope.Token).ConfigureAwait(false);
            Task? showJoin = null;
            var dispatcher = Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                var show = InvokeOriginalSource(() => GetOrStartSceneShow(generation, scope.Token));
                showJoin = original.AwaitAsync(show);
            }).GetTask();
            try { await original.AwaitAsync(dispatcher).ConfigureAwait(false); }
            catch (Exception error) { original.Capture(dispatcher, error); }
            if (showJoin is not null)
                try { await original.AwaitAsync(showJoin).ConfigureAwait(false); }
                catch (Exception error) { original.Capture(showJoin, error); }
            else original.Retain(new InvalidOperationException("No Chat Space Show was acquired."));
            original.ThrowRetained();
        });
    }

    private Task<CuiSceneAvailability> GetOrStartSceneShow(long generation, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        var hosted = _hostedNavigation;
        if (hosted is not null && _hostedOriginalShow is { } retained)
        {
            // A failed or unavailable publication is not a retained real workspace.
            if (!retained.IsCompletedSuccessfully || retained.Result.State != CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException("The original Team chat scene was not ready; reopen the tab.");
            return retained;
        }
        Task<CuiSceneAvailability>? exact = null;
        bool PublicationCurrent() => IsCurrent(generation) ||
            hosted is not null && exact is { IsCompletedSuccessfully: true } &&
            exact.Result.State == CuiSceneAvailabilityState.Ready && IsHostedNavigationCurrent(hosted);
        exact = _host.ShowAsync(new("spaces.chat", "Chat Space", "Chat",
            Document, this, this, _readiness) { IsPublicationCurrent = PublicationCurrent }, token);
        if (hosted is not null) _hostedOriginalShow = exact;
        return exact;
    }

    public void Deactivate()
    {
        lock (_gate) { _active = false; _generation++; DetachReadingWidthLocked(); }
        if (_hostedNavigation is not null) _teamEditor?.SetConversationId(null);
        if (Dispatcher.UIThread.CheckAccess())
        {
            _teamDraftTimer.Stop();
            _teamAttachments?.Hide();
            RefreshTeamPermission();
        }
    }

    private async Task RefreshOriginalAsync(DesktopOriginalWorkLifetime.Original original, long generation, CancellationToken token)
    {
        original.DemandPublication();
        bool initialize;
        lock (_gate) initialize = !_initialized;
        if (initialize)
        {
            var init = InvokeOriginalSource(() => _controller.InitializeAsync(InitialConversationId, token));
            await original.AwaitAsync(init).ConfigureAwait(false);
            lock (_gate) _initialized = !_controller.State.IsLoading && _controller.State.Status.Tone != ChatSpaceStatusTone.Error;
        }
        await RefreshTeamChoicesAsync(original, token).ConfigureAwait(false);
        // An empty restored Team has no conversation or branch ID change
        // to trigger the usual roster read. Load its actual Home catalogue
        // before showing Members, even when the host supplied no mode hint.
        if (_catalogueReader is not null && _controller.State.Conversation is null)
            await original.AwaitAsync(InvokeOriginalSource(() => RefreshCatalogueForEmptyChatAsync(token))).ConfigureAwait(false);
        // The shared composer mounts its own scene; join its guarded initialization before the
        // host publishes/restores the conversation so no empty mount or late input race is
        // presented as a ready composer.
        await original.AwaitAsync(_transcriptView.InitializeAsync(token)).ConfigureAwait(false);
        await original.AwaitAsync(_composerView.InitializeAsync(token)).ConfigureAwait(false);
        await original.AwaitAsync(_permissionCard.InitializeAsync(token)).ConfigureAwait(false);
        // A tab reactivation republishes this same controller, including navigation, draft and
        // any response completed while hidden. It does not reopen the construction-time chat.
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            original.DemandPublication();
            ObserveReadingWidth(generation);
            original.DemandPublication();
            SyncModeAndRosterState(_controller.State);
            _bindings.Refresh();
            RefreshTranscript();
            _composerView.RefreshSurface();
            RefreshCurrentNavigation();
            RefreshTeamPermission();
        }).GetTask()).ConfigureAwait(false);
    }

    private void OnControllerStateChanged(ChatSpaceViewState state)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring) return;
            generation = _generation;
        }
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            try
            {
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!IsCurrent(generation)) return;
                    SyncModeAndRosterState(state);
                    _bindings.Refresh();
                    RefreshTranscript();
                    RefreshCurrentNavigation();
                    RefreshTeamPermission();
                    _composerView.RefreshSurface();
                }).GetTask()).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The presentation was replaced or retired between the state change and
                // the dispatcher callback. The next state change republishes; nothing to do.
            }
        });
    }

    private bool IsCurrent(long generation)
    { lock (_gate) return !_work.IsRetiring && _active && _generation == generation; }

    public bool TryGetValue(string path, out object? value)
    {
        if (path == "ReadingWidth") { value = _readingWidth; return true; }
        return _bindings.TryGetValue(path, out value);
    }

    public bool TrySetValue(string path, object? value)
    {
        if (!HostedMutationAvailable()) return false;
        if (path.StartsWith("Instance.", StringComparison.Ordinal))
            return ReferenceEquals(_bindings.Snapshot, _controller.State) && WriteInstanceField(path, value);
        return _bindings.TrySetValue(path, value);
    }

    public bool TryGetItemValue(object item, string path, out object? value) => _bindings.TryGetItemValue(item, path, out value);
    public bool TrySetItemValue(object item, string path, object? value) =>
        item is BulkChoice row && path == "Copies" && value is string count
            ? HostedMutationAvailable() && ReferenceEquals(_bindings.Snapshot, _controller.State) && WriteBulkCopies(row, count)
            : _bindings.TrySetItemValue(item, path, value);

    private string? DeliveryRefusal() => ReviewDelivery(_controller.State, null, out _);

    private string? ReviewDelivery(ChatSpaceViewState state, object? parameter, out DeliveryTargets? targets)
    {
        targets = null;
        if (state.IsLoading || _savingCoordination) return "Wait for the chat to finish opening or saving.";
        if (state.IsSafetyLocked) return "This chat is locked.";
        if (state.Composer.IsEditing) return null;
        if (state.Composer.Tools.Any(tool => !tool.Available))
            return "Review or remove the unavailable tools before sending.";
        if (_mode != ChatConversationMode.SingleModel)
        {
            targets = ResolveCollaborativeTargets(state, parameter);
            if (targets.Refusal is { } reason) return reason;
            if (state.Composer.IsSending) return "Wait for the team to finish before sending again.";
            if (string.IsNullOrWhiteSpace(state.Composer.Draft) && state.Composer.Attachments.Count > 0)
                return "Add a message so the team knows what to do with the attachment.";
        }
        else if (_coordination is { IsSingleModel: false }) return "Wait for Single Model to finish opening.";
        return string.IsNullOrWhiteSpace(state.Composer.SelectedModelName)
            ? "Choose an available model before sending." : null;
    }

    public bool? IsActionAvailable(string command)
    {
        return HostedMutationAvailable() && _bindings.IsActionAvailable(command) == true;
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        long generation;
        lock (_gate) generation = _generation;
        if (IsActionAvailable(command) != true)
        {
            var state = _controller.State;
            if ((command is "chat.send" or "chat.send-collaborative") && IsCurrent(generation) &&
                ReferenceEquals(state, _bindings.Snapshot) &&
                ReviewDelivery(state, parameter, out var targets) is { } reason &&
                targets?.Refusal is not null)
            {
                _bindings.ExplainSendRefusal(reason);
                return;
            }
            throw new InvalidOperationException($"Chat Space command '{command}' is unavailable.");
        }

        await _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
            await DispatchOriginalAsync(original, generation, command, parameter, scope.Token).ConfigureAwait(false);
        });
    }

    private sealed record DroppedFiles(string[] Paths);

    private async Task DispatchOriginalAsync(DesktopOriginalWorkLifetime.Original original, long generation,
        string command, object? parameter, CancellationToken token)
    {
        original.DemandPublication();
        switch (command)
        {
            case "chat.new":
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.NewChatAsync(token))).ConfigureAwait(false);
                break;
            case "chat.open" when parameter is Guid conversationId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.OpenChatAsync(conversationId, token))).ConfigureAwait(false);
                break;
            case "chat.update-draft" when parameter is ChatSpaceComposerSource.DraftEdit edit:
                _mentionCaret = edit.Caret;
                InvokeOriginalSource(() => _controller.UpdateDraft(edit.Text, edit.Inline));
                // Consecutive native edits can precede the posted view refresh.
                // Acknowledge this exact projection before the next key arrives.
                _bindings.Refresh();
                ScheduleTeamDraft();
                break;
            case "chat.update-draft" when parameter is string draft:
                InvokeOriginalSource(() => _controller.UpdateDraft(draft));
                break;
            case "chat.select-model":
                var modelName = ResolveModelName(parameter);
                if (!string.IsNullOrWhiteSpace(modelName))
                    InvokeOriginalSource(() => _controller.SelectModel(modelName));
                break;
            case "chat.switch-branch" when parameter is Guid branchId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.SwitchBranchAsync(branchId, token))).ConfigureAwait(false);
                break;
            case "chat.branch" when parameter is Guid messageId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.BranchAsync(messageId, null, token))).ConfigureAwait(false);
                break;
            case "chat.regenerate" when parameter is Guid messageId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RegenerateFromOriginalAsync(messageId, original.RunAcceptedSourceCallback, token))).ConfigureAwait(false);
                break;
            case "chat.attach" when parameter is ToolChoice choice:
                await AttachToolAsync(choice, original, token);
                break;
            case "chat.attach":
                var anchor = parameter is TeamFileChoice selectedFile ? selectedFile.Anchor : _composerView.Input.Insertion;
                var paths = parameter switch
                {
                    DroppedFiles files => files.Paths,
                    string supplied when !string.IsNullOrWhiteSpace(supplied) => new[] { supplied },
                    _ => await PickOriginalAttachmentPathsAsync(original, token).ConfigureAwait(false)
                };
                foreach (var candidate in paths)
                {
                    await original.AwaitAsync(InvokeOriginalSource(() => _controller.AddAttachmentAsync(candidate, token, anchor))).ConfigureAwait(false);
                    anchor = anchor with { Preceding = anchor.Preceding + 1 };
                }
                break;
            case "chat.remove-tool" when parameter is ChatSpaceToolReference tool:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RemoveSelectedToolAsync(tool, token))).ConfigureAwait(false);
                break;
            case "chat.remove-attachment" when parameter is Guid attachmentId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.RemoveAttachmentAsync(attachmentId, token))).ConfigureAwait(false);
                break;
            case "chat.send":
            case "chat.send-collaborative":
                {
                    // The composer and Enter have one delivery decision.
                    // Never treat an unconfirmed team as Single.
                    var state = _controller.State;
                    if (ReviewDelivery(state, parameter, out var targets) is { } reason)
                    {
                        _bindings.ExplainSendRefusal(reason);
                        break;
                    }
                    if (command == "chat.send" &&
                        (state.Composer.IsEditing || _mode == ChatConversationMode.SingleModel))
                    {
                        await original.AwaitAsync(InvokeOriginalSource(() =>
                            _controller.SendFromOriginalAsync(original.RunAcceptedSourceCallback, token))).ConfigureAwait(false);
                        break;
                    }
                    if (targets is null || !ReferenceEquals(state, _controller.State) ||
                        _mode == ChatConversationMode.SingleModel ||
                        _coordination is not { IsSingleModel: false, Roster: not null } shown ||
                        _activeRoster is not { } collaboration)
                    {
                        _bindings.ExplainSendRefusal("Choose and save the roster before sending.");
                        break;
                    }
                    shown.DemandRoster(collaboration);
                    await original.AwaitAsync(InvokeOriginalSource(() =>
                        _controller.SendCollaborativeFromOriginalAsync(collaboration, targets.Directed, targets.ToAll,
                            original.RunAcceptedSourceCallback, token, shown))).ConfigureAwait(false);
                }
                break;
            case "chat.set-mode" when parameter is string modeKey:
                await original.AwaitAsync(InvokeOriginalSource(() => ApplyConversationModeAsync(modeKey, token))).ConfigureAwait(false);
                break;
            case "chat.manage-models":
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() =>
                {
                    if (!NeedsModelSetup || !IsCurrent(generation)) return;
                    if (_hostedOriginalShow is { IsCompletedSuccessfully: true } show &&
                        show.Result.State == CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready &&
                        OpenModelSetup?.Invoke(_host.CaptureOriginalActionSettlement(show)) == true) return;
                    _bindings.ExplainSendRefusal("Models couldn’t open. Open Models from Home to continue.");
                })).GetTask()).ConfigureAwait(false);
                break;
            case "chat.toggle-roster":
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() =>
                {
                    _rosterOpen = !_rosterOpen;
                    if (!_rosterOpen) _advancedEditorOpen = false;
                    _bindings.Refresh();
                    if (_rosterOpen && _rosterConversationId is null && _catalogue is null)
                        _ = RefreshCatalogueForEmptyChatAsync();
                    else if (_rosterOpen && (_coordination is null || _activeRoster is null) && _rosterConversationId is not null)
                        _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
                })).GetTask()).ConfigureAwait(false);
                break;
            case "chat.toggle-advanced-editor":
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() =>
                {
                    _advancedEditorOpen = !_advancedEditorOpen;
                    _bindings.Refresh();
                    if (_advancedEditorOpen && _teamEditor is not null && !_work.IsRetiring)
                    {
                        _teamEditor.SetConversationId(_rosterConversationId);
                        _ = _teamEditor.RefreshAsync();
                    }
                })).GetTask()).ConfigureAwait(false);
                break;
            case "chat.bulk-add" or "chat.increase-copies" or "chat.decrease-copies" or
                "chat.pick-assistant" or "chat.add-model" or "chat.edit-model" or "chat.remove-model" or "chat.lead-model" or
                "chat.cancel-model" or "chat.apply-model" or "chat.discard-roster":
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    InvokeOriginalSource(() => EditInstance(command, parameter))).GetTask()).ConfigureAwait(false);
                break;
            case "chat.toggle-participant" when parameter is string participantId:
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() => ToggleDraftParticipant(participantId))).GetTask()).ConfigureAwait(false);
                break;
            case "chat.select-leader" when parameter is string leaderId:
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() => SelectDraftLeader(leaderId))).GetTask()).ConfigureAwait(false);
                break;
            case "chat.save-coordination":
                await original.AwaitAsync(InvokeOriginalSource(() => SaveDraftCoordinationAsync(token))).ConfigureAwait(false);
                break;
            case "chat.insert-mention" when parameter is string participantId:
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => InvokeOriginalSource(() => InsertMention(participantId))).GetTask()).ConfigureAwait(false);
                break;
            case "chat.execute-assignment":
                {
                    var collaboration = await ResolveCollaborativeRosterAsync(parameter, token).ConfigureAwait(false);
                    await original.AwaitAsync(InvokeOriginalSource(() =>
                        _controller.ExecuteNextAssignmentAsync(collaboration, token))).ConfigureAwait(false);
                }
                break;
            case "chat.execute-procedure":
                {
                    var collaboration = await ResolveCollaborativeRosterAsync(parameter, token).ConfigureAwait(false);
                    await original.AwaitAsync(InvokeOriginalSource(() =>
                        _controller.ExecuteWaitingProcedureAsync(collaboration, token))).ConfigureAwait(false);
                }
                break;
            case "chat.stop":
                if (!_controller.StopActiveResponse())
                    throw new InvalidOperationException("There is no active Chat Space response to stop.");
                break;
            case "chat.invoke-chip":
                // Chat Space chips are persisted attachments; they are not invokable capabilities.
                throw new InvalidOperationException("Chat Space attachments are not invokable chips.");
            case "chat.clear-search":
                InvokeOriginalSource(_bindings.ClearRecentSearch);
                break;
            case "chat.copy" when parameter is Guid messageId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.CopyMessageAsync(messageId, token))).ConfigureAwait(false);
                break;
            case "chat.delete" when parameter is Guid messageId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.DeleteMessageAsync(messageId, token))).ConfigureAwait(false);
                break;
            case "chat.forget" when parameter is Guid messageId:
                await original.AwaitAsync(InvokeOriginalSource(() => _controller.ForgetMessageAsync(messageId, token))).ConfigureAwait(false);
                break;
            case "chat.edit" when parameter is Guid messageId:
                InvokeOriginalSource(() => _controller.StartEditMessage(messageId));
                break;
            case "chat.cancel-edit":
                InvokeOriginalSource(_controller.CancelEdit);
                break;
            case "chat.set-action-mode" when parameter is string actionMode && Enum.TryParse<ChatActionMode>(actionMode, true, out var parsedAction):
                InvokeOriginalSource(() => _controller.SetThreadActionMode(parsedAction));
                break;
            case "chat.set-response-mode" when parameter is string responseMode && Enum.TryParse<GenerativeUiResponseMode>(responseMode, true, out var parsedResponse):
                InvokeOriginalSource(() => _controller.SetThreadResponseMode(parsedResponse));
                break;
            case "chat.toggle-dual":
                InvokeOriginalSource(_controller.ToggleDualModel);
                break;
            case "chat.select-second-model" when parameter is string secondModel:
                InvokeOriginalSource(() => _controller.SelectDualSecondModel(secondModel));
                break;
            case "chat.select-dual-mode" when parameter is string dualMode && Enum.TryParse<DuoMode>(dualMode, true, out var parsedDuo):
                InvokeOriginalSource(() => _controller.SelectDualMode(parsedDuo));
                break;
            default:
                throw new InvalidOperationException($"Chat Space command '{command}' is not owned by this host.");
        }
    }

    /// <summary>Resolves the team roster strictly from the conversation's saved coordination
    /// snapshot and current personal Assistants catalogue. Never falls back to a catalogue-wide
    /// roster when no team is bound.</summary>
    private async Task<CollaborativeConversation> ResolveCollaborativeRosterAsync(object? parameter, CancellationToken token)
    {
        if (parameter is CollaborativeConversation supplied) return supplied;
        if (_catalogueReader is not null)
        {
            var snapshot = await _controller.ReadCoordinationAsync(token).ConfigureAwait(false);
            if (snapshot.IsSingleModel || snapshot.Roster is not { } team)
                throw new InvalidOperationException("Choose and save a Team or Swarm roster for this conversation before sending.");
            var catalogue = await _catalogueReader(token).ConfigureAwait(false);
            var active = ChatSpaceCollaborativeRoster.Build(snapshot.Conversation.Id, catalogue, team)
                ?? throw new InvalidOperationException("No eligible participants remain in this chat. Review its roster.");
            snapshot.DemandRoster(active);
            return active;
        }
        var conversationId = _controller.State.Conversation?.Id
            ?? throw new InvalidOperationException("Open a conversation before sending to a team.");
        var roster = _collaborativeRoster is null ? null : await _collaborativeRoster(conversationId, token).ConfigureAwait(false);
        return roster ?? throw new InvalidOperationException(
            "No collaborative team roster is available for this conversation (no saved bound team or no eligible Assistants).");
    }

    private string? ResolveModelName(object? parameter)
    {
        if (parameter is ChatSpaceModelChoice choice) return choice.Name;
        var state = _bindings.Snapshot;
        if (parameter is int index && index >= 0 && index < state.Models.Count)
            return state.Models[index].Name;
        if (parameter is string name && state.Models.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return name;
        return null;
    }

    /// <summary>
    /// Resolves attachment paths through the platform file picker.
    ///
    /// An unavailable picker is raised as an action failure rather than silently ignored, so the
    /// surface shows the real reason the Attach control did nothing instead of appearing broken.
    /// </summary>
    private async Task<string[]> PickOriginalAttachmentPathsAsync(
        DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        // The owning window, picker launch and returned paths all belong to
        // the same UI visit. Do not start a native picker on a pool thread.
        return await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync<Task<string[]>>(async () =>
        {
            token.ThrowIfCancellationRequested();
            original.DemandPublication();
            var window = TopLevel.GetTopLevel(this);
            if (window?.StorageProvider is not { CanOpen: true } storage)
            {
                _bindings.ExplainSendRefusal("The file picker is unavailable in this window.");
                return [];
            }
            var visit = _controller.ObserveNavigation();
            var draft = _controller.State.Composer;
            var files = await original.AwaitAsync(InvokeOriginalSource(() => storage.OpenFilePickerAsync(
                new FilePickerOpenOptions { Title = "Add files to this chat", AllowMultiple = true })));
            token.ThrowIfCancellationRequested();
            original.DemandPublication();
            if (!ReferenceEquals(window, TopLevel.GetTopLevel(this)) || visit != _controller.ObserveNavigation() ||
                !ReferenceEquals(draft, _controller.State.Composer) || _controller.State.IsSafetyLocked)
            {
                _bindings.ExplainSendRefusal("This chat or draft changed. Choose the files again.");
                return [];
            }
            // The native picker returns keyboard focus to the launching
            // button. A space typed after the chip must edit the draft.
            _composerView.Input.Focus();
            if (files.Count == 0) return [];
            return files.Select(file => file.TryGetLocalPath()).OfType<string>()
                .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        }).GetTask().Unwrap()).ConfigureAwait(false);
    }

    private ChatSpaceConversation? _shownConversation;
    private (long Generation, Guid Chat, Guid? Branch)? _pendingTail;
    private IReadOnlyList<ChatSpaceModelChoice>? _shownModels;
    private (bool Diagnostic, bool Copy, bool Edit, bool Branch, bool Retry, bool Delete, bool Forget) _shownActions;

    private void RefreshTranscript()
    {
        var snapshot = _bindings.Snapshot;
        var displayed = snapshot.Conversation;
        var diagnostics = _readingColumn?.Diagnostics?.Current?.Value.Enabled == true;
        var messages = displayed?.Messages ?? [];
        var canCopy = IsActionAvailable("chat.copy") == true;
        var canEdit = IsActionAvailable("chat.edit") == true;
        var canBranch = IsActionAvailable("chat.branch") == true;
        var canRegenerate = IsActionAvailable("chat.regenerate") == true;
        var canDelete = IsActionAvailable("chat.delete") == true;
        var canForget = IsActionAvailable("chat.forget") == true;
        // A composer keystroke publishes a new state with the same
        // immutable transcript. Preserve its rows and browsing position.
        var actions = (diagnostics, canCopy, canEdit, canBranch, canRegenerate, canDelete, canForget);
        if (ReferenceEquals(_shownConversation, displayed) && ReferenceEquals(_shownModels, snapshot.Models) &&
            _shownActions == actions) return;
        var projected = new ChatTranscriptMessage[messages.Count];
        var updateParents = messages.Any(item => item.Progress.Updates is not null)
            ? messages.Where(item => item.Role == MessageRole.User).Select(item => item.Id).ToHashSet() : null;
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var isUser = message.Role == MessageRole.User;
            var isAssistant = message.Role == MessageRole.Assistant;
            var speaker = message.SpeakerLabel;
            var model = message.ModelName?.Trim();
            if (isAssistant && !diagnostics && !string.IsNullOrEmpty(model))
            {
                // Live events carry the display label. Persisted messages keep
                // the route key, which may also refer to a removed connection.
                var found = snapshot.Models.FirstOrDefault(item => item.Name == model);
                model = found?.DisplayName ?? (model.Contains(':') ? null : model);
                // A verified Ollama name can include a tag. Other providers
                // may expose a qualified routing key instead of a label.
                if (model?.Contains(':') == true && model == found?.Name &&
                    found?.ProviderIdentity is not { ProviderId: "ollama", IsLocal: true }) model = null;
            }
            var byline = isAssistant && !string.IsNullOrWhiteSpace(model) &&
                !string.Equals(model, speaker, StringComparison.OrdinalIgnoreCase)
                ? model : null;
            var attachments = message.Attachments.Count == 0
                ? Array.Empty<ChatTranscriptAttachment>()
                : message.Attachments.Select(item => new ChatTranscriptAttachment(item.Id, item.OriginalName)).ToArray();
            var citations = message.Citations.Count == 0
                ? Array.Empty<ChatTranscriptCitation>()
                : message.Citations.Select(item => new ChatTranscriptCitation(item.Number, item.Title, item.Source)).ToArray();
            var tools = message.ToolActivities.Select(item => ChatTranscriptToolActivity.From(item, message.IsStreaming)).ToArray();
            // The original producer assigns one reply ID per participant.
            // A displayed name cannot identify a participant or a branch.
            var scope = isAssistant && displayed is { CurrentBranchId: { } branch } &&
                displayed.Id != Guid.Empty && branch != Guid.Empty && message.Id != Guid.Empty
                ? $"team:{displayed.Id:N}:{branch:N}:{message.Id:N}" : null;
            // Only live streaming state belongs in StageText ("Current response stage").
            // Non-streaming ProgressLabel carries exact terminal stop/interrupt notices.
            var hasActiveProgress = isAssistant && message.IsStreaming && message.Progress.Active;
            var stageText = hasActiveProgress
                ? message.Progress.Current
                : isAssistant && message.IsStreaming && message.HasProgress ? message.ProgressLabel : null;
            var terminalStatus = isAssistant && !message.IsStreaming && message.HasProgress ? message.ProgressLabel : null;
            projected[i] = new ChatTranscriptMessage(
                message.Id,
                message.Role,
                message.Content,
                speaker,
                byline,
                message.AvatarVisible,
                message.AvatarSource,
                message.IsStreaming,
                ProgressHistory: message.Progress.History,
                StageIcon: hasActiveProgress ? message.Progress.Symbol : null,
                StageText: stageText,
                Rate: message.Progress.Rate,
                attachments,
                citations,
                tools,
                HasGeneratedContent: false,
                ShowCopy: !string.IsNullOrWhiteSpace(message.Content), CanCopy: canCopy && !string.IsNullOrWhiteSpace(message.Content),
                ShowEdit: isUser || message.CanEdit, CanEdit: canEdit && message.CanEdit,
                ShowReadAloud: false, CanReadAloud: false, ReadAloudTooltip: null,
                ShowRegenerate: message.CanRegenerate, CanRegenerate: canRegenerate && message.CanRegenerate,
                ShowBranch: !message.IsUncommitted && (isUser || isAssistant),
                CanBranch: canBranch && !message.IsStreaming && !message.IsUncommitted,
                ShowSources: false, CanSources: false,
                ShowDelete: !message.IsUncommitted, CanDelete: canDelete && !message.IsStreaming && !message.IsUncommitted,
                ShowForget: !message.IsUncommitted, CanForget: canForget && !message.IsStreaming && !message.IsUncommitted)
            {
                InlineChips = message.InlineChips,
                ActivityStatus = terminalStatus,
                AssistantUpdates = isAssistant && displayed is not null && message.Progress.Updates is { } updates &&
                    updateParents?.Contains(updates.UserMessageId) == true
                        ? updates.Display(displayed.Id, displayed.CurrentBranchId, message.Id, message.Content) : null,
                ProgressSteps = isAssistant ? ChatTranscriptProgressStep.From(message.Progress, canExpand: scope is not null) : [],
                ScopeKey = scope,
                Usage = isAssistant ? message.Progress.Usage : null,
                SteeringNote = isAssistant ? message.Progress.SteeringNote : null,
                ActiveStage = hasActiveProgress ? message.Progress.ActiveStage : null
            };
        }
        // The composer can change height while a mention or file picker
        // closes. Capture tail intent before the row and viewport both grow.
        var previous = _shownConversation;
        var follow = displayed is not null && (previous is null || previous.Id != displayed.Id ||
            previous.CurrentBranchId != displayed.CurrentBranchId || _transcriptView.IsFollowingLatest ||
            snapshot.Composer.IsSending && messages.Count > previous.Messages.Count &&
            messages.Skip(previous.Messages.Count).Any(row => row.Role == MessageRole.User));
        _transcriptView.SetMessages(projected);
        _shownConversation = displayed;
        _shownModels = snapshot.Models;
        _shownActions = actions;
        if (follow && displayed is not null) FollowTeamTail(displayed);
    }

    private void FollowTeamTail(ChatSpaceConversation displayed)
    {
        var target = (Generation: _generation, Chat: displayed.Id, Branch: displayed.CurrentBranchId);
        if (_pendingTail == target) return;
        _pendingTail = target;
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingTail != target) return;
            _pendingTail = null;
            if (!IsCurrent(target.Generation) || _shownConversation is not { } current ||
                current.Id != target.Chat || current.CurrentBranchId != target.Branch) return;
            _transcriptView.ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }

    private ValueTask DispatchTranscriptActionAsync(ChatTranscriptActionRequest request)
    {
        var command = request.Action switch
        {
            ChatTranscriptAction.Copy => "chat.copy",
            ChatTranscriptAction.Edit => "chat.edit",
            ChatTranscriptAction.Branch => "chat.branch",
            ChatTranscriptAction.Regenerate => "chat.regenerate",
            ChatTranscriptAction.Delete => "chat.delete",
            ChatTranscriptAction.Forget => "chat.forget",
            _ => null
        };
        if (command is null || IsActionAvailable(command) != true)
            return ValueTask.CompletedTask;
        return DispatchAsync(command, request.MessageId);
    }

    private void OnTranscriptCodeActionRequested(object? sender, ChatTranscriptCodeActionRequest request)
    {
        if (request.Request.Action != CuiMarkdownCodeAction.Copy || string.IsNullOrEmpty(request.Request.Code))
            return;
        _ = CopyCodeAsync(request.Request.Code);
    }

    private async Task CopyCodeAsync(string code)
    {
        try
        {
            if (_clipboard is { } service)
                await service.SetClipboardTextAsync(code, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("Team Chat code copy failed: " + error.Message);
        }
    }

    /// <summary>Bridges <see cref="IPlatformShellService"/> clipboard operations to this control's
    /// live Avalonia <see cref="TopLevel.Clipboard"/> instead of the no-op infrastructure stub,
    /// throwing truthfully when no native clipboard exists so callers never announce fake success.</summary>
    internal sealed class AvaloniaTopLevelClipboardService(Control owner, IPlatformShellService? fallback) : IPlatformShellService
    {
        public Task OpenExternalAsync(string url, CancellationToken cancellationToken) =>
            fallback is not null
                ? fallback.OpenExternalAsync(url, cancellationToken)
                : throw new NotSupportedException("Opening external links is unavailable in this host.");

        public Task<string> GetClipboardTextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Dispatcher.UIThread.InvokeAsync<Task<string>>(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard
                    ?? throw new NotSupportedException("Clipboard access is unavailable in this host.");
                return await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard)
                    ?? string.Empty;
            }).GetTask().Unwrap();
        }

        public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Dispatcher.UIThread.InvokeAsync<Task>(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard
                    ?? throw new NotSupportedException("Clipboard access is unavailable in this host.");
                await clipboard.SetTextAsync(text ?? string.Empty);
            }).GetTask().Unwrap();
        }
    }

    private void OnBindingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        PropertyChanged?.Invoke(this, args);
        if (_work.IsRetiring || _composerView is null) return;
        var current = (_mode, _coordination?.Roster?.Revision, _draftDirty, _savingCoordination);
        if (current == _composerDelivery) return;
        _composerDelivery = current;
        _composerView.RefreshSurface();
    }

    private (ChatConversationMode Mode, long? Revision, bool Dirty, bool Saving) _composerDelivery;

    private void OwnNestedOriginalSource(Action callback) =>
        InvokeOriginalSource(() => { callback(); return true; });
    private void InvokeOriginalSource(Action callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { callback(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }
    private T InvokeOriginalSource<T>(Func<T> callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { return callback(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    public void DemandExternalOriginalRetirementJoin()
    {
        if (_sourceCallbacks?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An actual Chat Space source callback cannot join its encompassing close.");
        _work.DemandExternalClose();
    }

    public void RequestRetirement() => _work.RequestRetirement();

    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        return _work.CloseAndDrainAsync();
    }

    private Task StopOriginalPresentationAsync()
    {
        lock (_gate)
        {
            _active = false;
            _generation++;
            DetachReadingWidthLocked();
            _readingColumn = null;
        }
        // Withdraw the publications BEFORE the host close so no callback can republish into a
        // scene that is retiring, and a failed host close still leaves no live producer.
        _controller.StateChanged -= OnControllerStateChanged;
        _bindings.PropertyChanged -= OnBindingsPropertyChanged;
        _transcriptView.CodeActionRequested -= OnTranscriptCodeActionRequested;
        if (_teamEditor is not null)
        {
            _teamEditor.TeamSaved -= OnTeamRosterSaved;
            _teamEditor.TeamCoordinationSaved -= OnTeamCoordinationSaved;
            _teamEditor.TeamDeleted -= OnTeamRosterDeleted;
        }
        // Start the shared child closes now (withdraw producers and detach watchers); the
        // parent joins these exact tasks during detach.
        try { _transcriptClose = _transcriptView.CloseAsync(); }
        catch (Exception error) { _transcriptClose = Task.FromException(error); }
        try { _composerClose = _composerView.CloseAsync(); }
        catch (Exception error) { _composerClose = Task.FromException(error); }
        try { _permissionClose = _permissionCard.CloseAsync(); }
        catch (Exception error) { _permissionClose = Task.FromException(error); }
        try { _hostClose ??= _host.CloseOriginalAsync(); }
        catch (Exception error) { _hostClose ??= Task.FromException(error); }
        // Start all independent original closes before joining, including if a sibling
        // faults. No failed or missing close can acknowledge physical retirement.
        return Task.WhenAll(_hostClose, _transcriptClose, _composerClose, _permissionClose,
            Dispatcher.UIThread.InvokeAsync(RetireTeamAttachments).GetTask());
    }

    private async Task DetachOriginalPresentationAsync()
    {
        if (_hostClose is not { IsCompletedSuccessfully: true } ||
            _transcriptClose is not { IsCompletedSuccessfully: true } ||
            _composerClose is not { IsCompletedSuccessfully: true } ||
            _permissionClose is not { IsCompletedSuccessfully: true })
            throw new InvalidOperationException("The original Chat Space host and child closes did not all acknowledge retirement.");
        var actual = InvokeOriginalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            OwnNestedOriginalSource(() =>
            {
                _permissionCard.Release();
                _transcriptView.Dispose();
                _composerView.Dispose();
                if (ReferenceEquals(Content, _host)) Content = null;
            })).GetTask());
        await actual.ConfigureAwait(false);
    }

    public void Dispose()
    {
        _teamEditor?.Dispose();
        RequestRetirement();
    }
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());

    private sealed class ImmediateReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken) =>
            new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "ready", "Chat Space is ready."));
    }

    /// <summary>Shared readiness instance for callers that do not supply their own.</summary>
    public static ICuiSceneReadiness ImmediateReadinessInstance { get; } = new ImmediateReadiness();
}
