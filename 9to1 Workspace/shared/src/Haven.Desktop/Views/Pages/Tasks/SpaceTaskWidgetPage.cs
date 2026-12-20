using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Spaces.Development;
using HavenOS.Apps.Spaces.Tasks;

namespace Haven.Desktop.Views.Pages.Tasks;

/// <summary>
/// Native view of the existing Space task. The shell passes actual Space/conversation
/// identities and borrows the SAME coordinator/Dev service. View close stops presentation
/// admission and joins its actual originals; it never calls business Cancel or starts work.
/// An acquired Dev command keeps its explicit business token. A missing observation-transfer
/// port may leave close pending on that original, rather than inventing detachment.
/// Constructor-before-return failures and root shell acquisition remain separate prerequisites.
/// </summary>
public sealed partial class SpaceTaskWidgetPage : UserControl, IActivatablePage,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard, IAsyncDisposable
{
    private readonly SpaceTaskWorkspaceService _source;
    private readonly TaskExecutionCoordinator _canonical;
    private readonly SpaceDevelopmentWorkspace? _development;
    private readonly Func<SpaceDeveloperView, Task>? _openDev;
    private readonly Guid _spaceId, _conversationId;
    private readonly Guid _composerPreferenceSpaceId;
    private readonly TaskContextSelection? _selection;
    private readonly Guid? _projectReferenceId;
    private readonly ICuiSceneReadiness _readiness;
    private readonly CuiSceneHost _host;
    private readonly ChatComposerCuiView _composerView;
    private Task? _composerClose;
    private Task<CuiSceneAvailability>? _lastTaskShow;
    private TaskViewClosePreparation? _viewCloseLease;
    private Task<TaskViewClosePreparation?>? _viewClosePreparation;
    private readonly List<Task> _viewCloseOriginals = [];
    private long _instructionVersion;
    private long _acceptedInstructionVersion = -1;
    private bool _followUpAdmissionPending;
    private long _followUpAdmissionVersion = -1;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly IVersionedSettingsStore? _assumptionsStore;
    private readonly V10FoundationService? _v10Foundation;
    private readonly V10TaskReviewWorkspaceService? _v10Review;
    private readonly object _gate = new();
    [ThreadStatic] private static List<SpaceTaskWidgetPage>? _sourceCallbacks;
    private bool _active, _subscribed;
    private long _generation;
    private Guid? _originalTaskId, _originalRunId;
    private ITaskContextObservation? _observation;
    private ITaskContextObservation? _permissionSelection;
    private TaskRunOriginalTaskPermissionReview? _permissionReview;
    private bool _permissionOpen, _permissionPending, _permissionResponded;
    private long _permissionSequence;
    private const string PermissionReviewChangedStatus = "The permission request changed or could not be authorized. Refresh and review it again.";
    private string _permissionStatus = "";
    private SpaceDeveloperView? _developerView;
    private string _instruction = "", _status = "";
    // View-only layout and cached projections of the immutable source snapshot.
    private bool _reviewWide;
    private TaskExecutionSnapshot? _overviewSnapshot;
    private TaskOverviewProjection? _overviewProjection;
    // Presentation of the exact admitted control; this conveys no execution authority.
    private (DesktopOriginalWorkLifetime.Original Owner, string Command)? _runControlHeader;
    private Task? _hostClose, _nativeReadinessClose;
    private NativeCanonicalTaskSceneReadiness? _nativeReadinessOwner;
    private IDisposable? _permissionChanges;
    private DesktopOriginalWorkLifetime.Original? _nativeReadinessAcquisition;

    public SpaceTaskWidgetPage(SpaceTaskWorkspaceService source, TaskExecutionCoordinator canonical,
        Guid actualSpaceId, Guid actualConversationId, ICuiSceneReadiness readiness,
        SpaceDevelopmentWorkspace? development = null, Guid? originalProjectReferenceId = null,
        Func<SpaceDeveloperView, Task>? openSameProjectInDev = null,
        Guid? expectedOriginalTaskId = null, Guid? expectedOriginalExecutionId = null,
        IVersionedSettingsStore? assumptionsStore = null)
        : this(source, canonical, actualSpaceId, actualConversationId, readiness, development,
            originalProjectReferenceId, openSameProjectInDev, expectedOriginalTaskId, expectedOriginalExecutionId, null, assumptionsStore) { }

    public SpaceTaskWidgetPage(SpaceTaskWorkspaceService source, TaskExecutionCoordinator canonical,
        TaskContextSelection actualSelection, ICuiSceneReadiness readiness, IVersionedSettingsStore? assumptionsStore = null)
        : this(source, canonical, (actualSelection ?? throw new ArgumentNullException(nameof(actualSelection))).OriginSpaceId ?? Guid.Empty,
            actualSelection.ContextId, readiness, null, null, null, actualSelection.TaskId, actualSelection.ExecutionId, actualSelection, assumptionsStore) { }

    private SpaceTaskWidgetPage(SpaceTaskWorkspaceService source, TaskExecutionCoordinator canonical,
        Guid actualSpaceId, Guid actualConversationId, ICuiSceneReadiness readiness,
        SpaceDevelopmentWorkspace? development, Guid? originalProjectReferenceId,
        Func<SpaceDeveloperView, Task>? openSameProjectInDev,
        Guid? expectedOriginalTaskId, Guid? expectedOriginalExecutionId, TaskContextSelection? selection,
        IVersionedSettingsStore? assumptionsStore = null)
    {
        _assumptionsStore = assumptionsStore;
        _v10Foundation = App.Services?.GetService(typeof(V10FoundationService)) as V10FoundationService;
        _v10Review = _v10Foundation is null ? null : new V10TaskReviewWorkspaceService(_v10Foundation);
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _canonical = canonical ?? throw new ArgumentNullException(nameof(canonical));
        if (selection is null && actualSpaceId == Guid.Empty || actualConversationId == Guid.Empty || originalProjectReferenceId == Guid.Empty)
            throw new ArgumentException("Existing Space/conversation/reference identities are required.");
        if (expectedOriginalTaskId.HasValue != expectedOriginalExecutionId.HasValue ||
            expectedOriginalTaskId == Guid.Empty || expectedOriginalExecutionId == Guid.Empty)
            throw new ArgumentException("Supply the actual original Task/Run pair together, or neither for an unstarted context.");
        if (selection is not null && !source.IsIssuedSelection(selection))
            throw new UnauthorizedAccessException("The same actual task-context source must issue this selection.");
        _selection = selection;
        // This is the presentation preference owner, not an invented origin Space.
        _composerPreferenceSpaceId = actualSpaceId == Guid.Empty ? SpaceRegistry.TasksSpaceId : actualSpaceId;
        _originalTaskId = expectedOriginalTaskId; _originalRunId = expectedOriginalExecutionId;
        _spaceId = actualSpaceId; _conversationId = actualConversationId;
        _development = development; _projectReferenceId = originalProjectReferenceId; _openDev = openSameProjectInDev;
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        Document = SpaceTaskWidgetCuiDocument.Load();
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _composerView = ChatComposerCuiView.CreateDeferred(new TaskComposerSource(this));
        var controls = new CuiControlRegistry();
        controls.RegisterImageSourceResolver(HavenPackagedSvgResolver.Resolve);
        controls.BindAuthoredControl("task-composer-mount", _ => _composerView);
        MountWorkspaceWriteReview(controls);
        _host = new CuiSceneHost(controls);
        AutomationProperties.SetAutomationId(this, "SpaceCanonicalTaskWidget");
        AutomationProperties.SetName(this, "Space task and development workspace");
        SizeChanged += OnTaskWorkspaceSizeChanged;
        Content = _host;
    }

    internal SpaceTaskWorkspaceService OriginalTaskSource => _source;
    internal TaskContextSelection? OriginalTaskSelection => _selection;
    internal async Task<ITaskContextObservation> ReadOriginalTaskContextAsync(CancellationToken token, Action<Action> sourceScope)
    {
        if (_selection is { } selected) return await _source.ReadSelectionAsync(selected, token, sourceScope).ConfigureAwait(false);
        return await _source.ReadAsync(_spaceId, _conversationId, token, sourceScope).ConfigureAwait(false);
    }
    internal (Guid SpaceId, Guid ContextId, Guid? TaskId, Guid? RunId) OriginalReadinessContext
    { get { lock (_gate) return (_spaceId, _conversationId, _originalTaskId, _originalRunId); } }
    internal long OriginalReadinessGeneration { get { lock (_gate) return _generation; } }
    internal bool IsOriginalReadinessPresentationCurrent(CuiSceneHost actualHost, long generation)
    { lock (_gate) return ReferenceEquals(actualHost, _host) && _active && !_work.IsRetiring && _generation == generation; }
    internal Task<NativeCanonicalTaskSceneReadiness> AcquireOriginalNativeReadinessAsync(
        Func<SpaceTaskWidgetPage, NativeCanonicalTaskSceneReadiness> actualFactory) =>
        _work.RunAsync(async original =>
        {
            ArgumentNullException.ThrowIfNull(actualFactory);
            original.BindPublicationGuard(() => !_work.IsRetiring);
            original.DemandPublication();
            lock (_gate)
            {
                if (_nativeReadinessAcquisition is not null)
                    throw new InvalidOperationException("The original native Task readiness acquisition is already reserved.");
                // This SAME factor original was published before its body opened. Reserve
                // it before any factory callback; a failed/late source is not replaceable.
                _nativeReadinessAcquisition = original;
            }
            NativeCanonicalTaskSceneReadiness? acquired = null;
            InvokeOriginalSource(() =>
            {
                acquired = actualFactory(this) ?? throw new InvalidOperationException("No actual native readiness owner was returned.");
                lock (_gate) _nativeReadinessOwner = acquired;
                return true;
            });
            var actual = acquired!; // Returned product captured before leaving its source scope.
            // Capture BEFORE validation/retirement publication. The factory is called only
            // inside this prepublished page original and its actual physical source scope.
            if (!actual.IsBoundToOriginalPage(this))
                throw new InvalidOperationException("The native readiness source belongs to a different original page.");
            if (_work.IsRetiring)
            {
                actual.RequestRetirement();
                Task close; lock (_gate) close = _nativeReadinessClose ??= actual.CloseAndDrainAsync();
                await original.AwaitAsync(close).ConfigureAwait(false);
            }
            original.DemandPublication();
            return actual;
        });

    internal NativeCanonicalTaskSceneReadiness GetOriginalDevelopmentReadinessIssuer()
    {
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_selection is not null) throw new InvalidOperationException("A global task selection has no issued embedded Dev project binding.");
            return _nativeReadinessOwner ?? throw new InvalidOperationException("No SAME source-owned Task native readiness binder is attached.");
        }
    }

    public CuiDocument Document { get; }
    internal ChatComposerCuiView OriginalComposer => _composerView;
    internal CuiSceneHost OriginalHost => _host; // Root's genuine native-frame producer binds this exact host.
    public new event PropertyChangedEventHandler? PropertyChanged;
    public FollowUpDecision? AcknowledgedFollowUp { get; private set; }
    internal TaskRunOriginalTaskPermissionResponse? AcknowledgedPermissionResponse { get; private set; }
    public DeveloperOperationResult<DeveloperActionObservation>? OriginalDeveloperReply { get; private set; }
    private bool IsCurrent(long generation)
    { lock (_gate) return !_work.IsRetiring && _active && _generation == generation; }
    private void DemandCurrent(long generation)
    { if (!IsCurrent(generation)) throw new InvalidOperationException("This original task presentation was withdrawn."); }

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (_gate) { _work.DemandAdmission(); _active = true; generation = ++_generation; }
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
            original.DemandPublication();
            await WithholdTaskHistoryForActivationAsync(original, generation).ConfigureAwait(false);
            lock (_gate)
            {
                original.DemandPublication();
                if (!_subscribed)
                    InvokeOriginalSource(() => { _canonical.SnapshotChanged += OnSnapshotChanged; _canonical.RunActivityInvalidated += OnRunActivityInvalidated; _subscribed = true;
                        _permissionChanges = _canonical.WatchOriginalTaskPermissionChanges(OnPermissionInvalidated);
                        SubscribeWorkspaceWriteChanges(); return true; });
            }
            await RefreshOriginalAsync(original, generation, scope.Token).ConfigureAwait(false);
            await LoadAssumptionsAsync(original, generation, scope.Token).ConfigureAwait(false);
            await original.AwaitAsync(_composerView.InitializeAsync(scope.Token)).ConfigureAwait(false);
            Task? showJoin = null;
            var dispatcher = Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                var show = InvokeOriginalSource(() => _host.ShowAsync(new("spaces.task-development", "Task and Dev", "Tasks",
                    Document, this, this, _readiness) { IsPublicationCurrent = () => IsCurrent(generation) }, scope.Token));
                // Capture even if a subsequent publication callback retires the page.
                _lastTaskShow = show;
                showJoin = original.AwaitAsync(show);
            }).GetTask();
            try { await original.AwaitAsync(dispatcher).ConfigureAwait(false); }
            catch (Exception error) { original.Capture(dispatcher, error); }
            if (showJoin is not null)
                try { await original.AwaitAsync(showJoin).ConfigureAwait(false); }
                catch (Exception error) { original.Capture(showJoin, error); }
            else original.Retain(new InvalidOperationException("No original task-widget Show was acquired."));
            original.ThrowRetained();
        });
    }
    public void Deactivate() { lock (_gate) { _active = false; _generation++; } }

    private async Task RefreshOriginalAsync(DesktopOriginalWorkLifetime.Original original, long generation, CancellationToken token)
    {
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        original.DemandPublication();
        // A view borrows these admitted reads; closing it cannot cancel the shared Task owner.
        var sourceToken = CancellationToken.None;
        var actual = InvokeOriginalSource(() => ReadOriginalTaskContextAsync(sourceToken, OwnNestedOriginalSource));
        var observation = await original.AwaitAsync(actual).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        SpaceDeveloperView? project = null;
        if (_development is not null && _projectReferenceId is { } id)
        {
            original.DemandPublication();
            project = await original.AwaitAsync(InvokeOriginalSource(() => _development.OpenAsync(_spaceId, id, sourceToken, OwnNestedOriginalSource))).ConfigureAwait(false);
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            token.ThrowIfCancellationRequested();
            if (project.Task.Snapshot?.TaskId != observation.Snapshot?.TaskId ||
                project.Task.Snapshot?.ExecutionId != observation.Snapshot?.ExecutionId ||
                project.Task.Snapshot?.ContextId != observation.Snapshot?.ContextId ||
                project.Task.Conversation.Id != observation.ContextId)
                throw new InvalidDataException("The Dev project belongs to a different original Task/Run.");
            // Dev reopening resolves the project and then reads the SAME task again.
            // Present that fresh canonical revision, including acknowledged actions/checkpoint.
            observation = project.Task;
        }
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            original.DemandPublication();
            if (observation.Snapshot is { } snapshot)
            {
                if (_originalTaskId is { } task && (task != snapshot.TaskId || _originalRunId != snapshot.ExecutionId))
                    throw new InvalidOperationException("A different Task/Run now occupies this context; reopen its explicit task view.");
                if (_observation?.Snapshot is { } previous && previous.PersistenceRevision > snapshot.PersistenceRevision) return;
                _originalTaskId = snapshot.TaskId; _originalRunId = snapshot.ExecutionId;
            }
            _observation = observation; _developerView = project;
            ReconcilePermissionReview(observation);
            NotifyOriginal(original, generation);
        }).GetTask()).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        await RefreshOriginalRunControlsAsync(original, generation, observation, sourceToken).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        await RefreshWorkspaceWriteReviewAsync(original, generation, observation, sourceToken).ConfigureAwait(false);
    }

    private void OnSnapshotChanged(object? sender, TaskExecutionSnapshot snapshot)
    {
        if (snapshot.ContextId != _conversationId || _selection is { } selected && snapshot.TaskId != selected.TaskId) return;
        long generation;
        bool originalPairReplaced;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring) return;
            originalPairReplaced = _originalTaskId is { } task &&
                (snapshot.TaskId != task || snapshot.ExecutionId != _originalRunId);
            if (originalPairReplaced) { _active = false; _generation++; }
            generation = _generation;
        }
        if (originalPairReplaced)
        {
            // This SAME coordinator's successful ACK withdraws the old presentation
            // before any queued refresh or held native readiness can publish it.
            // Request-only retirement does not cancel the durable Task/Run or Dev owner.
            _work.RequestRetirement();
            return;
        }
        // SAME real publication/read driver retained before the canonical callback returns.
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            await RefreshOriginalAsync(original, generation, original.Token).ConfigureAwait(false);
        });
    }

    private void OnRunActivityInvalidated(object? sender, TaskRunActivityInvalidation hint)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || hint.ContextId != _conversationId || hint.TaskId != _originalTaskId || hint.ExecutionId != _originalRunId) return;
            generation = _generation;
        }
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            await RefreshOriginalAsync(original, generation, original.Token).ConfigureAwait(false);
        });
    }

    private void OnPermissionInvalidated(TaskPermissionReviewInvalidation hint)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || hint.TaskId != _originalTaskId || hint.ExecutionId != _originalRunId) return;
            generation = _generation;
        }
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            await RefreshOriginalAsync(original, generation, original.Token).ConfigureAwait(false);
        });
    }

    private async Task ReviewPermissionAsync(DesktopOriginalWorkLifetime.Original original, long generation,
        ITaskContextObservation? captured, CancellationToken token)
    {
        if (captured is null || !ReferenceEquals(captured, _observation) || captured.Snapshot is not { } task ||
            captured.PermissionReview is not { } pending)
            throw new InvalidOperationException("This task's pending permission changed before review.");
        long sequence;
        lock (_gate)
        {
            if (_permissionPending) throw new InvalidOperationException("A task permission review or response is already pending.");
            _permissionPending = true; sequence = ++_permissionSequence;
        }
        try
        {
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                if (_permissionSequence != sequence) return;
                _permissionSelection = captured; _permissionReview = null; _permissionResponded = false;
                _permissionOpen = true; _permissionStatus = "Loading the current owner-authorized permission request…";
                NotifyOriginal(original, generation);
            }).GetTask()).ConfigureAwait(false);
            var reviewed = await original.AwaitAsync(InvokeOriginalSource(() =>
                _source.ReadPermissionReviewAsync(captured, token, OwnNestedOriginalSource))).ConfigureAwait(false);
            if (!captured.HasCurrentCommandIdentity || reviewed.CanonicalTaskContext.TaskId != task.TaskId ||
                reviewed.CanonicalTaskContext.ExecutionId != task.ExecutionId || reviewed.CanonicalTaskContext.ContextId != task.ContextId ||
                reviewed.CanonicalTaskContext.PersistenceRevision != task.PersistenceRevision || reviewed.Request.Id != pending.Request.Id)
                throw new InvalidOperationException("The pending permission changed; refresh the task before responding.");
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                if (_permissionSequence != sequence) return;
                _permissionReview = reviewed;
                _permissionStatus = reviewed.CanRespond ? "Review the actual requested action and consequences before choosing."
                    : PermissionDecisionStatus(reviewed.AcknowledgedDecision);
                _permissionResponded = !reviewed.CanRespond;
                NotifyOriginal(original, generation);
            }).GetTask()).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            original.Retain(error);
            if (IsCurrent(generation))
                try
                {
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_permissionSequence != sequence) return;
                        ClosePermissionReview();
                        _permissionStatus = PermissionReviewChangedStatus;
                        NotifyOriginal(original, generation);
                    }).GetTask()).ConfigureAwait(false);
                }
                catch (Exception publishError) { original.Retain(publishError); }
        }
        finally
        {
            lock (_gate) _permissionPending = false;
            if (IsCurrent(generation))
                try { await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => NotifyOriginal(original, generation)).GetTask()).ConfigureAwait(false); }
                catch (Exception publishError) { original.Retain(publishError); }
        }
        original.ThrowRetained();
    }

    private async Task RespondPermissionAsync(DesktopOriginalWorkLifetime.Original original, long generation,
        bool approve, CancellationToken token)
    {
        var selected = _permissionSelection;
        var reviewed = _permissionReview;
        var acknowledged = false;
        PermissionDecision? actualDecision = null;
        long sequence;
        lock (_gate)
        {
            if (_permissionPending || !_permissionOpen || _permissionResponded || selected is null || reviewed?.CanRespond != true)
                throw new InvalidOperationException("No current owner-issued permission review is available.");
            _permissionPending = true; sequence = _permissionSequence;
        }
        try
        {
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => NotifyOriginal(original, generation)).GetTask()).ConfigureAwait(false);
            var reply = await original.AwaitAsync(InvokeOriginalSource(() =>
                _source.RespondPermissionReviewAsync(selected, reviewed, approve, token, OwnNestedOriginalSource))).ConfigureAwait(false);
            if (reply.TaskId != reviewed.CanonicalTaskContext.TaskId || reply.ExecutionId != reviewed.CanonicalTaskContext.ExecutionId ||
                reply.ContextId != reviewed.CanonicalTaskContext.ContextId || reply.RequestId != reviewed.Request.Id)
                throw new InvalidDataException("The permission owner acknowledged a different Task/Run/request.");
            AcknowledgedPermissionResponse = reply;
            actualDecision = reply.Decision;
            acknowledged = true;
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
            {
                original.DemandPublication();
                if (_permissionSequence != sequence) return;
                _permissionResponded = true; _permissionStatus = PermissionDecisionStatus(reply.Decision);
                NotifyOriginal(original, generation);
            }).GetTask()).ConfigureAwait(false);
            try { await RefreshOriginalAsync(original, generation, token).ConfigureAwait(false); }
            catch (Exception refreshError)
            {
                // The typed response ACK is already real. Preserve it and report the
                // separate refresh failure rather than calling the decision unacknowledged.
                original.Retain(refreshError);
                if (IsCurrent(generation))
                    try
                    {
                        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (_permissionSequence != sequence) return;
                            _permissionResponded = true;
                            _permissionStatus = PermissionDecisionStatus(reply.Decision) + " The decision was recorded; the task view could not refresh.";
                            NotifyOriginal(original, generation);
                        }).GetTask()).ConfigureAwait(false);
                    }
                    catch (Exception publishError) { original.Retain(publishError); }
            }
        }
        catch (Exception error)
        {
            original.Retain(error);
            if (IsCurrent(generation))
                try
                {
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_permissionSequence != sequence) return;
                        _permissionStatus = acknowledged
                            ? PermissionDecisionStatus(actualDecision) + " The decision was recorded, but the task view could not update."
                            : "The permission response outcome could not be confirmed. Refresh and review the current request.";
                        if (acknowledged) _permissionResponded = true;
                        NotifyOriginal(original, generation);
                    }).GetTask()).ConfigureAwait(false);
                }
                catch (Exception publishError) { original.Retain(publishError); }
        }
        finally
        {
            lock (_gate) _permissionPending = false;
            if (IsCurrent(generation))
                try { await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => NotifyOriginal(original, generation)).GetTask()).ConfigureAwait(false); }
                catch (Exception publishError) { original.Retain(publishError); }
        }
        original.ThrowRetained();
    }

    private void ReconcilePermissionReview(ITaskContextObservation observation)
    {
        if (!_permissionOpen) return;
        if (_permissionSelection?.Snapshot is not { } selected || observation.Snapshot is not { } current ||
            selected.TaskId != current.TaskId || selected.ExecutionId != current.ExecutionId || selected.ContextId != current.ContextId)
        {
            ClosePermissionReview();
            return;
        }
        var oldId = _permissionReview?.Request.Id ?? _permissionSelection.PermissionReview?.Request.Id;
        if (!observation.HasCurrentCommandIdentity || selected.PersistenceRevision != current.PersistenceRevision)
        {
            // A prior real ACK remains independently inspectable even though its
            // now-stale review surface and response actions must be retired.
            var acknowledged = AcknowledgedPermissionResponse;
            ClosePermissionReview();
            if (oldId is { } requestId && acknowledged is not null && acknowledged.RequestId == requestId &&
                acknowledged.TaskId == current.TaskId && acknowledged.ExecutionId == current.ExecutionId &&
                acknowledged.ContextId == current.ContextId)
                _permissionStatus = PermissionDecisionStatus(acknowledged.Decision);
            else
                // This refresh retired the old sequence, so its held review cannot
                // later publish feedback. Retain the reason at the retirement owner.
                _permissionStatus = PermissionReviewChangedStatus;
            return;
        }
        if (oldId is null || observation.PermissionReview is not { } refreshed || refreshed.Request.Id != oldId)
        {
            ClosePermissionReview();
            return;
        }
        _permissionSelection = observation; _permissionReview = refreshed;
        _permissionResponded = !refreshed.CanRespond;
        _permissionStatus = refreshed.CanRespond ? "Review the actual requested action and consequences before choosing."
            : PermissionDecisionStatus(refreshed.AcknowledgedDecision);
    }

    private static string PermissionDecisionStatus(PermissionDecision? decision) => decision?.Kind switch
    {
        PermissionDecisionKind.Allowed => "Permission allowed. Resume the task separately when ready.",
        PermissionDecisionKind.Denied => "Permission denied. The task remains suspended.",
        _ => "This request cannot accept another response."
    };

    private bool PermissionActionDeclared(string command)
    {
        var expected = command == "task.allow-permission" ? "Approve" : "Deny";
        return _permissionReview?.Request.AllowedActions.Any(action =>
            string.Equals(action, expected, StringComparison.OrdinalIgnoreCase)) == true;
    }

    private void ClosePermissionReview()
    {
        lock (_gate) _permissionSequence++;
        _permissionOpen = false; _permissionReview = null; _permissionSelection = null;
        _permissionResponded = false; _permissionStatus = "";
    }

    private string? PendingHeaderRunControl
    {
        get
        {
            lock (_gate) return _runControlHeader is { } pending &&
                ReferenceEquals(pending.Owner, _runControlCommand) && pending.Owner.HasLiveWork ? pending.Command : null;
        }
    }

    private string TaskHeaderState(ITaskContextObservation? view)
    {
        var task = view?.Snapshot;
        if (task is null) return "No recorded task";
        var pending = PendingHeaderRunControl;
        if (pending == "task.pause") return "Pausing…";
        if (pending == "task.stop") return "Stopping…";
        if (pending == "task.end-pass") return "Ending pass…";
        if (pending == "task.resume-original" && task.State == TaskExecutionLifecycle.Suspended) return "Resuming…";
        if (task.State == TaskExecutionLifecycle.Completed) return "Completed";
        if (task.State == TaskExecutionLifecycle.Cancelled) return "Stopped";
        if (task.State == TaskExecutionLifecycle.Failed) return "Failed";
        if (_composerView.Source.IsPassPaused) return "Paused";
        if (_workspaceWriteAvailable is { CanRespond: true }) return "Waiting for file approval";
        if (view?.PermissionReview is { CanRespond: true }) return "Waiting for approval";
        if (task.State == TaskExecutionLifecycle.Suspended && task.RecoveryObservation is not null) return "Recovery needed";
        return task.State switch
        {
            TaskExecutionLifecycle.Running => view!.HasObservedLiveExecution ? "Working" : "Saved: running",
            TaskExecutionLifecycle.WaitingSafeBoundary => "Waiting for a safe boundary",
            TaskExecutionLifecycle.Blocked => "Blocked",
            TaskExecutionLifecycle.Suspended => "Suspended",
            _ => "State unavailable"
        };
    }

    private void OnTaskWorkspaceSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (_work.IsRetiring) return;
        var wide = CuiInterfaceScale.LogicalWidth(args.NewSize.Width, CuiInterfaceScale.For(_host)) >= 880;
        if (_reviewWide == wide) return;
        _reviewWide = wide;
        foreach (var path in new[] { "ReviewColumns", "ReviewSecondaryColumn", "ReviewSecondaryRow",
            "WorkspaceWriteColumns", "WorkspaceWriteAfterColumn", "WorkspaceWriteAfterRow" })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(path));
    }

    private sealed record TaskOverviewProjection(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> PlanRows, string ProgressSummary,
        string AcceptanceSummary, string AcceptedWork);

    private TaskOverviewProjection GetTaskOverview(TaskExecutionSnapshot? task)
    {
        if (_overviewProjection is not null && ReferenceEquals(_overviewSnapshot, task)) return _overviewProjection;
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        if (task is not null)
            for (var index = 0; index < task.Plan.Count; index++)
            {
                var action = task.Plan[index];
                rows.Add(new Dictionary<string, object?>
                {
                    ["Id"] = action.ActionId.ToString("D"),
                    ["Number"] = action.State == TaskPlanNodeState.Completed ? "✓" : (index + 1).ToString(),
                    ["Title"] = action.Summary,
                    ["State"] = action.State switch
                    {
                        TaskPlanNodeState.Running => "Recorded: running",
                        TaskPlanNodeState.WaitingSafeBoundary => "Waiting for a safe boundary",
                        TaskPlanNodeState.RequiresReexecution => "Requires re-execution",
                        TaskPlanNodeState.Cancelled => "Stopped",
                        _ => action.State.ToString()
                    },
                    ["HasParent"] = action.ParentActionId is not null,
                    ["Parent"] = action.ParentActionId is { } parent ? $"Parent action: {parent:D}" : "",
                    ["Evidence"] = action.Acceptance is { } acceptance
                        ? $"Owner acceptance recorded at {acceptance.ObservedAt:O}; original attempt {acceptance.AttemptId:D}."
                        : "No owner acceptance is recorded for this action."
                });
            }
        var accepted = task?.Plan.Where(action => action.State == TaskPlanNodeState.Completed && action.Acceptance is not null).ToArray() ?? [];
        var completed = task?.Plan.Count(action => action.State == TaskPlanNodeState.Completed) ?? 0;
        var remaining = task?.Plan.Count(action => action.State is not (TaskPlanNodeState.Completed or TaskPlanNodeState.Superseded)) ?? 0;
        var superseded = task?.Plan.Count(action => action.State == TaskPlanNodeState.Superseded) ?? 0;
        _overviewSnapshot = task;
        return _overviewProjection = new(rows,
            task is null ? "The task's recorded progress is unavailable until it is loaded."
                : task.Plan.Count == 0 ? "No plan steps are recorded for this task."
                : $"{completed} completed · {remaining} remaining" + (superseded == 0 ? "" : $" · {superseded} superseded"),
            task is null ? "Acceptance evidence is unavailable until the task is loaded."
                : $"{accepted.Length} completed action{(accepted.Length == 1 ? "" : "s")} with recorded owner acceptance.",
            task is null ? "Task acceptance records are unavailable until the task is loaded."
                : accepted.Length == 0 ? "No owner-accepted completed actions are present in the current plan."
                : string.Join("\n\n", accepted.Select(action =>
                    $"{action.Summary}\nAccepted at {action.Acceptance!.ObservedAt:O}; original attempt {action.Acceptance.AttemptId:D}.")));
    }

    public bool TryGetValue(string path, out object? value)
    {
        if (TryGetWorkspaceWriteValue(path, out value)) return true;
        if (TryGetTaskHistoryValue(path, out value)) return true;
        if (TryGetAssumptionValue(path, out value)) return true;
        if (TryGetV10ReviewValue(path, out value)) return true;
        var view = _observation; var task = view?.Snapshot;
        var overview = GetTaskOverview(task);
        var hasPermissionNotice = !_permissionOpen && _active && !_work.IsRetiring &&
            _permissionStatus == PermissionReviewChangedStatus && task is not null &&
            task.TaskId == _originalTaskId && task.ExecutionId == _originalRunId && task.ContextId == _conversationId;
        value = path switch
        {
            "Title" => view?.Title ?? "Task",
            "HasTask" => task is not null,
            "ReviewColumns" => _reviewWide ? "2fr 1fr" : "1fr",
            "ReviewSecondaryColumn" => _reviewWide ? 1 : 0,
            "ReviewSecondaryRow" => _reviewWide ? 0 : 1,
            "PlanRows" => overview.PlanRows,
            "HasPlanSteps" => task?.Plan.Count > 0,
            "PlanRevision" => task is null ? "Plan revision unavailable" : $"Plan revision {task.PlanVersion}",
            "ProgressSummary" => overview.ProgressSummary,
            "AcceptanceSummary" => overview.AcceptanceSummary,
            "AcceptedWork" => overview.AcceptedWork,
            "ExecutionSummary" => view?.HasObservedLiveExecution == true
                ? "Live work is observed for this exact task and run."
                : task is null ? "No task execution has been loaded."
                : "Showing saved task state. No live execution is currently observed.",
            "HasFollowUps" => task is not null && (task.Steers.Count != 0 || task.Queue.Count != 0),
            "ProjectSummary" => _developerView?.Project.Project.Name ?? "No resolved Dev project is attached to this task.",
            "HasStatus" => !string.IsNullOrWhiteSpace(_status),
            "HeaderState" => TaskHeaderState(view),
            "ShowPauseOriginal" => task is { State: not (TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed) } &&
                !_composerView.Source.IsPassPaused &&
                IsActionAvailable("task.resume-original") != true && PendingHeaderRunControl != "task.resume-original",
            "ShowResumeOriginal" => task is not null && (_composerView.Source.IsPassPaused ||
                IsActionAvailable("task.resume-original") == true || PendingHeaderRunControl == "task.resume-original"),
            "PauseLabel" => PendingHeaderRunControl == "task.pause" ? "Pausing…" : "Pause",
            "ResumeLabel" => PendingHeaderRunControl == "task.resume-original" ? "Resuming…" : "Resume",
            "StopLabel" => PendingHeaderRunControl == "task.stop" ? "Stopping…" : "Stop",
            "Identities" => task is null ? "No canonical task is recorded." : $"Task {task.TaskId:D}\nRun {task.ExecutionId:D}\nContext {task.ContextId:D}\nSaved revision {task.PersistenceRevision}",
            "Objective" => task?.PromptSummary ?? "Open an existing task conversation; this widget does not start a new task.",
            "Observation" => view?.ExecutionObservation ?? "The original task observation has not been loaded.",
            "Plan" => task is null || task.Plan.Count == 0 ? "No plan action is recorded." : string.Join("\n", task.Plan.Select(action =>
                $"{action.Summary} — {action.State}; action {action.ActionId:D}" +
                (action.Acceptance is null ? " (no mutation acceptance)" : $"; accepted by original attempt {action.Acceptance.AttemptId:D} at {action.Acceptance.ObservedAt:g}") +
                (action.RemediationId is { } request ? $"; recorded remediation {request:D} (not a grant)" : "") +
                (action.RequiredPermissionScopes is { Count: > 0 } scopes ? "; requested scopes: " + string.Join(", ", scopes) : ""))),
            "Checkpoint" => view?.Projection?.CheckpointId is { } checkpoint ? $"Acknowledged checkpoint {checkpoint:D}" : "No acknowledged checkpoint is recorded.",
            "Attempts" => task is null || task.Attempts.Count == 0 ? "No provider attempt is recorded." : string.Join("\n", task.Attempts.Select(attempt =>
                $"{attempt.Id:D}: {attempt.Candidate.ProviderId}/{attempt.Candidate.ModelId}; {attempt.State}; retry of {attempt.RetryOfAttemptId}")),
            "Recovery" => view?.Snapshot?.RecoveryObservation is null
                && view?.Projection?.RecoveryHistory.LastOrDefault() is { } priorRecovery
                    ? $"Prior recovered boundary: {priorRecovery.ReasonCode}; iterator {priorRecovery.IteratorOutcome}; settlement {priorRecovery.SettlementOutcome}. This history does not authorize replay."
                    : view?.RecoveryObservation ?? "No recovery observation has been loaded.",
            "Continuation" => _runControlAvailability is null
                ? "The genuine original run controls are unavailable. Saved state or approval cannot authorize replay."
                : $"Original-owner observation: pause {_runControlAvailability.CanPause}; stop {_runControlAvailability.CanStop}; same-input unstarted resume {_runControlAvailability.CanResumeUnstartedOriginal}; live tool checkpoint resume {_runControlAvailability.CanResumeOriginalToolCheckpoint}; protected cold-journal resume {_runControlAvailability.CanResumeColdOriginal}. Every command revalidates fresh authority.",
            "CanPauseOriginal" => IsActionAvailable("task.pause") == true,
            "CanStopOriginal" => IsActionAvailable("task.stop") == true,
            "CanResumeOriginal" => IsActionAvailable("task.resume-original") == true,
            "HasPermissionReview" => _observation is { HasCurrentCommandIdentity: true, PermissionReview: { } permission } &&
                (permission.CanRespond || permission.AcknowledgedDecision is not null),
            "PermissionOpen" => _permissionOpen,
            "PermissionTitle" => _permissionReview?.Request.Title ?? "Task permission review",
            "PermissionQuestion" => _permissionReview?.Request.Explanation ?? "Loading the actual permission request…",
            "PermissionRequester" => _permissionReview is { } review ? "Requested by " + review.Request.RequestingComponentName : "",
            "PermissionProvider" => _permissionReview?.Request.ProviderName ?? "",
            "PermissionSensitivity" => _permissionReview is { } sensitivityReview
                ? $"Request type: {sensitivityReview.Request.Type}; sensitivity: {sensitivityReview.Request.Sensitivity}."
                : "",
            "PermissionInputs" => _permissionReview is { } inputReview && inputReview.Request.RequiredInputs.Count != 0
                ? string.Join("\n", inputReview.Request.RequiredInputs.Select(input =>
                    $"{input.Label} — {input.InputType}; {(input.Required ? "required" : "optional")}; {input.Sensitivity} sensitivity"))
                : "No additional user inputs are declared by this request.",
            "PermissionAllowedActions" => _permissionReview is { } optionReview
                ? "Owner-declared choices: " + (optionReview.Request.AllowedActions.Count == 0 ? "none" : string.Join(", ", optionReview.Request.AllowedActions))
                : "",
            "PermissionContinuation" => _permissionReview is { } continuationReview
                ? $"Request continuation advertised: {continuationReview.Request.CanResume}; retry advertised: {continuationReview.Request.CanRetry}. This permission decision does not itself resume the task or retry the provider."
                : "",
            "PermissionAction" => _permissionReview is { } actionReview
                ? $"Action {actionReview.Request.ActionId:D}; request {actionReview.Request.Id:D}; task {actionReview.CanonicalTaskContext.TaskId:D}; run {actionReview.CanonicalTaskContext.ExecutionId:D}; context {actionReview.CanonicalTaskContext.ContextId:D}"
                : "",
            "PermissionStatus" => _permissionStatus,
            "HasPermissionNotice" => hasPermissionNotice,
            "PermissionNotice" => hasPermissionNotice ? _permissionStatus : "",
            "CanReviewPermission" => IsActionAvailable("task.review-permission") == true,
            "CanRespondPermission" => IsActionAvailable("task.allow-permission") == true,
            "CanClosePermission" => _permissionOpen && !_permissionPending && !_work.IsRetiring,
            "Instruction" => _instruction,
            "CanSubmit" => IsActionAvailable("task.steer") == true,
            "FollowUps" => task is null ? "" : string.Join("\n", task.Steers.Select(steer => $"Steer: {steer.Summary} — {steer.State}")
                .Concat(task.Queue.Select(queued => $"Queued: {queued.Summary} — {queued.State}"))),
            "Project" => _developerView is { } project ? $"{project.Project.Project.Name}; project {project.Project.Reference.ProjectId:D}, revision {project.Project.Reference.ProjectRevision}\nWorkspace {project.Project.Reference.WorkspaceId:D}, revision {project.Project.Reference.WorkspaceRevision}\nRoot {project.Project.Reference.RootId:D}; environment {project.Project.Root.EnvironmentId}\nRepository {project.Project.Repository?.CanonicalRepositoryId ?? "not configured"}" : "No resolved Dev project is attached to this original task.",
            "CanOpenDev" => IsActionAvailable("dev.open") == true,
            "Status" => _status,
            _ => null
        };
        return path is "Title" or "HasTask" or "ReviewColumns" or "ReviewSecondaryColumn" or "ReviewSecondaryRow" or
            "PlanRows" or "HasPlanSteps" or "PlanRevision" or "ProgressSummary" or "AcceptanceSummary" or "AcceptedWork" or
            "ExecutionSummary" or "HasFollowUps" or "ProjectSummary" or "HasStatus" or "HeaderState" or "ShowPauseOriginal" or "ShowResumeOriginal" or
            "PauseLabel" or "ResumeLabel" or "StopLabel" or "Identities" or "Objective" or "Observation" or "Plan" or "Checkpoint" or "Attempts" or
            "Recovery" or "Continuation" or "CanPauseOriginal" or "CanStopOriginal" or "CanResumeOriginal" or
            "HasPermissionReview" or "PermissionOpen" or "PermissionTitle" or "PermissionQuestion" or "PermissionRequester" or
            "PermissionProvider" or "PermissionSensitivity" or "PermissionInputs" or "PermissionAllowedActions" or
            "PermissionContinuation" or "PermissionAction" or "PermissionStatus" or "HasPermissionNotice" or "PermissionNotice" or "CanReviewPermission" or
            "CanRespondPermission" or "CanClosePermission" or "Instruction" or "CanSubmit" or "FollowUps" or "Project" or "CanOpenDev" or "Status";
    }
    public bool TrySetValue(string path, object? value)
    {
        if (TrySetAssumptionValue(path, value)) return true;
        if (path != "Instruction" || value is not string instruction) return false;
        long generation; lock (_gate) { if (_viewCloseLease is not null) return false; generation = _generation; }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            lock (_gate)
            {
                if (_viewCloseLease is not null || _instruction == instruction) return;
                _instruction = instruction; _instructionVersion++;
            }
            NotifyOriginal(original, generation);
        });
        return true;
    }
    public bool? IsActionAvailable(string command)
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _viewCloseLease is not null) return false;
            return command switch
            {
                "task.refresh" => true,
                "task.pause" or "task.stop" or "task.resume-original" or "task.end-pass" => IsOriginalRunControlAvailable(command),
                "task.review-permission" => !_permissionPending && _observation is
                    { HasCurrentCommandIdentity: true, PermissionReview: not null, Snapshot: { OwnerBinding: not null } },
                "task.allow-permission" or "task.deny-permission" => !_permissionPending && _permissionOpen && !_permissionResponded &&
                    _permissionReview is { CanRespond: true } && _permissionSelection is not null &&
                    _permissionSelection.Snapshot is not null && PermissionActionDeclared(command),
                "task.close-permission" => _permissionOpen && !_permissionPending,
                "task.review-workspace-write" or "task.allow-workspace-write" or "task.deny-workspace-write" or "task.close-workspace-write"
                    => IsWorkspaceWriteActionAvailable(command),
                "task.steer" or "task.queue" => _runControlCommand is not { HasLiveWork: true } &&
                    (command == "task.queue" || _observation?.Snapshot is
                        { State: not (TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed) }) &&
                    !_followUpAdmissionPending && _instructionVersion != _acceptedInstructionVersion &&
                    !string.IsNullOrWhiteSpace(_instruction) && _source.HasConfiguredCommandOwner && _observation?.HasCurrentCommandIdentity == true && _observation.Snapshot?.OwnerBinding is not null,
                "dev.open" => _openDev is not null && _developerView is not null,
                _ => IsAssumptionActionAvailable(command) ?? IsTaskHistoryActionAvailable(command)
            };
        }
    }
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        lock (_gate) if (_viewCloseLease is not null) return ValueTask.CompletedTask;
        if (IsActionAvailable(command) != true) throw new InvalidOperationException("This task operation is unavailable.");
        if (IsWorkspaceWriteCommand(command)) return DispatchWorkspaceWriteAsync(command, cancellationToken);
        if (IsAssumptionCommand(command)) return DispatchAssumptionsAsync(command, parameter, cancellationToken);
        if (HistoryPanel(command) is not null) return DispatchTaskHistoryAsync(command, cancellationToken);
        long generation; lock (_gate) generation = _generation;
        string capturedInstruction; long instructionVersion;
        var followUp = command is "task.steer" or "task.queue";
        lock (_gate)
        {
            if (followUp && (_followUpAdmissionPending || _instructionVersion == _acceptedInstructionVersion))
                throw new InvalidOperationException("This follow-up is already pending or acknowledged. Edit the draft before another submission.");
            capturedInstruction = _instruction; instructionVersion = _instructionVersion;
            if (followUp) { _followUpAdmissionPending = true; _followUpAdmissionVersion = instructionVersion; }
        }
        var captured = _observation; var project = _developerView;
        try { return new(_work.RunAsync(async original =>
        {
            try
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
                using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
                if (followUp)
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => NotifyOriginal(original, generation)).GetTask()).ConfigureAwait(false);
                if (command == "task.refresh") await RefreshOriginalAsync(original, generation, scope.Token).ConfigureAwait(false);
                else if (command == "task.review-permission")
                    await ReviewPermissionAsync(original, generation, captured, scope.Token).ConfigureAwait(false);
                else if (command is "task.allow-permission" or "task.deny-permission")
                    await RespondPermissionAsync(original, generation, command == "task.allow-permission", scope.Token).ConfigureAwait(false);
                else if (command == "task.close-permission")
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        original.DemandPublication();
                        ClosePermissionReview();
                        NotifyOriginal(original, generation);
                    }).GetTask()).ConfigureAwait(false);
                else if (command is "task.steer" or "task.queue")
                {
                    var snapshot = captured?.Snapshot ?? throw new InvalidOperationException("No original canonical task was captured.");
                    var mode = command == "task.steer" ? TaskFollowUpMode.Steer : TaskFollowUpMode.Queue;
                    var actualFollowUp = InvokeOriginalSource(() => _selection is { } selected
                        ? _source.SubmitSelectedFollowUpAsync(selected, snapshot.PersistenceRevision, capturedInstruction, mode, scope.Token, OwnNestedOriginalSource)
                        : _source.SubmitFollowUpAsync(_spaceId, _conversationId, snapshot.TaskId, snapshot.ExecutionId,
                            snapshot.PersistenceRevision, capturedInstruction, mode, scope.Token, OwnNestedOriginalSource));
                    var reply = await original.AwaitAsync(actualFollowUp).ConfigureAwait(false);
                    AcknowledgedFollowUp = reply; // Actual CAS reply survives subsequent UI failure/withdrawal.
                    lock (_gate)
                    {
                        _acceptedInstructionVersion = instructionVersion;
                        // A real ACK clears only the exact admitted draft. New text typed
                        // while the owner was pending belongs to the next instruction.
                        if (_instructionVersion == instructionVersion)
                        { _instruction = ""; _instructionVersion++; }
                    }
                    await RefreshOriginalAsync(original, generation, scope.Token).ConfigureAwait(false);
                }
                else if (command is "task.pause" or "task.stop" or "task.resume-original" or "task.end-pass")
                {
                    var same = captured?.Snapshot ?? throw new InvalidOperationException("No original Task/Run was captured.");
                    await DispatchHeaderRunControlAsync(original, generation, command, same, scope.Token).ConfigureAwait(false);
                }
                else if (command == "dev.open")
                {
                    var current = await original.AwaitAsync(InvokeOriginalSource(() => _development!.OpenAsync(_spaceId,
                        project!.ContextReferenceId, scope.Token, OwnNestedOriginalSource))).ConfigureAwait(false);
                    original.DemandPublication();
                    await original.AwaitAsync(InvokeOriginalSource(() => _openDev!(current))).ConfigureAwait(false);
                }
            }
            finally { if (followUp) ReleaseFollowUpAdmission(instructionVersion); }
        })); }
        catch { if (followUp) ReleaseFollowUpAdmission(instructionVersion); throw; }
    }

    private async Task DispatchHeaderRunControlAsync(DesktopOriginalWorkLifetime.Original original,
        long generation, string command, TaskExecutionSnapshot same, CancellationToken token)
    {
        lock (_gate)
            if (_runControlHeader is not { } existingHeader || !existingHeader.Owner.HasLiveWork)
                _runControlHeader = (original, command);
        // Acquire the original command before optional presentation. A failed header
        // notification must not detach, replace or bypass joining this operation.
        var actual = DispatchOriginalRunControlAsync(original, generation, command, same, token);
        var settlement = original.AwaitAsync(actual); // Enrol the acquired task before any UI callback.
        try
        {
            await PublishRunControlHeaderAsync(original, generation).ConfigureAwait(false);
            await settlement.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
                if (_runControlHeader is { } ownedHeader && ReferenceEquals(ownedHeader.Owner, original))
                    _runControlHeader = null;
            await PublishRunControlHeaderAsync(original, generation).ConfigureAwait(false);
        }
        original.ThrowRetained();
    }

    private async Task PublishRunControlHeaderAsync(DesktopOriginalWorkLifetime.Original original, long generation)
    {
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        try
        {
            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (original.IsPublicationCurrent && IsCurrent(generation)) NotifyOriginal(original, generation);
            }).GetTask()).ConfigureAwait(false);
        }
        catch (Exception error) { original.Retain(error); }
    }

    private void ReleaseFollowUpAdmission(long version)
    {
        lock (_gate)
            if (_followUpAdmissionVersion == version)
            { _followUpAdmissionPending = false; _followUpAdmissionVersion = -1; }
    }

    public Task<DeveloperOperationResult<DeveloperActionObservation>> ExecuteOriginalDeveloperCommandAsync(
        DeveloperCanonicalActionContext originalContext, SpaceDeveloperCommand originalCommand,
        CancellationToken explicitBusinessCancellationToken = default)
    {
        var view = _developerView ?? throw new InvalidOperationException("No original Dev project is attached.");
        if (_development is null) throw new InvalidOperationException("The genuine Dev owner is unavailable.");
        long generation; lock (_gate) generation = _generation;
        return _work.RunAsync(async original =>
        {
            // Admission is checked before acquisition; after acquisition, view retirement
            // cannot replace the explicit business token or discard the actual producer.
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            var actual = InvokeOriginalSource(() => _development.ExecuteAsync(view, originalContext,
                originalCommand, explicitBusinessCancellationToken, OwnNestedOriginalSource));
            var reply = await original.AwaitAsync(actual).ConfigureAwait(false);
            OriginalDeveloperReply = reply;
            return reply;
        });
    }

    private void NotifyOriginal(DesktopOriginalWorkLifetime.Original original, long generation)
    {
        original.DemandPublication(); DemandCurrent(generation);
        try { InvokeOriginalSource(() => { _composerView.RefreshSurface(); return true; }); }
        catch (Exception error) { original.Retain(error); }
        foreach (var callback in PropertyChanged?.GetInvocationList() ?? [])
        {
            original.DemandPublication(); DemandCurrent(generation);
            try { InvokeOriginalSource(() => { ((PropertyChangedEventHandler)callback)(this, new(null)); return true; }); }
            catch (Exception error) { original.Retain(error); }
            original.DemandPublication(); DemandCurrent(generation);
        }
        original.ThrowRetained();
    }
    private void OwnNestedOriginalSource(Action callback) =>
        InvokeOriginalSource(() => { callback(); return true; });
    private T InvokeOriginalSource<T>(Func<T> callback)
    {
        var stack = _sourceCallbacks ??= []; stack.Add(this);
        try { return callback(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }
    public void DemandExternalOriginalRetirementJoin()
    {
        if (_sourceCallbacks?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An actual task-widget source callback cannot join its encompassing close.");
        _work.DemandExternalClose();
        DemandExternalOriginalResumeObservationJoin();
        NativeCanonicalTaskSceneReadiness? readiness; lock (_gate) readiness = _nativeReadinessOwner;
        readiness?.DemandExternalOriginalRetirementJoin();
        _development?.DemandExternalOriginalRetirementJoin(); // Pure borrowed-source dependency guard only.
    }
    /// <summary>View-only reversible admission freeze. This does not stop the durable
    /// Task/Run. A nonempty draft refuses closing rather than discarding unsent text.</summary>
    internal sealed class TaskViewClosePreparation(SpaceTaskWidgetPage owner, long generation, long version)
    {
        internal readonly SpaceTaskWidgetPage Owner = owner;
        internal readonly long Generation = generation, Version = version;
        internal bool Ready;
        internal bool IsCurrent { get { lock (Owner._gate) return Owner.IsCurrentTaskViewLease(this); } }
    }
    private bool IsCurrentTaskViewLease(TaskViewClosePreparation lease) => ReferenceEquals(_viewCloseLease, lease) &&
        lease.Ready && !_work.IsRetiring && lease.Generation == _generation && _instructionVersion == lease.Version && _instruction.Length == 0;
    internal Task<TaskViewClosePreparation?> PrepareTaskViewCloseAsync(CancellationToken caller)
    {
        DemandExternalOriginalRetirementJoin();
        lock (_gate)
        {
            _work.DemandAdmission();
            if (_viewCloseLease is not null) return _viewClosePreparation!;
            if (_instruction.Length != 0 || _followUpAdmissionPending) return Task.FromResult<TaskViewClosePreparation?>(null);
            var lease = new TaskViewClosePreparation(this, _generation, _instructionVersion);
            _viewCloseLease = lease;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _viewCloseOriginals.RemoveAll(task => task.IsCompletedSuccessfully);
            if (_viewCloseOriginals.Count >= 128) { _viewCloseLease = null; throw new InvalidOperationException("Retained Task-view preparations require retirement before another attempt."); }
            _viewClosePreparation = PrepareTaskViewDriverAsync(start.Task, lease, caller);
            _viewCloseOriginals.Add(_viewClosePreparation);
            start.SetResult();
            return _viewClosePreparation;
        }
    }
    private async Task<TaskViewClosePreparation?> PrepareTaskViewDriverAsync(Task start, TaskViewClosePreparation lease, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        var accepted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            Task? composer = null, controls = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _composerView.RefreshSurface();
                InvokeOriginalSource(() => { PropertyChanged?.Invoke(this, new(null)); return true; });
                composer = _composerView.CaptureOriginalActionSettlement();
                if (_lastTaskShow is { IsCompletedSuccessfully: true } shown && shown.Result.State == CuiSceneAvailabilityState.Ready)
                    controls = _host.CaptureOriginalActionSettlement(shown);
            }).GetTask().ConfigureAwait(false);
            foreach (var original in new[] { composer, controls }.OfType<Task>()) await original.ConfigureAwait(false);
            await _work.JoinAdmittedOriginalsAsync().ConfigureAwait(false);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                lease.Ready = true;
                accepted = IsCurrentTaskViewLease(lease);
            }
        }
        catch (Exception primary)
        {
            try { await AbortTaskViewCloseAsync(lease).ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException("Task-view preparation and its actual restoration failed.", primary, cleanup); }
            throw;
        }
        if (!accepted) await AbortTaskViewCloseAsync(lease).ConfigureAwait(false);
        return accepted ? lease : null;
    }
    internal Task AbortTaskViewCloseAsync(TaskViewClosePreparation lease)
    {
        lock (_gate)
        {
            _viewCloseOriginals.RemoveAll(task => task.IsCompletedSuccessfully);
            if (_viewCloseOriginals.Count >= 128) throw new InvalidOperationException("Retained Task-view restoration originals require retirement.");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var actual = AbortTaskViewDriverAsync(start.Task, lease);
            _viewCloseOriginals.Add(actual); start.SetResult();
            return actual;
        }
    }
    private async Task AbortTaskViewDriverAsync(Task start, TaskViewClosePreparation lease)
    {
        await start.ConfigureAwait(false);
        lock (_gate)
        {
            if (!ReferenceEquals(lease.Owner, this)) throw new InvalidOperationException("Foreign Task view preparation.");
            if (!ReferenceEquals(_viewCloseLease, lease) || _work.IsRetiring) return;
            _viewCloseLease = null; _viewClosePreparation = null; lease.Ready = false;
        }
        await Dispatcher.UIThread.InvokeAsync(() =>
        { if (!_work.IsRetiring) { _composerView.RefreshSurface(); InvokeOriginalSource(() => { PropertyChanged?.Invoke(this, new(null)); return true; }); } }).GetTask().ConfigureAwait(false);
    }
    internal Task BeginTaskViewClosePrepared(TaskViewClosePreparation lease)
    {
        DemandExternalOriginalRetirementJoin();
        lock (_gate)
        {
            if (!IsCurrentTaskViewLease(lease)) throw new InvalidOperationException("This exact Task view preparation changed.");
            return _work.CloseAndDrainAsync();
        }
    }

    public void RequestRetirement() => _work.RequestRetirement();
    public Task? OriginalClose => _work.OriginalClose;
    public Task CloseAndDrainAsync() { DemandExternalOriginalRetirementJoin(); return _work.CloseAndDrainAsync(); }
    private Task StopOriginalPresentationAsync()
    {
        NativeCanonicalTaskSceneReadiness? readiness;
        lock (_gate) { _active = false; _generation++; readiness = _nativeReadinessOwner; }
        SizeChanged -= OnTaskWorkspaceSizeChanged;
        if (_subscribed) { _canonical.SnapshotChanged -= OnSnapshotChanged; _canonical.RunActivityInvalidated -= OnRunActivityInvalidated; _subscribed = false; }
        var permissionChanges = Interlocked.Exchange(ref _permissionChanges, null);
        InvokeOriginalSource(() => { permissionChanges?.Dispose(); return true; });
        var failures = new List<Exception>();
        try { DisposeWorkspaceWriteChanges(); } catch (Exception error) { failures.Add(error); }
        RequestOriginalResumeObservationRetirement(failures); // Request every observer, never the business producer.
        Task? nativeClose = null, hostClose = null;
        try { _composerClose ??= _composerView.CloseAsync(); } catch (Exception error) { failures.Add(error); }
        if (readiness is not null)
            try { lock (_gate) nativeClose = _nativeReadinessClose ??= readiness.RequestOriginalRetirementTask(); }
            catch (Exception error) { failures.Add(error); }
        try { hostClose = _hostClose ??= _host.CloseOriginalAsync(); } catch (Exception error) { failures.Add(error); }
        Task[] preparations; lock (_gate) preparations = _viewCloseOriginals.ToArray();
        return JoinOriginalPresentationChildrenAsync([nativeClose, hostClose, _composerClose, .. preparations], failures);
    }
    private static async Task JoinOriginalPresentationChildrenAsync(Task?[] actualTasks, List<Exception> failures)
    {
        foreach (var actual in actualTasks.OfType<Task>().Distinct<Task>(ReferenceEqualityComparer.Instance))
        {
            try { await actual.ConfigureAwait(false); }
            catch (Exception error)
            {
                if (actual.Exception is { InnerExceptions.Count: > 0 } group)
                { foreach (var cause in group.InnerExceptions) if (!failures.Any(value => ReferenceEquals(value, cause))) failures.Add(cause); }
                else if (!failures.Any(value => ReferenceEquals(value, actual.Exception ?? error))) failures.Add(actual.Exception ?? error);
            }
        }
        if (failures.Count > 0) throw new AggregateException("Original Task readiness and host retirement failed.", failures);
    }
    private async Task DetachOriginalPresentationAsync()
    {
        NativeCanonicalTaskSceneReadiness? readiness; Task? actualReadinessClose;
        lock (_gate) { readiness = _nativeReadinessOwner; actualReadinessClose = _nativeReadinessClose; }
        // A child may be captured after Stop while its factory original was pending.
        // Join that same child before any resource detach; no borrowed Home service close.
        var childFailures = new List<Exception>();
        Task? observerClose = null;
        try { observerClose = JoinOriginalResumeObservationRetirementAsync(); } catch (Exception error) { childFailures.Add(error); }
        if (readiness is not null && actualReadinessClose is null)
            try { lock (_gate) actualReadinessClose = _nativeReadinessClose ??= readiness.RequestOriginalRetirementTask(); }
            catch (Exception error) { childFailures.Add(error); }
        Task? composerClose = null;
        try { composerClose = _composerClose ??= _composerView.CloseAsync(); } catch (Exception error) { childFailures.Add(error); }
        await JoinOriginalPresentationChildrenAsync([actualReadinessClose, observerClose, composerClose], childFailures).ConfigureAwait(false);
        if (_hostClose is not { IsCompletedSuccessfully: true })
            throw new InvalidOperationException("The actual task-widget host close did not acknowledge retirement.");
        var actual = InvokeOriginalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            OwnNestedOriginalSource(() => { if (ReferenceEquals(Content, _host)) Content = null; _composerView.Dispose(); })).GetTask());
        await JoinOriginalDispatcherCloseAsync(actual).ConfigureAwait(false);
    }
    internal static async Task JoinOriginalDispatcherCloseAsync(Task actual)
    {
        try { await actual.ConfigureAwait(false); }
        catch (Exception error)
        {
            if (actual.Exception is { } group) throw group;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
    }
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
}
